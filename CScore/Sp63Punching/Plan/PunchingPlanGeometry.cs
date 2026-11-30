namespace CScore.Sp63Punching.Plan;

/// <summary>Геометрические помощники разбора плана: многоугольники произвольной формы, повороты, прямоугольники.</summary>
public static class PunchingPlanGeometry
{
    /// <summary>Поворот точки вокруг начала на угол в градусах против часовой стрелки.</summary>
    public static PlanPoint Rotate(PlanPoint p, double deg)
    {
        double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return new PlanPoint(p.X * c - p.Y * s, p.X * s + p.Y * c);
    }

    /// <summary>Угол, приведённый к (−45°; 45°] по модулю 90°.</summary>
    public static double NormalizeQuarter(double deg)
    {
        double r = deg % 90;
        if (r > 45) r -= 90;
        if (r <= -45) r += 90;
        return Math.Abs(r) < 1e-9 ? 0 : r;
    }

    /// <summary>Угол, приведённый к (−180°; 180°].</summary>
    public static double NormalizeHalf(double deg)
    {
        double r = deg % 360;
        if (r > 180) r -= 360;
        if (r <= -180) r += 360;
        return Math.Abs(r) < 1e-9 ? 0 : r;
    }

    /// <summary>Точка внутри многоугольника произвольной формы (луч; граница — неопределённо).</summary>
    public static bool Inside(IReadOnlyList<PlanPoint> poly, PlanPoint q)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i]; var b = poly[j];
            if ((a.Y > q.Y) != (b.Y > q.Y) && q.X < (b.X - a.X) * (q.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Расстояние от точки до границы многоугольника; 0 — внутри.</summary>
    public static double DistanceToPolygon(IReadOnlyList<PlanPoint> poly, PlanPoint p)
    {
        if (poly.Count >= 3 && Inside(poly, p)) return 0;
        return DistanceToBoundary(poly, p);
    }

    /// <summary>Расстояние от точки до границы многоугольника (без учёта «внутри»).</summary>
    public static double DistanceToBoundary(IReadOnlyList<PlanPoint> poly, PlanPoint p)
    {
        double d = double.MaxValue;
        for (int i = 0; i < poly.Count; i++)
            d = Math.Min(d, PunchingPlanEdges.PointSegment(p, poly[i], poly[(i + 1) % poly.Count]));
        return d;
    }

    /// <summary>Многоугольник, обращённый против часовой стрелки.</summary>
    public static List<PlanPoint> Ccw(IReadOnlyList<PlanPoint> p)
    {
        var l = p.ToList();
        if (PunchingPlanEdges.SignedArea(l) < 0) l.Reverse();
        return l;
    }

    /// <summary>Центр тяжести многоугольника.</summary>
    public static PlanPoint Centroid(IReadOnlyList<PlanPoint> p)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var q = p[(i + 1) % p.Count];
            double cr = p[i].Cross(q);
            a += cr; cx += (p[i].X + q.X) * cr; cy += (p[i].Y + q.Y) * cr;
        }
        return Math.Abs(a) > 1e-18 ? new PlanPoint(cx / (3 * a), cy / (3 * a)) : p[0];
    }

    /// <summary>Вершины без коллинеарных (излом меньше 0,5°) и совпадающих (ближе <paramref name="tol"/>).</summary>
    public static List<PlanPoint> Simplify(IReadOnlyList<PlanPoint> poly, double tol = 1e-6)
    {
        var p = new List<PlanPoint>();
        foreach (var q in poly)
            if (p.Count == 0 || (q - p[^1]).Length > tol) p.Add(q);
        if (p.Count > 1 && (p[0] - p[^1]).Length <= tol) p.RemoveAt(p.Count - 1);
        double sinTol = Math.Sin(0.5 * Math.PI / 180);
        bool changed = true;
        while (changed && p.Count > 3)
        {
            changed = false;
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[(i - 1 + p.Count) % p.Count]; var b = p[i]; var c = p[(i + 1) % p.Count];
                var u = (b - a).Normalized(); var v = (c - b).Normalized();
                if (Math.Abs(u.Cross(v)) < sinTol && u.Dot(v) > 0)
                {
                    p.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        return p;
    }

    /// <summary>
    /// Прямоугольник: 4 вершины (после упрощения) с прямыми углами ±0,5°. <paramref name="angleDeg"/> — угол стороны 0→1
    /// к оси X, <paramref name="a"/> — её длина, <paramref name="b"/> — длина стороны 1→2.
    /// </summary>
    public static bool TryRectangle(IReadOnlyList<PlanPoint> poly, out PlanPoint center, out double angleDeg, out double a, out double b)
    {
        center = default; angleDeg = 0; a = 0; b = 0;
        var p = Simplify(poly);
        if (p.Count != 4) return false;
        p = Ccw(p);
        double sinTol = Math.Sin(0.5 * Math.PI / 180);
        for (int i = 0; i < 4; i++)
        {
            var u = (p[(i + 1) % 4] - p[i]).Normalized();
            var v = (p[(i + 2) % 4] - p[(i + 1) % 4]).Normalized();
            if (Math.Abs(u.Dot(v)) > sinTol) return false;
        }
        var e0 = p[1] - p[0];
        a = e0.Length;
        b = (p[2] - p[1]).Length;
        angleDeg = Math.Atan2(e0.Y, e0.X) * 180 / Math.PI;
        center = new PlanPoint((p[0].X + p[2].X) / 2, (p[0].Y + p[2].Y) / 2);
        return a > 0 && b > 0;
    }

    /// <summary>Окружность ломаной из <paramref name="n"/> вершин против часовой стрелки.</summary>
    public static List<PlanPoint> CirclePolygon(PlanPoint c, double r, int n = 32) =>
        [.. Enumerable.Range(0, n).Select(i => c + r * new PlanPoint(Math.Cos(2 * Math.PI * i / n), Math.Sin(2 * Math.PI * i / n)))];

    /// <summary>Выпуклая оболочка против часовой стрелки.</summary>
    public static List<PlanPoint> ConvexHull(IReadOnlyList<PlanPoint> points)
    {
        var p = points.Select(q => new PlanPoint(Math.Round(q.X, 9), Math.Round(q.Y, 9))).Distinct()
            .OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        if (p.Count < 3) return p;
        var h = new List<PlanPoint>();
        foreach (var pass in new[] { p, Enumerable.Reverse(p).ToList() })
        {
            int start = h.Count;
            foreach (var q in pass)
            {
                while (h.Count >= start + 2 && (h[^1] - h[^2]).Cross(q - h[^2]) <= 1e-12) h.RemoveAt(h.Count - 1);
                h.Add(q);
            }
            h.RemoveAt(h.Count - 1);
        }
        return h;
    }

    /// <summary>Расстояние между границами двух многоугольников (0 — пересекаются или один внутри другого).</summary>
    public static double PolygonsDistance(IReadOnlyList<PlanPoint> a, IReadOnlyList<PlanPoint> b)
    {
        if (a.Count >= 3 && b.Count > 0 && Inside(a, b[0])) return 0;
        if (b.Count >= 3 && a.Count > 0 && Inside(b, a[0])) return 0;
        double d = double.MaxValue;
        for (int i = 0; i < a.Count; i++)
        for (int j = 0; j < b.Count; j++)
        {
            var p = a[i]; var q = a[(i + 1) % a.Count];
            var r = b[j]; var s = b[(j + 1) % b.Count];
            if (SegmentsIntersect(p, q, r, s)) return 0;
            d = Math.Min(d, Math.Min(Math.Min(PunchingPlanEdges.PointSegment(p, r, s), PunchingPlanEdges.PointSegment(q, r, s)),
                Math.Min(PunchingPlanEdges.PointSegment(r, p, q), PunchingPlanEdges.PointSegment(s, p, q))));
        }
        return d;
    }

    static bool SegmentsIntersect(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint d)
    {
        double d1 = (b - a).Cross(c - a), d2 = (b - a).Cross(d - a), d3 = (d - c).Cross(a - c), d4 = (d - c).Cross(b - c);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }
}
