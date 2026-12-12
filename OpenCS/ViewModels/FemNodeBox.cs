using System.Windows;
using System.Windows.Media.Media3D;

namespace OpenCS.ViewModels;

/// <summary>Выбор узлов КонЭ и импортной сетки по экранным координатам в редакторе схемы.</summary>
public static class FemNodeBox
{
    /// <summary>Рамка захватывает все глубины, щелчок — ближайшую проекцию, при совпадении передний узел.</summary>
    public static List<string> Hits(IEnumerable<(string Tag, Point3D Position)> nodes, Matrix3D transform,
        Rect rect, Point end, bool click)
    {
        var hits = new List<string>();
        double best = 36, depth = double.PositiveInfinity;
        foreach (var (tag, p) in nodes)
        {
            var q = transform.Transform(new Point4D(p.X, p.Y, p.Z, 1));
            if (q.W <= 1e-9) continue;
            var point = new Point(q.X / q.W, q.Y / q.W);
            if (click)
            {
                double d = (point - end).LengthSquared;
                if (d > best || (d == best && q.Z / q.W >= depth)) continue;
                best = d;
                depth = q.Z / q.W;
                hits.Clear();
            }
            else if (!rect.Contains(point)) continue;
            hits.Add(tag);
        }
        return hits;
    }
}
