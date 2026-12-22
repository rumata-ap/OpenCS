using System.Windows;
using System.Windows.Media;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;

namespace OpenCS.Views.Ground;

public partial class SurveyWindow
{
    public IReadOnlyList<GroundBore> Bores { get; init; } = [];
    public IReadOnlyList<GroundFoundation> Foundations { get; init; } = [];

    bool ShowTerrain => Mesh.IsChecked == true || Shading.IsChecked == true || Contours.IsChecked == true;

    static double Interval(double span) => span <= 0 ? 1 : Math.Pow(10, Math.Floor(Math.Log10(span))) / 2;

    Point Vertex(Point2d site)
    {
        var v = _registration!.ToCad(site.X, site.Y);
        return At(v.X, v.Y);
    }

    void DrawOverlays(DrawingContext dc)
    {
        if (_registration == null) return;
        if (ShowTerrain && _terrain?.Mesh is SurfaceMesh mesh && mesh.MinElevation is double min &&
            mesh.MaxElevation is double max)
        {
            double span = max - min;
            var edge = Mesh.IsChecked == true ? new Pen(Brushes.SteelBlue, 0.8) : null;
            var contour = new Pen(Brushes.SaddleBrown, 1.4);
            foreach (var t in mesh.Triangles)
            {
                var a = Vertex(t.A);
                var b = Vertex(t.B);
                var c = Vertex(t.C);
                if (Shading.IsChecked == true || edge != null)
                {
                    Brush? fill = null;
                    if (Shading.IsChecked == true)
                    {
                        double u = span > 0 ? ((t.Za + t.Zb + t.Zc) / 3 - min) / span : 0.5;
                        fill = new SolidColorBrush(Color.FromArgb(140, (byte)(245 * u), 155, (byte)(230 * (1 - u))));
                    }
                    var polygon = new StreamGeometry();
                    using (var ctx = polygon.Open())
                    {
                        ctx.BeginFigure(a, true, true);
                        ctx.LineTo(b, true, false);
                        ctx.LineTo(c, true, false);
                    }
                    dc.DrawGeometry(fill, edge, polygon);
                }
                if (Contours.IsChecked != true || span <= 0) continue;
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
        }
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
