using System.ComponentModel;
using CSground.Geometry;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CSground.Calculations.Sp22;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS.Views.Ground;

public partial class GroundResultsWindow : Window
{
    readonly AppViewModel vm;
    readonly GroundSiteBundle bundle;
    GroundReport? report;
    int? first;
    bool loading;
    readonly Dictionary<GroundField, (double Low, double High)> limits = [];
    readonly Dictionary<GroundField, (double Low, double High)> locked = [];
    static string S(string key) => Loc.S("Gr" + key);
    static string TitleOf(GroundField f) => Loc.S((f is GroundField.Wmm or GroundField.LocalC1
        or GroundField.LocalC2 or GroundField.BackgroundMm ? "Gr" : "GroundCalc") + f);

    public GroundResultsWindow(AppViewModel vm, int siteId, GroundCalcResult saved)
    {
        InitializeComponent();
        this.vm = vm;
        bundle = GroundSiteBundle.Load(vm.GroundDb, siteId)!;
        first = saved.Id;
        Swatch.Fill = GroundResultMapView.Hatch;
        Map.Selected = UpdateInspector;
        Map.Hovered = (p, x, y) => Hover.Text = $"X {x:F3}   Y {y:F3}    {Describe(p)}";
        Map.Zoomed = z => Zoom.Text = z.ToString("P0");
        Map.IsPan = () => Pan.IsChecked == true;
        Map.UseSnap = () => Snap.IsChecked == true;
        Map.UseB = () => PickB.IsChecked == true;
        Foundation.ItemsSource = bundle.AllFoundations.Where(f => bundle.CalcResults.Any(r =>
            r.TargetType == GroundCalcTargetType.Foundation && r.TargetId == f.Id)).ToList();
        Foundation.SelectedValue = saved.TargetId;
        vm.PropertyChanged += ProjectChanged;
        Closed += (_, _) => { CancelProbe(); vm.PropertyChanged -= ProjectChanged; };
        Activated += (_, _) => CheckState();
    }

