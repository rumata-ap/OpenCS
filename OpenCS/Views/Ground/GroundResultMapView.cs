using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CScore.PlateRebar;
using CSground.Calculations.Sp22;
using CSground.Geometry;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views.Ground;

public class GroundResultMapView : FrameworkElement
{
    public GroundResultMap? Data { get; private set; }
    public GroundProbe? A { get; private set; }
    public GroundProbe? B { get; private set; }
    public Action? Selected;
    public Action<GroundProbe?, double, double>? Hovered;
    public Action<double>? Zoomed;
    public Func<bool>? IsPan, UseSnap, UseB;
    public Brush[] Colors { get; private set; } = [];
    public double[] Levels { get; private set; } = [];
    public static readonly Brush Hatch = MakeHatch();
    static Brush MakeHatch()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, 9, 9));
            dc.DrawLine(new Pen(Brushes.LightSteelBlue, 1), new(0, 9), new(9, 0));
        }
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new(0, 0, 9, 9) };
        brush.Freeze();
        return brush;
    }

    DrawingGroup? fill;
    Geometry? mesh, outer, border, lines;
    readonly List<(Point P, double Value)> captions = [];
    bool dots, labels;
    Point? drag, anchorA, anchorB;
    double zoom = 1, scale = 1;
    Point center;
    int extent = 1;
    Rect bounds;
    Point Mid => new((ActualWidth + 32) / 2, (ActualHeight - 24) / 2);
    Point Screen(Point p) => new(Mid.X + (p.X - center.X) * scale, Mid.Y - (p.Y - center.Y) * scale);
    Point World(Point p) => new(center.X + (p.X - Mid.X) / scale, center.Y - (p.Y - Mid.Y) / scale);
    static Point Pos(GroundProbe p) => new(p.X, p.Y);
    public void Reset()
    {
        Data = null;
        fill = null;
        ClearSelection();
        InvalidateVisual();
    }
    public void ClearSelection()
    {
        A = B = null;
        anchorA = anchorB = null;
        Selected?.Invoke();
        InvalidateVisual();
    }
    public void Set(GroundResultMap data)
    {
        bool fit = Data == null || (Data.Field >= GroundField.Q) != (data.Field >= GroundField.Q);
        Data = data;
        GroundProbe? At(Point? p) => p is { } q ? data.Probe(q.X, q.Y, 0) : null;
        A = At(anchorA);
        B = At(anchorB);
        if (fit) Fit(extent);
    }

    public void SetScale(double low, double high)
    {
        if (low == high)
        {
            Levels = [low];
            Colors = [low == 0 ? Brushes.WhiteSmoke : Brushes.SteelBlue];
            return;
        }
        bool signed = low < 0;
        var thresholds = Enumerable.Range(1, 8).Select(i => low + (high - low) * i / 9).ToList();
        if (signed && high > 0) thresholds.Add(0);
        var bands = PlateRebarMosaicScale.Manual(thresholds, signed);
        var colors = PlateRebarMosaicVM.BandColors(bands, PlateRebarMosaicVM.Palette.Forces);
        Colors = colors.Skip(signed ? 0 : 1).Select(c => (Brush)new SolidColorBrush(c)).ToArray();
        Levels = [low, .. bands.Thresholds, high];
    }
    int Band(double v)
    {
        int i = 0;
        while (i < Colors.Length - 1 && v >= Levels[i + 1]) i++;
        return i;
    }
    public void Fit(int mode)
    {
        extent = mode;
        if (Data == null) return;
        bounds = Rect.Empty;
        if (mode != 2)
            foreach (var e in Data.Edges.Where(e => e.Plate))
            {
                bounds.Union(Pos(Data.Vertices[e.A]));
                bounds.Union(Pos(Data.Vertices[e.B]));
            }
        if (bounds.IsEmpty || bounds.Height == 0 || bounds.Width == 0 || mode == 2)
            foreach (var p in Data.Vertices) bounds.Union(Pos(p));
        foreach (var cell in Data.Cells)
            foreach (var p in cell.Outer) bounds.Union(new Point(p.X, p.Y));
        if (Data.Footprint != null)
            foreach (var p in Data.Footprint.Outer) bounds.Union(new Point(p.X, p.Y));
        if (mode == 1 && Data.Edges.Count > 0) bounds.Inflate(bounds.Width * .16, bounds.Height * .22);
        center = new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        zoom = 1;
        Resize();
    }
    void Resize()
    {
        if (Data == null) return;
        scale = zoom * Math.Min(Math.Max(1, ActualWidth - 90) / Math.Max(.01, bounds.Width),
            Math.Max(1, ActualHeight - 80) / Math.Max(.01, bounds.Height));
        Zoomed?.Invoke(zoom);
        InvalidateVisual();
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Resize();
    }
    public void Zoom(double factor, Point? pivot = null)
    {
        if (Data == null) return;
        var pos = pivot ?? Mid;
        var before = World(pos);
        zoom = Math.Clamp(zoom * factor, .1, 150);
        Resize();
        center += before - World(pos);
    }
    public void Locate(GroundProbe? p)
    {
        if (p == null) return;
        anchorA = center = Pos(p);
        A = p;
        Selected?.Invoke();
        InvalidateVisual();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this));
        e.Handled = true;
    }
    GroundProbe? Pick(Point p)
    {
        if (Data == null) return null;
        bool snap = UseSnap?.Invoke() == true && !Data.Element;
        var hit = Data.Probe(p.X, p.Y, Data.Discrete || snap || dots ? 12 / scale : 0, dots || snap && Data.Smooth);
        return snap && hit?.Kind is ProbeKind.Interpolated or ProbeKind.Idw ? null : hit;
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (Data == null) return;
        var pos = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || IsPan?.Invoke() == true)
        {
            if (e.ClickCount == 2) { Fit(extent); return; }
            drag = pos; CaptureMouse(); return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        var p = Pick(World(pos));
        if (p == null) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || UseB?.Invoke() == true) { B = p; anchorB = Pos(p); }
        else { A = p; anchorA = Pos(p); }
        Selected?.Invoke();
        InvalidateVisual();
    }
    protected override void OnMouseUp(MouseButtonEventArgs e) { drag = null; ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) { drag = null; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (drag is { } old) { center += World(old) - World(pos); drag = pos; InvalidateVisual(); return; }
        var p = World(pos);
        Hovered?.Invoke(Pick(p), p.X, p.Y);
    }

    readonly record struct Vertex(Point P, double V);
    static int Cut(ReadOnlySpan<Vertex> input, Span<Vertex> output, double level, bool above)
    {
        int n = 0;
        var prev = input[^1];
        foreach (var next in input)
        {
            if ((prev.V < level) != (next.V < level))
                output[n++] = new(prev.P + (next.P - prev.P) * ((level - prev.V) / (next.V - prev.V)), level);
            if ((next.V >= level) == above) output[n++] = next;
            prev = next;
        }
        return n;
    }

    // Пересекаем треугольник с полосами шкалы в координатах модели.
    void PaintFace(GroundFace t, StreamGeometryContext[] groups)
    {
        int first = Band(Math.Min(t.A.Value, Math.Min(t.B.Value, t.C.Value)));
        int last = Band(Math.Max(t.A.Value, Math.Max(t.B.Value, t.C.Value)));
        Span<Vertex> a = stackalloc Vertex[6];
        Span<Vertex> b = stackalloc Vertex[6];
        for (int i = first; i <= last; i++)
        {
            a[0] = new(Pos(t.A), t.A.Value); a[1] = new(Pos(t.B), t.B.Value); a[2] = new(Pos(t.C), t.C.Value);
            int n = Cut(a[..3], b, i == first ? double.NegativeInfinity : Levels[i], true);
            if (n < 3) continue;
            n = Cut(b[..n], a, i == last ? double.PositiveInfinity : Levels[i + 1], false);
            if (n < 3) continue;
            groups[i].BeginFigure(a[0].P, true, true);
            for (int j = 1; j < n; j++) groups[i].LineTo(a[j].P, false, false);
        }
    }

    static StreamGeometry Polygon(FieldCell cell)
    {
        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var path = g.Open())
        {
            void Ring(Point2d[] ring)
            {
                if (ring.Length < 3) return;
                path.BeginFigure(new(ring[0].X, ring[0].Y), true, true);
                for (int j = 1; j < ring.Length; j++) path.LineTo(new(ring[j].X, ring[j].Y), true, false);
            }
            Ring(cell.Outer);
            foreach (var hole in cell.Holes) Ring(hole);
        }
        g.Freeze();
        return g;
    }

    public void Rebuild(bool grid, bool iso, bool text, bool outline, bool mute, bool points)
    {
        if (Data is not { } data) return;
        dots = points;
        labels = text;
        captions.Clear();
        var drawing = new DrawingGroup();
        RenderOptions.SetEdgeMode(drawing, EdgeMode.Aliased);
        if (data.Cells.Length > 0 && !data.Smooth)
        {
            var clip = data.Boundary == null ? null : Polygon(data.Boundary);
            var gridLines = new GeometryGroup();
            using (var dc = drawing.Open())
            {
                if (clip != null) dc.PushClip(clip);
                for (int i = 0; i < data.Cells.Length; i++)
                {
                    var polygon = Polygon(data.Cells[i]);
                    if (!dots) dc.DrawGeometry(Colors[Band(data.Samples[i].Value)], null, polygon);
                    if (grid) gridLines.Children.Add(polygon);
                }
                if (clip != null) dc.Pop();
            }
            drawing.Freeze();
            gridLines.Freeze();
            fill = drawing;
            border = outline ? data.Footprint == null ? clip : Polygon(data.Footprint) : null;
            mesh = grid ? gridLines : null;
            lines = null;
            outer = outline && data.SeparateBoundary ? clip : null;
            InvalidateVisual();
            return;
        }
        using (var dc = drawing.Open())
        {
            if (!dots)
                foreach (bool outside in new[] { false, true })
                {
                    var geos = Colors.Select(_ => new StreamGeometry { FillRule = FillRule.Nonzero }).ToArray();
                    var groups = geos.Select(g => g.Open()).ToArray();
                    foreach (var t in data.DisplayFaces) if (t.Plate != outside) PaintFace(t, groups);
                    if (outside && mute) dc.PushOpacity(.35);
                    for (int i = 0; i < groups.Length; i++) { groups[i].Close(); dc.DrawGeometry(Colors[i], null, geos[i]); }
                    if (outside && mute) dc.Pop();
                }
        }
        drawing.Freeze();
        fill = drawing;
        Geometry Edges(Func<GroundEdge, bool> test)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
                foreach (var edge in data.Edges.Where(test))
                {
                    ctx.BeginFigure(Pos(data.Vertices[edge.A]), false, false);
                    ctx.LineTo(Pos(data.Vertices[edge.B]), true, false);
                }
            g.Freeze(); return g;
        }
        mesh = grid ? Edges(_ => true) : null;
        outer = Edges(e => e.Outer);
        border = outline ? Edges(e => e.Plate) : null;
        if (data.Smooth)
        {
            border = outline && (data.Footprint ?? data.Boundary) is { } ring ? Polygon(ring) : null;
            outer = outline && data.SeparateBoundary ? Polygon(data.Boundary!) : null;
            if (grid)
            {
                var group = new GeometryGroup();
                foreach (var cell in data.Cells) group.Children.Add(Polygon(cell));
                group.Freeze();
                mesh = group;
            }
        }
        var contours = new StreamGeometry();
        using (var ctx = contours.Open())
            if (iso && !dots && !data.Element)
                foreach (var t in data.DisplayFaces)
                    for (int i = 1; i < Levels.Length - 1; i++)
                    {
                        if (GroundResultMap.Contour(t, Levels[i]) is not { } segment) continue;
                        var p = new Point(segment.A.X, segment.A.Y);
                        ctx.BeginFigure(p, false, false);
                        ctx.LineTo(new(segment.B.X, segment.B.Y), true, false);
                        if (text) captions.Add((p, Levels[i]));
                    }
        contours.Freeze();
        lines = contours;
        InvalidateVisual();
    }

    internal static void Text(Visual source, DrawingContext dc, string text, Point p, Brush? bg = null, Brush? ink = null)
    {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 13, ink ?? Brushes.MidnightBlue, VisualTreeHelper.GetDpi(source).PixelsPerDip);
        if (bg != null) dc.DrawRectangle(bg, null, new(p.X - 3, p.Y - 1, label.Width + 6, label.Height + 2));
        dc.DrawText(label, p);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Data == null || fill == null || ActualWidth < 90 || ActualHeight < 90) return;
        var area = new Rect(46, 8, ActualWidth - 60, ActualHeight - 44);
        dc.DrawRectangle(Hatch, null, area);
        dc.PushClip(new RectangleGeometry(area));
        var origin = Screen(new());
        dc.PushTransform(new MatrixTransform(scale, 0, 0, -scale, origin.X, origin.Y));
        if (Data.Boundary != null) dc.PushClip(Polygon(Data.Boundary));
        dc.DrawDrawing(fill);
        dc.DrawGeometry(null, new Pen(Brushes.DarkSlateGray, .75 / scale), lines);
        if (mesh != null) dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(110, 25, 48, 70)), .8 / scale), mesh);
        if (Data.Boundary != null) dc.Pop();
        dc.DrawGeometry(null, new Pen(Data.SeparateBoundary ? Brushes.Black : Brushes.SlateGray,
            (Data.SeparateBoundary ? 2 : 1.5) / scale) { DashStyle = DashStyles.Dash }, outer);
        if (border != null) dc.DrawGeometry(null, new Pen(Brushes.Black, 2.4 / scale), border);
        dc.Pop();
        var taken = new List<Point>();
        bool Free(Point p)
        {
            if (!area.Contains(p) || taken.Any(q => Math.Abs(q.X - p.X) < 76 && Math.Abs(q.Y - p.Y) < 32)) return false;
            taken.Add(p); return true;
        }
        foreach (var p in new[] { A, B }) if (p != null) taken.Add(Screen(Pos(p)) + new Vector(32, -24));
        if (dots || (Data.Element || Data.Cells.Length > 0 && !Data.Smooth) && labels)
            foreach (var p in Data.Samples)
            {
                var q = Screen(Pos(p));
                if (!area.Contains(q)) continue;
                if (dots) dc.DrawEllipse(Colors[Band(p.Value)], new Pen(Brushes.White, 1), q, 5, 5);
                if (labels && Free(q)) Text(this, dc, p.Value.ToString("G4"), q + new Vector(5, -16), Brushes.White);
            }
        var annotated = new HashSet<double>();
        foreach (var item in captions)
        {
            var q = Screen(item.P);
            if (annotated.Contains(item.Value) || q.X < area.Left + 12 || q.X > area.Right - 52 || q.Y < area.Top + 10 || q.Y > area.Bottom - 40 || !Free(q)) continue;
            annotated.Add(item.Value);
            Text(this, dc, item.Value.ToString("G3"), q, Brushes.White);
        }
        void Marker(GroundProbe? p, bool second)
        {
            if (p == null) return;
            var q = Screen(Pos(p));
            var color = second ? Brushes.Chocolate : Brushes.RoyalBlue;
            if (second) { dc.PushTransform(new RotateTransform(45, q.X, q.Y)); dc.DrawRectangle(color, new Pen(Brushes.White, 2), new(q.X - 7, q.Y - 7, 14, 14)); dc.Pop(); }
            else dc.DrawEllipse(color, new Pen(Brushes.White, 2), q, 8, 8);
            var offset = new Vector(q.X > area.Right - 106 ? -95 : 12, q.Y < area.Top + 35 ? 12 : -29);
            Text(this, dc, $"{(second ? "B" : "A")}  {p.Value:G5}", q + offset, color, Brushes.White);
        }
        if (A != null && B != null)
        {
            var a = Screen(Pos(A)); var b = Screen(Pos(B));
            dc.DrawLine(new Pen(Brushes.Black, 2), a, b);
            dc.DrawLine(new Pen(Brushes.White, 2) { DashStyle = DashStyles.Dash }, a, b);
            Text(this, dc, string.Format(Loc.S("GrLength"), (Pos(A) - Pos(B)).Length), a + (b - a) * .5, Brushes.White);
        }
        Marker(A, false); Marker(B, true);
        double length = PlateRebarMosaicScale.NiceStep(65 / scale);
        double bottom = area.Bottom;
        var pen = new Pen(Brushes.MidnightBlue, 2);
        dc.DrawRectangle(Brushes.White, null, new(55, bottom - 32, length * scale + 84, 26));
        dc.DrawLine(pen, new(62, bottom - 18), new(62 + length * scale, bottom - 18));
        Text(this, dc, string.Format(Loc.S("GrLength"), length), new(70 + length * scale, bottom - 28));
        dc.Pop();
        double step = PlateRebarMosaicScale.NiceStep(76 / scale);
        var min = World(area.BottomLeft);
        var max = World(area.TopRight);
        for (double x = Math.Ceiling(min.X / step) * step; x < max.X && x + step > x; x += step)
            Text(this, dc, x.ToString("G5"), new(Screen(new(x, 0)).X - 6, bottom + 1));
        for (double y = Math.Ceiling(min.Y / step) * step; y < max.Y - 22 / scale && y + step > y; y += step)
            Text(this, dc, y.ToString("G5"), new(1, Screen(new(0, y)).Y - 8));
        Text(this, dc, Loc.S("GrX"), new(area.Right - 34, bottom + 16));
        Text(this, dc, Loc.S("GrY"), new(1, 0), Brushes.WhiteSmoke);
    }
}
