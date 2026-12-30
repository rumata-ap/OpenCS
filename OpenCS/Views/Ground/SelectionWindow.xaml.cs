using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Calculations;
using CSground.Calculations.Sp22;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class SelectionWindow : Window
{
    sealed class Member(GroundFoundation f)
    {
        public int Id => f.Id;
        public string Name => f.Name;
        public bool Included { get; set; }
        public bool Fixed { get; set; }
        public string Original => Size(f);
        public string Allowed { get; set; } = Size(f);
    }

    sealed class LoadRow(GroundFoundation f, GroundFoundationLoad? load)
    {
        public int Id => f.Id;
        public string Name => f.Name;
        public GroundFoundationLoad? Load => load;
        public bool Adjust { get; set; }
        public bool Derived { get; set; }
        public string Situation { get; set; } = load?.Num.ToString() ?? "";
    }

    sealed record Option(string Title, CheckedLayout<SelectionLine[]>? Data, string Status, string Sizes,
        int? K, decimal? Area, decimal? Delta, decimal? Extra, string Proof = "", decimal? Bound = null, decimal? Gap = null);
    sealed record IssueRow(SelectionIssue Source, long Count, string Situation, string Name, string Check, string Status, double? Step);
    IssueRow[] issues = [];
    sealed record Detail(SelectionLine Line, string Name, string Check, string Status, string Value, string Limit);
    sealed record Item(int Id, string Name, FootSize Original, FootSize Size, int Count);
    readonly GroundSiteBundle site;
    readonly Dictionary<int, GroundFoundation> all;
    readonly Member[] members;
    readonly LoadRow[] loads;
    FootChoices[] group = [];
    CancellationTokenSource? active;
    string snapshot = "";
    Option[] options = [];
    static string T(string key) => Loc.S(key);
    static string F(string key, params object[] values) => string.Format(T(key), values);
    static string Size(GroundFoundation f) => $"{f.B * 1000:0.###}×{f.L * 1000:0.###}";
    static string Number(double? x) => x?.ToString("G8") ?? "—";
    static string State(LayoutStatus status) => T("Sel" + status);

    public SelectionWindow(GroundSiteBundle b, HashSet<int> ids) : this(b, ids, null) { }

    internal SelectionWindow(GroundSiteBundle b, HashSet<int> ids, DatabaseService? db)
    {
        database = db;
        site = b;
        all = b.AllFoundations.ToDictionary(f => f.Id);
        members = all.Values.Where(f => db != null || ids.Contains(f.Id)).OrderBy(f => f.Id)
            .Select(f => new Member(f) { Included = ids.Count == 0 || ids.Contains(f.Id) }).ToArray();
        loads = all.Values.OrderBy(f => f.Id).SelectMany(f => (b.LoadsByFoundation.GetValueOrDefault(f.Id) ?? [])
            .DefaultIfEmpty().Select(l => new LoadRow(f, l))).ToArray();
        InitializeComponent();
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        void Col(DataGrid grid, string key, string path, int width = 90, bool edit = false, bool flag = false)
        {
            var header = new TextBlock();
            if (key.StartsWith("Sel") || key.StartsWith("Def")) header.SetResourceReference(TextBlock.TextProperty, key);
            else header.Text = key;
            DataGridBoundColumn col = flag ? new DataGridCheckBoxColumn() : new DataGridTextColumn();
            col.Header = header;
            col.Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width);
            col.MinWidth = 50;
            col.IsReadOnly = !edit;
            col.Binding = new Binding(path) { Mode = edit ? BindingMode.TwoWay : BindingMode.OneWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
            if (grid == Governing || grid == DetailsGrid || grid == Checks || grid == Options || grid == Issues)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.ToolTipProperty, new Binding(path)));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                if (path == "Status")
                    foreach (var (status, brush) in new[]{(LayoutStatus.Failed,Brushes.Firebrick),
                        (LayoutStatus.Unresolved,Brushes.DarkGoldenrod),(LayoutStatus.Passed,Brushes.DarkGreen)})
                    {
                        var trigger = new DataTrigger { Binding = new Binding(path), Value = State(status) };
                        trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, brush));
                        style.Triggers.Add(trigger);
                    }
                col.ElementStyle = style;
            }
            grid.Columns.Add(col);
        }
        foreach (var grid in new[] { Members, Loads, Schedule })
        {
            Col(grid, "ID", "Id", 58);
            Col(grid, "SelName", "Name", grid == Loads ? 100 : 155);
        }
        Col(Members, "SelOriginal", "Original", 130);
        if (db == null)
        {
            Col(Members, "SelFixed", "Fixed", 112, true, true);
            Col(Members, "SelAllowed", "Allowed", 0, true);
        }
        else Col(Members, "DefMember", "Included", 150, true, true);
        Col(Loads, "SelSituation", "Situation", 100, true);
        Col(Loads, "SelLoadId", "Load.Id", 85);
        Col(Loads, "SelLoadName", "Load.Name", 100);
        Col(Loads, "SelFoot", "Load.InFoot", 89, false, true);
        if (db == null) Col(Loads, "SelAdjust", "Adjust", 113, true, true);
        Col(Loads, "SelDerived", "Derived", 70, true, true);
        foreach (string field in new[] { "N", "Mx", "My", "Qx", "Qy", "Q" }) Col(Loads, field == "Q" ? "q" : field, "Load." + field, 73);
        Col(Options, "SelOption", "Title", 112);
        Col(Options, "SelStatus", "Status", 107);
        Col(Options, "SelProof", "Proof", 155);
        Col(Options, "K", "K", 52);
        Col(Options, "SelArea", "Area", 82);
        Col(Options, "SelBound", "Bound", 105);
        Col(Options, "SelAreaGap", "Gap", 92);
        Col(Options, "SelDelta", "Delta", 126);
        Col(Options, "SelCompared", "Extra", 120);
        Col(Options, "SelSizes", "Sizes", 208);
        Col(Issues, "SelFrequency", "Count", 100);
        Col(Issues, "SelSituation", "Situation", 86);
        Col(Issues, "SelName", "Name", 135);
        Col(Issues, "SelStatus", "Status", 125);
        Col(Issues, "SelCheck", "Check", 0);
        Col(Issues, "h", "Step", 54);
        Col(Checks, "SelSituation", "Line.Situation", 74);
        Col(Checks, "SelName", "Name", 90);
        Col(Checks, "SelStatus", "Status", 116);
        Col(Checks, "SelCheck", "Check", 184);
        Col(Checks, "SelValue", "Value", 84);
        Col(Checks, "SelCap", "Limit", 82);
        Col(Checks, "h", "Line.Step", 55);
        Col(Schedule, "SelOriginal", "Original", 120);
        Col(Schedule, "SelSize", "Size", 120);
        Col(Schedule, "SelQuantity", "Count", 85);
        Members.ItemsSource = members;
        Loads.ItemsSource = loads;
        Loads.FrozenColumnCount = 2;
        Catalog.Text = string.Join(" ", members.Select(m => m.Original).Distinct());
        Variant.Items.Add(T("SelNatural"));
        foreach (var v in b.Variants) Variant.Items.Add(v.Name);
        Variant.SelectedIndex = 0;
        PitPanel.Visibility = b.Pits.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var pit in b.Pits) Pits.Children.Add(new CheckBox { Tag = pit.Id, Content = pit.Name });
        Confirm.Unchecked += (_, _) => { Verification.IsEnabled = Results.IsEnabled = Export.IsEnabled = false; };
        Settings.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => Invalidate()));
        Settings.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => Invalidate()));
        Settings.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is CheckBox box && box != Confirm) Invalidate();
        }));
        EstimateCount();
        if (db != null)
        {
            foreach (var grid in new[] { Governing, DetailsGrid })
            {
                Col(grid, "SelSituation", "Line.Situation", 105);
                Col(grid, "SelName", "Name", 155);
                Col(grid, "SelStatus", "Status", 125);
                Col(grid, "SelCheck", "Check", 215);
                Col(grid, "SelValue", "Value", 100);
                Col(grid, "SelCap", "Limit", 90);
                Col(grid, "h", "Line.Step", 60);
                Col(grid, "SelSources", "Source", 240);
            }
            InitVerification(db);
        }
    }

    void Invalidate()
    {
        Verification.IsEnabled = false;
        Confirm.IsChecked = false;
        Export.IsEnabled = Results.IsEnabled = false;
        Status.Text = "";
    }

    GeologyVariant? Selected => Variant.SelectedIndex > 0 ? site.Variants[Variant.SelectedIndex - 1] : null;
    void VariantChanged(object sender, SelectionChangedEventArgs e)
    {
        var works = Selected?.Works ?? [];
        Geo.Visibility = Selected == null ? Visibility.Collapsed : Visibility.Visible;
        Step.IsEnabled = works.Any(w => w.Kind == GroundWorkKind.Backfill);
        Material.IsEnabled = Weight.IsEnabled = works.Any(w => w.Kind == GroundWorkKind.Preparation);
    }

    static FootSize[] Parse(string text)
    {
        return text.Split([' ', ';', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(t =>
        {
            var parts = t.ToLowerInvariant().Split(['×', 'x', 'х', '*']);
            if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], out int b) || !int.TryParse(parts[^1], out int l)
                || b is <= 0 or > 1000000 || l is <= 0 or > 1000000) throw new FormatException(T("SelHelp"));
            return new FootSize(b, l);
        }).Distinct().ToArray();
    }

    void EstimateCount()
    {
        try
        {
            decimal count = 1;
            foreach (var m in members.Where(m => !m.Fixed)) count *= Parse(m.Allowed).Length;
            Estimate.Text = F("SelCount", count);
        }
        catch (FormatException) { Estimate.Text = T("SelHelp"); }
        catch (OverflowException) { Estimate.Text = F("SelCount", "> " + decimal.MaxValue); }
    }

    void Edited(object sender, DataGridCellEditEndingEventArgs e)
    {
        Invalidate();
        if (database == null) Dispatcher.InvokeAsync(EstimateCount);
    }

    void Fill(object sender, RoutedEventArgs e)
    {
        Members.CommitEdit();
        Members.CommitEdit();
        foreach (var m in members.Where(m => !m.Fixed)) m.Allowed = Catalog.Text;
        Members.Items.Refresh();
        Invalidate();
        EstimateCount();
    }

    static double Read(TextBox box, bool zero = false)
    {
        if (double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            && double.IsFinite(x) && (zero ? x >= 0 : x > 0)) return x;
        box.Focus(); box.SelectAll();
        throw new FormatException(T("SelInput"));
    }

    GroundSelection Prepare(out long budget)
    {
        foreach (var grid in new[] { Members, Loads }) { grid.CommitEdit(); grid.CommitEdit(); }
        group = members.Select(m =>
        {
            try
            {
                var size = GroundSelection.Original(all[m.Id]);
                var allowed = m.Fixed ? [size] : Parse(m.Allowed);
                if (allowed.Length == 0) throw new FormatException(T("SelHelp"));
                return new FootChoices(m.Id, size, allowed);
            }
            catch (Exception e) when (e is GroundInputException or FormatException)
            {
                Tabs.SelectedItem = GroupTab;
                Members.SelectedItem = m;
                Members.ScrollIntoView(m);
                throw new FormatException(F("SelBad", m.Id, T(e.Message)));
            }
        }).ToArray();
        foreach (var f in all.Values)
        {
            try { GroundSelection.Original(f); }
            catch (GroundInputException ex) { throw new FormatException(F("SelBad", Label(f.Id), T(ex.Message))); }
        }
        var cases = new List<SelectionCase>();
        foreach (var c in loads.Where(l => !string.IsNullOrWhiteSpace(l.Situation)).GroupBy(l => l.Situation.Trim()))
        {
            foreach (var key in all.Keys)
            {
                if (c.Count(l => l.Id == key && l.Load != null) == 1) continue;
                Tabs.SelectedItem = LoadsTab;
                Loads.SelectedItem = c.FirstOrDefault(l => l.Id == key) ?? loads.First(l => l.Id == key);
                Loads.ScrollIntoView(Loads.SelectedItem);
                throw new FormatException(F("SelBad", key + " / " + c.Key, T("SelCase")));
            }
            cases.Add(new(c.Key, c.ToDictionary(l => l.Id, l => l.Load!.Id),
                c.Where(l => l.Adjust).Select(l => l.Id).ToHashSet(), c.Where(l => l.Derived).Select(l => l.Id).ToHashSet()));
        }
        if (cases.Count == 0) { Tabs.SelectedItem = LoadsTab; throw new FormatException(T("SelCase")); }
        Tabs.SelectedItem = CheckTab;
        if (Confirm.IsChecked != true) throw new FormatException(T("SelConfirmNeeded"));
        if (!long.TryParse(Budget.Text, out budget) || budget <= 0) throw new FormatException(T("SelInput"));
        var pairs = new List<SettlementPair>();
        foreach (string line in Pairs.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] p = line.Split([' ', ';', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (p.Length != 3 || !int.TryParse(p[0], out int a) || !int.TryParse(p[1], out int b) ||
                !double.TryParse(p[2].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) ||
                !all.ContainsKey(a) || !all.ContainsKey(b) || a == b || !double.IsFinite(limit) || limit <= 0 ||
                (all[a].X == all[b].X && all[a].Y == all[b].Y))
            {
                Pairs.Focus();
                Pairs.Select(Pairs.Text.IndexOf(line, StringComparison.Ordinal), line.Length);
                throw new FormatException(F("SelBad", line, T("SelPair")));
            }
            pairs.Add(new(a, b, limit));
        }
        var settings = ReadSettings([.. pairs]);
        var opt = settings.Options;
        snapshot = JsonSerializer.Serialize(new { Source = GroundCalculationService.Snapshot(site, opt), group, cases, settings, budget, Basis = Basis.Text });
        try { return new(site, group, [.. cases], settings); }
        catch (GroundInputException ex) when (ex.Data["Foundation"] is int id && ex.Data["Case"] is string name)
        {
            Tabs.SelectedItem = LoadsTab;
            Loads.SelectedItem = loads.First(l => l.Id == id && l.Situation.Trim() == name);
            Loads.ScrollIntoView(Loads.SelectedItem);
            throw new FormatException(F("SelValueError", id, name, T(ex.Message)));
        }
    }

    SelectionSettings ReadSettings(SettlementPair[] pairs)
    {
        var padIds = Selected?.Works.Where(w => w.Kind == GroundWorkKind.Preparation && w.FoundationId.HasValue)
            .Select(w => w.FoundationId!.Value).Distinct().ToArray() ?? [];
        if (padIds.Length > 0 && Material.SelectedIndex < 0) throw new FormatException(T("GeoPreparationInvalid"));
        var pits = Pits.Children.OfType<CheckBox>().Where(x => x.IsChecked == true).Select(x => (int)x.Tag).ToArray();
        var opt = new Sp22Options(TabulatedStrength: Tabulated.IsChecked == true, EeRatio: Read(Ee), PitMargin: Read(MarginBox, true))
        {
            VariantId = Selected?.Id,
            PitIds = pits.Length == 0 ? null : pits,
            ContactAtPreparation = padIds.Length > 0,
            SideGamma = Selected != null && (Step.IsEnabled || padIds.Length > 0 || !string.IsNullOrWhiteSpace(Gamma.Text)) ? Read(Gamma) : null,
            BackfillStep = Step.IsEnabled ? Read(Step) : null
        };
        return new SelectionSettings(opt, Read(Settlement), Read(Tilt), Read(Gap, true),
            padIds.ToDictionary(id => id, _ => Read(Weight)), padIds.ToDictionary(id => id, _ => Material.SelectedIndex == 0 ?
                PreparationMaterial.Concrete : PreparationMaterial.CrushedStone), pairs, Selected == null ? .5 : Read(Survey));
    }

    void Cancel(object sender, RoutedEventArgs e) => active?.Cancel();
    void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (active == null) return;
        e.Cancel = true;
        active.Cancel();
    }

    static string Summary(SearchProgress p) => F("SelRunning", p.Tested,
        p.Total == decimal.MaxValue ? "> " + decimal.MaxValue : p.Total.ToString("N0"), p.Rejected, p.Unresolved);
    async void Run(object sender, RoutedEventArgs e)
    {
        if (active != null) return;
        Status.Foreground = Brushes.Firebrick;
        Export.IsEnabled = Results.IsEnabled = false;
        try
        {
            if (database != null)
            {
                await Verify(database);
                return;
            }
            var model = Prepare(out long budget);
            using var cancel = new CancellationTokenSource();
            active = cancel;
            Tabs.IsEnabled = Start.IsEnabled = false;
            Stop.IsEnabled = true;
            Status.Foreground = Brushes.DarkSlateGray;
            Status.Text = T("SelRun") + "…";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var progress = new Progress<SearchProgress>(p =>
            {
                if (active == cancel && p.Tested > 0)
                    Status.Text = Summary(p) + " " + F("SelProgress", clock.Elapsed.TotalSeconds * (Math.Min((double)p.Total, budget) - p.Tested) / p.Tested);
            });
            var data = await Task.Run(() => model.Run(budget, cancel.Token, progress));
            var search = data.Search;
            Status.Text = Summary(search.Progress);
            if (!search.Complete)
                Status.Text += " " + T(cancel.IsCancellationRequested ? "SelCancelled" :
                    search.BudgetReached ? "SelBudgetReached" : "SelReviewNeeded");
            Verdict.Text = (search.Complete ? T("SelComplete") : F("SelPartial", search.Limits.Count(l => l.Complete), search.Limits.Length)) +
                (string.IsNullOrWhiteSpace(Pairs.Text) ? "   •   " + T("SelNoPairs") : "");
            var bestArea = search.Best.LastOrDefault()?.Layout.Area;
            Option LimitRow(CheckedLayout<SelectionLine[]>? item, int index)
            {
                var limit = search.Limits[index];
                var row = Row($"K ≤ {index + 1}", item);
                string proof = limit.CatalogueImpossible ? "SelIncompatible" :
                    limit.Complete ? (item == null ? "SelExcluded" : "SelMinimum") :
                    limit.PendingChecks ? "SelPending" : "SelOpen";
                decimal? bound = limit.LowerArea / 1000000m;
                return row with
                {
                    Status = item == null ? T(limit.Complete ? "SelNone" : "SelUnknown") : row.Status,
                    Proof = T(proof), Bound = bound, Gap = row.Area - bound
                };
            }
            Option Row(string title, CheckedLayout<SelectionLine[]>? item)
            {
                if (item == null) return new(title, null, T("SelUnknown"), "", null, null, null, null);
                var layout = item.Layout;
                return new(title, item, State(item.Check.Status),
                    string.Join("   ", layout.Sizes.GroupBy(s => s).Select(g => $"{g.Key} ({g.Count()})")),
                    layout.Types, layout.Area / 1000000m, (layout.Area - data.Original.Layout.Area) / 1000000m,
                    item.Check.Status == LayoutStatus.Passed ? (layout.Area - bestArea) / 1000000m : null);
            }
            options = [Row(T("SelOriginal"),data.Original),
                ..search.Best.Select(LimitRow),
                ..search.Examples.Select((item,i)=>Row($"{T("SelExample")} {i+1}",item))];
            issues = data.Issues.OrderByDescending(x => x.Value).Select(x =>
                new IssueRow(x.Key, x.Value, x.Key.Situation, Label(x.Key.Id) +
                    (x.Key.Other is int id ? " / " + Label(id) : ""), T(x.Key.Key), State(x.Key.Status), x.Key.Step)).ToArray();
            Issues.ItemsSource = issues;
            Options.ItemsSource = options;
            Results.IsEnabled = Export.IsEnabled = true;
            Tabs.SelectedItem = Results;
            Options.SelectedItem = options.Skip(1).FirstOrDefault(o => o.Data?.Check.Status == LayoutStatus.Passed) ?? options[0];
        }
        catch (OperationCanceledException) { Status.Text = T("SelCancelled"); }
        catch (FormatException ex) { Status.Text = F("SelError", ex.Message); }
        catch (Exception ex)
        {
            Status.Foreground = Brushes.Firebrick;
            Status.Text = F("SelError", T(ex.GetBaseException().Message));
        }
        finally
        {
            active = null;
            Tabs.IsEnabled = Start.IsEnabled = true;
            Stop.IsEnabled = false;
        }
    }

    string Label(int id) => all.TryGetValue(id, out var f) ? $"{id} · {f.Name}" : "—";
    IEnumerable<Detail> Details(Option row) =>
        (row.Data?.Check.Details ?? []).OrderByDescending(l => l.Status != LayoutStatus.Passed)
        .ThenByDescending(l => l.Limit > 0 ? l.Value / l.Limit : null)
        .Select(l => new Detail(l, Label(l.Id) + (l.Other is int id ? " / " + Label(id) : ""), T(l.Key) + (l.Work.HasValue ? " · " + T("Geo" + l.Work) : "") + (string.IsNullOrEmpty(l.Material) ? "" : " · " + l.Material), State(l.Status),
            Number(l.Value), Number(l.Limit)));

    IEnumerable<Item> Items(Option row)
    {
        if (row.Data == null) yield break;
        var sizes = row.Data.Layout.Sizes;
        var counts = sizes.CountBy(s => s).ToDictionary();
        for (int i = 0; i < group.Length; i++)
            yield return new(group[i].Id, all[group[i].Id].Name, group[i].Original, sizes[i], counts[sizes[i]]);
    }

    void Changed(object sender, SelectionChangedEventArgs e)
    {
        var row = Options.SelectedItem as Option;
        Checks.ItemsSource = row == null ? null : Details(row).ToArray();
        Schedule.ItemsSource = row == null ? null : Items(row).ToArray();
        Checks.SelectedIndex = Checks.Items.Count > 0 ? 0 : -1;
        if (Checks.SelectedItem is Detail d) Draw(d.Line.Id, d.Line.Other);
        else Draw();
    }
    void Resize(object sender, SizeChangedEventArgs e)
    {
        if (Checks?.SelectedItem is Detail d) Draw(d.Line.Id, d.Line.Other);
        else Draw();
    }
    void Highlight(object sender, SelectionChangedEventArgs e)
    {
        if (sender == Checks && Checks.SelectedItem is Detail d) Draw(d.Line.Id, d.Line.Other);
        if (sender == Schedule && Schedule.SelectedItem is Item item) Draw(item.Id);
        if (sender == Issues && Issues.SelectedItem is IssueRow issue) Draw(issue.Source.Id, issue.Source.Other);
    }

    void Draw(int? selected = null, int? other = null)
    {
        Plan.Children.Clear();
        if (Options.SelectedItem is not Option { Data: not null } row || Plan.ActualWidth < 32 || Plan.ActualHeight < 32) return;
        var map = Items(row).ToDictionary(x => x.Id, x => x.Size);
        var rings = all.Values.ToDictionary(f => f.Id, f => GroundSelection.Corners(f, map.TryGetValue(f.Id, out var size) ? size : GroundSelection.Original(f)));
        var points = rings.Values.SelectMany(p => p).ToArray();
        double x0 = points.Min(p => p.X), y1 = points.Max(p => p.Y);
        double scale = Math.Min((Plan.ActualWidth - 32) / (points.Max(p => p.X) - x0), (Plan.ActualHeight - 32) / (y1 - points.Min(p => p.Y)));
        double dx = (Plan.ActualWidth - (points.Max(p => p.X) - x0) * scale) / 2;
        double dy = (Plan.ActualHeight - (y1 - points.Min(p => p.Y)) * scale) / 2;
        Point At(double x, double y) => new(dx + (x - x0) * scale, dy + (y1 - y) * scale);
        Brush[] colors = [Brushes.LightSkyBlue, Brushes.MediumAquamarine, Brushes.SandyBrown, Brushes.Plum, Brushes.Khaki, Brushes.LightCoral];
        var palette = map.Values.Distinct().OrderBy(s => s.Area).ToArray();
        foreach (var (id, ring) in rings)
        {
            var f = all[id];
            bool marked = selected == id || other == id;
            var polygon = new Polygon
            {
                Points = new PointCollection(ring.Select(p => At(p.X, p.Y))),
                Fill = map.TryGetValue(id, out var size) ? colors[Array.IndexOf(palette, size) % colors.Length] : Brushes.LightGray,
                Stroke = marked ? Brushes.Crimson : Brushes.SlateGray,
                StrokeThickness = marked ? 3 : 1,
                ToolTip = Label(id) + " · " + (map.ContainsKey(id) ? size.ToString() : Size(f))
            };
            polygon.MouseLeftButtonDown += (_, _) =>
            {
                Checks.SelectedItem = Checks.Items.OfType<Detail>().FirstOrDefault(d => d.Line.Id == id);
                if (Checks.SelectedItem != null) Checks.ScrollIntoView(Checks.SelectedItem); Draw(id);
            };
            Plan.Children.Add(polygon);
            var center = At(f.X!.Value, f.Y!.Value);
            var label = new TextBlock { Text = id.ToString(), IsHitTestVisible = false, FontWeight = FontWeights.SemiBold };
            Canvas.SetLeft(label, center.X - 5); Canvas.SetTop(label, center.Y - 9);
            if (marked || Math.Min(f.B!.Value, f.L!.Value) * scale > 16) Plan.Children.Add(label);
        }
        if (selected is int a && other is int b)
        {
            var p = At(all[a].X!.Value, all[a].Y!.Value); var q = At(all[b].X!.Value, all[b].Y!.Value);
            Plan.Children.Add(new Line { X1 = p.X, Y1 = p.Y, X2 = q.X, Y2 = q.Y, Stroke = Brushes.Crimson, StrokeThickness = 2, IsHitTestVisible = false });
        }
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV|*.csv", FileName = "OpenCS-Ground.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try { ExportCsv(dialog.FileName); }
        catch (Exception ex) { Status.Text = F("SelError", ex.Message); }
    }

    internal void ExportCsv(string file)
    {
        using var writer = new StreamWriter(file, false, new UTF8Encoding(true));
        static string Escape(object? value)
        {
            var s = value?.ToString() ?? "";
            if (value is string && s.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        void Row(params object?[] values) => writer.WriteLine(string.Join(";", values.Select(Escape)));
        if (database != null)
        {
            ExportVerification(Row);
            return;
        }
        Row(T("SelScope"));
        Row(Verdict.Text);
        Row(Status.Text);
        Row(snapshot);
        Row(T("SelOption"), T("SelStatus"), T("SelProof"), "K", T("SelArea"), T("SelBound"), T("SelAreaGap"), T("SelDelta"), T("SelCompared"), T("SelSizes"));
        foreach (var r in options) Row(r.Title, r.Status, r.Proof, r.K, r.Area, r.Bound, r.Gap, r.Delta, r.Extra, r.Sizes);
        Row(T("SelIssues"), T("SelIssueHelp"));
        Row(T("SelFrequency"), T("SelSituation"), T("SelName"), T("SelStatus"), T("SelCheck"), "h");
        foreach (var issue in issues) Row(issue.Count, issue.Situation, issue.Name, issue.Status, issue.Check, issue.Step);
        foreach (var r in options.Where(r => r.Data != null))
        {
            Row(r.Title, r.Status);
            Row("ID", T("SelName"), T("SelOriginal"), T("SelSize"), T("SelQuantity"));
            foreach (var m in Items(r)) Row(m.Id, m.Name, m.Original, m.Size, m.Count);
            Row(T("SelSituation"), T("SelName"), T("SelCheck"), T("SelValue"), T("SelCap"), T("SelStatus"), "h");
            foreach (var d in Details(r)) Row(d.Line.Situation, d.Name, d.Check, d.Line.Value, d.Line.Limit, d.Status, d.Line.Step);
        }
    }
}
