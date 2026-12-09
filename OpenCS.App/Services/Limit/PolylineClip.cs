using CSlimit.Geometry;

namespace OpenCS.Services.Limit;

/// <summary>Обрезка ломаной по полигону: звенья режутся в точках пересечения с рёбрами, остаются куски, середина
/// которых внутри полигона (или на границе); соседние куски склеиваются.</summary>
public static class PolylineClip
{
    /// <summary>Куски ломаной внутри полигона (включая границу), каждый ≥ 2 точек.</summary>
    public static List<List<Pt>> Inside(IReadOnlyList<Pt> line, IReadOnlyList<Pt> polygon, double tol)
    {
        var result = new List<List<Pt>>();
        List<Pt>? cur = null;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            Pt a = line[i], b = line[i + 1];
            var ts = new List<double> { 0, 1 };
            for (int j = 0, k = polygon.Count - 1; j < polygon.Count; k = j++)
                if (Geom2D.LineIntersection(a, b, polygon[k], polygon[j], out double t, out double u)
                    && t > 0 && t < 1 && u >= -1e-12 && u <= 1 + 1e-12)
                    ts.Add(t);
            ts.Sort();
            for (int s = 0; s + 1 < ts.Count; s++)
            {
                if (ts[s + 1] - ts[s] < 1e-12) continue;
                Pt p = a + ts[s] * (b - a), q = a + ts[s + 1] * (b - a);
                if (!Geom2D.InsideOrOn(p + 0.5 * (q - p), polygon, tol)) { Flush(); continue; }
                if (cur == null) cur = [p];
                else if ((cur[^1] - p).Length > tol) { Flush(); cur = [p]; }
                cur.Add(q);
            }
        }
        Flush();
        return result;

        void Flush()
        {
            if (cur is { Count: >= 2 }) result.Add(cur);
            cur = null;
        }
    }
}
