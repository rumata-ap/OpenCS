namespace CSlimit.Geometry;

/// <summary>Плоская геометрия многоугольников (открытый контур, без повтора первой вершины).</summary>
public static class Geom2D
{
    public static double Cross(Pt a, Pt b) => a.X * b.Y - a.Y * b.X;
    public static double Dot(Pt a, Pt b) => a.X * b.X + a.Y * b.Y;

    /// <summary>Ориентированная площадь: больше нуля — обход против часовой стрелки.</summary>
    public static double SignedArea(IReadOnlyList<Pt> p)
    {
        double s = 0;
        for (int i = 0; i < p.Count; i++) s += Cross(p[i], p[(i + 1) % p.Count]);
        return s / 2;
    }

    /// <summary>Расстояние от p до прямой ab (a ≠ b).</summary>
    public static double DistanceToLine(Pt p, Pt a, Pt b) => Math.Abs(Cross(b - a, p - a)) / (b - a).Length;

    public static double DistanceToSegment(Pt p, Pt a, Pt b)
    {
        var ab = b - a;
        double l2 = Dot(ab, ab);
        double t = l2 == 0 ? 0 : Math.Clamp(Dot(p - a, ab) / l2, 0, 1);
        return (p - (a + t * ab)).Length;
    }

    /// <summary>Строго внутри (луч вправо, чётность). На границе ответ не определён — проверять расстоянием.</summary>
    public static bool InsidePolygon(Pt p, IReadOnlyList<Pt> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            Pt a = poly[i], b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    public static double DistanceToBoundary(Pt p, IReadOnlyList<Pt> poly)
    {
        double d = double.PositiveInfinity;
        for (int i = 0; i < poly.Count; i++)
            d = Math.Min(d, DistanceToSegment(p, poly[i], poly[(i + 1) % poly.Count]));
        return d;
    }

    public static bool InsideOrOn(Pt p, IReadOnlyList<Pt> poly, double tol) =>
        DistanceToBoundary(p, poly) <= tol || InsidePolygon(p, poly);

    /// <summary>Пересечение прямых ab и cd: t — параметр на ab, u — на cd; false — параллельны.</summary>
    public static bool LineIntersection(Pt a, Pt b, Pt c, Pt d, out double t, out double u)
    {
        var r = b - a; var s = d - c;
        double den = Cross(r, s);
        if (Math.Abs(den) <= 1e-15 * r.Length * s.Length) { t = u = double.NaN; return false; }
        t = Cross(c - a, s) / den;
        u = Cross(c - a, r) / den;
        return true;
    }

    /// <summary>Внутренности отрезков пересекаются в одной точке; касание концом (в пределах tol) не считается.</summary>
    public static bool ProperlyCross(Pt a, Pt b, Pt c, Pt d, double tol)
    {
        double lab = (b - a).Length, lcd = (d - c).Length;
        if (lab == 0 || lcd == 0) return false;
        double d1 = Cross(b - a, c - a) / lab, d2 = Cross(b - a, d - a) / lab;
        double d3 = Cross(d - c, a - c) / lcd, d4 = Cross(d - c, b - c) / lcd;
        return ((d1 > tol && d2 < -tol) || (d1 < -tol && d2 > tol))
            && ((d3 > tol && d4 < -tol) || (d3 < -tol && d4 > tol));
    }

    /// <summary>Несмежные стороны пересекаются или вершина касается несмежной стороны.</summary>
    public static bool SelfIntersects(IReadOnlyList<Pt> poly, double tol)
    {
        int n = poly.Count;
        for (int i = 0; i < n; i++)
        {
            Pt a = poly[i], b = poly[(i + 1) % n];
            for (int j = 0; j < n; j++)
            {
                if (j == i || j == (i + 1) % n || (j + 1) % n == i) continue; // смежные
                Pt c = poly[j], d = poly[(j + 1) % n];
                if (ProperlyCross(a, b, c, d, tol)) return true;
            }
            for (int k = 0; k < n; k++)
            {
                if (k == i || k == (i + 1) % n) continue;
                if (DistanceToSegment(poly[k], a, b) <= tol) return true;
            }
        }
        return false;
    }

    /// <summary>Стороны двух многоугольников пересекаются, или вершина одного лежит на стороне другого.</summary>
    public static bool EdgesTouchOrCross(IReadOnlyList<Pt> p, IReadOnlyList<Pt> q, double tol)
    {
        for (int i = 0; i < p.Count; i++)
        {
            Pt a = p[i], b = p[(i + 1) % p.Count];
            for (int j = 0; j < q.Count; j++)
                if (ProperlyCross(a, b, q[j], q[(j + 1) % q.Count], tol)) return true;
        }
        return p.Any(v => DistanceToBoundary(v, q) <= tol) || q.Any(v => DistanceToBoundary(v, p) <= tol);
    }
}
