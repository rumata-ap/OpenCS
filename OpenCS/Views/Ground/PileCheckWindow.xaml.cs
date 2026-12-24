using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Calculations.Sp24;
using CSground.Domain;
using OpenCS.Utilites;
using OpenCS.Services.Ground;

namespace OpenCS.Views.Ground;

public partial class GroundFoundationPage
{
    void CheckPile24_Click(object sender, RoutedEventArgs e)
    {
        if (!PilesGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !PilesGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        if (PilesGrid.SelectedItem is not GroundPile pile)
        {
            MessageBox.Show(Loc.S("Pile24Select"));
            return;
        }
        if (pile.PileType != GroundPileType.Driven || pile.WorkingMode != GroundPileWorkingMode.Friction ||
            pile.SectionShape == GroundPileSectionShape.HollowRound ||
            pile.GammaC != 1 || pile.GammaCr != 1 || pile.GammaCf != 1)
        {
            MessageBox.Show(Loc.S("Pile24Unsupported"));
            return;
        }
        try
        {
            var db = _vm.GroundDb;
            var bores = db.GetGroundBores(_siteId);
            // Только локальные копии диалога. В отчёте видна поправка от отметки ИГИ.
            if (db.GetGroundSite(_siteId)?.UseTerrain == true && db.GetSurvey(_siteId) is { } survey &&
                SurveyTerrainBuilder.Build(survey).Mesh is { } mesh)
                foreach (var bore in bores)
                    if (mesh.TrySampleElevation(bore.X, bore.Y) is double z)
                        bore.Dz = z - bore.ZTop;
            var dialog = new PileCheckWindow(pile, bores, db.GetGroundIges(_siteId)) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            GroundGridHelper.SafeRefresh(PilesGrid);
            RedrawPileSketch();
            SavePiles_Click(sender, e);
        }
        catch (JsonException) { MessageBox.Show(Loc.S("Pile24InvalidJson")); }
    }
}

public partial class PileCheckWindow : Window
{
    record Settings(int BoreId, double Load, double Gamma, bool Column, double Rise = 0,
        double Step = 2, int? FillId = null, bool Other = false, string? Limit = null,
        string? Points = null, bool First = false, double Equivalent = 0);
    readonly GroundPile _pile;
    readonly List<GroundBore> _bores;
    readonly Dictionary<int, GroundIge> _iges;
    readonly JsonObject _parameters;
    static string S(string key) => Loc.S("Pile24" + key);

    public PileCheckWindow(GroundPile pile, List<GroundBore> bores, List<GroundIge> iges)
    {
        InitializeComponent();
        _pile = pile;
        _iges = iges.ToDictionary(x => x.Id);
        _bores = bores;
        _parameters = JsonNode.Parse(pile.ParamsJson) as JsonObject ?? throw new JsonException();
        var saved = _parameters["Sp24Check"]?.Deserialize<Settings>();
        Heading.Text = $"{pile.Name}   ·   {S("Code")}   /   7.2.4";
        Bore.ItemsSource = bores.Select((b, i) => BoreNaming.TreeTitle(b, i + 1)).ToList();
        Bore.SelectedIndex = saved != null ? bores.FindIndex(x => x.Id == saved.BoreId) : bores.Count == 1 ? 0 : -1;
        Shape.SelectedIndex = pile.SectionShape == GroundPileSectionShape.Round ? 1 : 0;
        A.Text = pile.SizeA.ToString();
        B.Text = pile.SizeB.ToString();
        LengthBox.Text = pile.LengthM.ToString();
        Head.Text = (pile.ZHead ?? pile.ZTip + pile.LengthM)?.ToString() ?? "";
        LoadBox.Text = saved?.Load.ToString() ?? "";
        Gamma.Text = (saved?.Gamma ?? 1).ToString();
        Column.IsChecked = saved?.Column ?? false;
        Rise.Text = (saved?.Rise ?? 0).ToString();
        Equivalent.Text = (saved?.Equivalent ?? 0).ToString();
        Step.Text = (saved?.Step ?? 2).ToString();
        FillSoil.ItemsSource = iges;
        FillSoil.SelectedValue = saved?.FillId;
        Other.IsChecked = saved?.Other == true;
        First.IsChecked = saved?.First == true;
        Limit.Text = saved?.Limit;
        Points.Text = saved?.Points;
        FillSoil.SelectionChanged += InvalidateResult;
        Other.Click += InvalidateResult;
        First.Click += InvalidateResult;
        foreach (var box in new[] { A, B, LengthBox, Head, LoadBox, Gamma, Rise, Step, Limit, Points, Equivalent })
            box.TextChanged += InvalidateResult;
        Shape.SelectionChanged += InvalidateResult;
        Bore.SelectionChanged += InvalidateResult;
        Column.Click += InvalidateResult;
        Reset();
    }

