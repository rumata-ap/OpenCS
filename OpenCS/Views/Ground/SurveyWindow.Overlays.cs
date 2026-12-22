using System.Windows;
using System.Globalization;
using System.Windows.Media;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;

namespace OpenCS.Views.Ground;

public partial class SurveyWindow
{
    readonly Dictionary<string, StreamGeometry> _paths = [];
    bool VectorMode => _page != null && Underlay.IsChecked == true &&
        (VectorView.IsChecked == true || Isolate.IsChecked == true);

    void DrawVectors(DrawingContext dc, Rect bounds)
    {
        // Геометрия листа не зависит от масштаба окна. Перестраиваем только при смене источника.
        if (_paths.Count == 0)
        {
            foreach (var layer in _page!.Lines.GroupBy(l => l.Layer))
            {
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    foreach (var line in layer)
                    {
                        ctx.BeginFigure(new(line.X1, line.Y1), false, false);
                        ctx.LineTo(new(line.X2, line.Y2), true, false);
                    }
                }
                path.Freeze();
                _paths.Add(layer.Key, path);
            }
        }
        var origin = At(0, 0);
        dc.PushTransform(new MatrixTransform(Factor, 0, 0, -Factor, origin.X, origin.Y));
        var pen = new Pen(Brushes.DimGray, 0.85 / Factor);
        foreach (var (layer, path) in _paths)
            if (VisibleLayer(layer)) dc.DrawGeometry(null, pen, path);
        dc.Pop();

        var face = new Typeface("Segoe UI");
        double dpi = VisualTreeHelper.GetDpi(Plot).PixelsPerDip;
        foreach (var run in _page!.Texts)
        {
            if (!VisibleLayer(run.Layer)) continue;
            var start = At(run.X, run.Y);
            var end = At(run.EndX, run.EndY);
            var axis = end - start;
            double size = axis.Length / run.Text.Length;
            if (size < 1) continue;
            var box = new Rect(start, end);
            box.Inflate(2 * size, 2 * size);
            if (!bounds.IntersectsWith(box)) continue;
            var text = new FormattedText(run.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, 24, Brushes.Black, dpi);
            if (text.WidthIncludingTrailingWhitespace <= 0) continue;
            double scale = axis.Length / text.WidthIncludingTrailingWhitespace;
            dc.PushTransform(new TranslateTransform(start.X, start.Y));
            dc.PushTransform(new RotateTransform(Math.Atan2(axis.Y, axis.X) * 180 / Math.PI));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawText(text, new Point(0, -text.Baseline));
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    public IReadOnlyList<GroundBore> Bores { get; init; } = [];
    public IReadOnlyList<GroundFoundation> Foundations { get; init; } = [];

    bool ShowTerrain => Mesh.IsChecked == true || Shading.IsChecked == true || Contours.IsChecked == true;

    Point Vertex(Point2d site)
    {
        var v = _registration!.ToCad(site.X, site.Y);
        return At(v.X, v.Y);
    }

    void DrawOverlays(DrawingContext dc)
    {
        if (_registration == null) return;
        if (Mesh.IsChecked == true && _terrain != null)
        {
            var pending = new Pen(Brushes.DarkOrange, 1) { DashStyle = DashStyles.Dash };
            foreach (var t in _terrain.Candidates)
                if (!_coverage.Contains(Services.Ground.SurveyFace.From(t)))
                    dc.DrawGeometry(null, pending, TerrainRenderer.Polygon(Vertex(t.A), Vertex(t.B), Vertex(t.C)));
        }
        TerrainRenderer.Draw(dc, _terrain?.Mesh, Vertex, Shading.IsChecked == true,
            Mesh.IsChecked == true, Contours.IsChecked == true);
        if (ShowFoundations.IsChecked == true)
        {
            var outline = new Pen(Brushes.DarkMagenta, 2);
            foreach (var f in Foundations)
            {
                var points = FoundationCentroid.ParseContour(f.ContourJson);
                if (points.Count < 3 && f.X.HasValue && f.Y.HasValue && f.B.HasValue && f.L.HasValue)
                    points = SldSiteMapper.BuildRectangleContour(f.X.Value, f.Y.Value, f.B.Value, f.L.Value,
                        f.AlfaDeg ?? 0).Select(p => new Point2d(p.X, p.Y)).ToList();
                if (points.Count < 3) continue;
                for (int i = 0; i < points.Count; i++)
                    dc.DrawLine(outline, Vertex(points[i]), Vertex(points[(i + 1) % points.Count]));
            }
        }
        if (ShowBores.IsChecked == true)
        {
            var ring = new Pen(Brushes.DarkRed, 2);
            foreach (var bore in Bores)
                dc.DrawEllipse(Brushes.Gold, ring, Vertex(new(bore.X, bore.Y)), 5, 5);
        }
    }
}

/// <summary>Единая отрисовка сетки в координатах редактора и плана площадки.</summary>
internal static class TerrainRenderer
{
    public static StreamGeometry Polygon(Point a, Point b, Point c)
    {
        var polygon = new StreamGeometry();
        using var ctx = polygon.Open();
        ctx.BeginFigure(a, true, true);
        ctx.LineTo(b, true, false);
        ctx.LineTo(c, true, false);
        return polygon;
    }

