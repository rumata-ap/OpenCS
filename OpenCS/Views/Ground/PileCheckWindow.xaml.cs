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
            var dialog = new PileCheckWindow(pile, _vm.GroundDb.GetGroundBores(_siteId),
                _vm.GroundDb.GetGroundIges(_siteId)) { Owner = Window.GetWindow(this) };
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
    record Settings(int BoreId, double Load, double Gamma, bool Column);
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
        foreach (var box in new[] { A, B, LengthBox, Head, LoadBox, Gamma })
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

    static double Number(TextBox field) =>
        double.TryParse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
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
            _bores[Bore.SelectedIndex].Id, Number(LoadBox), Number(Gamma), Column.IsChecked == true));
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
        try { r = DrivenPileCapacity.Calculate(pile, head, layers, n, gamma, Column.IsChecked == true); }
        catch (ArgumentException ex)
        {
            Status.Text = S(ex.ParamName switch
            {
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
        Trace.Text = Report(pile, bore, layers, r);
        Trace.ScrollToHome();
        Draw(bore, head, r);
        SaveCheck.IsEnabled = true;
    }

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
        Line($"zₜ = Z₀ − Zₜ = {bore.ZTop + bore.Dz:G8} − ({p.ZHead - p.LengthM:G8}) = {r.TipDepthM:G8} {m}");
        double a = p.SizeA, b = p.SizeB;
        bool round = p.SectionShape == GroundPileSectionShape.Round;
        Line($"A = {(round ? $"π × {a}² / 4" : $"{a} × {b}")} = {r.AreaM2:G8} {m}²");
        Line($"u = {(round ? $"π × {a}" : $"2 × ({a} + {b})")} = {r.PerimeterM:G8} {m}");
        Line($"γc = γR,R = γR,f = 1    (7.2.4, {S("Table")} 7.4 / 1)");
        Line($"\n02    {S("Tip")}   ·   {IgeNaming.TreeTitle(_iges[r.TipIgeId], r.TipIgeId)}");
        Line($"8.14    Δz = {r.TipDepthM:G8} − {r.TipDepthM - r.PenetrationM:G8} = {r.PenetrationM:G8} ≥ {r.RequiredPenetrationM} {m}");
        Interpolation(r.R, r.TipDepthM);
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
            Line(S(soil.Kind.ToString()) + (soil.Kind <= PileSoilKind.SiltySand
                ? " · " + S(soil.Density.ToString()!)
                : $"   Iₗ = {soil.IL}   e = {soil.VoidRatio}" +
                  (soil.Kind == PileSoilKind.SandyLoam ? $"   Iₚ = {soil.PlasticityPercent} %" : "")));
            if (soil.Kind == PileSoilKind.SandyLoam && soil.PlasticityPercent <= 4 && soil.VoidRatio < 0.8)
                Line($"→ {S("SiltySand")}   ({S("Table")} 7.2 / 7)");
            foreach (var x in slices)
            {
                Line($"zᵢ = ({x.TopM:G8} + {x.BottomM:G8}) / 2 = {x.MidDepthM:G8} {m}    hᵢ = {x.ThicknessM:G8} {m}");
                Interpolation(x.Fi, x.MidDepthM);
                Line($"fᵢ = {x.Fi.TableKpa:G8} × {x.Fi.Factor} = {x.Fi.Kpa:G8} {kpa}");
                Line($"ΔFᵢ = u γR,f fᵢ hᵢ = {r.PerimeterM:G8} × 1 × {x.Fi.Kpa:G8} × {x.ThicknessM:G8} = {x.ForceKn:G8} {kn}");
            }
            Line($"Σ ΔFᵢ = {slices.Sum(x => x.ForceKn):G8} {kn}");
        }
        Line($"\n04    {S("Total")}   ·   7.2.4 (7.9)");
        Line($"Fd = γc (γR,R R A + u Σ γR,f fᵢ hᵢ) = 1 × ({r.TipKn:G8} + {r.ShaftKn:G8}) = {r.FdKn:G8} {kn}");
        Line($"7.1.11 (7.2)    γc,g = {r.GammaCg}   ·   {S("Column")} {(Column.IsChecked == true ? "✓" : "−")}   ·   N = {r.LoadKn} {kn}");
        Line($"γₙ N = {r.GammaN} × {r.LoadKn} = {r.DemandKn:G8} {kn}");
        Line($"Fd / γc,g = {r.FdKn:G8} / {r.GammaCg} = {r.ResistanceKn:G8} {kn}");
        Line($"η = {r.DemandKn:G8} / {r.ResistanceKn:G8} = {r.Utilization:G8} {(r.Passed ? "≤" : ">")} 1    {S(r.Passed ? "Pass" : "Fail")}");
        return t.ToString();
    }

    void Draw(GroundBore bore, double head, DrivenPileResult r)
    {
        double start = Math.Min(0, head);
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
        Profile.Height = 465;
        Label(S("Axes"), 8, 8);
        double maxFi = r.Slices.Max(x => x.Fi.Kpa);
        Label($"▰  fᵢ ≤ {maxFi:G6} {S("Pressure")}", 158, 8);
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
                    ToolTip = title, Foreground = Brushes.Black }, 158, y + 3);
        }
        Place(new Rectangle { Width = 24, Height = (r.TipDepthM - head) * scale,
            Stroke = Brushes.MidnightBlue, StrokeThickness = 2, Fill = Brushes.WhiteSmoke }, 109, Y(head));
        foreach (var s in r.Slices)
            Place(new Rectangle { Width = 32 * s.Fi.Kpa / maxFi,
                Height = Math.Max(1, s.ThicknessM * scale - 1), Fill = Brushes.Teal,
                ToolTip = $"fᵢ = {s.Fi.Kpa:G6} {S("Pressure")}" }, 108 - 32 * s.Fi.Kpa / maxFi, Y(s.TopM));
        Label($"N ↓ {r.LoadKn:G6} {S("Force")}", 95, Y(head) - 21);
        Label($"▲ {r.TipDepthM:G6} {S("Meter")}  ·  R = {r.R.Kpa:G6} {S("Pressure")}", 70, Y(r.TipDepthM));
    }
}