    void InvalidateResult(object sender, RoutedEventArgs e) => Reset();

    void Reset()
    {
        B.IsEnabled = Shape.SelectedIndex == 0;
        SaveCheck.IsEnabled = false;
        Trace.Clear();
        Profile.Children.Clear();
        Status.Foreground = Brushes.Firebrick;
        Status.Text = "";
    }

    static double Number(TextBox field) => Parse(field.Text);
    static double Parse(string text) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
            out var v) && double.IsFinite(v) ? v : double.NaN;

    void Apply(object sender, RoutedEventArgs e)
    {
        _pile.SizeA = Number(A);
        _pile.SizeB = B.IsEnabled ? Number(B) : _pile.SizeA;
        _pile.SectionShape = B.IsEnabled ? GroundPileSectionShape.Square : GroundPileSectionShape.Round;
        _pile.LengthM = Number(LengthBox);
        _pile.ZHead = Number(Head);
        _pile.ZTip = _pile.ZHead - _pile.LengthM;
        _parameters["Sp24Check"] = JsonSerializer.SerializeToNode(new Settings(
            _bores[Bore.SelectedIndex].Id, Number(LoadBox), Number(Gamma), Column.IsChecked == true,
            Number(Rise), Number(Step), (FillSoil.SelectedItem as GroundIge)?.Id, Other.IsChecked == true,
            Limit.Text, Points.Text, First.IsChecked == true, Number(Equivalent)));
        _pile.ParamsJson = _parameters.ToJsonString();
        DialogResult = true;
    }

