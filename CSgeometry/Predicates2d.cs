namespace CSgeometry;

/// <summary>Положение точки относительно многоугольника или кольца.</summary>
public enum Location2d
{
    Exterior = 0,
    Boundary = 1,
    Interior = 2
}

/// <summary>Устойчивые 2D-предикаты, расстояния и проверка корректности полигонов.</summary>
public static class Predicates2d
{
    /// <summary>Ориентированное удвоенное значение площади треугольника (a, b, c). Положительно для CCW.</summary>
    public static double Orient2d(Vec2d a, Vec2d b, Vec2d c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    /// <summary>Квадрат расстояния от точки <paramref name="p"/> до отрезка [a, b].</summary>
    public static double DistanceSquaredToSegment(Vec2d p, Vec2d a, Vec2d b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 == 0.0)
        {
            double ex = p.X - a.X, ey = p.Y - a.Y;
            return ex * ex + ey * ey;
        }
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0.0, 1.0);
        double qx = a.X + t * dx - p.X;
        double qy = a.Y + t * dy - p.Y;
        return qx * qx + qy * qy;
    }

    public static double DistanceToSegment(Vec2d p, Vec2d a, Vec2d b) =>
        Math.Sqrt(DistanceSquaredToSegment(p, a, b));

    /// <summary>Проверяет, лежит ли точка на замкнутом отрезке [a, b] с допуском по расстоянию.</summary>
    public static bool IsPointOnSegment(Vec2d p, Vec2d a, Vec2d b, double tolerance = 1e-9) =>
        DistanceSquaredToSegment(p, a, b) <= tolerance * tolerance;

    /// <summary>Пересечение замкнутых отрезков [a, b] и [c, d] (включая касания и коллинеарное наложение).</summary>
    public static bool SegmentsIntersect(Vec2d a, Vec2d b, Vec2d c, Vec2d d, double tolerance = 1e-9)
    {
        double ox = 0.25 * (a.X + b.X + c.X + d.X);
        double oy = 0.25 * (a.Y + b.Y + c.Y + d.Y);
        var la = new Vec2d(a.X - ox, a.Y - oy);
        var lb = new Vec2d(b.X - ox, b.Y - oy);
        var lc = new Vec2d(c.X - ox, c.Y - oy);
        var ld = new Vec2d(d.X - ox, d.Y - oy);

        if (Math.Max(la.X, lb.X) < Math.Min(lc.X, ld.X) - tolerance ||
            Math.Max(lc.X, ld.X) < Math.Min(la.X, lb.X) - tolerance ||
            Math.Max(la.Y, lb.Y) < Math.Min(lc.Y, ld.Y) - tolerance ||
            Math.Max(lc.Y, ld.Y) < Math.Min(la.Y, lb.Y) - tolerance)
            return false;

        double lab = la.DistanceTo(lb);
        double lcd = lc.DistanceTo(ld);
        double t1 = tolerance * Math.Max(1e-12, lcd);
        double t2 = tolerance * Math.Max(1e-12, lab);

        double d1 = Orient2d(lc, ld, la);
        double d2 = Orient2d(lc, ld, lb);
        double d3 = Orient2d(la, lb, lc);
        double d4 = Orient2d(la, lb, ld);

        if (((d1 > t1 && d2 < -t1) || (d1 < -t1 && d2 > t1)) &&
            ((d3 > t2 && d4 < -t2) || (d3 < -t2 && d4 > t2)))
            return true;

        if (IsPointOnSegment(la, lc, ld, tolerance)) return true;
        if (IsPointOnSegment(lb, lc, ld, tolerance)) return true;
        if (IsPointOnSegment(lc, la, lb, tolerance)) return true;
        if (IsPointOnSegment(ld, la, lb, tolerance)) return true;

        return false;
    }

    /// <summary>Строгое пересечение открытых отрезков (a, b) и (c, d) (без касаний концами).</summary>
    public static bool SegmentsCrossProperly(Vec2d a, Vec2d b, Vec2d c, Vec2d d, double tolerance = 1e-9)
    {
        double ox = 0.25 * (a.X + b.X + c.X + d.X);
        double oy = 0.25 * (a.Y + b.Y + c.Y + d.Y);
        var la = new Vec2d(a.X - ox, a.Y - oy);
        var lb = new Vec2d(b.X - ox, b.Y - oy);
        var lc = new Vec2d(c.X - ox, c.Y - oy);
        var ld = new Vec2d(d.X - ox, d.Y - oy);

        double t1 = tolerance * Math.Max(1e-12, lc.DistanceTo(ld));
        double t2 = tolerance * Math.Max(1e-12, la.DistanceTo(lb));

        double d1 = Orient2d(lc, ld, la);
        double d2 = Orient2d(lc, ld, lb);
        double d3 = Orient2d(la, lb, lc);
        double d4 = Orient2d(la, lb, ld);

        return ((d1 > t1 && d2 < -t1) || (d1 < -t1 && d2 > t1)) &&
               ((d3 > t2 && d4 < -t2) || (d3 < -t2 && d4 > t2));
    }

    /// <summary>Точка строгого пересечения отрезков [a, b] и [c, d] (с параметрами t, u ∈ (0, 1)).</summary>
    public static bool TrySegmentProperIntersection(
        Vec2d a, Vec2d b, Vec2d c, Vec2d d,
        out double t, out double u, out Vec2d point, double tolerance = 1e-12)
    {
        double abx = b.X - a.X, aby = b.Y - a.Y;
        double cdx = d.X - c.X, cdy = d.Y - c.Y;
        double denom = abx * cdy - aby * cdx;
        double scale = Math.Sqrt((abx * abx + aby * aby) * (cdx * cdx + cdy * cdy));
        if (scale <= 0.0 || Math.Abs(denom) <= 1e-14 * scale)
        {
            t = u = 0.0;
            point = default;
            return false;
        }

        double acx = c.X - a.X, acy = c.Y - a.Y;
        t = (acx * cdy - acy * cdx) / denom;
        u = (acx * aby - acy * abx) / denom;

        double lenAb = Math.Sqrt(abx * abx + aby * aby);
        double lenCd = Math.Sqrt(cdx * cdx + cdy * cdy);
        double epsT = lenAb > 0 ? tolerance / lenAb : 1e-12;
        double epsU = lenCd > 0 ? tolerance / lenCd : 1e-12;

        if (t > epsT && t < 1.0 - epsT && u > epsU && u < 1.0 - epsU)
        {
            point = new Vec2d(a.X + t * abx, a.Y + t * aby);
            return true;
        }

        point = default;
        return false;
    }

    /// <summary>Минимальное расстояние между замкнутыми отрезками [a, b] и [c, d].</summary>
    public static double DistanceBetweenSegments(Vec2d a, Vec2d b, Vec2d c, Vec2d d)
    {
        if (SegmentsIntersect(a, b, c, d, 0.0)) return 0.0;
        double d1 = DistanceSquaredToSegment(a, c, d);
        double d2 = DistanceSquaredToSegment(b, c, d);
        double d3 = DistanceSquaredToSegment(c, a, b);
        double d4 = DistanceSquaredToSegment(d, a, b);
        return Math.Sqrt(Math.Min(Math.Min(d1, d2), Math.Min(d3, d4)));
    }

    /// <summary>
    /// Положение точки относительно простого открытого кольца (внутренность, граница или внешняя область).
    /// Устойчиво к большим абсолютным координатам (сдвиг относительно точки запроса).
    /// </summary>
    public static Location2d LocateInRing(IReadOnlyList<Vec2d> ring, Vec2d point, double tolerance = 1e-9)
    {
        int n = ring.Count;
        if (n < 3) return Location2d.Exterior;

        double px = point.X, py = point.Y;
        double tol2 = tolerance * tolerance;
        bool inside = false;

        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double x1 = ring[j].X - px, y1 = ring[j].Y - py;
            double x2 = ring[i].X - px, y2 = ring[i].Y - py;

            // Проверка попадания на ребро [j, i]
            double dx = x2 - x1, dy = y2 - y1;
            double len2 = dx * dx + dy * dy;
            if (len2 > 0.0)
            {
                double t = Math.Clamp(-(x1 * dx + y1 * dy) / len2, 0.0, 1.0);
                double qx = x1 + t * dx, qy = y1 + t * dy;
                if (qx * qx + qy * qy <= tol2) return Location2d.Boundary;
            }
            else if (x1 * x1 + y1 * y1 <= tol2)
            {
                return Location2d.Boundary;
            }

            // Полуоткрытый луч вправо (+X)
            if ((y1 > 0.0) != (y2 > 0.0))
            {
                double xCross = x1 + (0.0 - y1) * (x2 - x1) / (y2 - y1);
                if (xCross > 0.0) inside = !inside;
            }
        }

        return inside ? Location2d.Interior : Location2d.Exterior;
    }

    /// <summary>
    /// Положение точки относительно полигона с отверстиями (Interior / Boundary / Exterior).
    /// Точка на границе отверстия принадлежит границе полигона (<see cref="Location2d.Boundary"/>),
    /// строго внутри отверстия — внешней области (<see cref="Location2d.Exterior"/>).
    /// </summary>
    public static Location2d LocateInPolygon(
        IReadOnlyList<Vec2d> outer,
        IReadOnlyList<Vec2d[]>? holes,
        Vec2d point,
        double tolerance = 1e-9)
    {
        var outerLoc = LocateInRing(outer, point, tolerance);
        if (outerLoc != Location2d.Interior) return outerLoc;

        if (holes is not null)
        {
            for (int i = 0; i < holes.Count; i++)
            {
                var holeLoc = LocateInRing(holes[i], point, tolerance);
                if (holeLoc == Location2d.Interior) return Location2d.Exterior;
                if (holeLoc == Location2d.Boundary) return Location2d.Boundary;
            }
        }

        return Location2d.Interior;
    }

    /// <summary>Принадлежность точки полигону с отверстиями, включая границу внешнего контура и отверстий.</summary>
    public static bool CoversPoint(
        IReadOnlyList<Vec2d> outer,
        IReadOnlyList<Vec2d[]>? holes,
        Vec2d point,
        double tolerance = 1e-9) =>
        LocateInPolygon(outer, holes, point, tolerance) != Location2d.Exterior;

    public static double DistanceToRingBoundary(IReadOnlyList<Vec2d> ring, Vec2d point)
    {
        int n = ring.Count;
        if (n == 0) return double.PositiveInfinity;
        if (n == 1) return point.DistanceTo(ring[0]);

        double best2 = double.PositiveInfinity;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double d2 = DistanceSquaredToSegment(point, ring[j], ring[i]);
            if (d2 < best2) best2 = d2;
        }
        return Math.Sqrt(best2);
    }

    public static double DistanceToPolygonBoundary(
        IReadOnlyList<Vec2d> outer,
        IReadOnlyList<Vec2d[]>? holes,
        Vec2d point)
    {
        double best = DistanceToRingBoundary(outer, point);
        if (holes is not null)
        {
            for (int i = 0; i < holes.Count; i++)
            {
                double d = DistanceToRingBoundary(holes[i], point);
                if (d < best) best = d;
            }
        }
        return best;
    }

    public static bool PolygonsIntersect(Polygon2d a, Polygon2d b, double tolerance = 1e-9)
    {
        if (a.IsEmpty || b.IsEmpty || !a.Bounds.Intersects(b.Bounds, tolerance)) return false;

        // 1. Любое пересечение/касание границ
        foreach (var ra in a.AllRings())
            foreach (var rb in b.AllRings())
                if (RingsBoundaryIntersect(ra, rb, tolerance))
                    return true;

        // 2. Один полностью внутри другого
        if (a.Covers(b.Outer[0], tolerance)) return true;
        if (b.Covers(a.Outer[0], tolerance)) return true;
        return false;
    }

    public static double DistanceBetweenPolygons(Polygon2d a, Polygon2d b)
    {
        if (a.IsEmpty || b.IsEmpty) return double.PositiveInfinity;
        if (PolygonsIntersect(a, b, 0.0)) return 0.0;

        double best = double.PositiveInfinity;
        foreach (var ra in a.AllRings())
        {
            for (int i = 0; i < ra.Length; i++)
            {
                var a0 = ra[i];
                var a1 = ra[(i + 1) % ra.Length];
                foreach (var rb in b.AllRings())
                {
                    for (int j = 0; j < rb.Length; j++)
                    {
                        double d = DistanceBetweenSegments(a0, a1, rb[j], rb[(j + 1) % rb.Length]);
                        if (d < best) best = d;
                    }
                }
            }
        }
        return best;
    }

    /// <summary>Проверяет, полностью ли полигон <paramref name="container"/> покрывает <paramref name="target"/>.</summary>
    public static bool PolygonCovers(Polygon2d container, Polygon2d target, double tolerance = 1e-9)
    {
        if (target.IsEmpty) return true;
        if (container.IsEmpty || !container.Bounds.Contains(target.Bounds, tolerance)) return false;

        // Все вершины target должны быть внутри или на границе container.
        foreach (var v in target.Outer)
            if (!container.Covers(v, tolerance)) return false;

        // Ни одно ребро target не должно выходить за пределы container.
        foreach (var ra in target.AllRings())
        {
            for (int i = 0; i < ra.Length; i++)
            {
                var p0 = ra[i];
                var p1 = ra[(i + 1) % ra.Length];
                var mid = new Vec2d(0.5 * (p0.X + p1.X), 0.5 * (p0.Y + p1.Y));
                if (!container.Covers(mid, tolerance)) return false;

                // Проверяем строгие пересечения с рёбрами container (и касания изнутри отверстий)
                foreach (var rc in container.AllRings())
                {
                    for (int j = 0; j < rc.Length; j++)
                    {
                        var c0 = rc[j];
                        var c1 = rc[(j + 1) % rc.Length];
                        if (TrySegmentProperIntersection(p0, p1, c0, c1, out double t, out _, out _, tolerance))
                        {
                            // Если пересекли строго, проверяем соседние внутренние точки ребра p0->p1
                            var q1 = new Vec2d(p0.X + Math.Max(0, t - 1e-4) * (p1.X - p0.X), p0.Y + Math.Max(0, t - 1e-4) * (p1.Y - p0.Y));
                            var q2 = new Vec2d(p0.X + Math.Min(1, t + 1e-4) * (p1.X - p0.X), p0.Y + Math.Min(1, t + 1e-4) * (p1.Y - p0.Y));
                            if (!container.Covers(q1, tolerance) || !container.Covers(q2, tolerance)) return false;
                        }
                    }
                }
            }
        }

        // Отверстия container не должны попадать строго внутрь target (кроме тех, что внутри отверстий target).
        foreach (var hole in container.Holes)
        {
            if (hole.Length < 3) continue;
            var testPoly = new Polygon2d(hole);
            var pt = testPoly.InteriorPoint();
            if (target.ContainsInterior(pt, tolerance)) return false;
        }

        // Быстрая проверка на случай сложных касаний невыпуклых рёбер: середина каждого отрезка разбитой границы.
        if (target.Outer.Length >= 3)
        {
            for (int i = 0; i < target.Outer.Length; i++)
            {
                var p0 = target.Outer[i];
                var p1 = target.Outer[(i + 1) % target.Outer.Length];
                var ts = new List<double> { 0.0, 1.0 };
                foreach (var rc in container.AllRings())
                {
                    for (int j = 0; j < rc.Length; j++)
                    {
                        var c0 = rc[j];
                        var c1 = rc[(j + 1) % rc.Length];
                        if (TrySegmentProperIntersection(p0, p1, c0, c1, out double t, out _, out _, tolerance))
                            ts.Add(t);
                        else
                        {
                            double len2 = p0.DistanceSquaredTo(p1);
                            if (len2 > 0)
                            {
                                double tc0 = ((c0.X - p0.X) * (p1.X - p0.X) + (c0.Y - p0.Y) * (p1.Y - p0.Y)) / len2;
                                if (tc0 > 0 && tc0 < 1 && IsPointOnSegment(c0, p0, p1, tolerance)) ts.Add(tc0);
                                double tc1 = ((c1.X - p0.X) * (p1.X - p0.X) + (c1.Y - p0.Y) * (p1.Y - p0.Y)) / len2;
                                if (tc1 > 0 && tc1 < 1 && IsPointOnSegment(c1, p0, p1, tolerance)) ts.Add(tc1);
                            }
                        }
                    }
                }
                if (ts.Count > 2)
                {
                    ts.Sort();
                    for (int k = 0; k < ts.Count - 1; k++)
                    {
                        if (ts[k + 1] - ts[k] < 1e-12) continue;
                        double tm = 0.5 * (ts[k] + ts[k + 1]);
                        var m = new Vec2d(p0.X + tm * (p1.X - p0.X), p0.Y + tm * (p1.Y - p0.Y));
                        if (!container.Covers(m, tolerance)) return false;
                    }
                }
            }
        }

        return true;
    }

    static bool RingsBoundaryIntersect(IReadOnlyList<Vec2d> a, IReadOnlyList<Vec2d> b, double tolerance)
    {
        for (int i = 0; i < a.Count; i++)
        {
            var a0 = a[i];
            var a1 = a[(i + 1) % a.Count];
            for (int j = 0; j < b.Count; j++)
            {
                if (SegmentsIntersect(a0, a1, b[j], b[(j + 1) % b.Count], tolerance))
                    return true;
            }
        }
        return false;
    }

    /// <summary>Проверяет валидность простого кольца (≥3 вершин, конечные координаты, без самопересечений и самокасаний).</summary>
    public static bool IsValidSimpleRing(IReadOnlyList<Vec2d> ring, double tolerance = 1e-9)
    {
        int n = ring.Count;
        if (n < 3) return false;
        for (int i = 0; i < n; i++)
            if (!ring[i].IsFinite) return false;

        // Проверка вырожденных (нулевой длины) рёбер и дубликатов вершин
        for (int i = 0; i < n; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % n];
            if (a.DistanceSquaredTo(b) <= tolerance * tolerance) return false;
        }

        // Проверка несмежных рёбер на пересечение/касание и смежных рёбер на наложение (разворот на 180°).
        for (int i = 0; i < n; i++)
        {
            int i2 = (i + 1) % n;
            var a0 = ring[i];
            var a1 = ring[i2];
            for (int j = i + 1; j < n; j++)
            {
                int j2 = (j + 1) % n;
                if (j == i2 || j2 == i)
                {
                    // Смежные рёбра: проверяем наложение (угол 180°, т.е. одно лежит на другом)
                    Vec2d common, p1, p2;
                    if (j == i2) { common = a1; p1 = a0; p2 = ring[j2]; }
                    else { common = a0; p1 = a1; p2 = ring[j]; }
                    double v1x = p1.X - common.X, v1y = p1.Y - common.Y;
                    double v2x = p2.X - common.X, v2y = p2.Y - common.Y;
                    double cross = Math.Abs(v1x * v2y - v1y * v2x);
                    double dot = v1x * v2x + v1y * v2y;
                    double l1 = Math.Sqrt(v1x * v1x + v1y * v1y);
                    double l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
                    if (dot > 0 && cross <= tolerance * Math.Max(l1, l2))
                        return false;
                    continue;
                }
                if (SegmentsIntersect(a0, a1, ring[j], ring[j2], tolerance))
                    return false;
            }
        }

        return Math.Abs(PolygonOps2d.SignedArea(ring)) > 1e-15;
    }

    /// <summary>
    /// Проверяет топологическую корректность полигона с отверстиями (семантика OGC Simple Features / NTS IsValid):
    /// простые кольца, ненулевая площадь, отверстия строго внутри внешнего контура (допускается касание в одной точке),
    /// отверстия не пересекают друг друга и не вложены друг в друга.
    /// </summary>
    public static bool IsValidPolygon(IReadOnlyList<Vec2d> outer, IReadOnlyList<Vec2d[]>? holes, double tolerance = 1e-9)
    {
        if (!IsValidSimpleRing(outer, tolerance)) return false;
        double outerArea = Math.Abs(PolygonOps2d.SignedArea(outer));
        if (outerArea <= 1e-12) return false;

        if (holes is null || holes.Count == 0) return true;

        var holeBounds = new Bounds2d[holes.Count];
        for (int h = 0; h < holes.Count; h++)
        {
            var hole = holes[h];
            if (!IsValidSimpleRing(hole, tolerance)) return false;
            holeBounds[h] = Bounds2d.FromPoints(hole);

            // Вершины отверстия должны быть внутри или на границе внешнего контура.
            int touchCount = 0;
            for (int i = 0; i < hole.Length; i++)
            {
                var loc = LocateInRing(outer, hole[i], tolerance);
                if (loc == Location2d.Exterior) return false;
                if (loc == Location2d.Boundary) touchCount++;
            }
            if (touchCount > 1) return false;

            // Середины рёбер отверстия — тоже внутри (не допускается совпадение ребра или выход наружу).
            for (int i = 0; i < hole.Length; i++)
            {
                var a = hole[i];
                var b = hole[(i + 1) % hole.Length];
                var mid = new Vec2d(0.5 * (a.X + b.X), 0.5 * (a.Y + b.Y));
                if (LocateInRing(outer, mid, tolerance) != Location2d.Interior) return false;

                // Нет строгих пересечений с внешним контуром
                for (int j = 0; j < outer.Count; j++)
                    if (SegmentsCrossProperly(a, b, outer[j], outer[(j + 1) % outer.Count], tolerance))
                        return false;
            }
        }

        // Попарная проверка отверстий: не пересекаются, не касаются по ребру/более чем в 1 точке, не вложены.
        for (int h1 = 0; h1 < holes.Count; h1++)
        {
            for (int h2 = h1 + 1; h2 < holes.Count; h2++)
            {
                if (!holeBounds[h1].Intersects(holeBounds[h2], tolerance)) continue;
                var a = holes[h1];
                var b = holes[h2];
                int touch = 0;
                for (int i = 0; i < a.Length; i++)
                {
                    var a0 = a[i];
                    var a1 = a[(i + 1) % a.Length];
                    if (LocateInRing(b, a0, tolerance) == Location2d.Interior) return false;
                    for (int j = 0; j < b.Length; j++)
                    {
                        var b0 = b[j];
                        var b1 = b[(j + 1) % b.Length];
                        if (SegmentsCrossProperly(a0, a1, b0, b1, tolerance)) return false;
                        if (IsPointOnSegment(a0, b0, b1, tolerance) || IsPointOnSegment(b0, a0, a1, tolerance))
                            touch++;
                    }
                }
                if (LocateInRing(a, b[0], tolerance) == Location2d.Interior) return false;
                if (touch > 2) return false; // одиночное касание двух вершин даёт <= 2 инцидентности
            }
        }

        return true;
    }
}
