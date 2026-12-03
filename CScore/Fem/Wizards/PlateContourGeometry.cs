namespace CScore.Fem.Wizards;

/// <summary>
/// Геометрия контура плиты в плане: точка в многоугольнике с отверстиями, площадь, габарит, опорные узлы A/B (статически
/// определимое закрепление плиты в её плоскости).
/// </summary>
public static class PlateContourGeometry
{
    /// <summary>Точка внутри плиты или на границе (внешнего контура или отверстия) с допуском <paramref name="tol"/>, м.</summary>
    public static bool Inside(PlateContourParams c, double x, double y, double tol = 1e-9)
    {
        if (OnBoundary(c.Hull, x, y, tol)) return true;
        foreach (var h in c.Holes)
            if (OnBoundary(h, x, y, tol)) return true;
        if (!InLoop(c.Hull, x, y)) return false;
        return !c.Holes.Any(h => InLoop(h, x, y));
    }

    /// <summary>Точка внутри петли или на её границе.</summary>
    public static bool InsideLoop(IReadOnlyList<double[]> loop, double x, double y, double tol = 1e-9) =>
        OnBoundary(loop, x, y, tol) || InLoop(loop, x, y);

    /// <summary>Площадь плиты: |площадь внешнего контура| − Σ|площадей отверстий|, м².</summary>
    public static double Area(PlateContourParams c) =>
        Math.Abs(SignedArea(c.Hull)) - c.Holes.Sum(h => Math.Abs(SignedArea(h)));

    /// <summary>Площадь Гаусса петли (плюс — против часовой).</summary>
    public static double SignedArea(IReadOnlyList<double[]> loop)
    {
        double s = 0;
        for (int i = 0, n = loop.Count; i < n; i++)
        {
            var p = loop[i]; var q = loop[(i + 1) % n];
            s += p[0] * q[1] - q[0] * p[1];
        }
        return s / 2;
    }

    /// <summary>Габарит внешнего контура.</summary>
    public static (double MinX, double MinY, double MaxX, double MaxY) Bounds(PlateContourParams c) =>
        c.Hull.Count == 0
            ? (0, 0, 0, 0)
            : (c.Hull.Min(v => v[0]), c.Hull.Min(v => v[1]), c.Hull.Max(v => v[0]), c.Hull.Max(v => v[1]));

    /// <summary>
    /// Опорные узлы в плоскости плиты: A — вершина с наименьшим x (при равенстве — с наименьшим y), закреплена по X и Y;
    /// B — самая дальняя от A вершина, закреплена по той общей оси, что ближе к перпендикуляру AB (Y, если |ΔX| ≥ |ΔY|,
    /// иначе X). Маски — биты UX = 1, UY = 2.
    /// </summary>
    public static (int A, int B, int MaskA, int MaskB) Anchors(IReadOnlyList<double[]> hull)
    {
        int a = 0;
        for (int i = 1; i < hull.Count; i++)
        {
            double dx = hull[i][0] - hull[a][0];
            if (dx < -1e-9 || Math.Abs(dx) <= 1e-9 && hull[i][1] < hull[a][1]) a = i;
        }
        int b = a; double best = -1;
        for (int i = 0; i < hull.Count; i++)
        {
            double dx = hull[i][0] - hull[a][0], dy = hull[i][1] - hull[a][1], d = dx * dx + dy * dy;
            if (d > best + 1e-12) { best = d; b = i; }
        }
        double ax = Math.Abs(hull[b][0] - hull[a][0]), ay = Math.Abs(hull[b][1] - hull[a][1]);
        return (a, b, 1 | 2, ax >= ay ? 2 : 1);
    }

    /// <summary>Отрезки пересекаются или касаются (общая точка, включая концы).</summary>
    public static bool SegmentsCross(double x1, double y1, double x2, double y2, double x3, double y3, double x4, double y4)
    {
        double d1 = Cross(x3, y3, x4, y4, x1, y1), d2 = Cross(x3, y3, x4, y4, x2, y2);
        double d3 = Cross(x1, y1, x2, y2, x3, y3), d4 = Cross(x1, y1, x2, y2, x4, y4);
        const double eps = 1e-12;
        if ((d1 > eps && d2 < -eps || d1 < -eps && d2 > eps) && (d3 > eps && d4 < -eps || d3 < -eps && d4 > eps)) return true;
        return Math.Abs(d1) <= eps && OnSegment(x3, y3, x4, y4, x1, y1) || Math.Abs(d2) <= eps && OnSegment(x3, y3, x4, y4, x2, y2)
            || Math.Abs(d3) <= eps && OnSegment(x1, y1, x2, y2, x3, y3) || Math.Abs(d4) <= eps && OnSegment(x1, y1, x2, y2, x4, y4);
    }

    /// <summary>Пересекаются или касаются ли границы двух петель.</summary>
    public static bool LoopsTouch(IReadOnlyList<double[]> p, IReadOnlyList<double[]> q)
    {
        for (int i = 0; i < p.Count; i++)
        {
            var a = p[i]; var b = p[(i + 1) % p.Count];
            for (int j = 0; j < q.Count; j++)
            {
                var c = q[j]; var d = q[(j + 1) % q.Count];
                if (SegmentsCross(a[0], a[1], b[0], b[1], c[0], c[1], d[0], d[1])) return true;
            }
        }
        return false;
    }

    static double Cross(double ax, double ay, double bx, double by, double px, double py) =>
        (bx - ax) * (py - ay) - (by - ay) * (px - ax);

    static bool OnSegment(double ax, double ay, double bx, double by, double px, double py) =>
        px >= Math.Min(ax, bx) - 1e-12 && px <= Math.Max(ax, bx) + 1e-12 && py >= Math.Min(ay, by) - 1e-12 && py <= Math.Max(ay, by) + 1e-12;

    /// <summary>Точка на границе петли: расстояние до какой-либо грани ≤ tol.</summary>
    static bool OnBoundary(IReadOnlyList<double[]> loop, double x, double y, double tol)
    {
        for (int i = 0, n = loop.Count; i < n; i++)
        {
            var p = loop[i]; var q = loop[(i + 1) % n];
            double dx = q[0] - p[0], dy = q[1] - p[1], len2 = dx * dx + dy * dy;
            double t = len2 > 0 ? Math.Clamp(((x - p[0]) * dx + (y - p[1]) * dy) / len2, 0, 1) : 0;
            double ex = p[0] + t * dx - x, ey = p[1] + t * dy - y;
            if (ex * ex + ey * ey <= tol * tol) return true;
        }
        return false;
    }

    /// <summary>Строго внутри петли (чётность пересечений горизонтального луча).</summary>
    static bool InLoop(IReadOnlyList<double[]> loop, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
        {
            double xi = loop[i][0], yi = loop[i][1], xj = loop[j][0], yj = loop[j][1];
            if (yi > y != yj > y && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }
}
