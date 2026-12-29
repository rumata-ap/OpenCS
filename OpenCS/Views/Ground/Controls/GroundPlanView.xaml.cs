using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CSground.Domain;
using OpenCS.Services.Cad;
using System.Windows.Media.Imaging;
using System.IO;
using CSground.Formats.Sld;
using CSground.Interpolation;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS.Views.Ground.Controls;

/// <summary>Легковесный хост отрисовки 2D-плана площадки через DrawingContext (без тысяч UIElement).</summary>
public sealed class PlanDrawingHost : FrameworkElement
{
    internal Action<DrawingContext, double, double>? RenderCallback { get; set; }

    protected override void OnRender(DrawingContext drawingContext)
    {
        RenderCallback?.Invoke(drawingContext, ActualWidth, ActualHeight);
    }
}

/// <summary>Интерактивный 2D-план площадки: скважины, контуры фундаментов, линии разрезов, зум/пан и клик-интерполяция.</summary>
public partial class GroundPlanView : UserControl
{
    const int DenseFoundationThreshold = 500;
    const int MaxDenseVisibleLabels = 80;

    sealed record CachedFoundation(
        int Id,
        string Name,
        GroundFoundationKind Kind,
        Point[] WorldPts,
        double MinX,
        double MaxX,
        double MinY,
        double MaxY,
        double Cx,
        double Cy);

    sealed record CachedSection(string Name, Point[] WorldPts);

    sealed record PendingLabel(
        string Text,
        Point Anchor,
        double OffsetX,
        double OffsetY,
        Brush Brush,
        double FontSize,
        bool Bold,
        bool WithBackdrop,
        bool AllowLeader);

    sealed class KindStyle
    {
        public required Brush Stroke { get; init; }
        public required Pen NormalPen { get; init; }
        public required Brush NormalFill { get; init; }
        public required Pen DensePen { get; init; }
        public required Brush DenseFill { get; init; }
    }

    static readonly Typeface UiTypeface = new("Segoe UI");
    static readonly Brush BackgroundBrush = FreezeBrush(Color.FromRgb(252, 252, 253));
    static readonly Pen GridPen = FreezePen(Color.FromRgb(232, 236, 242), 1.0);
    static readonly Brush AxisTextBrush = FreezeBrush(Colors.Gray);
    static readonly Brush BoreNormalBrush = FreezeBrush(Colors.RoyalBlue);
    static readonly Brush BoreHighlightBrush = FreezeBrush(Colors.OrangeRed);
    static readonly Pen BoreOutlinePen = FreezePen(Colors.White, 1.4);
    static readonly Brush LabelBlackBrush = FreezeBrush(Colors.Black);
    static readonly Brush LabelBackdropBrush = FreezeBrush(Color.FromArgb(220, 255, 255, 255));
    static readonly Pen LeaderPen = FreezePen(Color.FromRgb(100, 116, 139), 0.9);
    static readonly Brush SectionBrush = FreezeBrush(Colors.Crimson);
    static readonly Pen SectionPen = CreateDashedPen(Colors.Crimson, 1.6, [6, 3]);
    static readonly Pen HighlightFoundationPen = FreezePen(Colors.Black, 2.5);
    static readonly Brush HighlightFoundationFill = FreezeBrush(Color.FromArgb(95, 37, 99, 235));
    static readonly Pen MarkerPen = FreezePen(Colors.DarkMagenta, 1.8);
    static readonly Dictionary<GroundFoundationKind, KindStyle> FoundationStyles = BuildFoundationStyles();

    static Brush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static Pen FreezePen(Color c, double thickness)
    {
        var p = new Pen(FreezeBrush(c), thickness);
        p.Freeze();
        return p;
    }

    static Pen CreateDashedPen(Color c, double thickness, double[] dashes)
    {
        var p = new Pen(FreezeBrush(c), thickness)
        {
            DashStyle = new DashStyle(dashes, 0)
        };
        p.Freeze();
        return p;
    }

    static Dictionary<GroundFoundationKind, KindStyle> BuildFoundationStyles()
    {
        var dict = new Dictionary<GroundFoundationKind, KindStyle>();
        foreach (var kind in Enum.GetValues<GroundFoundationKind>())
        {
            var color = (Color)ColorConverter.ConvertFromString(GroundFoundationTreeNode.KindColor(kind));
            var stroke = FreezeBrush(color);
            var normalFill = FreezeBrush(Color.FromArgb(45, color.R, color.G, color.B));
            var denseFill = FreezeBrush(Color.FromArgb(18, color.R, color.G, color.B));
            var normalPen = new Pen(stroke, 1.4);
            normalPen.Freeze();
            var densePen = new Pen(stroke, 0.55);
            densePen.Freeze();
            dict[kind] = new KindStyle
            {
                Stroke = stroke,
                NormalPen = normalPen,
                NormalFill = normalFill,
                DensePen = densePen,
                DenseFill = denseFill
            };
        }
        return dict;
    }

