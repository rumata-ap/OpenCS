using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class GeologyWindow : Window
{
    readonly DatabaseService db;
    readonly GroundSiteBundle bundle;
    readonly Func<double,double,VirtualBorehole> natural;
    List<GeologyVariant> Items => bundle.Variants;
    int Index => Variants.SelectedIndex;
    GeologyVariant Current => Items[Index];

    readonly int[] selection;
    public GeologyWindow(DatabaseService database, int siteId) : this(database,siteId,[]) { }

    internal GeologyWindow(DatabaseService database, int siteId, int[] ids)
    {
        selection = ids;
        InitializeComponent();
        SharedAdd.Visibility = GroupAdd.Visibility = ids.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ids.Length > 0) GroupAdd.Content = $"{Loc.S("GeoAddGroup")} ({ids.Length})";
        db = database;
        bundle = GroundSiteBundle.Load(db,siteId)!;
        natural = bundle.Columns(null);
        foreach (var f in bundle.AllFoundations)
            Places.Items.Add(new ComboBoxItem { Content = $"{f.Name} · #{f.Id}", Tag = FoundationCentroid.Get(f) });
        foreach (var f in bundle.AllFoundations.Where(f => f.Kind != GroundFoundationKind.Pile && f.Fl.HasValue))
            ContactBase.Items.Add(new ComboBoxItem { Content = $"{f.Name} · #{f.Id}", Tag = f });
        ContactBase.SelectedIndex = 0;
        CheckBase.IsEnabled = ContactBase.SelectedIndex >= 0;
        foreach (var b in bundle.Bores)
            Places.Items.Add(new ComboBoxItem { Content = b.Name, Tag = new Point2d(b.X,b.Y) });
        Places.SelectedIndex = 0;
        foreach (var v in Items) Variants.Items.Add(new ListBoxItem { Content = v.Name });
        if (Items.Count == 0) Create([]);
        else Variants.SelectedIndex = 0;
        UpdateGroupButtons();
    }

    internal static void Populate(ComboBox box, IEnumerable<GeologyVariant> variants)
    {
        var original = new ComboBoxItem();
        original.SetResourceReference(ContentControl.ContentProperty, "GeoNatural");
        box.Items.Add(original);
        foreach (var v in variants) box.Items.Add(new ComboBoxItem { Tag = v.Id, Content = v.Name });
        box.SelectedIndex = 0;
    }

    void Create(GroundWork[] works, bool draft = false)
    {
        int n = 1;
        string name;
        do name = $"{Loc.S("GeoVariant")} {n++}";
        while (Items.Any(v => v.Name == name));
        Items.Add(new(Guid.NewGuid(), name, works) { Draft=draft });
        Variants.SelectedIndex = Variants.Items.Add(new ListBoxItem { Content = name });
        TitleBox.Focus();
        TitleBox.SelectAll();
    }

    void New(object sender, RoutedEventArgs e) => Create([]);
    void CopyVariant(object sender, RoutedEventArgs e) { if (Index >= 0) Create([..Current.Works],Current.Draft); }

    void RemoveVariant(object sender, RoutedEventArgs e)
    {
        int i = Index;
        if (i < 0 || MessageBox.Show(this, string.Format(Loc.S("GeoConfirm"), Current.Name), Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Items.RemoveAt(i);
        Variants.Items.RemoveAt(i);
        Variants.SelectedIndex = Math.Min(Items.Count - 1, i);
    }

    void Rename(object sender, TextChangedEventArgs e)
    {
        if (Index < 0) return;
        Items[Index] = Current with { Name = TitleBox.Text.Trim() };
        ((ListBoxItem)Variants.SelectedItem).Content = Current.Name;
        if (Comparison != null && Comparison.Text.Length > 0 && Current.Works.Length > 0) ShowColumn();
    }

    void ToggleDraft(object sender, RoutedEventArgs e)
    {
        if (Index >= 0) Items[Index] = Current with { Draft = Draft.IsChecked == true };
    }

    void SelectVariant(object sender, SelectionChangedEventArgs e)
    {
        Draft.IsChecked = Index >= 0 && Current.Draft;
        Details.IsEnabled = Index >= 0;
        TitleBox.Text = Index >= 0 ? Current.Name : "";
        RefreshList(0);
    }

    void RefreshList(int selected)
    {
        ResetContact();
        Error.Text = Output.Text = "";
        Works.Items.Clear();
        Comparison.Clear();
        DrawPlan();
        if (Index < 0) return;
        var names = bundle.AllFoundations.ToDictionary(f => f.Id, f => f.Name);
        foreach (var w in Current.Works)
        {
            string? area = w.PitId != null ? bundle.Pits.FirstOrDefault(p => p.Id == w.PitId)?.Name :
                w.StructureId != null ? bundle.Structures.FirstOrDefault(s => s.Id == w.StructureId)?.Name :
                w.FoundationId != null ? names.GetValueOrDefault(w.FoundationId.Value) :
                Loc.S("GeoOutline");
            string Soil(int? id) => bundle.Iges.FirstOrDefault(s => s.Id == id) is { } s ?
                IgeNaming.TreeTitle(s, bundle.Iges.IndexOf(s)+1) : Loc.S("GeoMissing");
            string topLabel = w.ToContact ? Loc.S("GeoContactTop") : w.Top?.ToString("G") ?? Loc.S("GeoSurface");
            string range = w.Kind switch
            {
                GroundWorkKind.Preparation => $"{w.Grade} · {w.Thickness:G}",
                GroundWorkKind.Excavation => $"{w.Bottom ?? bundle.Pits.FirstOrDefault(p => p.Id == w.PitId)?.Bottom:G}",
                GroundWorkKind.Replace => $"{w.Bottom:G} → {topLabel} · {Soil(w.MaterialId)}",
                GroundWorkKind.ReplaceToLayer => $"{Soil(w.TargetId)} → {topLabel} · {Soil(w.MaterialId)}",
                _ => $"→ {topLabel} · {Soil(w.MaterialId)}"
            };
            if (w.RequiredIds is { } ids) area = $"{Loc.S("GeoFixed")} ({ids.Length})";
            if (w.Group is { } group)
            {
                bool custom = group.For(w.FoundationId!.Value) != w;
                area = $"{group.Name} / {area} {(custom ? Loc.S("GeoOverride") : "")}";
            }
            Works.Items.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(4),
                Text = $"{Works.Items.Count+1}. {Loc.S("Geo" + w.Kind)} · {area ?? Loc.S("GeoMissing")} · {range}" });
        }
        Works.SelectedIndex = Math.Min(selected, Works.Items.Count-1);
        if (Works.SelectedItem != null) Works.ScrollIntoView(Works.SelectedItem);
        UpdateGroupButtons();
        if (Current.Works.Length == 0) Output.Text = Loc.S("GeoEmpty");
        else if (CoordX.Text.Length > 0) ShowColumn();
    }

    GroundWork? SelectedWork => Index >= 0 && Works.SelectedIndex is int i && i >= 0 && i < Current.Works.Length
        ? Current.Works[i] : null;

    void UpdateGroupButtons()
    {
        GroupEdit.IsEnabled = SelectedWork?.Group != null;
        GroupReset.IsEnabled = SelectedWork is { Group: { } group, FoundationId: int id } w && group.For(id) != w;
        GroupCheck.IsEnabled = SelectedWork?.Group != null || SelectedWork?.RequiredIds != null || selection.Length > 0;
    }

    void AddShared(object sender, RoutedEventArgs e)
    {
        var editor = new WorkEditor(bundle, null, required:selection) { Owner=this };
        if (editor.ShowDialog() == true) ApplyWorks([..Current.Works,editor.Result!],Current.Works.Length);
    }

    void AddGroup(object sender, RoutedEventArgs e) => ChangeGroup(null);
    void EditGroup(object sender, RoutedEventArgs e) => ChangeGroup(SelectedWork?.Group);

    void ChangeGroup(WorkGroup? previous)
    {
        var ids = previous == null ? selection : Current.Works.Where(w => w.Group?.Id == previous.Id)
            .Select(w => w.FoundationId!.Value).ToArray();
        if (ids.Length == 0) return;
        var editor = new WorkEditor(bundle, previous?.Defaults, ids, previous?.Name) { Owner = this };
        if (editor.ShowDialog() != true) return;
        var group = new WorkGroup(previous?.Id ?? Guid.NewGuid(),editor.GroupName,editor.Result!);
        var works = previous == null
            ? Current.Works.Concat(ids.Select(id => group.For(id))).ToArray()
            : Current.Works.Select(w => w.Group?.Id == previous.Id ? group.For(w.FoundationId!.Value,w) : w).ToArray();
        ApplyWorks(works,previous == null ? Current.Works.Length : Works.SelectedIndex);
    }

    void ResetMember(object sender, RoutedEventArgs e)
    {
        if (SelectedWork is not { Group: { } group, FoundationId: int id }) return;
        var works = Current.Works.ToArray();
        works[Works.SelectedIndex] = group.For(id);
        ApplyWorks(works,Works.SelectedIndex);
    }

    void ApplyWorks(GroundWork[] works, int i)
    {
        var candidate = Current with { Works = works };
        try { bundle.Design(candidate); }
        catch (GroundInputException ex) { Error.Text = GroundCalculationService.FormatError(ex); return; }
        Items[Index] = candidate;
        RefreshList(i);
    }

    void Modify(int i)
    {
        if (Index < 0) return;
        var editor = new WorkEditor(bundle, i < 0 ? null : Current.Works[i]) { Owner = this };
        if (editor.ShowDialog() != true) return;
        var works = Current.Works.ToList();
        if (i < 0) { i = works.Count; works.Add(editor.Result!); }
        else works[i] = editor.Result!;
        ApplyWorks(works.ToArray(),i);
    }

    void AddWork(object sender, RoutedEventArgs e) => Modify(-1);
    void EditWork(object sender, RoutedEventArgs e) { if (Works.SelectedIndex >= 0) Modify(Works.SelectedIndex); }
    void RemoveWork(object sender, RoutedEventArgs e) => Move(0);
    void Up(object sender, RoutedEventArgs e) => Move(-1);
    void Down(object sender, RoutedEventArgs e) => Move(1);
    void Move(int delta)
    {
        int i = Works.SelectedIndex, j = i + delta;
        if (i < 0 || j < 0 || j >= Current.Works.Length) return;
        var list = Current.Works.ToList();
        if (delta == 0)
        {
            if (list[i].Group != null && MessageBox.Show(this,Loc.S("GeoExcludeMember"),Title,
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            list.RemoveAt(i);
        }
        else (list[i], list[j]) = (list[j], list[i]);
        Items[Index] = Current with { Works = list.ToArray() };
        RefreshList(j);
    }

    void Locate(object sender, SelectionChangedEventArgs e)
    {
        if (Places.SelectedItem is not ComboBoxItem { Tag: Point2d pt }) return;
        CoordX.Text = pt.X.ToString("F6");
        CoordY.Text = pt.Y.ToString("F6");
        if (Index >= 0) ShowColumn();
    }

    void ResetPreview(object sender, TextChangedEventArgs e)
    {
        Output?.Clear();
        Comparison?.Clear();
        DrawPlan();
        if (Places.SelectedItem is ComboBoxItem { Tag: Point2d p } && (CoordX.IsKeyboardFocusWithin || CoordY.IsKeyboardFocusWithin)
            && (CoordX.Text != p.X.ToString("F6") || CoordY.Text != p.Y.ToString("F6"))) Places.SelectedIndex = -1;
    }

    GroundFoundation? ActiveBase => (ContactBase.SelectedItem as ComboBoxItem)?.Tag as GroundFoundation;

    void Survey(object sender, RoutedEventArgs e)
    {
        if (Index < 0) return;
        try
        {
            var group = SelectedWork?.Group;
            var ids = group == null ? SelectedWork?.RequiredIds ?? selection : Current.Works
                .Where(w => w.Group?.Id == group.Id).Select(w => w.FoundationId!.Value).Distinct().ToArray();
            new WorkSurveyWindow(bundle,Current,ActiveBase,ids) { Owner=this }.ShowDialog();
        }
        catch (GroundInputException ex) { Error.Text = GroundCalculationService.FormatError(ex); }
    }

    void IssueSection(object sender, RoutedEventArgs e)
    {
        if (Index < 0) return;
        try
        {
            var f = checkedModel != null && issueIndex >= 0 && issueIndex < issueOwners.Length
                ? issueOwners[issueIndex] : ActiveBase;
            if (f == null) throw new GroundInputException("GroundCalcGeometry");
            var point = new CSgeometry.Vec2d(Number(CoordX.Text),Number(CoordY.Text));
            var (bores,settings) = bundle.Geology();
            WorkSurveyWindow.ShowSection(this,bundle.Design(Current),bores,settings,f,point);
        }
        catch (GroundInputException ex) { Error.Text = GroundCalculationService.FormatError(ex); }
    }

    internal static double Number(string value) =>
        double.TryParse(value.Trim().Replace(',','.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
            && double.IsFinite(d) ? d : throw new GroundInputException("GeoNumber");

    CSgeometry.Polygon2d? contactPlate;
    ContactIssue[] issues = [];
    int issueIndex;
    GroundFoundation[] issueOwners = [];
    DesignGeology? checkedModel;
    readonly CancellationTokenSource lifetime = new();

    async void CheckGroup(object sender, RoutedEventArgs e)
    {
        ResetContact();
        try
        {
            var group = SelectedWork?.Group;
            var ids = group == null ? (SelectedWork?.RequiredIds ?? selection).ToHashSet() : Current.Works.Where(w => w.Group?.Id == group.Id)
                .Select(w => w.FoundationId!.Value).ToHashSet();
            var bases = bundle.AllFoundations.Where(f => ids.Contains(f.Id)).OrderBy(f => f.Id).ToArray();
            if (bases.Length != ids.Count) throw new GroundInputException("GeoMissing");
            var model = bundle.Design(Current);
            var results = new ContactIssue[bases.Length][];
            ContentPanel.IsEnabled = false;
            ContactSummary.SetResourceReference(TextBlock.TextProperty,"GeoChecking");
            var token = lifetime.Token;
            await Task.Run(() => Parallel.For(0,bases.Length,new ParallelOptions { CancellationToken=token }, i =>
            {
                try { results[i] = model.CheckWorks(bases[i],natural).ToArray(); }
                catch (GroundInputException ex)
                {
                    var c = FoundationCentroid.Get(bases[i]);
                    results[i] = [new(new(c.X,c.Y),ex.Message,null)];
                }
            }),token);
            if (token.IsCancellationRequested) return;
            checkedModel = model;
            issues = results.SelectMany(x => x).ToArray();
            issueOwners = results.SelectMany((x,i) => Enumerable.Repeat(bases[i],x.Length)).ToArray();
            PlanHint.SetResourceReference(TextBlock.TextProperty,"GeoSampleLimits");
            ContactSummary.Text = string.Format(Loc.S("GeoGroupSummary"),bases.Length,results.Count(x => x.Length>0),issues.Length);
            FullPlan.Visibility = Visibility.Visible;
            if (issues.Length > 1) NextIssue.Visibility = Visibility.Visible;
            if (issues.Length > 0) NextContact(sender,e);
            DrawPlan();
        }
        catch (OperationCanceledException) { }
        catch (GroundInputException ex) { ContactMessage.Text = GroundCalculationService.FormatError(ex); }
        catch (Exception ex) { ContactSummary.Text = ""; ContactMessage.Text = ex.GetBaseException().Message; }
        finally { ContentPanel.IsEnabled = true; }
    }

    protected override void OnClosed(EventArgs e)
    {
        lifetime.Cancel();
        base.OnClosed(e);
    }

    void ResetContact()
    {
        checkedModel = null;
        issueOwners = [];
        contactPlate = null;
        issues = [];
        issueIndex = -1;
        ContactSummary.Text = ContactMessage.Text = "";
        NextIssue.Visibility = FullPlan.Visibility = Visibility.Collapsed;
        PlanHint.SetResourceReference(TextBlock.TextProperty, "GeoPlan");
    }

    void ClearContact(object sender, RoutedEventArgs e)
    {
        ResetContact();
        DrawPlan();
    }

    void CheckContact(object sender, RoutedEventArgs e)
    {
        ResetContact();
        if (Index < 0 || ContactBase.SelectedItem is not ComboBoxItem { Tag: GroundFoundation f } item) return;
        try
        {
            var model = bundle.Design(Current);
            var (_, level) = model.Contact(f);
            issues = model.CheckWorks(f,natural).ToArray();
            contactPlate = model.WorkPlate(f);
            PlanHint.SetResourceReference(TextBlock.TextProperty, "GeoSampleLimits");
            ContactSummary.Text = string.Format(Loc.S("GeoContactSummary"), item.Content, level, issues.Length);
            FullPlan.Visibility = Visibility.Visible;
            if (issues.Length > 1) NextIssue.Visibility = Visibility.Visible;
            if (issues.Length > 0) NextContact(sender, e);
        }
        catch (GroundInputException ex) { ContactMessage.Text = GroundCalculationService.FormatError(ex); }
        DrawPlan();
    }

    void NextContact(object sender, RoutedEventArgs e)
    {
        if (issues.Length == 0) return;
        issueIndex = (issueIndex + 1) % issues.Length;
        var issue = issues[issueIndex];
        ContactMessage.Text = $"{issueIndex+1}/{issues.Length} · {GroundCalculationService.FormatContact(issue)}";
        if (checkedModel != null)
        {
            var owner = issueOwners[issueIndex];
            ContactMessage.Text = $"{owner.Name} · {ContactMessage.Text}";
            try { contactPlate = checkedModel.WorkPlate(owner); }
            catch (GroundInputException) { contactPlate = null; }
        }
        Places.SelectedIndex = -1;
        CoordX.Text = issue.Point.X.ToString("R");
        CoordY.Text = issue.Point.Y.ToString("R");
        ShowColumn();
        DrawPlan();
    }

    Func<Point, Point2d>? pick;

    void PlanChanged(object sender, SizeChangedEventArgs e) => DrawPlan();
    void WorkChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateGroupButtons();
        DrawPlan();
    }

    void PickPoint(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (pick == null) return;
        if (e.OriginalSource is Ellipse { Tag: int index })
        {
            issueIndex = index - 1;
            NextContact(sender, e);
            return;
        }
        var pt = pick(e.GetPosition(Plan));
        Places.SelectedIndex = -1;
        CoordX.Text = pt.X.ToString("F4");
        CoordY.Text = pt.Y.ToString("F4");
        ShowColumn();
    }

    void DrawPlan()
    {
        if (Plan == null) return;
        Plan.Children.Clear();
        pick = null;
        if (Index < 0 || Index >= Items.Count || Current.Works.Length == 0 ||
            Plan.ActualWidth < 30 || Plan.ActualHeight < 30) return;
        try
        {
            var polygons = bundle.Design(Current).Boundaries.ToArray();
            var pts = contactPlate?.Outer ?? polygons.SelectMany(p => p.Outer).ToArray();
            double x0 = pts.Min(p => p.X), x1 = pts.Max(p => p.X);
            double y0 = pts.Min(p => p.Y), y1 = pts.Max(p => p.Y);
            double scale = Math.Min((Plan.ActualWidth - 20)/(x1-x0), (Plan.ActualHeight - 20)/(y1-y0));
            double left = (Plan.ActualWidth - scale*(x1+x0))/2;
            double top = (Plan.ActualHeight + scale*(y1+y0))/2;
            Point Map(double x, double y) => new(left+x*scale, top-y*scale);
            pick = p => new((p.X-left)/scale, (top-p.Y)/scale);
            foreach (int i in Enumerable.Range(0, polygons.Length).OrderBy(i => i == Works.SelectedIndex))
            {
                var polygon = polygons[i];
                var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var ctx = geometry.Open())
                foreach (var ring in polygon.Holes.Prepend(polygon.Outer))
                {
                    ctx.BeginFigure(Map(ring[0].X,ring[0].Y), true, true);
                    ctx.PolyLineTo(ring.Skip(1).Select(p => Map(p.X,p.Y)).ToArray(), true, false);
                }
                bool selected = i == Works.SelectedIndex;
                var color = selected ? Colors.Teal : Colors.SlateGray;
                Plan.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(color),
                    StrokeThickness = selected ? 2 : 1, Fill = new SolidColorBrush(color) { Opacity = selected ? .22 : .08 },
                    ToolTip = $"{i+1}. {Loc.S("Geo"+Current.Works[i].Kind)}" });
            }
            if (contactPlate != null)
            {
                foreach (var ring in contactPlate.AllRings())
                    Plan.Children.Add(new Polygon { Points = new PointCollection(ring.Select(p => Map(p.X,p.Y))),
                        Stroke = Brushes.MidnightBlue, StrokeThickness = 2, StrokeDashArray = new() { 4, 2 } });
                for (int i = 0; i < issues.Length; i++)
                {
                    var issue = issues[i];
                    if (checkedModel != null && issueOwners[i] != issueOwners[issueIndex]) continue;
                    var p = Map(issue.Point.X, issue.Point.Y);
                    var circle = new Ellipse { Tag = i, Width = 16, Height = 16, Stroke = Brushes.OrangeRed,
                        StrokeThickness = 3, Fill = Brushes.Transparent, ToolTip = GroundCalculationService.FormatContact(issue) };
                    Canvas.SetLeft(circle, p.X-8);
                    Canvas.SetTop(circle, p.Y-8);
                    Plan.Children.Add(circle);
                }
            }
            var marker = Map(Number(CoordX.Text),Number(CoordY.Text));
            var dot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.MidnightBlue, Stroke = Brushes.White, IsHitTestVisible = false };
            Canvas.SetLeft(dot, marker.X-5);
            Canvas.SetTop(dot, marker.Y-5);
            Plan.Children.Add(dot);
        }
        catch (GroundInputException) { } // Подробности выводит проверка вертикали.
    }

    void Compare(VirtualBorehole source)
    {
        var summary = new List<string>();
        var lines = new List<string>();
        foreach (var variant in Items)
        {
            string name = variant.Id == Current.Id ? "● " + variant.Name : variant.Name;
            try
            {
                var s = bundle.Design(variant).Evaluate(source);
                lines.Add(name);
                lines.Add(string.Format(Loc.S("GeoLevels"), source.ZTop, s.Excavated.ZTop, s.Final.ZTop));
                string value = s.Replacement is { } w
                    ? string.Format(Loc.S("GeoDepth"), w.Top - s.Excavated.ZTop, s.Excavated.ZTop)
                    : variant.Works.Any(work => work.Kind is GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer)
                        ? Loc.S("GeoOutside") : $"{Loc.S("GeoFinal")} · {s.Final.ZTop:F3}";
                summary.Add($"{name}   ·   {value}");
                if ((s.Replacement != null || s.Excavated.ZTop < source.ZTop) &&
                    s.Excavated.Layers.FirstOrDefault() is { } below)
                    lines.Add(string.Format(Loc.S("GeoUnderCut"), below.Name, below.Thickness * 1000));
                if (s.Final.Layers.FirstOrDefault() is { } upper)
                    lines.Add($"{Loc.S("GeoFinal")} · {upper.Name}");
                if (s.Preparation is { } pad)
                    lines.Add($"{Loc.S("GeoPreparation")} · {pad.Grade} · {s.PreparationTop:F3} … {s.Final.ZTop:F3}");
            }
            catch (GroundInputException ex) { summary.Add($"{name}   ·   {GroundCalculationService.FormatError(ex)}"); }
            lines.Add("");
        }
        summary.Add("");
        Comparison.Text = string.Join(Environment.NewLine, summary.Concat(lines));
        Comparison.ScrollToHome();
    }

    void Preview(object sender, RoutedEventArgs e) => ShowColumn();
    void ShowColumn()
    {
        try
        {
            Output.Text = "";
            Comparison.Clear();
            var source = Places.SelectedItem is ComboBoxItem { Tag: Point2d pt } &&
                CoordX.Text == pt.X.ToString("F6") && CoordY.Text == pt.Y.ToString("F6")
                ? natural(pt.X, pt.Y) : natural(Number(CoordX.Text), Number(CoordY.Text));
            if (source.Layers.Count == 0) throw new GroundInputException("GroundCalcDepth");
            Compare(source);
            var state = bundle.Design(Current).Evaluate(source);
            var lines = new List<string>();
            if (state.Replacement is { } replacement)
            {
                lines.Add(string.Format(Loc.S("GeoDepth"), replacement.Top - state.Excavated.ZTop, state.Excavated.ZTop));
                if (state.Excavated.Layers.FirstOrDefault() is { } below)
                    lines.Add(string.Format(Loc.S("GeoBelow"), below.Name, below.Thickness * 1000));
                if (source.Layers.DistinctBy(l => l.IgeId).Count() < source.Layers.Count)
                    lines.Add(Loc.S("GeoRepeated"));
                if (bundle.Site.InterpStrategy is GroundInterpStrategy.S2 or GroundInterpStrategy.S2Boundary &&
                    bundle.Bores.Any(b => b.Layers.DistinctBy(l => l.IgeId).Count() < b.Layers.Count))
                    lines.Add(Loc.S("GeoS2"));
            }
            else if (Current.Works.Any(w => w.Kind is GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer))
                lines.Add(Loc.S("GeoOutside"));
            void Column(string key, VirtualBorehole bore)
            {
                lines.Add($"{Loc.S(key)}  ·  {bore.ZTop:F3}");
                foreach (var l in bore.Layers)
                    lines.Add($"    {l.AbsTop:F3} … {l.AbsBot:F3}   ·   {l.Name}   ·   Δ {l.Thickness:F3}");
            }
            if (state.Preparation is { } pad)
                lines.Add($"{Loc.S("GeoPreparation")} · {pad.Grade} · {state.PreparationTop:F3} … {state.Final.ZTop:F3}");
            Column("GeoFinal",state.Final);
            Column("GeoCut",state.Excavated);
            Column("GeoNatural",source);
            Output.Text = string.Join(Environment.NewLine,lines);
        }
        catch (GroundInputException ex)
        {
            Output.Text = GroundCalculationService.FormatError(ex);
            if (Comparison.Text.Length == 0) Comparison.Text = Output.Text;
        }
    }

    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Items.Any(v => v.Name.Length == 0) || Items.DistinctBy(v => v.Name,StringComparer.OrdinalIgnoreCase).Count() != Items.Count)
                throw new GroundInputException("GeoNames");
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].Draft && Items[i].Works.Length == 0) continue;
                try { bundle.Design(Items[i]); }
                catch (GroundInputException) { Variants.SelectedIndex = i; throw; }
            }
            db.SaveGeologyVariants(bundle.Site.Id,Items);
            DialogResult = true;
        }
        catch (GroundInputException ex) { Error.Text = GroundCalculationService.FormatError(ex); }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    sealed class WorkEditor : Window
    {
        readonly ComboBox kind = new(), area = new(), soil = new(), target = new();
        readonly TextBox top = new(), bottom = new(), margin = new(), grade = new(), thickness = new(),
            outline = new() { AcceptsReturn = true, Height = 88, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            compaction = new();
        readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick };
        readonly StackPanel form = new();
        readonly GroundSiteBundle site;
        readonly Dictionary<Control,StackPanel> rows = [];
        readonly TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,8,0,8) };
        public GroundWork? Result { get; private set; }
        sealed record Choice(string Name, int? Pit = null, int? Structure = null, int? Foundation = null)
        {
            public override string ToString() => Name;
        }
        GroundWorkKind Kind => (GroundWorkKind)kind.SelectedIndex;
        Choice? Selected => area.SelectedItem as Choice;

        readonly TextBox groupName = new();
        readonly CheckBox contact = new();
        readonly bool grouped;
        readonly int[]? shared;
        readonly WorkGroup? memberGroup;
        public string GroupName => groupName.Text.Trim();

        public WorkEditor(GroundSiteBundle b, GroundWork? old, int[]? ids = null, string? name = null, int[]? required = null)
        {
            site = b;
            grouped = ids != null;
            shared = old?.RequiredIds ?? required;
            memberGroup = old?.Group;
            SetResourceReference(TitleProperty,"GeoWork");
            Width = 515;
            Height = Math.Min(730,SystemParameters.WorkArea.Height*.94);
            MinWidth = 370;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var panel = new DockPanel { Margin = new(18) };
            Content = panel;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons,Dock.Bottom);
            panel.Children.Add(buttons);
            DockPanel.SetDock(message,Dock.Bottom);
            panel.Children.Add(message);
            foreach (string key in new[] { "GeoCancel","GeoApply" })
            {
                var btn = new Button { IsCancel = key == "GeoCancel", Margin = new(6,8,0,0), Padding = new(12,5,12,5) };
                btn.SetResourceReference(ContentProperty,key);
                if (!btn.IsCancel) btn.Click += Apply;
                buttons.Children.Add(btn);
            }
            panel.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            void Row(string key, Control control)
            {
                var row = rows[control] = new StackPanel { Margin = new(0,0,12,7) };
                var label = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0,0,0,3) };
                label.SetResourceReference(TextBlock.TextProperty,key);
                row.Children.Add(label);
                if (control is TextBox input) input.TextAlignment = TextAlignment.Left;
                control.MinHeight = 26;
                control.Name = key;
                System.Windows.Automation.AutomationProperties.SetLabeledBy(control, label);
                row.Children.Add(control);
                form.Children.Add(row);
            }
            if ((ids ?? shared) is { } members)
            {
                var set = members.ToHashSet();
                var list = b.AllFoundations.Where(f => set.Contains(f.Id)).Select(f => $"{f.Name} #{f.Id} (FL {f.Fl:G})");
                form.Children.Add(new TextBlock { Text = string.Join(", ",list), TextWrapping = TextWrapping.Wrap });
            }
            if (grouped)
            {
                Row("GeoGroupName",groupName);
                groupName.Text = name ?? $"{Loc.S("GeoGroupName")} {b.Variants.SelectMany(v => v.Works)
                    .Select(w => w.Group?.Id).OfType<Guid>().Distinct().Count()+1}";
            }
            Row("GeoKind",kind);
            foreach (var k in Enum.GetValues<GroundWorkKind>())
                kind.Items.Add(new ComboBoxItem { Content = Loc.S("Geo"+k),
                    IsEnabled = shared != null ? k is GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer or GroundWorkKind.Fill
                        : !grouped || k is not (GroundWorkKind.Excavation or GroundWorkKind.Backfill) });
            kind.IsEnabled = name == null && memberGroup == null;
            Row("GeoArea",area);
            Row("GeoCoords",outline);
            Row("GeoMargin",margin);
            Row("GeoBottom",bottom);
            Row("GeoTargetLabel",target);
            Row("GeoContactTop",contact);
            contact.IsChecked = old?.ToContact ?? grouped;
            contact.Checked += (_,_) => ShowFields();
            contact.Unchecked += (_,_) => ShowFields();
            Row("GeoTop",top);
            Row("GeoSoil",soil);
            Row("GeoCompaction",compaction);
            Row("GeoGrade",grade);
            Row("GeoThickness",thickness);
            form.Children.Add(hint);
            foreach (var s in b.Iges)
                foreach (var box in new[] { soil,target })
                {
                    int i = box.Items.Add(new ComboBoxItem { Content = IgeNaming.TreeTitle(s,b.Iges.IndexOf(s)+1), Tag = s.Id });
                    if (s.Id == (box == soil ? old?.MaterialId : old?.TargetId)) box.SelectedIndex = i;
                }
            top.Text = old?.Top?.ToString() ?? "";
            bottom.Text = old?.Bottom?.ToString() ?? "";
            thickness.Text = old?.Thickness?.ToString() ?? "";
            grade.Text = old?.Grade ?? "";
            compaction.Text = old?.Compaction?.ToString() ?? "";
            margin.Text = (old?.Margin ?? 0).ToString();
            outline.Text = string.Join(Environment.NewLine,(old?.Outline ?? []).Select(p => $"{p.X}  {p.Y}"));
            kind.SelectedIndex = (int)(old?.Kind ?? GroundWorkKind.Replace);
            area.SelectionChanged += (_,_) => ShowFields();
            kind.SelectionChanged += (_,_) => SetAreas(Selected);
            SetAreas(old == null ? null : new("",old.PitId,old.StructureId,old.FoundationId));
        }

        void SetAreas(Choice? current)
        {
            area.Items.Clear();
            if (grouped || shared != null)
            {
                area.Items.Add(new Choice(Loc.S(grouped ? "GeoLocal" : "GeoFixed")));
                area.SelectedIndex = 0;
                area.IsEnabled = false;
                ShowFields();
                return;
            }
            area.IsEnabled = memberGroup == null;
            if (Kind != GroundWorkKind.Preparation)
            {
                area.Items.Add(new Choice(Loc.S("GeoOutline")));
                foreach (var p in site.Pits) area.Items.Add(new Choice($"{Loc.S("GeoPit")} · {p.Name} · {p.Bottom:G} · #{p.Id}",Pit:p.Id));
                foreach (var s in site.Structures) area.Items.Add(new Choice($"{Loc.S("GeoStructure")} · {s.Name} · #{s.Id}",Structure:s.Id));
            }
            foreach (var f in site.AllFoundations.Where(f => f.Kind != GroundFoundationKind.Pile))
                area.Items.Add(new Choice($"{Loc.S("GeoFoundation")} · {f.Name} · FL {f.Fl:G} · #{f.Id}",Foundation:f.Id));
            area.SelectedItem = area.Items.Cast<Choice>().FirstOrDefault(c => current != null &&
                c.Pit == current.Pit && c.Structure == current.Structure && c.Foundation == current.Foundation);
            if (current == null && Kind != GroundWorkKind.Preparation) area.SelectedIndex = 0;
            ShowFields();
        }

        void ShowFields()
        {
            bool pad = Kind == GroundWorkKind.Preparation, cut = Kind == GroundWorkKind.Excavation;
            void Show(Control c, bool show) => rows[c].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Show(outline,!grouped && Selected is { Pit:null, Structure:null, Foundation:null });
            Show(grade,pad);
            Show(thickness,pad);
            Show(bottom, Kind == GroundWorkKind.Replace || cut && Selected?.Pit == null);
            bool canLink = (grouped || memberGroup != null) && !pad;
            Show(contact,canLink);
            Show(top,!cut && !pad && !(canLink && contact.IsChecked == true));
            Show(soil,!cut && !pad);
            Show(compaction,!cut && !pad);
            Show(target,Kind == GroundWorkKind.ReplaceToLayer);
            hint.SetResourceReference(TextBlock.TextProperty,"GeoHint"+Kind);
        }

        void Apply(object sender, RoutedEventArgs e)
        {
            try
            {
                var a = Selected ?? throw new GroundInputException("GeoInvalid");
                double? Read(TextBox box) => rows[box].Visibility == Visibility.Collapsed || string.IsNullOrWhiteSpace(box.Text)
                    ? null : Number(box.Text);
                int? Id(ComboBox box) => rows[box].Visibility == Visibility.Collapsed ? null :
                    (box.SelectedItem as ComboBoxItem)?.Tag as int?;
                Point2d[]? path = null;
                if (rows[outline].Visibility == Visibility.Visible)
                    path = outline.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line =>
                    {
                        var pair = line.Split([' ', '\t',';'], StringSplitOptions.RemoveEmptyEntries);
                        if (pair.Length != 2) throw new GroundInputException("GeoNumber");
                        return new Point2d(Number(pair[0]),Number(pair[1]));
                    }).ToArray();
                var work = new GroundWork(Kind,a.Pit,a.Structure,path,Read(top),Read(bottom),Id(soil),Id(target),
                    a.Foundation,Read(thickness),Read(margin) ?? 0,Kind == GroundWorkKind.Preparation ? grade.Text.Trim() : null,Read(compaction));
                if (grouped && GroupName.Length == 0) throw new GroundInputException("GeoInvalid");
                work = work with { RequiredIds = shared, Group = memberGroup, ToContact = rows[contact].Visibility == Visibility.Visible && contact.IsChecked == true };
                if (!grouped && memberGroup == null) site.Design(new(Guid.NewGuid(),"",[work]));
                Result = work;
                DialogResult = true;
            }
            catch (GroundInputException ex) { message.Text = GroundCalculationService.FormatError(ex); }
        }
    }
}
