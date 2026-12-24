using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CSgeometry;
using CSground.Domain;
using CSground.Geometry;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class EarthWindow : Window
{
    readonly DatabaseService _db;
    readonly int _siteId;
    readonly List<GroundStructure> _structures;
    EarthMap? _map;
    List<GroundPit> _pits = [];
    bool _refreshing;
    public bool PitsChanged { get; private set; }
    int SelectedId => SavedBox.SelectedIndex > 0 ? _pits[SavedBox.SelectedIndex-1].Id : 0;
    Polygon2d? _limit;
    bool Pit => ModeBox.SelectedIndex > 0;

    public EarthWindow(DatabaseService db, int siteId)
    {
        _db = db;
        _siteId = siteId;
        _structures = db.GetGroundStructures(siteId).ToList();
        InitializeComponent();
        LimitBox.Items.Add(Loc.S("EarthSite"));
        foreach (var s in _structures) LimitBox.Items.Add(s.Name);
        LimitBox.SelectedIndex = 0;
        RefreshPits(0);
        Loaded += Run;
    }

    void RefreshPits(int id)
    {
        _refreshing = true;
        try
        {
            _pits = _db.GetGroundPits(_siteId);
            SavedBox.Items.Clear();
            UnionBox.Items.Clear();
            SavedBox.Items.Add(Loc.S("EarthNew"));
            foreach (var pit in _pits)
            {
                string label = $"{pit.Name} · {_structures.First(s => s.Id == pit.StructureId).Name}";
                SavedBox.Items.Add(label);
                UnionBox.Items.Add(new ListBoxItem { Tag = pit,
                    Content = $"{label} · {pit.Bottom:G} · {Loc.S(pit.Design ? "EarthPitDesign" : "EarthPitNatural")}" });
            }
            SavedBox.SelectedIndex = _pits.FindIndex(p => p.Id == id) + 1;
            DeleteButton.IsEnabled = SelectedId != 0;
        }
        finally { _refreshing = false; }
    }

    void LoadPit(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        DeleteButton.IsEnabled = SelectedId != 0;
        if (SelectedId == 0)
        {
            NameBox.Clear();
            BottomBox.Clear();
            MarginBox.Text = SlopeBox.Text = "0";
            if (!Pit) ModeBox.SelectedIndex = 1;
            return;
        }
        var pit = _pits[SavedBox.SelectedIndex-1];
        ModeBox.SelectedIndex = pit.Design ? 2 : 1;
        LimitBox.SelectedIndex = _structures.FindIndex(s => s.Id == pit.StructureId)+1;
        NameBox.Text = pit.Name;
        BottomBox.Text = pit.Bottom.ToString();
        MarginBox.Text = pit.Margin.ToString();
        SlopeBox.Text = pit.Slope.ToString();
        StepBox.Text = pit.Step.ToString();
        Run(sender,e);
    }

    void SavePit(object sender, RoutedEventArgs e)
    {
        if (!Pit || _map == null) return;
        var pit = new GroundPit(SelectedId,_structures[LimitBox.SelectedIndex-1].Id,NameBox.Text.Trim(),
            ModeBox.SelectedIndex == 2,Number(BottomBox),Number(MarginBox),Number(SlopeBox),Number(StepBox));
        if (pit.Name.Length == 0 || _pits.Any(p => p.StructureId == pit.StructureId && p.Id != pit.Id &&
            string.Equals(p.Name,pit.Name,StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this,Loc.S("EarthBadName"),Title);
            return;
        }
        try
        {
            int id = _db.SaveGroundPit(pit);
            PitsChanged = true;
            RefreshPits(id);
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,Title); }
    }

    void DeletePit(object sender, RoutedEventArgs e)
    {
        if (SelectedId == 0 || MessageBox.Show(this,string.Format(Loc.S("EarthConfirm"),
            _pits[SavedBox.SelectedIndex-1].Name),Title,MessageBoxButton.YesNo,MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            _db.DeleteGroundPit(SelectedId);
            PitsChanged = true;
            RefreshPits(0);
            NameBox.Clear();
            BottomBox.Clear();
            Changed(sender,e);
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,Title); }
    }

    void Changed(object sender, RoutedEventArgs e)
    {
        if (Plot == null || _refreshing) return;
        bool union = ModeBox.SelectedIndex == 3;
        Editor.Visibility = union ? Visibility.Collapsed : Visibility.Visible;
        UnionBox.Visibility = union ? Visibility.Visible : Visibility.Collapsed;
        LimitBox.IsEnabled = !union;
        _map = null;
        Plot.Source = null;
        Rows.ItemsSource = null;
        Summary.Text = "";
        Legend.Text = "";
        ScalePanel.Children.Clear();
        SaveButton.IsEnabled = false;
        if (!Pit && SelectedId != 0)
        {
            RefreshPits(0);
            NameBox.Clear();
        }
        BottomBox.IsEnabled = NameBox.IsEnabled = MarginBox.IsEnabled = SlopeBox.IsEnabled = Pit && !union;
        DepthColumn.Visibility = Pit ? Visibility.Visible : Visibility.Collapsed;
        FillLabel.Visibility = FillColumn.Visibility = Pit ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = Loc.S(union ? "EarthUnionHint" : Pit ? "EarthPitHint" : LimitBox.SelectedIndex > 0 ? "EarthLimitHint" : "EarthSiteHint");
    }

    static double Number(TextBox input) => double.TryParse(input.Text.Replace(',', '.'),
        NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN;

    async void Run(object sender, RoutedEventArgs e)
    {
        Changed(sender,e);
        double step = Number(StepBox), bottom = Number(BottomBox);
        int mode = ModeBox.SelectedIndex;
        double margin = Number(MarginBox), slope = Number(SlopeBox);
        bool union = mode == 3;
        var selected = UnionBox.SelectedItems.Cast<ListBoxItem>().Select(item => (GroundPit)item.Tag).OrderBy(p => p.Id).ToArray();
        if (union && (selected.Length < 2 || selected.Any(p => p.Design != selected[0].Design)))
        { Summary.Text = Loc.S("EarthUnionHint"); return; }
        if (Pit && !union && (!(margin >= 0 && slope >= 0) || !double.IsFinite(margin) || !double.IsFinite(slope)))
        { Summary.Text = Loc.S("EarthBadSlope"); return; }
        if (!(step > 0 && double.IsFinite(step))) { Summary.Text = Loc.S("EarthBadStep"); return; }
        try
        {
            _limit = !union && LimitBox.SelectedIndex > 0 ? StructureVertex.Boundary(StructureVertex.Combine(
                _db.GetGroundPlanningVertices(_structures[LimitBox.SelectedIndex-1].Id))) : null;
            if (!union && (Pit || LimitBox.SelectedIndex > 0) && _limit == null)
            { Summary.Text = Loc.S("EarthBadLimit"); return; }
            if (Pit && !union && !double.IsFinite(bottom)) { Summary.Text = Loc.S("EarthBadBottom"); return; }
            Inputs.IsEnabled = false;
            Summary.Text = Loc.S("EarthBusy");
            var others = _pits.Where(p => union ? selected.Contains(p) : Pit && p.Id != SelectedId)
                .Select(p => (Pit:p, Boundary:StructureVertex.Boundary(StructureVertex.Combine(
                    _db.GetGroundPlanningVertices(p.StructureId))))).ToArray();
            if (union && others.Any(o => o.Boundary == null)) { Summary.Text = Loc.S("EarthBadLimit"); return; }
            if (union) mode = selected[0].Design ? 2 : 1;
            var bores = _db.GetGroundBores(_siteId, false);
            var natural = mode == 2 && !others.Any(o => !o.Pit.Design) ? null : _db.GetSurvey(_siteId, false);
            var design = mode == 1 && !others.Any(o => o.Pit.Design) ? null : _db.GetSurvey(_siteId, true);
            var overlaps = new List<string>();
            var skipped = new List<string>();
            _map = await Task.Run(() =>
            {
                var a = (natural == null ? null : SurveyTerrainBuilder.Build(natural).Mesh) ?? SurveyTerrainBuilder.FromBores(bores);
                var b = design == null ? null : SurveyTerrainBuilder.Build(design).Mesh;
                if (mode == 0) return a == null || b == null ? null : Earthworks.Grade(a,b,step,_limit);
                var source = mode == 1 ? a : b;
                if (source == null) return null;
                if (union) return Earthworks.Union(source, others.Select(o => new Earthworks.Excavation(
                    o.Boundary!, o.Pit.Bottom, o.Pit.Margin, o.Pit.Slope)).ToArray(), step);
                var map = Earthworks.Pit(source,_limit!,bottom,step,margin,slope);
                foreach (var (pit,boundary) in others)
                {
                    var terrain = pit.Design ? b : a;
                    if (terrain == null || boundary == null) { skipped.Add(pit.Name); continue; }
                    try
                    {
                        var other = Earthworks.Pit(terrain,boundary,pit.Bottom,pit.Step,pit.Margin,pit.Slope,footprintOnly:true);
                        if (map.Overlaps(other)) overlaps.Add(pit.Name);
                        else if (other.IncompleteSlopes || other.Uncovered > 1e-6) skipped.Add(pit.Name);
                    }
                    catch (ArgumentException) { skipped.Add(pit.Name); }
                }
                return map;
            });
            if (_map == null) { Summary.Text = Loc.S("EarthNoSurvey"); return; }
            var v = _map.Total;
            Summary.Text = string.Format(Loc.S(Pit ? "EarthPitResult" : "EarthResult"),
                v.Area,_map.Uncovered,v.Cut,v.Fill,v.Balance);
            if (Pit)
            {
                SaveButton.IsEnabled = !union;
                Summary.Text += " " + string.Format(Loc.S("EarthSlopeVolume"),_map.SlopeCut);
                if (_map.IncompleteSlopes) Hint.Text += " " + Loc.S("EarthPartial");
                if (overlaps.Count > 0) Hint.Text += " " + string.Format(Loc.S("EarthOverlap"),string.Join(", ",overlaps));
                if (skipped.Count > 0) Hint.Text += " " + string.Format(Loc.S("EarthUnchecked"),string.Join(", ",skipped));
            }
            Rows.ItemsSource = _map.Cells;
            Zoom.Value = 1;
            Draw();
        }
        catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "step")
        { Summary.Text = Loc.S("EarthBadStep"); }
        catch (ArgumentException ex) when (ex.ParamName == "margin")
        { Summary.Text = Loc.S("EarthGeometry"); }
        catch (Exception ex) { Summary.Text = ex.Message; }
        finally { Inputs.IsEnabled = true; }
    }

    void ZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Draw();
    void Resize(object sender, SizeChangedEventArgs e) => Draw();
    void CellSelected(object sender, SelectionChangedEventArgs e) => Draw();

    void Draw()
    {
        if (_map == null || _map.Cells.Count == 0) return;
        var map = _map;
        double step = map.Step;
        var bounds = map.Floor?.Bounds ?? _limit?.Bounds ?? Bounds2d.Empty;
        foreach (var c in map.Cells)
            bounds = bounds.ExpandToInclude(c.X,c.Y).ExpandToInclude(c.X+step,c.Y+step);
        double scale = Zoom.Value * Math.Min(Math.Max(10,Viewport.ActualWidth-90)/bounds.Width,
            Math.Max(10,Viewport.ActualHeight-90)/bounds.Height);
        Point Screen(Vec2d p) => new(35+(p.X-bounds.MinX)*scale,35+(bounds.MaxY-p.Y)*scale);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,bounds.Width*scale+70,bounds.Height*scale+70));
            var cut = new SolidColorBrush(Color.FromRgb(250,201,158));
            var fill = new SolidColorBrush(Color.FromRgb(164,222,204));
            var edge = new Pen(Brushes.SlateGray,0.65);
            var outline = new Pen(Brushes.MidnightBlue,1.6);
            void Polygon(Vec2d[] ring, Brush? brush, Pen? pen)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(Screen(ring[0]),brush != null,true);
                    for (int i=1;i<ring.Length;i++) ctx.LineTo(Screen(ring[i]),true,false);
                }
                g.Freeze();
                dc.DrawGeometry(brush,pen,g);
            }
            void Label(string value, Point p, Brush color, double size, double width)
            {
                var text = new FormattedText(value,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"),size,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                if (text.Width + 4 > width) return;
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(220,255,255,255)),null,
                    new Rect(p.X-text.Width/2-2,p.Y-text.Height/2,text.Width+4,text.Height),3,3);
                dc.DrawText(text,new Point(p.X-text.Width/2,p.Y-text.Height/2));
            }
            static Brush Shade(int level) => new SolidColorBrush(Color.FromRgb(
                (byte)(255-level*7),(byte)(243-level*25),(byte)(221-level*31)));
            if (Pit && Legend.Text.Length == 0)
            {
                Legend.Text = string.Format(Loc.S("EarthLegend"),map.MaxDepth);
                if (map.MaxDepth > 0)
                    for (int i = 1; i <= 5; i++)
                        ScalePanel.Children.Add(new TextBlock
                        {
                            Text = $"{map.MaxDepth*(i-1)/5:F2}–{map.MaxDepth*i/5:F2}",
                            Background = Shade(i), Padding = new Thickness(7,2,7,2), FontSize = 11
                        });
            }
            var zones = Pit ? map.DepthBands.Concat(map.Patches.Where(p => p.Sign == 0)) : map.Patches;
            foreach (var zone in zones.GroupBy(p => p.Sign))
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                    foreach (var patch in zone)
                    {
                        ctx.BeginFigure(Screen(patch.Ring[0]),true,true);
                        for (int i=1;i<patch.Ring.Length;i++) ctx.LineTo(Screen(patch.Ring[i]),true,false);
                    }
                geometry.Freeze();
                Brush shade = Pit && zone.Key < 0 ? Shade(-zone.Key) : cut;
                dc.DrawGeometry(zone.Key < 0 ? shade : zone.Key > 0 ? fill : Brushes.LightGray,null,geometry);
            }
            double side = step*scale;
            foreach (var c in map.Cells)
            {
                var p = Screen(new(c.X,c.Y+step));
                if (side >= 4) dc.DrawRectangle(null,edge,new Rect(p.X,p.Y,side,side));
                if (side < 50) continue;
                var shift = new Vector(0,c.Volume.Cut > 0 && c.Volume.Fill > 0 ? 8 : 0);
                var center = new Point(p.X+side/2,p.Y+side/2);
                if (c.Volume.Cut > 0) Label($"−{c.Volume.Cut:F1}",center-shift,Brushes.SaddleBrown,12,side);
                if (c.Volume.Fill > 0) Label($"+{c.Volume.Fill:F1}",center+shift,Brushes.DarkGreen,12,side);
            }
            if ((map.Floor ?? _limit) is { } boundary)
            {
                Polygon(boundary.Outer,null,outline);
                foreach (var hole in boundary.Holes) Polygon(hole,null,outline);
            }
            foreach (var level in map.FloorGroups)
            {
                var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var ctx = geometry.Open())
                    foreach (var ring in level)
                    {
                        ctx.BeginFigure(Screen(ring[0]),true,true);
                        for (int i=1;i<ring.Length;i++) ctx.LineTo(Screen(ring[i]),true,false);
                    }
                dc.DrawGeometry(null,outline,geometry.GetOutlinedPathGeometry());
            }
            var crest = new Pen(Brushes.MediumVioletRed,2);
            foreach (var (a,b) in map.Crest) dc.DrawLine(crest,Screen(a),Screen(b));
            if (Rows.SelectedItem is EarthCell selected)
            {
                var p = Screen(new(selected.X,selected.Y+step));
                dc.DrawRectangle(null,new Pen(Brushes.RoyalBlue,2.5),new Rect(p.X,p.Y,side,side));
            }
            if (side >= 50)
                foreach (var (node,h) in map.Marks)
                {
                    var p = Screen(node);
                    Label(h.ToString("+0.00;-0.00;0.00"),p,Brushes.Black,10,side);
                }
        }
        group.Freeze();
        Plot.Source = new DrawingImage(group);
        Plot.Width = group.Bounds.Width;
        Plot.Height = group.Bounds.Height;
    }
}
