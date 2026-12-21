namespace CSgeometry;

/// <summary>Базовые операции с полигонами: площадь, центроид, ориентация, выпуклая оболочка, триангуляция ушами, внутренняя точка.</summary>
public static class PolygonOps2d
{
    const double LineTolerance = 1e-12;

    /// <summary>Убирает замыкающий дубликат последней вершины, если он совпадает с первой.</summary>
    public static Vec2d[] StripClosingDuplicate(IReadOnlyList<Vec2d> ring, double tolerance = 1e-12)
    {
        int n = ring.Count;
        while (n > 1 && ring[0].DistanceSquaredTo(ring[n - 1]) <= tolerance * tolerance)
            n--;
        if (n == 0) return [];
        var res = new Vec2d[n];
        for (int i = 0; i < n; i++) res[i] = ring[i];
        return res;
    }

    /// <summary>Ориентированная площадь кольца (положительна для CCW). Со сдвигом к первой вершине.</summary>
    public static double SignedArea(IReadOnlyList<Vec2d> ring)
    {
        int n = ring.Count;
        if (n < 3) return 0.0;
        double ox = ring[0].X, oy = ring[0].Y;
        double s = 0.0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double x0 = ring[i].X - ox, y0 = ring[i].Y - oy;
            double x1 = ring[j].X - ox, y1 = ring[j].Y - oy;
            s += x0 * y1 - x1 * y0;
        }
        return 0.5 * s;
    }

    public static Vec2d[] EnsureCcw(IReadOnlyList<Vec2d> ring)
    {
        var arr = ring is Vec2d[] a ? (Vec2d[])a.Clone() : ring.ToArray();
        if (SignedArea(arr) < 0.0) Array.Reverse(arr);
        return arr;
    }

    public static Vec2d[] EnsureCw(IReadOnlyList<Vec2d> ring)
    {
        var arr = ring is Vec2d[] a ? (Vec2d[])a.Clone() : ring.ToArray();
        if (SignedArea(arr) > 0.0) Array.Reverse(arr);
        return arr;
    }

    /// <summary>Площадь и центр тяжести полигона с отверстиями (сдвиг к первой вершине).</summary>
    public static (double Area, double Cx, double Cy) ComputeAreaAndCentroid(
        IReadOnlyList<Vec2d> outer, IReadOnlyList<Vec2d[]>? holes = null)
    {
        if (outer.Count < 3) return (0.0, 0.0, 0.0);
        double ox = outer[0].X, oy = outer[0].Y;
        AccumulateAreaCentroid(outer, ox, oy, +1.0, out double a, out double sx, out double sy);
        if (holes is not null)
        {
            for (int i = 0; i < holes.Count; i++)
            {
                if (holes[i].Length < 3) continue;
                AccumulateAreaCentroid(holes[i], ox, oy, -1.0, out double ha, out double hsx, out double hsy);
                a += ha;
                sx += hsx;
                sy += hsy;
            }
        }
        if (Math.Abs(a) <= 1e-15) return (0.0, ox, oy);
        return (a, ox + sx / a, oy + sy / a);
    }

    static void AccumulateAreaCentroid(
        IReadOnlyList<Vec2d> ring, double ox, double oy, double sign,
        out double area, out double sx, out double sy)
    {
        double a2 = 0.0, cx6 = 0.0, cy6 = 0.0;
        int n = ring.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = ring[i];
            var p1 = ring[(i + 1) % n];
            double x0 = p0.X - ox, y0 = p0.Y - oy;
            double x1 = p1.X - ox, y1 = p1.Y - oy;
            double cross = x0 * y1 - x1 * y0;
            a2 += cross;
            cx6 += (x0 + x1) * cross;
            cy6 += (y0 + y1) * cross;
        }
        double dir = a2 >= 0.0 ? sign : -sign;
        area = dir * 0.5 * a2;
        sx = dir * cx6 / 6.0;
        sy = dir * cy6 / 6.0;
    }

    /// <summary>Выпуклая оболочка (монотонная цепь Эндрю) против часовой стрелки без коллинеарных вершин.</summary>
    public static Vec2d[] ConvexHull(IEnumerable<Vec2d> points, double tolerance = 1e-9)
    {
        var all = points as IList<Vec2d> ?? points.ToList();
        if (all.Count == 0) return [];

        double ox = all[0].X, oy = all[0].Y;
        var sorted = new List<Vec2d>(all.Count);
        for (int i = 0; i < all.Count; i++) sorted.Add(new(all[i].X - ox, all[i].Y - oy));
        sorted.Sort((a, b) =>
        {
            int cx = a.X.CompareTo(b.X);
            return cx != 0 ? cx : a.Y.CompareTo(b.Y);
        });

        var unique = new List<Vec2d>(sorted.Count);
        foreach (var q in sorted)
            if (unique.Count == 0 || Math.Abs(unique[^1].X - q.X) > tolerance || Math.Abs(unique[^1].Y - q.Y) > tolerance)
                unique.Add(q);

        if (unique.Count < 3)
        {
            var resSmall = new Vec2d[unique.Count];
            for (int i = 0; i < unique.Count; i++) resSmall[i] = new(unique[i].X + ox, unique[i].Y + oy);
            return resSmall;
        }

        var hull = new List<Vec2d>(2 * unique.Count);
        foreach (var q in unique) Push(hull, q, 0, tolerance);
        int lowerCount = hull.Count;
        for (int i = unique.Count - 2; i >= 0; i--) Push(hull, unique[i], lowerCount - 1, tolerance);
        hull.RemoveAt(hull.Count - 1);

        var result = new Vec2d[hull.Count];
        for (int i = 0; i < hull.Count; i++) result[i] = new(hull[i].X + ox, hull[i].Y + oy);
        return result;

        static void Push(List<Vec2d> h, Vec2d q, int floor, double tol)
        {
            while (h.Count >= floor + 2 && Predicates2d.Orient2d(h[^2], h[^1], q) <= tol * tol)
                h.RemoveAt(h.Count - 1);
            h.Add(q);
        }
    }

    /// <summary>Проверка выпуклости простого многоугольника (допускаются коллинеарные вершины).</summary>
    public static bool IsConvex(IReadOnlyList<Vec2d> ring, double tolerance = 1e-12)
    {
        if (ring.Count < 3) return false;
        double sign = Math.Sign(SignedArea(ring));
        if (sign == 0.0) return false;
        for (int i = 0; i < ring.Count; i++)
            if (sign * Predicates2d.Orient2d(ring[i], ring[(i + 1) % ring.Count], ring[(i + 2) % ring.Count]) < -tolerance)
                return false;
        return true;
    }

    /// <summary>Разбиение простого многоугольника на треугольники (отсечение ушей), все CCW.</summary>
    public static List<Vec2d[]> TriangulateEarClip(IReadOnlyList<Vec2d> simple)
    {
        var poly = EnsureCcw(simple).ToList();
        var triangles = new List<Vec2d[]>();
        int guard = poly.Count * poly.Count + 4;
        while (poly.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[(i + poly.Count - 1) % poly.Count];
                var b = poly[i];
                var c = poly[(i + 1) % poly.Count];
                double turn = Predicates2d.Orient2d(a, b, c);
                if (turn <= LineTolerance)
                {
                    if (Math.Abs(turn) <= LineTolerance) { poly.RemoveAt(i); clipped = true; break; }
                    continue;
                }
                Vec2d[] tri = [a, b, c];
                bool blocked = false;
                for (int k = 0; k < poly.Count; k++)
                {
                    if (k == i || k == (i + poly.Count - 1) % poly.Count || k == (i + 1) % poly.Count) continue;
                    var q = poly[k];
                    if (q.DistanceSquaredTo(a) <= LineTolerance * LineTolerance ||
                        q.DistanceSquaredTo(b) <= LineTolerance * LineTolerance ||
                        q.DistanceSquaredTo(c) <= LineTolerance * LineTolerance) continue;
                    if (Predicates2d.LocateInRing(tri, q, 0.0) != Location2d.Exterior)
                    {
                        blocked = true;
                        break;
                    }
                }
                if (blocked) continue;
                triangles.Add(tri);
                poly.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break;
        }
        if (poly.Count == 3 && SignedArea(poly) > LineTolerance)
            triangles.Add(poly.ToArray());
        return triangles;
    }

    /// <summary>Убирает подряд идущие совпадающие и (опционально) коллинеарные вершины замкнутого кольца.</summary>
    public static Vec2d[] DedupRing(IReadOnlyList<Vec2d> ring, double tolerance = 1e-12, bool removeCollinear = false)
    {
        var pts = new List<Vec2d>(ring.Count);
        for (int i = 0; i < ring.Count; i++)
            if (pts.Count == 0 || pts[^1].DistanceSquaredTo(ring[i]) > tolerance * tolerance)
                pts.Add(ring[i]);
        while (pts.Count > 1 && pts[0].DistanceSquaredTo(pts[^1]) <= tolerance * tolerance)
            pts.RemoveAt(pts.Count - 1);

        if (removeCollinear && pts.Count >= 3)
        {
            bool changed = true;
            while (changed && pts.Count >= 3)
            {
                changed = false;
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[(i + pts.Count - 1) % pts.Count];
                    var b = pts[i];
                    var c = pts[(i + 1) % pts.Count];
                    double len = Math.Max(a.DistanceTo(b), b.DistanceTo(c));
                    if (len > 0 && Math.Abs(Predicates2d.Orient2d(a, b, c)) <= tolerance * len)
                    {
                        pts.RemoveAt(i);
                        changed = true;
                        break;
                    }
                }
            }
        }
        return pts.Count >= 3 ? pts.ToArray() : [];
    }

    /// <summary>
    /// Находит гарантированно внутреннюю точку полигона с отверстиями (устойчиво для невыпуклых КЭ и колец).
    /// Сначала проверяет центроид, затем середины горизонтальных хорд через центроид и Y-уровни вершин.
    /// </summary>
    public static Vec2d FindInteriorPoint(Polygon2d poly)
    {
        if (poly.IsEmpty) return default;
        if (poly.ContainsInterior(poly.Centroid, 1e-12)) return poly.Centroid;

        var b = poly.Bounds;
        var ys = new List<double> { b.CenterY, poly.Centroid.Y };
        foreach (var v in poly.Outer) ys.Add(v.Y);
        foreach (var h in poly.Holes)
            foreach (var v in h) ys.Add(v.Y);
        ys.Sort();

        // Берём середины соседних различных Y-полос — в каждой полосе полигон образует непустые интервалы.
        double bestSpan = -1.0;
        Vec2d bestPt = poly.Centroid;
        var scanYs = new List<double> { b.CenterY, poly.Centroid.Y };
        for (int i = 0; i + 1 < ys.Count; i++)
        {
            if (ys[i + 1] - ys[i] > 1e-12 * Math.Max(1.0, b.Height))
                scanYs.Add(0.5 * (ys[i] + ys[i + 1]));
        }

        var xs = new List<double>(16);
        foreach (double y in scanYs)
        {
            xs.Clear();
            foreach (var ring in poly.AllRings())
            {
                int n = ring.Length;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    double y1 = ring[j].Y, y2 = ring[i].Y;
                    if ((y1 > y) == (y2 > y)) continue;
                    double x = ring[j].X + (y - y1) * (ring[i].X - ring[j].X) / (y2 - y1);
                    xs.Add(x);
                }
            }
            xs.Sort();
            for (int k = 0; k + 1 < xs.Count; k += 2)
            {
                double span = xs[k + 1] - xs[k];
                if (span > bestSpan)
                {
                    var candidate = new Vec2d(0.5 * (xs[k] + xs[k + 1]), y);
                    if (poly.ContainsInterior(candidate, 1e-12))
                    {
                        bestSpan = span;
                        bestPt = candidate;
                    }
                }
            }
        }
        return bestPt;
    }
}