    void ProjectChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.ProjectTitle)) Close();
        if (e.PropertyName != nameof(AppViewModel.LangID)) return;
        foreach (ComboBoxItem item in Reports.Items)
            item.Content = ReportLabel(bundle.CalcResults.First(r => Equals(r.Id, item.Tag)));
        if (report == null)
        {
            Summary.Text = S("Invalid");
            CenterTitle.Text = S("NoLayers");
            return;
        }
        CancelProbe();
        compared = default;
        Hover.Text = "";
        RefreshSummary(report);
        foreach (ListBoxItem item in Fields.Items)
            item.Content = item.Tag is GroundField field ? TitleOf(field) : S((string)item.Tag);
        foreach (var column in Table.Columns)
            column.Header = TableTitle(column.SortMemberPath);
        foreach (var column in ProfileTable.Columns)
            column.Header = ProfileTitle(column.SortMemberPath);
        if (Map.Data is { } map)
        {
            RefreshCaption(map);
            RefreshScale();
            UpdateInspector();
        }
        CheckState();
    }

    static string ReportLabel(GroundCalcResult r) =>
        $"#{r.Id}   {Loc.S(GroundCalculationService.Key(r.CalcKind))}   {r.CreatedAt}";

    void RefreshSummary(GroundReport report)
    {
        Summary.Text = GroundCalculationService.Summary(report);
        var notes = report.Warnings.Select(k => Loc.S(k)).ToList();
        if (report.Coupled is { } m)
        {
            BalanceTab.IsEnabled = true;
            Balance.Text = string.Format(S("BalanceText"), m.AppliedKn, m.InsideKn, m.OutsideKn,
                m.InsideKn + m.OutsideKn, m.ContactKn, m.Balance) + Environment.NewLine + Summary.Text;
            if (m.LiftOffEnabled) notes.Add(S("Caution"));
        }
        Notes.Text = notes.Count > 0 ? string.Join(Environment.NewLine, notes) : S("NoIssues");
        NotesTab.Header = $"{S("Notes")} ({notes.Count})";
    }

    void RefreshCaption(GroundResultMap map)
    {
        var f = map.Field;
        Caption.Text = Unit.Text = TitleOf(f);
        Explanation.Text = map.Cells.Length > 0 ? S("CellInfo") : f >= GroundField.Q ? S("Points") :
            f == GroundField.ReactionKn ? S("Reactions") : "";
    }

    void FoundationChanged(object sender, SelectionChangedEventArgs e)
    {
        Reports.Items.Clear();
        foreach (var r in bundle.CalcResults.Where(r => r.TargetType == GroundCalcTargetType.Foundation &&
            Equals(r.TargetId, Foundation.SelectedValue)))
            Reports.Items.Add(new ComboBoxItem { Tag = r.Id, Content = ReportLabel(r) });
        if (first.HasValue) Reports.SelectedValue = first.Value;
        else Reports.SelectedIndex = 0;
        first = null;
    }

    // Кеш принадлежит одному открытому отчёту с неизменными параметрами.
    readonly GroundProfileRequests profiles = new();
    Point2d? aPoint, bPoint;
    GroundVertical? aProfile, bProfile;
    (GroundVertical? A, GroundVertical? B) compared;
    string? restriction, message;

    GroundSiteBundle? CheckState()
    {
        if (report == null || Reports.SelectedValue is not int id) return null;
        var current = GroundSiteBundle.Load(vm.GroundDb, bundle.Site.Id);
        bool valid = GroundCalculationService.IsCurrent(current, bundle, id, report.Options);
        State.Text = valid ? S("Current") : Loc.S("GroundCalcStale");
        State.Foreground = valid ? Brushes.SeaGreen : Brushes.DarkRed;
        restriction = valid ? GroundCalculationService.ProbeRestriction(
            bundle.CalcResults.Single(r => r.Id == id).CalcKind, report) : "GroundCalcStale";
        if (!valid) ResetProfiles();
        RefreshDepth();
        return valid ? current : null;
    }

    void CancelProbe()
    {
        profiles.Cancel();
        message = null;
    }

    void ResetProfiles()
    {
        CancelProbe();
        profiles.Reset();
        aProfile = bProfile = null;
        aPoint = bPoint = null;
    }

    void CenterClick(object sender, RoutedEventArgs e)
    {
        CancelProbe();
        aProfile = bProfile = null;
        RefreshDepth();
    }

    void RefreshDepth()
    {
        static Point2d? PointOf(GroundProbe? p) => p == null ? null : new(p.X, p.Y);
        var a = PointOf(Map.A);
        var b = PointOf(Map.B);
        if (aPoint != a || bPoint != b)
        {
            CancelProbe();
            if (aPoint != a) aProfile = null;
            if (bPoint != b) bProfile = null;
            aPoint = a;
            bPoint = b;
        }
        bool enabled = report != null && restriction == null;
        CalculateA.IsEnabled = enabled && a != null;
        CalculateB.IsEnabled = enabled && b != null;
        ShowCenter.IsEnabled = report?.Layers.Length > 0;
        var title = new List<string>();
        if (aProfile == null && bProfile == null)
        {
            Depth.Set(report?.Layers ?? [], report?.Hc ?? 0);
            title.Add(report?.Layers.Length > 0
                ? $"{S("Central")}  ·  {Loc.S("GroundCalcSmm")}  {report.Smm:G6}" : S("NoLayers"));
        }
        else
        {
            Depth.Compare(aProfile, bProfile);
            title.Add(report!.Options.ReactionsFrom is int source ? string.Format(S("Reaction"), source) : S("Original"));
            string DescribeProfile(string label, GroundVertical p) =>
                $"{label}  X {p.Point.X:F3}  Y {p.Point.Y:F3}  {Loc.S("GroundCalcSmm")} {p.SpMm:G5}  {Loc.S("GroundCalcHc")} {p.Hc:G4}";
            if (aProfile != null) title.Add(DescribeProfile("A ━", aProfile));
            if (bProfile != null) title.Add(DescribeProfile("B ┄", bProfile));
        }
        if (restriction != null && restriction != "GrNoLayers") title.Add(Loc.S(restriction));
        else if (message != null) title.Add(message);
        else if (enabled && a == null && b == null && Map.Data != null) title.Add(S("Pick"));
        CenterTitle.Text = string.Join("   ·   ", title);
        RefreshComparison();
    }

    void RefreshComparison()
    {
        bool both = aProfile != null && bProfile != null;
        ComparePrompt.Visibility = !both && restriction == null && Map.Data != null ? Visibility.Visible : Visibility.Collapsed;
        ProfilePanel.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(compared.A, aProfile) && ReferenceEquals(compared.B, bProfile)) return;
        compared = (aProfile, bProfile);
        if (aProfile is not { } a || bProfile is not { } b)
        {
            ProfileTable.ItemsSource = null;
            ProfileSummary.Text = "";
            return;
        }
        double distance = double.Hypot(b.Point.X - a.Point.X, b.Point.Y - a.Point.Y);
        double delta = b.SpMm - a.SpMm;
        string source = report!.Options.ReactionsFrom is int id ? string.Format(S("Reaction"), id) : S("Original");
        ProfileSummary.Text = $"{source}   ·   {Loc.S("GroundCalcSmm")}   A {a.SpMm:G6}   B {b.SpMm:G6}   B − A {delta:G6}" +
            (distance > 0 ? $"   |ΔSp| / L {Math.Abs(delta) / 1000 / distance:G5}" : "") +
            $"   ·   {Loc.S("GroundCalcHc")}   A {a.Hc:G5}   B {b.Hc:G5}";
        ProfileTable.ItemsSource = GroundResultsVM.CompareDepths(a.Rows, b.Rows);
    }

    static string ProfileTitle(string name)
    {
        string unit = name.Contains("Gravity") ? Loc.S("GroundCalcSigmaG")
            : name.Contains("Pressure") ? Loc.S("GroundCalcSigmaP") : S("Total");
        string label = name.StartsWith("Delta", StringComparison.Ordinal) ? "B − A" : name[^1].ToString();
        return name == "Z" ? Loc.S("GroundCalcZ") : $"{label}\n{unit}";
    }

    void ProfileColumnCreated(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        string name = e.PropertyName;
        e.Column.SortMemberPath = name;
        e.Column.Header = ProfileTitle(name);
        if (e.Column is DataGridTextColumn col)
            col.Binding = new System.Windows.Data.Binding(name)
            {
                StringFormat = "G6",
                ConverterCulture = System.Globalization.CultureInfo.CurrentCulture
            };
    }

    void ProfileColumnsReady(object sender, EventArgs e)
    {
        var columns = ((DataGrid)sender).Columns;
        if (columns.Count != 10) return;
        // Для каждой величины рядом стоят A, B и их разность.
        columns.Single(c => c.SortMemberPath == nameof(GroundResultsVM.DepthPair.DeltaGravity)).DisplayIndex = 3;
        columns.Single(c => c.SortMemberPath == nameof(GroundResultsVM.DepthPair.DeltaPressure)).DisplayIndex = 6;
    }

    async void ProbeClick(object sender, RoutedEventArgs e)
    {
        CancelProbe();
        var current = CheckState();
        bool isB = sender == CalculateB;
        if (current == null || restriction != null || Reports.SelectedValue is not int id ||
            (isB ? bPoint : aPoint) is not { } point) return;
        message = (isB ? "B · " : "A · ") + S("Calculating");
        RefreshDepth();
        try
        {
            var value = await profiles.GetAsync(point,
                token => Task.Run(() => GroundCalculationService.Probe(current, bundle, id, point, token), token),
                () => CheckState() != null);
            if (value == null) return;
            if (isB) bProfile = value;
            else aProfile = value;
            message = null;
        }
        catch (Exception ex)
        {
            message = (isB ? "B · " : "A · ") + (ex is GroundInputException input ? GroundCalculationService.FormatError(input) : S("ProfileError"));
        }
        RefreshDepth();
    }

    void ReportChanged(object sender, SelectionChangedEventArgs e)
    {
        ResetProfiles();
        CalculateA.IsEnabled = CalculateB.IsEnabled = ShowCenter.IsEnabled = false;
        loading = true;
        Fields.Items.Clear();
        limits.Clear();
        Map.Reset();
        RefreshComparison();
        Depth.Set([], 0);
        Table.ItemsSource = null;
        report = null;
        PickB.IsChecked = false;
        Inspector.Text = Comparison.Text = Balance.Text = Notes.Text = Hover.Text = State.Text = Caption.Text = "";
        Ticks.Children.Clear();
        RangeNote.Text = Unit.Text = Low.Text = High.Text = Explanation.Text = "";
        Bands.Children.Clear();
        Minimum.Content = Maximum.Content = null;
        SummaryPanel.Visibility = Visibility.Visible;
        ScalePanel.Visibility = Visibility.Collapsed;
        Summary.Text = S("Invalid");
        CenterTitle.Text = S("NoLayers");
        BalanceTab.IsEnabled = false;
        NotesTab.Header = S("Notes");
        loading = false;
        if (Reports.SelectedValue is not int id) return;
        try { report = GroundResultsVM.Read(bundle.CalcResults, id); }
        catch (JsonException) { return; }
        try { report = GroundResultMap.RestoreGeometry(report, bundle.CalcResults.First(r => r.Id == id), bundle); }
        catch (GroundInputException) { /* Неполные исходные данные — оставляем сохранённые центры. */ }
        CheckState();
        RefreshSummary(report);
        Table.ItemsSource = report.Layers;
        foreach (var f in GroundResultsVM.Fields(report))
        {
            if (f is GroundField.Wmm or GroundField.Q)
                Fields.Items.Add(new ListBoxItem
                {
                    Tag = f == GroundField.Q ? "Layered" : "SlabSoil",
                    Content = S(f == GroundField.Q ? "Layered" : "SlabSoil"),
                    IsEnabled = false,
                    FontWeight = FontWeights.SemiBold
                });
            Fields.Items.Add(new ListBoxItem { Content = TitleOf(f), Tag = f });
        }
        if (Fields.Items.Count > 1) Fields.SelectedIndex = 1;
        else if (report.Layers.Length > 0) { Tabs.SelectedIndex = 0; Expand(true); }
    }

    void FieldChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || report == null || Fields.SelectedItem is not ListBoxItem { Tag: GroundField f }) return;
        loading = true;
        var map = new GroundResultMap(report, f);
        SummaryPanel.Visibility = Visibility.Collapsed;
        ScalePanel.Visibility = Visibility.Visible;
        RefreshCaption(map);
        Table.ItemsSource = f >= GroundField.Q ? report.Points.Select((p, i) => new { Number = i + 1, p.X, p.Y, p.Q, p.Smm, p.Hc, p.C1, p.C2 }).ToArray()
            : map.Element ? report.Coupled!.Cells.Select((t, i) => new { Number = i + 1, A = t.A + 1, B = t.B + 1, C = t.C + 1, t.Plate, t.C1, t.C2 }).ToArray()
            : report.Coupled!.Nodes.Select((p, i) => GroundResultsVM.NodeRow(p, i)).ToArray();
        Basis.SelectedIndex = map.Element || map.Cells.Length > 0 && !map.CanSmooth ? 1 : map.Discrete ? 2 : 0;
        Basis.IsEnabled = !map.Element && !map.Discrete;
        ((ComboBoxItem)Basis.Items[0]).IsEnabled = map.Cells.Length == 0 || map.CanSmooth;
        var mosaic = (ComboBoxItem)Basis.Items[1];
        mosaic.IsEnabled = map.Element || map.Cells.Length > 0;
        mosaic.SetResourceReference(ContentControl.ContentProperty, map.Cells.Length > 0 ? "GrCellMap" : "GrCells");
        Extent.IsEnabled = Mute.IsEnabled = f < GroundField.Q;
        Mesh.IsEnabled = Outline.IsEnabled = f < GroundField.Q || map.Cells.Length > 0;
        Snap.IsEnabled = !map.Element && !map.Discrete && (map.Cells.Length == 0 || map.CanSmooth);
        Lines.IsEnabled = Basis.SelectedIndex == 0;
        LockScale.IsChecked = locked.ContainsKey(f);
        Map.Set(map);
        loading = false;
        RefreshScale();
        UpdateInspector();
    }

    void RefreshScale()
    {
        if (Map.Data is not { } m) return;
        if (!locked.TryGetValue(m.Field, out var range) && !limits.TryGetValue(m.Field, out range))
            range = (m.Min.Value, m.Max.Value);
        Low.Text = range.Low.ToString("G5");
        High.Text = range.High.ToString("G5");
        RangeNote.Text = m.Min.Value < range.Low || m.Max.Value > range.High ? S("Outside") : "";
        Minimum.Content = $"{S("Min")} {m.Min.Value:G5} ↗";
        Maximum.Content = $"{S("Max")} {m.Max.Value:G5} ↗";
        Map.SetScale(range.Low, range.High);
        Bands.Children.Clear();
        foreach (var brush in Map.Colors.Reverse())
            Bands.Children.Add(new Border { Background = brush });
        Ticks.Children.Clear();
        bool constant = Map.Levels.Length == 1;
        Bands.Height = constant ? 20 : 20 * Map.Colors.Length;
        Bands.VerticalAlignment = Ticks.VerticalAlignment = VerticalAlignment.Top;
        Ticks.Margin = new Thickness(5, constant ? 10 : 0, 0, 0);
        foreach (var v in Map.Levels.Reverse())
        {
            var label = new TextBlock
            {
                Text = v.ToString("G5"),
                ToolTip = v.ToString("G12"),
                FontSize = 13,
                Height = 20,
                LineHeight = 20,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Ticks.Children.Add(label);
        }
        DrawOptions();
    }

    void LockChanged(object sender, RoutedEventArgs e)
    {
        if (Map.Data is not { } m) return;
        if (LockScale.IsChecked == true) locked[m.Field] = (Map.Levels.First(), Map.Levels.Last());
        else locked.Remove(m.Field);
        RefreshScale();
    }
    void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (Map.Data is not { } m) return;
        if (!double.TryParse(Low.Text, out var lo) || !double.TryParse(High.Text, out var hi) ||
            !double.IsFinite(hi - lo) || hi <= lo) { RangeNote.Text = S("Range"); return; }
        limits[m.Field] = (lo, hi);
        if (LockScale.IsChecked == true) locked[m.Field] = (lo, hi);
        RefreshScale();
    }
    void AutoClick(object sender, RoutedEventArgs e)
    {
        if (Map.Data is not { } m) return;
        locked.Remove(m.Field);
        limits.Remove(m.Field);
        LockScale.IsChecked = false;
        RefreshScale();
    }

    string Describe(GroundProbe? p) => p == null ? "—" :
        $"{string.Format(S(p.Kind.ToString()), p.Index + 1)}   ·   {Unit.Text}   {p.Value:G6}";
    void UpdateInspector()
    {
        var a = Map.A; var b = Map.B;
        string Block(string key, GroundProbe? p) => p == null ? key + "   —" :
            $"{key}    X {p.X:F3}    Y {p.Y:F3}\n{Describe(p)}";
        var text = Block("A", a) + "\n" + Block("B", b);
        if (a != null && b != null && Map.Data is { } m)
        {
            var diff = GroundResultsVM.Compare(a, b, m.Field);
            text += $"\nB − A   {diff.Delta:G6}    {string.Format(S("Distance"), diff.Distance)}";
            if (diff.Ratio is { } r) text += $"\n|Δ| / L    {r:G5}";
        }
        Inspector.Text = Comparison.Text = text;
        if (!loading) RefreshDepth();
    }

    static string TableTitle(string name) => name switch
        {
            "Number" => "№",
            "Plate" => S("Plate"),
            "Wmm" => S("Wmm"),
            _ => Loc.S("GroundCalc" + name, name)
        };

    void ColumnCreated(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        e.Column.SortMemberPath = e.PropertyName;
        e.Column.Header = TableTitle(e.PropertyName);
        if (e.Column is DataGridTextColumn col) col.Binding = new System.Windows.Data.Binding(e.PropertyName) { StringFormat = "G6", ConverterCulture = System.Globalization.CultureInfo.CurrentCulture };
    }
    void DrawOptions()
    {
        if (loading || Map?.Data is not { } data) return;
        if (data.Cells.Length > 0)
        {
            data.Smooth = Basis.SelectedIndex == 0 && data.CanSmooth;
            Explanation.Text = S(data.Smooth ? "IdwInfo" : "CellInfo");
            if (data.SeparateBoundary && Outline.IsChecked == true)
                Explanation.Text += Environment.NewLine + S("PressureEdge");
            Snap.IsEnabled = data.Smooth;
            Snap.SetResourceReference(ContentControl.ContentProperty, "GrSnapCenter");
            Map.Set(data);
            UpdateInspector();
        }
        else Snap.SetResourceReference(ContentControl.ContentProperty, "GrSnap");
        Map.Rebuild(Mesh.IsChecked == true, Lines.IsChecked == true,
            Labels.IsChecked == true, Outline.IsChecked == true, Mute.IsChecked == true, Basis.SelectedIndex == 2);
    }
    void OptionsChanged(object sender, RoutedEventArgs e) => DrawOptions();
    void BasisChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || Lines == null) return;
        Lines.IsEnabled = Basis.SelectedIndex == 0;
        DrawOptions();
    }
    void ExtentChanged(object sender, SelectionChangedEventArgs e) => Map?.Fit(Extent.SelectedIndex);
    void FitClick(object sender, RoutedEventArgs e) => Map.Fit(Extent.SelectedIndex);
    void ZoomIn(object sender, RoutedEventArgs e) => Map.Zoom(1.25);
    void ZoomOut(object sender, RoutedEventArgs e) => Map.Zoom(.8);
    void MinClick(object sender, RoutedEventArgs e) => Map.Locate(Map.Data?.Min);
    void MaxClick(object sender, RoutedEventArgs e) => Map.Locate(Map.Data?.Max);
    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Map.ClearSelection(); PickB.IsChecked = false; }
    }
    void PanelsClick(object sender, RoutedEventArgs e)
    {
        bool open = LeftPanel.Width.Value == 0;
        LeftPanel.MinWidth = open ? 155 : 0;
        RightPanel.MinWidth = open ? 220 : 0;
        LeftPanel.Width = new(open ? 220 : 0);
        RightPanel.Width = new(open ? 316 : 0);
    }
    void Expand(bool open)
    {
        Bottom.Height = new(open ? Math.Clamp(ActualHeight * .32, 180, 360) : 38);
        BottomSplitter.IsEnabled = open;
    }
    void ExpandClick(object sender, RoutedEventArgs e) => Expand(Bottom.ActualHeight < 60);
    void TabClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(Tabs, o) is TabItem)
            Expand(true);
    }
    void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && e.Source == Tabs) Expand(true);
    }
}