    void Calculate(object sender, RoutedEventArgs e)
    {
        Reset();
        var pile = new GroundPile
        {
            SizeA = Number(A), SizeB = B.IsEnabled ? Number(B) : Number(A),
            SectionShape = B.IsEnabled ? GroundPileSectionShape.Square : GroundPileSectionShape.Round,
            LengthM = Number(LengthBox), ZHead = Number(Head)
        };
        double n = Number(LoadBox), gamma = Number(Gamma);
        if (Bore.SelectedIndex < 0 || !(n >= 0 && gamma >= 1 && pile.SizeA > 0 && pile.SizeB > 0 &&
            pile.LengthM > 0 && double.IsFinite(Number(Head))))
        {
            Status.Text = S("Input");
            return;
        }
        var bore = _bores[Bore.SelectedIndex];
        double head = bore.ZTop + bore.Dz - Number(Head);
        var layers = new List<PileLayer>();
        foreach (var l in bore.Layers.OrderBy(x => x.DepthFrom))
        {
            if (l.DepthFrom > head + pile.LengthM) break;
            if (l.DepthTo <= Math.Max(head, -Number(Rise))) continue;
            string label = $"{l.DepthFrom:g}–{l.DepthTo:g} {S("Meter")}  ";
            if (!_iges.TryGetValue(l.IgeId, out var ige)) { Status.Text = label + S("SoilError"); return; }
            try
            {
                layers.Add(new(l.IgeId, l.DepthFrom, l.DepthTo, PileProfile.Resolve(ige, l)));
            }
            catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException)
            {
                Status.Text = label + ige.Code + "  " + S(ex is NotSupportedException ? "Special" : "SoilError");
                return;
            }
        }
        DrivenPileResult r;
        double rise = Number(Rise);
        var points = new List<GroundSettlement>();
        foreach (string pair in Points.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = pair.Split('/');
            if (fields.Length != 2) { Status.Text = S("Missing"); return; }
            points.Add(new(Parse(fields[0]), Parse(fields[1])));
        }
        PileLayer? fill = null;
        if (rise > 0 && head < 0 && FillSoil.SelectedItem is GroundIge material)
        {
            try { fill = new(material.Id, -rise, 0, PileProfile.Resolve(material, new())); }
            catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException)
            {
                Status.Text = S("Fill") + " · " + S("SoilError");
                return;
            }
        }
        var plan = new PilePlanning(rise, Number(Step), fill, Other.IsChecked == true,
            Number(Limit), points, First.IsChecked == true, Number(Equivalent));
        try { r = DrivenPileCapacity.Calculate(pile, head, layers, n, gamma, Column.IsChecked == true, plan); }
        catch (ArgumentException ex)
        {
            Status.Text = S(ex.ParamName switch
            {
                "settlement" => "Missing",
                "fill" => "Fill",
                "organic" => "Organic",
                "planning" => "PlanError",
                "shallow" => "Shallow",
                "depth" or "IL" => "Range",
                "headDepthM" or "profile" => "Depth",
                "penetration" => "Penetration",
                _ => "Input"
            });
            return;
        }
        Status.Foreground = r.Passed ? Brushes.DarkGreen : Brushes.Firebrick;
        Status.Text = $"{S(r.Passed ? "Pass" : "Fail")}    ·    Fd = {r.FdKn:G8} {S("Force")}    ·    " +
            $"{r.DemandKn:G8} {(r.Passed ? "≤" : ">")} {r.ResistanceKn:G8} {S("Force")}    ·    η = {r.Utilization:P2}";
        if (fill != null) layers.Insert(0, fill);
        Status.Text += "    ·    " + Maximum(r);
        if (r.Slices.Any(x => x.MidDepthM + r.DatumM < 1 && x.Fi.Interpolation.Z1 > 0))
            Status.Text += "    ·    " + S("First");
        Trace.Text = Report(pile, bore, layers, r);
        Trace.ScrollToHome();
        Draw(bore, head, r);
        SaveCheck.IsEnabled = true;
    }

    static string Maximum(DrivenPileResult r) => r.FdKn <= 0 ? S("NoCapacity") :
        $"{S("Max")} N ≤ {r.AllowableKn:F2} {S("Force")} = {r.AllowableTf:F2} {S("Tf")}";

    string Report(GroundPile p, GroundBore bore, List<PileLayer> layers, DrivenPileResult r)
    {
        string m = S("Meter"), kn = S("Force"), kpa = S("Pressure");
        var t = new StringBuilder();
        void Line(string text) => t.AppendLine(text);
        void Interpolation(PileResistance resistance, double depth)
        {
            var q = resistance.Interpolation;
            if (q.ColumnFraction > 0)
            {
                Line($"Iₗ → {q.Z1} {m}    {q.Left1} + {q.ColumnFraction:G6} × ({q.Right1} − {q.Left1}) = {q.Row1:G8} {kpa}");
                Line($"Iₗ → {q.Z2} {m}    {q.Left2} + {q.ColumnFraction:G6} × ({q.Right2} − {q.Left2}) = {q.Row2:G8} {kpa}");
            }
            if (q.DepthFraction is > 0 and < 1)
                Line($"z → {q.Row1:G8} + ({depth:G8} − {q.Z1}) / ({q.Z2} − {q.Z1}) × ({q.Row2:G8} − {q.Row1:G8}) = {q.Value:G8} {kpa}");
        }
        Line($"{_pile.Name}   ·   {Bore.Text}   ·   {S("Code")}");
        Line($"01    {S("Data")}");
        Line($"Z₀ = {bore.ZTop} + ({bore.Dz}) = {bore.ZTop + bore.Dz:G8} {m}");
        Line($"Zₜ = {p.ZHead} − {p.LengthM} = {p.ZHead - p.LengthM:G8} {m}");
        double natural = bore.ZTop + bore.Dz;
        Line($"{S("Grade")} = {natural + Number(Rise):G8} {m}   ΔZ = {Number(Rise)} {m}");
        Line($"{S("Datum")} (7.2 / 2) Z* = {natural:G8} + ({r.DatumM:G8}) = {natural + r.DatumM:G8} {m}");
        Line($"zₜ = Z* − Zₜ = {natural + r.DatumM:G8} − ({p.ZHead - p.LengthM:G8}) = {r.TableTipM:G8} {m}");
        Line($"Δh ≤ {Number(Step)} {m}");
        Line($"7.2.30   ΔZ > 1 {m} {(Number(Rise) > 1 ? "✓" : "−")}   {S("Other")} {(Other.IsChecked == true ? "✓" : "−")}");
        Line($"{S("Equivalent")} = {Number(Equivalent)}");
        if (r.PeatRule)
        {
            double h = Math.Max(0, Number(Rise)) + Number(Equivalent);
            Line($"{S("Peat")} > 0.30 {m} · 7.2.31   H = {h:G8} {m}   " +
                (h < 2 ? "H < 2" : h <= 5 ? "2 ≤ H ≤ 5" : "H > 5"));
        }
        else if (Number(Rise) > 1 || Number(Equivalent) > 0 || Other.IsChecked == true)
            Line($"{S("Profile")}  {Points.Text}    s > sᵤ/2 = {Number(Limit)/2:G8} {S("Mm")}");
        if (r.PeatRule || Number(Rise) > 1 || Number(Equivalent) > 0 || Other.IsChecked == true)
            Line($"{S("Zone")}   h = {r.DragDepthM:G8} {m}   Z = {natural + Number(Rise) - r.DragDepthM:G8} {m}");
        double a = p.SizeA, b = p.SizeB;
        bool round = p.SectionShape == GroundPileSectionShape.Round;
        Line($"A = {(round ? $"π × {a}² / 4" : $"{a} × {b}")} = {r.AreaM2:G8} {m}²");
        Line($"u = {(round ? $"π × {a}" : $"2 × ({a} + {b})")} = {r.PerimeterM:G8} {m}");
        Line($"γc = γR,R = γR,f = 1    (7.2.4, {S("Table")} 7.4 / 1)");
        Line($"\n02    {S("Tip")}   ·   {IgeNaming.TreeTitle(_iges[r.TipIgeId], r.TipIgeId)}");
        Line($"8.14    Δz = {r.TipDepthM:G8} − {r.TipDepthM - r.PenetrationM:G8} = {r.PenetrationM:G8} ≥ {r.RequiredPenetrationM} {m}");
        Interpolation(r.R, r.TableTipM);
        Line($"{S("Table")} 7.2    R = {r.R.TableKpa:G8} × {r.R.Factor} = {r.R.Kpa:G8} {kpa}");
        Line($"Fᵣ = γR,R R A = 1 × {r.R.Kpa:G8} × {r.AreaM2:G8} = {r.TipKn:G8} {kn}");
        Line($"\n03    {S("Shaft")}   ·   {S("Table")} 7.3");
        int i = 0;
        foreach (var l in layers)
        {
            var slices = r.Slices.Where(x => x.TopM >= l.TopM && x.BottomM <= l.BottomM).ToList();
            if (slices.Count == 0) continue;
            var soil = l.Soil;
            Line($"\n{S("Layer")} {++i}   ·   {IgeNaming.TreeTitle(_iges[l.IgeId], l.IgeId)}   ·   {l.TopM}–{l.BottomM} {m}");
            if (soil.Kind >= PileSoilKind.Peat) Line(S(soil.Kind.ToString()));
            else Line(S(soil.Kind.ToString()) + (soil.Kind <= PileSoilKind.SiltySand
                ? " · " + S(soil.Density.ToString()!)
                : $"   Iₗ = {soil.IL}   e = {soil.VoidRatio}" +
                  (soil.Kind == PileSoilKind.SandyLoam ? $"   Iₚ = {soil.PlasticityPercent} %" : "")));
            if (soil.Kind == PileSoilKind.SandyLoam && soil.PlasticityPercent <= 4 && soil.VoidRatio < 0.8)
                Line($"→ {S("SiltySand")}   ({S("Table")} 7.2 / 7)");
            foreach (var x in slices)
            {
                double z = x.MidDepthM + r.DatumM;
                Line($"zᵢ = ({x.TopM:G8} + {x.BottomM:G8}) / 2 + ({r.DatumM:G8}) = {z:G8} {m}    hᵢ = {x.ThicknessM:G8} {m}");
                if (x.ForceKn < 0) Line($"↓ {S("Drag")} · 7.2.31");
                if (x.Fi.Interpolation.Z1 > 0 && z < 1) Line(S("First"));
                Interpolation(x.Fi, Math.Max(1, z));
                Line($"fᵢ = {x.Fi.TableKpa:G8} × {x.Fi.Factor} = {x.Fi.Kpa:G8} {kpa}");
                Line($"ΔFᵢ = u γR,f fᵢ hᵢ = {r.PerimeterM:G8} × 1 × {x.Fi.Kpa:G8} × {x.ThicknessM:G8} = {x.ForceKn:G8} {kn}");
            }
            Line($"Σ ΔFᵢ = {slices.Sum(x => x.ForceKn):G8} {kn}");
        }
        Line($"\n04    {S("Total")}   ·   7.2.4 (7.9)");
        Line($"Σ ΔF⁺ = {r.Slices.Sum(x => Math.Max(0, x.ForceKn)):G8} {kn}    Σ ΔF⁻ = {r.Slices.Sum(x => Math.Min(0, x.ForceKn)):G8} {kn}");
        Line($"Fd = γc (γR,R R A + u Σ γR,f fᵢ hᵢ) = 1 × ({r.TipKn:G8} + {r.ShaftKn:G8}) = {r.FdKn:G8} {kn}");
        Line($"7.1.11 (7.2)    γc,g = {r.GammaCg}   ·   {S("Column")} {(Column.IsChecked == true ? "✓" : "−")}   ·   N = {r.LoadKn} {kn}");
        Line($"γₙ N = {r.GammaN} × {r.LoadKn} = {r.DemandKn:G8} {kn}");
        Line($"Fd / γc,g = {r.FdKn:G8} / {r.GammaCg} = {r.ResistanceKn:G8} {kn}");
        if (r.FdKn > 0) Line($"η = {r.DemandKn:G8} / {r.ResistanceKn:G8} = {r.Utilization:G8} {(r.Passed ? "≤" : ">")} 1    {S(r.Passed ? "Pass" : "Fail")}");
        Line($"N₁ = Fd / (γₙ × 1.4) = {r.FdKn / r.GammaN / 1.4:G8} {kn}");
        if (Column.IsChecked == true && !round && a == b)
            Line($"N > 600 {kn} → N₂ = Fd / (γₙ × 1.6) = {r.FdKn / r.GammaN / 1.6:G8} {kn}");
        Line(Maximum(r) + $"   (1 {S("Tf")} = 9.80665 {kn})");
        return t.ToString();
    }

    void Draw(GroundBore bore, double head, DrivenPileResult r)
    {
        double rise = Number(Rise);
        double start = Math.Min(-Math.Max(0, rise), head);
        double end = Math.Min(bore.Layers.Max(l => l.DepthTo), r.TipDepthM + 2);
        double scale = 388 / (end - start);
        double Y(double depth) => 52 + (depth - start) * scale;
        void Place(UIElement item, double x, double y)
        {
            Canvas.SetLeft(item, x);
            Canvas.SetTop(item, y);
            Profile.Children.Add(item);
        }
        void Label(string text, double x, double y) => Place(new TextBlock
        {
            Text = text, Foreground = Brushes.MidnightBlue, Background = Brushes.WhiteSmoke,
            Padding = new Thickness(3, 1, 3, 1), FontSize = 12
        }, x, y);
        Profile.Height = 578;
        Label(S("Axes"), 8, 8);
        double maxFi = Math.Max(1, r.Slices.Max(x => Math.Abs(x.Fi.Kpa)));
        Label($"|fᵢ| ≤ {maxFi:G6} {S("Pressure")}", 158, 8);
        if (rise > 0)
            Place(new Rectangle { Width = 198, Height = rise * scale, Fill = Brushes.Wheat,
                ToolTip = (FillSoil.SelectedItem as GroundIge)?.Code }, 62, Y(-rise));
        double last = 0;
        foreach (var layer in bore.Layers.OrderBy(l => l.DepthFrom))
        {
            if (layer.DepthFrom >= end) break;
            var y = Y(layer.DepthFrom);
            _iges.TryGetValue(layer.IgeId, out var ige);
            var color = IgePalette.Resolve(ige?.Color ?? IgePalette.Default, ige?.Num ?? 1);
            var title = ige == null ? $"#{layer.IgeId}" : IgeNaming.TreeTitle(ige, ige.Num);
            Place(new Rectangle
            {
                Width = 198, Height = (Math.Min(end, layer.DepthTo) - layer.DepthFrom) * scale,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) { Opacity = 0.57 },
                Stroke = Brushes.SlateGray, StrokeThickness = 0.6, ToolTip = title
            }, 62, y);
            if (y - last >= 20)
            {
                Label($"{layer.DepthFrom:G5}", 4, y - 9);
                last = y;
            }
            if ((Math.Min(end, layer.DepthTo) - layer.DepthFrom) * scale >= 21)
                Place(new TextBlock { Text = title, Width = 98, TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = title, Foreground = Brushes.Black }, 168, y + 3);
        }
        if (rise < 0)
            Place(new Rectangle { Width = 198, Height = -rise * scale, Fill = Brushes.White, Opacity = 0.85 }, 62, Y(0));
        void Level(string key, double depth, Brush brush, int row)
        {
            Place(new Line { X2 = 204, Stroke = brush, StrokeThickness = 1.6,
                StrokeDashArray = new DoubleCollection { 5, 2 }, ToolTip = S(key) }, 58, Y(depth));
            Place(new Rectangle { Width = 20, Height = 3, Fill = brush }, 12, 477 + 20 * row);
            Label($"{S(key)}   {bore.ZTop + bore.Dz - depth:F3} {S("Meter")}", 38, 468 + 20 * row);
        }
        Place(new Rectangle { Width = 20, Height = 9, Fill = Brushes.Crimson }, 12, 562);
        Label($"↓ {S("Drag")}   (−fᵢ)", 38, 556);
        Level("Natural", 0, Brushes.ForestGreen, 0);
        Level("Grade", -rise, Brushes.DarkOrange, 1);
        Level("Datum", -r.DatumM, Brushes.RoyalBlue, 2);
        if (r.DragDepthM > 0) Level("Zone", r.DragDepthM - rise, Brushes.Crimson, 3);
        Place(new Rectangle { Width = 24, Height = (r.TipDepthM - head) * scale,
            Stroke = Brushes.MidnightBlue, StrokeThickness = 2, Fill = Brushes.WhiteSmoke }, 109, Y(head));
        foreach (var s in r.Slices)
            Place(new Rectangle { Width = 32 * Math.Abs(s.Fi.Kpa) / maxFi,
                Height = s.ThicknessM * scale, Fill = s.ForceKn < 0 ? Brushes.Crimson : Brushes.Teal,
                ToolTip = $"fᵢ = {s.Fi.Kpa:G6} {S("Pressure")}" }, s.ForceKn < 0 ? 134 : 108 - 32 * Math.Abs(s.Fi.Kpa) / maxFi, Y(s.TopM));
        Label($"N ↓ {r.LoadKn:G6} {S("Force")}", 95, Y(head) - 21);
        Label($"▲ {r.TipDepthM:G6} {S("Meter")}  ·  R = {r.R.Kpa:G6} {S("Pressure")}", 70, Y(r.TipDepthM));
    }
}