    public static double Interval(double span) => span <= 0 ? 1 : Math.Pow(10, Math.Floor(Math.Log10(span))) / 2;

    public static void Draw(DrawingContext dc, SurfaceMesh? mesh, Func<Point2d, Point> vertex,
        bool fillFaces, bool edges, bool contours)
    {
        if ((fillFaces || edges || contours) && mesh != null && mesh.MinElevation is double min &&
            mesh.MaxElevation is double max)
        {
            double span = max - min;
            var edge = edges ? new Pen(Brushes.SteelBlue, 0.8) : null;
            var contour = new Pen(Brushes.SaddleBrown, 1.4);
            var boundary = new HashSet<(Point2d, Point2d)>();
            void Toggle(Point2d p, Point2d q)
            {
                if (!boundary.Remove((q, p)) && !boundary.Remove((p, q))) boundary.Add((p, q));
            }
            foreach (var t in mesh.Triangles)
            {
                Toggle(t.A, t.B);
                Toggle(t.B, t.C);
                Toggle(t.C, t.A);
                var a = vertex(t.A);
                var b = vertex(t.B);
                var c = vertex(t.C);
                if (fillFaces || edge != null)
                {
                    Brush? fill = null;
                    if (fillFaces)
                    {
                        double u = span > 0 ? ((t.Za + t.Zb + t.Zc) / 3 - min) / span : 0.5;
                        fill = new SolidColorBrush(Color.FromArgb(140, (byte)(245 * u), 155, (byte)(230 * (1 - u))));
                    }
                    dc.DrawGeometry(fill, edge, Polygon(a, b, c));
                }
                if (!contours || span <= 0) continue;
                double step = Interval(span);
                // Ограничиваем число итераций и для отметок с большим абсолютным смещением.
                for (int i = 0; i <= 21; i++)
                {
                    double level = (Math.Ceiling(min / step) + i) * step;
                    if (level > max) break;
                    Point? first = null;
                    void Cross(Point p, Point q, double z1, double z2)
                    {
                        if ((z1 < level) == (z2 < level)) return;
                        var point = p + (q - p) * ((level - z1) / (z2 - z1));
                        if (first.HasValue) dc.DrawLine(contour, first.Value, point);
                        else first = point;
                    }
                    Cross(a, b, t.Za, t.Zb);
                    Cross(b, c, t.Zb, t.Zc);
                    Cross(c, a, t.Zc, t.Za);
                }
            }
            var outline = new Pen(Brushes.DarkCyan, 2.2);
            foreach (var (a, b) in boundary) dc.DrawLine(outline, vertex(a), vertex(b));
        }
    }
}