    public static readonly DependencyProperty SiteBundleProperty =
        DependencyProperty.Register(nameof(SiteBundle), typeof(GroundSiteBundle), typeof(GroundPlanView),
            new PropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty HighlightedBoreIdProperty =
        DependencyProperty.Register(nameof(HighlightedBoreId), typeof(int?), typeof(GroundPlanView),
            new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty HighlightedFoundationIdProperty =
        DependencyProperty.Register(nameof(HighlightedFoundationId), typeof(int?), typeof(GroundPlanView),
            new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty IsClickInterpolateEnabledProperty =
        DependencyProperty.Register(nameof(IsClickInterpolateEnabled), typeof(bool), typeof(GroundPlanView),
            new PropertyMetadata(false));

    public static readonly DependencyProperty ShowMeshProperty =
        DependencyProperty.Register(nameof(ShowMesh), typeof(bool), typeof(GroundPlanView),
            new FrameworkPropertyMetadata(false, OnVisualChanged));

    public bool ShowMesh
    {
        get => (bool)GetValue(ShowMeshProperty);
        set => SetValue(ShowMeshProperty, value);
    }

    public static readonly DependencyProperty ShowFoundationsProperty =
        DependencyProperty.Register(nameof(ShowFoundations), typeof(bool), typeof(GroundPlanView),
            new PropertyMetadata(true, OnVisualChanged));

    public GroundSiteBundle? SiteBundle
    {
        get => (GroundSiteBundle?)GetValue(SiteBundleProperty);
        set => SetValue(SiteBundleProperty, value);
    }

    public int? HighlightedBoreId
    {
        get => (int?)GetValue(HighlightedBoreIdProperty);
        set => SetValue(HighlightedBoreIdProperty, value);
    }

    public int? HighlightedFoundationId
    {
        get => (int?)GetValue(HighlightedFoundationIdProperty);
        set => SetValue(HighlightedFoundationIdProperty, value);
    }

    public bool IsClickInterpolateEnabled
    {
        get => (bool)GetValue(IsClickInterpolateEnabledProperty);
        set => SetValue(IsClickInterpolateEnabledProperty, value);
    }

    public bool ShowFoundations
    {
        get => (bool)GetValue(ShowFoundationsProperty);
        set => SetValue(ShowFoundationsProperty, value);
    }

    public event Action<double, double>? PointClicked;

    readonly Dictionary<int, SldMesh> _meshes = [];
    readonly List<(Point[] Ring, string? Name)> _boundaries = [];
    StreamGeometry? _meshDrawing;
    CachedFoundation[] _foundations = [];
    CachedSection[] _sections = [];
    double _worldMinX = -10, _worldMaxX = 10, _worldMinY = -10, _worldMaxY = 10;
    bool _hasWorldBounds;

    double _scale = 10.0;
    double _offsetX;
    double _offsetY;
    bool _isPanning;
    bool _moved;
    bool _selecting;
    HashSet<int> _selectedIds = [];
    internal event Action<int[], bool>? FoundationsPicked;

    internal void Highlight(IEnumerable<int> ids)
    {
        _selectedIds = ids.ToHashSet();
        InvalidatePlot();
    }

    bool Hit(CachedFoundation f, Point point)
    {
        if (point.X < f.MinX || point.X > f.MaxX || point.Y < f.MinY || point.Y > f.MaxY) return false;
        var polygon = new CSgeometry.Polygon2d(f.WorldPts.Select(p => new CSgeometry.Vec2d(p.X,p.Y)).ToArray(),
            _meshes.TryGetValue(f.Id, out var mesh)
                ? mesh.Holes.Select(r => r.Select(p => new CSgeometry.Vec2d(p.X,p.Y)).ToArray()).ToArray() : null, true);
        return polygon.Covers(new CSgeometry.Vec2d(point.X, point.Y));
    }
    Point _lastMouse;
    Point _downMouse;
    (double X, double Y)? _marker;

    public GroundPlanView()
    {
        InitializeComponent();
        PlotHost.RenderCallback = RenderPlot;
    }

    static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GroundPlanView v)
        {
            v.RebuildCache();
            v.FitToView();
        }
    }

    static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GroundPlanView v)
            v.InvalidatePlot();
    }

    public sealed record Spot(double X, double Y, double Z, string Layer, Point[]? Path = null);
    public event Action<Spot>? SpotPicked;
    IReadOnlyList<Spot> _spots = [];
    Spot? _selectedSpot;
    SurveyDrawing? _survey;
    SurveyTerrainResult? _terrain;
    BitmapImage? _preview;
    TerrainViewSettings _view = new(false, false, false, false, false, true, true, true, true);

    public void SetTerrain(SurveyDrawing? drawing, IReadOnlyList<Spot> spots, SurveyTerrainResult? terrain)
    {
        _spots = spots;
        _selectedSpot = null;
        _survey = drawing;
        _terrain = terrain;
        _preview = null;
        RebuildCache();
        FitToView();
    }

    public void SetLayers(TerrainViewSettings view)
    {
        _view = view;
        InvalidatePlot();
    }

    public void SelectSpot(Spot? spot)
    {
        _selectedSpot = spot;
        if (spot != null && !new Rect(PlotHost.RenderSize).Contains(ToScreen(spot.X, spot.Y)))
        {
            _offsetX = PlotHost.ActualWidth / 2 - spot.X * _scale;
            _offsetY = PlotHost.ActualHeight / 2 + spot.Y * _scale;
        }
        InvalidatePlot();
    }

    void DrawSurvey(DrawingContext dc)
    {
        if (_survey?.Registration is { } transform && _view.Background && _survey.PreviewPng is { } png)
        {
            if (_preview == null)
            {
                using var stream = new MemoryStream(png);
                _preview = new BitmapImage();
                _preview.BeginInit();
                _preview.CacheOption = BitmapCacheOption.OnLoad;
                _preview.StreamSource = stream;
                _preview.EndInit();
                _preview.Freeze();
            }
            Point Map(double x, double y)
            {
                var p = transform.ToSite(x, y);
                return ToScreen(p.X, p.Y);
            }
            var origin = Map(0, _survey.Height);
            var u = Map(_survey.Width, _survey.Height) - origin;
            var v = Map(0, 0) - origin;
            dc.PushTransform(new MatrixTransform(u.X, u.Y, v.X, v.Y, origin.X, origin.Y));
            dc.DrawImage(_preview, new Rect(0, 0, 1, 1));
            dc.Pop();
        }
        TerrainRenderer.Draw(dc, _terrain?.Mesh, p => ToScreen(p.X, p.Y), _view.Fill, _view.Mesh, _view.Contours);
    }

    void InvalidatePlot() => PlotHost.InvalidateVisual();

    void RebuildCache()
    {
        _meshes.Clear();
        _boundaries.Clear();
        _meshDrawing = null;
        var b = SiteBundle;
        if (b is null)
        {
            _foundations = [];
            _sections = [];
            _hasWorldBounds = false;
            return;
        }

        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        void AddBounds(double x, double y)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        foreach (var spot in _spots)
        {
            AddBounds(spot.X, spot.Y);
            if (spot.Path != null)
                foreach (var p in spot.Path) AddBounds(p.X, p.Y);
        }
        foreach (var bore in b.Bores)
            AddBounds(bore.X, bore.Y);

        foreach (var structure in b.Structures)
        {
            if (!b.PlanningByStructure.TryGetValue(structure.Id, out var vertices)) continue;
            var rows = StructureVertex.Combine(vertices);
            if (StructureVertex.Boundary(rows) == null) continue;
            foreach (var ring in rows.GroupBy(v => v.RingIndex))
            {
                foreach (var v in ring) AddBounds(v.X, v.Y);
                _boundaries.Add((ring.Select(v => new Point(v.X, v.Y)).ToArray(),
                    ring.Key == 0 ? structure.Name : null));
            }
        }

        var rawFounds = b.AllFoundations;
        var cachedFounds = new List<CachedFoundation>(rawFounds.Count);
        foreach (var f in rawFounds)
        {
            if (SldMesh.Read(f) is { } mesh) _meshes.Add(f.Id, mesh);
            var pts = FoundationCentroid.ParseContour(f.ContourJson);
            Point[] worldPts;
            if (pts.Count >= 3)
            {
                worldPts = new Point[pts.Count];
                for (var i = 0; i < pts.Count; i++)
                    worldPts[i] = new Point(pts[i].X, pts[i].Y);
            }
            else
            {
                var rect = SldSiteMapper.BuildRectangleContour(f.X ?? 0, f.Y ?? 0, f.B ?? 1, f.L ?? 1, f.AlfaDeg ?? 0);
                worldPts = new Point[rect.Count];
                for (var i = 0; i < rect.Count; i++)
                    worldPts[i] = new Point(rect[i].X, rect[i].Y);
            }

            double fMinX = double.MaxValue, fMaxX = double.MinValue, fMinY = double.MaxValue, fMaxY = double.MinValue;
            foreach (var p in worldPts)
            {
                if (p.X < fMinX) fMinX = p.X;
                if (p.X > fMaxX) fMaxX = p.X;
                if (p.Y < fMinY) fMinY = p.Y;
                if (p.Y > fMaxY) fMaxY = p.Y;
                AddBounds(p.X, p.Y);
            }

            var c = FoundationCentroid.Get(f);
            cachedFounds.Add(new CachedFoundation(f.Id, f.Name, f.Kind, worldPts, fMinX, fMaxX, fMinY, fMaxY, c.X, c.Y));
        }

        var cachedSections = new List<CachedSection>(b.Sections.Count);
        foreach (var sec in b.Sections)
        {
            var pts = GroundInterpolationService.ParsePoints(sec.PointsJson);
            if (pts.Count == 0) continue;
            var worldPts = new Point[pts.Count];
            for (var i = 0; i < pts.Count; i++)
            {
                worldPts[i] = new Point(pts[i].X, pts[i].Y);
                AddBounds(pts[i].X, pts[i].Y);
            }
            cachedSections.Add(new CachedSection(sec.Name, worldPts));
        }

        _foundations = cachedFounds.ToArray();
        _sections = cachedSections.ToArray();
        if (minX <= maxX)
        {
            _worldMinX = minX;
            _worldMaxX = maxX;
            _worldMinY = minY;
            _worldMaxY = maxY;
            _hasWorldBounds = true;
        }
        else
        {
            _worldMinX = -10;
            _worldMaxX = 10;
            _worldMinY = -10;
            _worldMaxY = 10;
            _hasWorldBounds = false;
        }
    }

    public void SetMarker(double x, double y)
    {
        _marker = (x, y);
        InvalidatePlot();
    }

    public void FitToView()
    {
        double w = PlotHost.ActualWidth;
        double h = PlotHost.ActualHeight;
        if (SiteBundle is null || w < 20 || h < 20)
            return;

        double minX = _hasWorldBounds ? _worldMinX : -10;
        double maxX = _hasWorldBounds ? _worldMaxX : 10;
        double minY = _hasWorldBounds ? _worldMinY : -10;
        double maxY = _hasWorldBounds ? _worldMaxY : 10;

        double spanX = Math.Max(4.0, maxX - minX);
        double spanY = Math.Max(4.0, maxY - minY);
        double padL = 44;
        double padR = Math.Min(110, w * 0.22);
        double padT = 36;
        double padB = 38;
        double usableW = Math.Max(40, w - padL - padR);
        double usableH = Math.Max(40, h - padT - padB);
        _scale = Math.Min(usableW / spanX, usableH / spanY);
        if (_scale <= 0 || double.IsNaN(_scale)) _scale = 10.0;

        double cx = (minX + maxX) * 0.5;
        double cy = (minY + maxY) * 0.5;
        _offsetX = padL + usableW * 0.5 - cx * _scale;
        _offsetY = padT + usableH * 0.5 + cy * _scale;
        InvalidatePlot();
    }

    Point ToScreen(double x, double y) => new(x * _scale + _offsetX, -y * _scale + _offsetY);
    (double X, double Y) ToWorld(Point p) => ((p.X - _offsetX) / _scale, -(p.Y - _offsetY) / _scale);

    FormattedText MakeText(string text, Brush brush, double fontSize, bool bold, double dpi) =>
        new(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            bold ? new Typeface(UiTypeface.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : UiTypeface,
            fontSize,
            brush,
            dpi);

    void RenderPlot(DrawingContext dc, double w, double h)
    {
        if (w < 1 || h < 1) return;
        dc.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, w, h));

        var b = SiteBundle;
        if (b is null || w < 20 || h < 20)
            return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var (visMinX, visMaxY) = ToWorld(new Point(0, 0));
        var (visMaxX, visMinY) = ToWorld(new Point(w, h));

        DrawSurvey(dc);
        DrawGrid(dc, w, h, visMinX, visMaxX, visMinY, visMaxY, dpi);

        var boreLabelsHi = new List<PendingLabel>();
        var boreLabels = new List<PendingLabel>(b.Bores.Count);
        var sectionLabels = new List<PendingLabel>(_sections.Length);
        var foundationLabels = new List<PendingLabel>();

        // 1. Фундаменты (группировка в до 4 StreamGeometry + viewport culling)
        if (ShowFoundations && _foundations.Length > 0)
        {
            void DrawHoles(StreamGeometryContext ctx, int id)
            {
                if (!_meshes.TryGetValue(id, out var mesh)) return;
                foreach (var hole in mesh.Holes)
                {
                    ctx.BeginFigure(ToScreen(hole[0].X, hole[0].Y), true, true);
                    foreach (var p in hole.Skip(1)) ctx.LineTo(ToScreen(p.X, p.Y), true, false);
                }
            }

            var dense = _foundations.Length > DenseFoundationThreshold;
            var geoms = new Dictionary<GroundFoundationKind, (StreamGeometry Geom, StreamGeometryContext Ctx)>();
            var visibleCount = 0;
            var highlighted = new List<CachedFoundation>();
            var hiId = HighlightedFoundationId;

            foreach (var f in _foundations)
            {
                if (f.MaxX < visMinX || f.MinX > visMaxX || f.MaxY < visMinY || f.MinY > visMaxY)
                    continue;
                visibleCount++;

                if (hiId == f.Id || _selectedIds.Contains(f.Id))
                {
                    highlighted.Add(f);
                    continue;
                }

                if (!geoms.TryGetValue(f.Kind, out var entry))
                {
                    var g = new StreamGeometry();
                    entry = (g, g.Open());
                    geoms[f.Kind] = entry;
                }

                var ctx = entry.Ctx;
                var pts = f.WorldPts;
                ctx.BeginFigure(ToScreen(pts[0].X, pts[0].Y), isFilled: true, isClosed: true);
                for (var i = 1; i < pts.Length; i++)
                    ctx.LineTo(ToScreen(pts[i].X, pts[i].Y), isStroked: true, isSmoothJoin: false);
                DrawHoles(ctx, f.Id);
            }

            foreach (var (kind, (geom, ctx)) in geoms)
            {
                ctx.Close();
                geom.Freeze();
                var style = FoundationStyles[kind];
                dc.DrawGeometry(dense ? style.DenseFill : style.NormalFill, dense ? style.DensePen : style.NormalPen, geom);
            }

            foreach (var hiFound in highlighted)
            {
                var hiGeom = new StreamGeometry();
                using (var ctx = hiGeom.Open())
                {
                    var pts = hiFound.WorldPts;
                    ctx.BeginFigure(ToScreen(pts[0].X, pts[0].Y), isFilled: true, isClosed: true);
                    for (var i = 1; i < pts.Length; i++)
                        ctx.LineTo(ToScreen(pts[i].X, pts[i].Y), isStroked: true, isSmoothJoin: false);
                    DrawHoles(ctx, hiFound.Id);
                }
                hiGeom.Freeze();
                dc.DrawGeometry(HighlightFoundationFill, HighlightFoundationPen, hiGeom);

                var cs = ToScreen(hiFound.Cx, hiFound.Cy);
                foundationLabels.Add(new PendingLabel(hiFound.Name, cs, 2, -8, LabelBlackBrush, 10, true, true, false));
            }

            // Подписи фундаментов: в плотном режиме показываем только при хорошем масштабе и малом числе видимых
            if (!dense || visibleCount <= MaxDenseVisibleLabels)
            {
                foreach (var f in _foundations)
                {
                    if (f.MaxX < visMinX || f.MinX > visMaxX || f.MaxY < visMinY || f.MinY > visMaxY)
                        continue;
                    if (hiId == f.Id || _selectedIds.Contains(f.Id))
                        continue;
                    if (dense)
                    {
                        var sw = (f.MaxX - f.MinX) * _scale;
                        var sh = (f.MaxY - f.MinY) * _scale;
                        if (Math.Max(sw, sh) < 22)
                            continue;
                    }
                    var cs = ToScreen(f.Cx, f.Cy);
                    foundationLabels.Add(new PendingLabel(f.Name, cs, 2, -8, FoundationStyles[f.Kind].Stroke, 10, false, false, false));
                }
            }
        }

        if (ShowFoundations && ShowMesh && _meshes.Count > 0)
        {
            if (_meshDrawing == null)
            {
                _meshDrawing = new StreamGeometry();
                using (var ctx = _meshDrawing.Open())
                    foreach (var e in _meshes.Values.SelectMany(m => m.Elements))
                    {
                        ctx.BeginFigure(new Point(e.Nodes[0].X, e.Nodes[0].Y), false, true);
                        foreach (var p in e.Nodes.Skip(1)) ctx.LineTo(new Point(p.X, p.Y), true, false);
                    }
                _meshDrawing.Freeze();
            }
            dc.PushTransform(new MatrixTransform(_scale, 0, 0, -_scale, _offsetX, _offsetY));
            dc.DrawGeometry(null, new Pen(Brushes.SlateGray, 0.6 / _scale), _meshDrawing);
            dc.Pop();
        }

        foreach (var (boundary, name) in _boundaries)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                var anchor = ToScreen(boundary[0].X, boundary[0].Y);
                if (new Rect(0, 0, w, h).Contains(anchor))
                    sectionLabels.Add(new PendingLabel(name, anchor, 4, -14, Brushes.DarkSlateGray, 11, true, true, true));
            }
            var pen = new Pen(Brushes.DarkSlateGray, 1.8) { DashStyle = DashStyles.DashDot };
            var prev = boundary[^1];
            foreach (var p in boundary)
            {
                dc.DrawLine(pen, ToScreen(prev.X, prev.Y), ToScreen(p.X, p.Y));
                prev = p;
            }
        }

        // 2. Линии разрезов
        if (_view.Sections)
        foreach (var sec in _sections)
        {
            if (sec.WorldPts.Length < 2) continue;
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(ToScreen(sec.WorldPts[0].X, sec.WorldPts[0].Y), isFilled: false, isClosed: false);
                for (var i = 1; i < sec.WorldPts.Length; i++)
                    ctx.LineTo(ToScreen(sec.WorldPts[i].X, sec.WorldPts[i].Y), isStroked: true, isSmoothJoin: false);
            }
            sg.Freeze();
            dc.DrawGeometry(null, SectionPen, sg);

            var p0 = ToScreen(sec.WorldPts[0].X, sec.WorldPts[0].Y);
            sectionLabels.Add(new PendingLabel(sec.Name, p0, 4, -16, SectionBrush, 10, true, true, true));
        }

        // 3. Скважины (всегда поверх фундаментов и разрезов)
        if (_view.Bores)
        foreach (var bore in b.Bores)
        {
            var sp = ToScreen(bore.X, bore.Y);
            var isHi = HighlightedBoreId == bore.Id;
            double r = isHi ? 7 : 5;
            dc.DrawEllipse(isHi ? BoreHighlightBrush : BoreNormalBrush, BoreOutlinePen, sp, r, r);

            var label = new PendingLabel(
                $"{bore.Name} ({bore.ZTop:F2})",
                sp,
                r + 3,
                -7,
                isHi ? BoreHighlightBrush : LabelBlackBrush,
                10.5,
                isHi,
                WithBackdrop: true,
                AllowLeader: true);
            if (isHi) boreLabelsHi.Add(label);
            else boreLabels.Add(label);
        }

        // 4. Умное размещение подписей без перекрытий (приоритет: подсвеченная скважина > скважины > разрезы > фундаменты)
        var placedRects = new List<Rect>(b.Bores.Count + _sections.Length + foundationLabels.Count);
        DrawLabelsWithCollisionAvoidance(dc, boreLabelsHi, placedRects, w, h, dpi);
        DrawLabelsWithCollisionAvoidance(dc, boreLabels, placedRects, w, h, dpi);
        DrawLabelsWithCollisionAvoidance(dc, sectionLabels, placedRects, w, h, dpi);
        DrawLabelsWithCollisionAvoidance(dc, foundationLabels, placedRects, w, h, dpi);

        if (_view.Points || _view.Labels || _selectedSpot != null)
        {
            var labels = new List<PendingLabel>();
            var sourceLine = new Pen(Brushes.Crimson, 1.6);
            var highlight = new Pen(Brushes.DarkOrange, 3);
            foreach (var spot in _spots)
            {
                if (spot.Path is { } path && (_view.Points || ReferenceEquals(spot, _selectedSpot)))
                {
                    var pen = ReferenceEquals(spot, _selectedSpot) ? highlight : sourceLine;
                    for (int i = 1; i < path.Length; i++)
                        dc.DrawLine(pen, ToScreen(path[i - 1].X, path[i - 1].Y), ToScreen(path[i].X, path[i].Y));
                }
                var p = ToScreen(spot.X, spot.Y);
                if (p.X < 0 || p.Y < 0 || p.X > w || p.Y > h) continue;
                if (_view.Points && spot.Path == null) dc.DrawEllipse(Brushes.Teal, null, p, 2.5, 2.5);
                if (ReferenceEquals(spot, _selectedSpot))
                    dc.DrawEllipse(Brushes.White, new Pen(Brushes.OrangeRed, 2), p, 5, 5);
                if (_view.Labels)
                    labels.Add(new PendingLabel(spot.Z.ToString("F2"), p, 4, -12, Brushes.DarkBlue, 10, false, false, false));
            }
            DrawLabelsWithCollisionAvoidance(dc, labels, placedRects, w, h, dpi);
        }

        // 5. Маркер клик-интерполяции
        if (_marker is var (mx, my))
        {
            var mp = ToScreen(mx, my);
            dc.DrawLine(MarkerPen, new Point(mp.X - 8, mp.Y), new Point(mp.X + 8, mp.Y));
            dc.DrawLine(MarkerPen, new Point(mp.X, mp.Y - 8), new Point(mp.X, mp.Y + 8));
        }

        if (_isPanning && _selecting && _moved)
            dc.DrawRectangle(HighlightFoundationFill, HighlightFoundationPen, new Rect(_downMouse, _lastMouse));

        if (!_hasWorldBounds)
            dc.DrawText(MakeText(Loc.S("GroundLblNoDataToPlot"), AxisTextBrush, 12, false, dpi), new Point(18, 18));
    }

    void DrawLabelsWithCollisionAvoidance(
        DrawingContext dc,
        List<PendingLabel> labels,
        List<Rect> placedRects,
        double w,
        double h,
        double dpi)
    {
        if (labels.Count == 0) return;

        foreach (var item in labels)
        {
            if (string.IsNullOrEmpty(item.Text)) continue;
            var ft = MakeText(item.Text, item.Brush, item.FontSize, item.Bold, dpi);
            double tw = ft.Width;
            double th = ft.Height;
            double pad = item.WithBackdrop ? 2.0 : 0.0;
            double rw = tw + pad * 2;
            double rh = th + pad * 2;

            var ax = item.Anchor.X;
            var ay = item.Anchor.Y;
            var ox = Math.Abs(item.OffsetX);
            var oy = item.OffsetY;
            var stepY = rh + 2;

            (double Left, double Top)[] candidates =
            [
                (ax + ox, ay + oy),
                (ax - ox - rw, ay + oy),
                (ax + ox, ay - rh - 3),
                (ax + ox, ay + 6),
                (ax - ox - rw, ay - rh - 3),
                (ax - ox - rw, ay + 6),
                (ax - rw * 0.5, ay - rh - 6),
                (ax - rw * 0.5, ay + 8),
                (ax + ox, ay + oy - stepY),
                (ax + ox, ay + oy + stepY),
                (ax - ox - rw, ay + oy - stepY),
                (ax - ox - rw, ay + oy + stepY),
                (ax + ox, ay + oy - stepY * 2),
                (ax + ox, ay + oy + stepY * 2),
                (ax - ox - rw, ay + oy - stepY * 2),
                (ax - ox - rw, ay + oy + stepY * 2)
            ];

            Rect bestRect = Rect.Empty;
            double bestOverlap = double.MaxValue;

            foreach (var (rawLeft, rawTop) in candidates)
            {
                double left = Math.Clamp(rawLeft, 4, Math.Max(4, w - rw - 4));
                double top = Math.Clamp(rawTop, 2, Math.Max(2, h - rh - 2));
                var rect = new Rect(left, top, rw, rh);

                double overlap = 0;
                foreach (var p in placedRects)
                {
                    if (!rect.IntersectsWith(p)) continue;
                    var inter = Rect.Intersect(rect, p);
                    overlap += inter.Width * inter.Height;
                    if (overlap >= bestOverlap) break;
                }

                if (overlap < bestOverlap)
                {
                    bestOverlap = overlap;
                    bestRect = rect;
                    if (overlap == 0) break;
                }
            }

            // Если подпись без подложки (фон фундамента) всё равно перекрывает приоритетную — пропускаем.
            if (!item.WithBackdrop && bestOverlap > 0)
                continue;

            placedRects.Add(bestRect);

            if (item.AllowLeader)
            {
                var cx = Math.Clamp(ax, bestRect.Left, bestRect.Right);
                var cy = Math.Clamp(ay, bestRect.Top, bestRect.Bottom);
                var dx = cx - ax;
                var dy = cy - ay;
                if (dx * dx + dy * dy > 14 * 14)
                    dc.DrawLine(LeaderPen, item.Anchor, new Point(cx, cy));
            }

            if (item.WithBackdrop)
                dc.DrawRoundedRectangle(LabelBackdropBrush, null, bestRect, 2, 2);

            dc.DrawText(ft, new Point(bestRect.Left + pad, bestRect.Top + pad));
        }
    }

    void DrawGrid(DrawingContext dc, double w, double h, double x0, double xMax, double y0, double yMax, double dpi)
    {
        double rawStep = Math.Max(86, Math.Max(w, h) / 12) / _scale;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, rawStep))));
        double step = (rawStep / mag) switch { <= 1 => mag, <= 2 => 2 * mag, <= 5 => 5 * mag, _ => 10 * mag };

        for (double x = Math.Floor(x0 / step) * step; x <= xMax; x += step)
        {
            var sx = ToScreen(x, 0).X;
            dc.DrawLine(GridPen, new Point(sx, 0), new Point(sx, h));
            dc.DrawText(MakeText($"{x:0.#}", AxisTextBrush, 9, false, dpi), new Point(sx + 2, h - 16));
        }
        for (double y = Math.Floor(y0 / step) * step; y <= yMax; y += step)
        {
            var sy = ToScreen(0, y).Y;
            dc.DrawLine(GridPen, new Point(0, sy), new Point(w, sy));
            dc.DrawText(MakeText($"{y:0.#}", AxisTextBrush, 9, false, dpi), new Point(3, sy + 1));
        }
    }

    void PlotHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Width < 10 && SiteBundle != null) FitToView();
        else InvalidatePlot();
    }

    void PlotHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(PlotHost);
        var (wx, wy) = ToWorld(pos);
        var factor = e.Delta > 0 ? 1.18 : 1.0 / 1.18;
        _scale = Math.Clamp(_scale * factor, 0.2, 500.0);
        _offsetX = pos.X - wx * _scale;
        _offsetY = pos.Y + wy * _scale;
        InvalidatePlot();
    }

    void PlotHost_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _selecting = FoundationsPicked != null && e.ChangedButton == MouseButton.Left && ShowFoundations;
        _downMouse = _lastMouse = e.GetPosition(PlotHost);
        _moved = false;
        if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Left)
        {
            _isPanning = true;
            PlotHost.CaptureMouse();
        }
    }

    void PlotHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        var pos = e.GetPosition(PlotHost);
        if ((pos - _downMouse).Length > 4) _moved = true;
        if (!_selecting)
        {
            _offsetX += pos.X - _lastMouse.X;
            _offsetY += pos.Y - _lastMouse.Y;
        }
        _lastMouse = pos;
        InvalidatePlot();
    }

    void PlotHost_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        PlotHost.ReleaseMouseCapture();
        if (_selecting)
        {
            _selecting = false;
            var end = e.GetPosition(PlotHost);
            var (x,y) = ToWorld(end);
            var rect = new Rect(_downMouse, end);
            var ids = _foundations.Where(f => _moved ? rect.Contains(ToScreen(f.Cx,f.Cy)) : Hit(f, new Point(x,y)))
                .Select(f => f.Id).ToArray();
            FoundationsPicked?.Invoke(ids, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            InvalidatePlot();
            return;
        }

        if (!_moved && e.ChangedButton == MouseButton.Left && !IsClickInterpolateEnabled &&
            (_view.Points || _view.Labels) && _spots.Count > 0)
        {
            var mouse = e.GetPosition(PlotHost);
            double Distance(Spot spot)
            {
                double best = (ToScreen(spot.X, spot.Y) - mouse).LengthSquared;
                if (_view.Points && spot.Path is { } path)
                {
                    for (int i = 1; i < path.Length; i++)
                    {
                        var a = ToScreen(path[i - 1].X, path[i - 1].Y);
                        var d = ToScreen(path[i].X, path[i].Y) - a;
                        if (d.LengthSquared == 0) continue;
                        var t = Math.Clamp(Vector.Multiply(mouse - a, d) / d.LengthSquared, 0, 1);
                        best = Math.Min(best, (mouse - (a + t * d)).LengthSquared);
                    }
                }
                return best;
            }
            var hit = _spots.MinBy(Distance)!;
            if (Distance(hit) <= 64) SpotPicked?.Invoke(hit);
        }
        if (!_moved && e.ChangedButton == MouseButton.Left && IsClickInterpolateEnabled)
        {
            var (wx, wy) = ToWorld(e.GetPosition(PlotHost));
            _marker = (wx, wy);
            InvalidatePlot();
            PointClicked?.Invoke(Math.Round(wx, 3), Math.Round(wy, 3));
        }
    }
}
