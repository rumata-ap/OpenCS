namespace CSgeometry;

/// <summary>Из рёбер результата булевой операции не удалось собрать замкнутые контуры.</summary>
public sealed class UnclosedBoundaryException : InvalidOperationException { }

/// <summary>
/// Собственные 2D булевы операции (пересечение, объединение, пакетное объединение и исправление самокасаний)
/// на основе планарного разбиения ориентированных полурёбер с сохранением отверстий и несвязных компонент.
/// </summary>
public static class PolygonBoolean2d
{
    const double DefaultSnap = 1e-8;

    /// <summary>Пересечение двух полигонов с отверстиями.</summary>
    public static MultiPolygon2d Intersection(Polygon2d a, Polygon2d b, double snap = DefaultSnap, double minArea = 1e-12)
    {
        if (a.IsEmpty || b.IsEmpty || !a.Bounds.Intersects(b.Bounds, snap)) return MultiPolygon2d.Empty;
        return BooleanOp([a], [b], isUnion: false, snap, minArea);
    }

    /// <summary>Пересечение мультиполигона с полигоном.</summary>
    public static MultiPolygon2d Intersection(MultiPolygon2d a, Polygon2d b, double snap = DefaultSnap, double minArea = 1e-12)
    {
        if (a.IsEmpty || b.IsEmpty || !a.Bounds.Intersects(b.Bounds, snap)) return MultiPolygon2d.Empty;
        var pieces = new List<Polygon2d>();
        foreach (var pa in a.Polygons)
        {
            var sub = Intersection(pa, b, snap, minArea);
            if (!sub.IsEmpty) pieces.AddRange(sub.Polygons);
        }
        return pieces.Count == 0 ? MultiPolygon2d.Empty : new MultiPolygon2d(pieces);
    }

    /// <summary>Объединение двух полигонов с отверстиями.</summary>
    public static MultiPolygon2d Union(Polygon2d a, Polygon2d b, double snap = DefaultSnap, double minArea = 1e-12)
    {
        if (a.IsEmpty && b.IsEmpty) return MultiPolygon2d.Empty;
        if (a.IsEmpty) return new MultiPolygon2d([b]);
        if (b.IsEmpty) return new MultiPolygon2d([a]);
        if (!a.Bounds.Intersects(b.Bounds, snap)) return new MultiPolygon2d([a, b]);
        return BooleanOp([a], [b], isUnion: true, snap, minArea);
    }

    /// <summary>
    /// Объединение набора полигонов (в т. ч. смежных КЭ плиты в SLD с отверстиями и несвязными островами).
    /// Использует единую привязку вершин к <paramref name="snap"/> для быстрого и общего путей.
    /// </summary>
    public static MultiPolygon2d UnaryUnion(IReadOnlyList<Polygon2d> polygons, double snap = 1e-4, double minArea = 1e-10)
    {
        var nonEmpty = polygons.Where(p => !p.IsEmpty).ToList();
        if (nonEmpty.Count == 0) return MultiPolygon2d.Empty;
        if (nonEmpty.Count == 1) return new MultiPolygon2d(nonEmpty);

        var totalBounds = Bounds2d.Empty;
        foreach (var p in nonEmpty) totalBounds = totalBounds.ExpandToInclude(p.Bounds);
        double ox = totalBounds.CenterX, oy = totalBounds.CenterY;

        var snapped = SnapPolygons(nonEmpty, ox, oy, snap, minArea);
        if (snapped.Count == 0) return MultiPolygon2d.Empty;
        if (snapped.Count == 1) return ShiftBackMulti(new MultiPolygon2d(snapped), ox, oy);

        double graphTol = ComputeGraphTol(totalBounds.Diameter, ox, oy, snap);

        // Быстрый путь: для смежных неперекрывающихся КЭ внутренние противоположные рёбра взаимно уничтожаются за O(E log E).
        if (TryFastDisjointUnion(snapped, graphTol, minArea, out var fastResult))
            return ShiftBackMulti(fastResult, ox, oy);

        // Общий путь: те же самые привязанные полигоны с единым snap и точным планарным разбиением.
        var merged = UnionPlanar(snapped, graphTol, minArea);
        return ShiftBackMulti(merged, ox, oy);
    }

    /// <summary>
    /// Исправляет некорректный полигон (самокасание в вершине, дублирующиеся вершины, коллинеарный возврат).
    /// Например, в SLD самокасающееся кольцо может кодировать плиту с отверстием.
    /// </summary>
    public static Polygon2d? FixPolygon(Polygon2d raw, double snap = 1e-7, double minArea = 1e-12)
    {
        if (raw.Outer.Length < 3) return null;
        if (raw.IsValid(snap)) return new Polygon2d(raw.Outer, raw.Holes, normalizeOrientation: true);

        double ox = raw.Bounds.CenterX, oy = raw.Bounds.CenterY;
        var shifted = SnapPolygon(raw, ox, oy, snap);
        if (shifted.Outer.Length < 3) return null;
        double graphTol = ComputeGraphTol(raw.Bounds.Diameter, ox, oy, snap);
        var fixedLocal = UnionPlanar([shifted], graphTol, minArea);
        if (fixedLocal.IsEmpty) return null;
        var best = fixedLocal.Largest();
        return best is null ? null : best.Shifted(ox, oy);
    }

    // ────────────────────────── Привязка вершин и допуск графа ──────────────────────────

    /// <summary>
    /// Вычисляет топологический допуск планарного графа (в локальных координатах после сдвига к (ox, oy)).
    /// Допуск определяется исключительно машинной точностью координат и масштабом, не перепрыгивая
    /// через узкие полосы/зазоры, существенно превышающие погрешность double.
    /// </summary>
    static double ComputeGraphTol(double diameter, double ox, double oy, double snap)
    {
        double span = Math.Max(diameter, 1e-12);
        double absOrigin = Math.Max(Math.Abs(ox), Math.Abs(oy));
        double ulp = Math.Max(absOrigin, span) * 2.220446049250313e-16;
        // Минимум 8 ulp для склейки погрешностей сдвига/пересечений, сверху ограничен span*1e-11 и snap*0.25.
        double floorTol = Math.Max(1e-13, Math.Max(ulp * 8.0, span * 1e-12));
        double capTol = snap > 0.0 ? Math.Max(floorTol, Math.Min(span * 1e-11, snap * 0.25)) : Math.Max(floorTol, span * 1e-11);
        return Math.Max(floorTol, capTol);
    }

    static Vec2d SnapCoord(Vec2d v, double ox, double oy, double snap)
    {
        double lx = v.X - ox;
        double ly = v.Y - oy;
        if (snap > 0.0)
        {
            lx = Math.Round(lx / snap) * snap;
            ly = Math.Round(ly / snap) * snap;
        }
        return new Vec2d(lx, ly);
    }

    static Polygon2d SnapPolygon(Polygon2d p, double ox, double oy, double snap)
    {
        double dedupTol = snap > 0.0 ? Math.Min(snap * 0.25, 1e-12) : 1e-13;
        Vec2d[] SnapRing(Vec2d[] ring)
        {
            var pts = new Vec2d[ring.Length];
            for (int i = 0; i < ring.Length; i++) pts[i] = SnapCoord(ring[i], ox, oy, snap);
            return PolygonOps2d.DedupRing(pts, dedupTol);
        }

        var outer = SnapRing(p.Outer);
        if (outer.Length < 3) return Polygon2d.Empty;
        var holes = p.Holes.Length == 0
            ? []
            : p.Holes.Select(SnapRing).Where(h => h.Length >= 3).ToArray();
        return new Polygon2d(outer, holes, normalizeOrientation: true);
    }

    static List<Polygon2d> SnapPolygons(IReadOnlyList<Polygon2d> polys, double ox, double oy, double snap, double minArea)
    {
        var result = new List<Polygon2d>(polys.Count);
        for (int i = 0; i < polys.Count; i++)
        {
            var sp = SnapPolygon(polys[i], ox, oy, snap);
            if (sp.Area > minArea) result.Add(sp);
        }
        return result;
    }

    // ────────────────────────── Быстрый путь для смежных КЭ SLD ──────────────────────────

    static bool TryFastDisjointUnion(
        List<Polygon2d> localPolys, double graphTol, double minArea, out MultiPolygon2d result)
    {
        result = MultiPolygon2d.Empty;

        var index = new SpatialIndex2d<Polygon2d>();
        foreach (var lp in localPolys)
            index.Insert(lp.Bounds.ExpandBy(graphTol), lp);
        index.Build();

        var edgeCounts = new Dictionary<(long X0, long Y0, long X1, long Y1), int>();
        var vertMap = new Dictionary<(long, long), Vec2d>();
        var allEdges = new List<((long X, long Y) A, (long X, long Y) B)>();

        (long X, long Y) Key(Vec2d v)
        {
            var k = ((long)Math.Round(v.X / graphTol), (long)Math.Round(v.Y / graphTol));
            if (!vertMap.ContainsKey(k)) vertMap[k] = v;
            return k;
        }

        var segList = new List<(Vec2d A, Vec2d B, int PolyIdx)>();
        var segIndex = new SpatialIndex2d<int>();
        for (int pi = 0; pi < localPolys.Count; pi++)
        {
            var lp = localPolys[pi];
            foreach (var ring in lp.AllRings())
            {
                for (int i = 0; i < ring.Length; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % ring.Length];
                    var ka = Key(a);
                    var kb = Key(b);
                    if (ka == kb) continue;
                    int segId = segList.Count;
                    segList.Add((vertMap[ka], vertMap[kb], pi));
                    segIndex.Insert(Bounds2d.FromPoint(a).ExpandToInclude(b).ExpandBy(graphTol), segId);
                    allEdges.Add((ka, kb));
                    var ek = (ka.X, ka.Y, kb.X, kb.Y);
                    edgeCounts[ek] = edgeCounts.GetValueOrDefault(ek) + 1;
                }
            }
        }
        segIndex.Build();

        // Если один полигон полностью внутри другого (без пересечения границ) — переходим в общий путь.
        for (int i = 0; i < localPolys.Count; i++)
        {
            var p = localPolys[i];
            if (p.Outer.Length == 0) continue;
            var probe = p.Outer[0];
            var box = Bounds2d.FromPoint(probe).ExpandBy(graphTol);
            foreach (var other in index.Query(box))
            {
                if (ReferenceEquals(p, other)) continue;
                if (Predicates2d.LocateInPolygon(other.Outer, other.Holes, probe, graphTol) == Location2d.Interior)
                    return false;
            }
        }

        // Одинаково направленное общее ребро означает перекрытие — переходим в общий путь.
        foreach (var kv in edgeCounts)
            if (kv.Value > 1) return false;

        for (int i = 0; i < segList.Count; i++)
        {
            var s1 = segList[i];
            var box = Bounds2d.FromPoint(s1.A).ExpandToInclude(s1.B).ExpandBy(graphTol);
            foreach (int j in segIndex.Query(box))
            {
                if (j <= i) continue;
                var s2 = segList[j];
                if (s1.PolyIdx == s2.PolyIdx) continue;
                if (Predicates2d.TrySegmentProperIntersection(s1.A, s1.B, s2.A, s2.B, out _, out _, out _, graphTol))
                    return false;
                if (IsInteriorOnSegment(s1.A, s2.A, s2.B, graphTol) ||
                    IsInteriorOnSegment(s1.B, s2.A, s2.B, graphTol) ||
                    IsInteriorOnSegment(s2.A, s1.A, s1.B, graphTol) ||
                    IsInteriorOnSegment(s2.B, s1.A, s1.B, graphTol))
                    return false;
            }
        }

        var boundary = new List<((long X, long Y) A, (long X, long Y) B)>();
        foreach (var (a, b) in allEdges)
        {
            var rev = (b.X, b.Y, a.X, a.Y);
            if (edgeCounts.GetValueOrDefault(rev) > 0)
                continue;
            boundary.Add((a, b));
        }

        double sumInputArea = 0.0;
        foreach (var lp in localPolys) sumInputArea += lp.Area;

        var localResult = AssemblePolygonsFromBoundary(vertMap, boundary, graphTol, minArea, out bool hasUnclosed);
        if (hasUnclosed)
            return false;
        if (Math.Abs(localResult.Area - sumInputArea) > Math.Max(1e-6, 1e-5 * sumInputArea))
            return false;

        result = localResult;
        return true;
    }

    static bool IsInteriorOnSegment(Vec2d p, Vec2d a, Vec2d b, double tol)
    {
        if (p.DistanceSquaredTo(a) <= tol * tol || p.DistanceSquaredTo(b) <= tol * tol) return false;
        return Predicates2d.IsPointOnSegment(p, a, b, tol);
    }

    // ────────────────────────── Общее планарное разбиение ──────────────────────────

    static MultiPolygon2d BooleanOp(
        IReadOnlyList<Polygon2d> setA,
        IReadOnlyList<Polygon2d> setB,
        bool isUnion,
        double snap,
        double minArea)
    {
        var bounds = Bounds2d.Empty;
        foreach (var p in setA) bounds = bounds.ExpandToInclude(p.Bounds);
        foreach (var p in setB) bounds = bounds.ExpandToInclude(p.Bounds);
        double ox = bounds.CenterX, oy = bounds.CenterY;

        var localA = SnapPolygons(setA, ox, oy, snap, minArea * 0.01);
        var localB = SnapPolygons(setB, ox, oy, snap, minArea * 0.01);
        if (isUnion)
        {
            if (localA.Count == 0 && localB.Count == 0) return MultiPolygon2d.Empty;
            if (localA.Count == 0) return ShiftBackMulti(new MultiPolygon2d(localB), ox, oy);
            if (localB.Count == 0) return ShiftBackMulti(new MultiPolygon2d(localA), ox, oy);
        }
        else if (localA.Count == 0 || localB.Count == 0)
        {
            return MultiPolygon2d.Empty;
        }

        double graphTol = ComputeGraphTol(bounds.Diameter, ox, oy, snap);

        var segments = new List<(Vec2d A, Vec2d B)>();
        foreach (var p in localA) CollectRingSegments(p, segments);
        foreach (var p in localB) CollectRingSegments(p, segments);

        var splitEdges = SplitAllSegments(segments, graphTol);
        var edgeIndex = BuildSegmentIndex(splitEdges, graphTol);
        double maxSearch = Math.Max(bounds.Diameter, 1.0);

        var kept = new List<(Vec2d A, Vec2d B)>();
        for (int i = 0; i < splitEdges.Count; i++)
        {
            var (a, b) = splitEdges[i];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= graphTol) continue;

            double mx = 0.5 * (a.X + b.X), my = 0.5 * (a.Y + b.Y);
            double nx = -dy / len, ny = dx / len;
            var mid = new Vec2d(mx, my);
            var leftDir = new Vec2d(nx, ny);
            var rightDir = new Vec2d(-nx, -ny);

            double epsLeft = SafeProbeOffset(mid, leftDir, i, splitEdges, edgeIndex, maxSearch, len, graphTol);
            double epsRight = SafeProbeOffset(mid, rightDir, i, splitEdges, edgeIndex, maxSearch, len, graphTol);

            var leftPt = new Vec2d(mx + nx * epsLeft, my + ny * epsLeft);
            var rightPt = new Vec2d(mx - nx * epsRight, my - ny * epsRight);

            bool inLeft = isUnion
                ? InAny(localA, leftPt) || InAny(localB, leftPt)
                : InAny(localA, leftPt) && InAny(localB, leftPt);
            bool inRight = isUnion
                ? InAny(localA, rightPt) || InAny(localB, rightPt)
                : InAny(localA, rightPt) && InAny(localB, rightPt);

            if (inLeft && !inRight) kept.Add((a, b));
            else if (inRight && !inLeft) kept.Add((b, a));
        }

        var localResult = AssembleBoundaryFromCoords(kept, graphTol, minArea, out bool hasUnclosed);
        if (hasUnclosed)
            throw new UnclosedBoundaryException();
        return ShiftBackMulti(localResult, ox, oy);
    }

    static MultiPolygon2d UnionPlanar(IReadOnlyList<Polygon2d> localPolys, double graphTol, double minArea)
    {
        var bounds = Bounds2d.Empty;
        foreach (var p in localPolys) bounds = bounds.ExpandToInclude(p.Bounds);

        var segments = new List<(Vec2d A, Vec2d B)>();
        foreach (var p in localPolys) CollectRingSegments(p, segments);

        var polyIndex = new SpatialIndex2d<Polygon2d>();
        foreach (var p in localPolys) polyIndex.Insert(p.Bounds.ExpandBy(graphTol), p);
        polyIndex.Build();

        bool InUnion(Vec2d pt)
        {
            foreach (var p in polyIndex.Query(Bounds2d.FromPoint(pt)))
                if (Predicates2d.LocateInPolygon(p.Outer, p.Holes, pt, 0.0) == Location2d.Interior)
                    return true;
            return false;
        }

        var splitEdges = SplitAllSegments(segments, graphTol);
        var edgeIndex = BuildSegmentIndex(splitEdges, graphTol);
        double maxSearch = Math.Max(bounds.Diameter, 1.0);

        var kept = new List<(Vec2d A, Vec2d B)>();
        for (int i = 0; i < splitEdges.Count; i++)
        {
            var (a, b) = splitEdges[i];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= graphTol) continue;

            double mx = 0.5 * (a.X + b.X), my = 0.5 * (a.Y + b.Y);
            double nx = -dy / len, ny = dx / len;
            var mid = new Vec2d(mx, my);

            double epsLeft = SafeProbeOffset(mid, new Vec2d(nx, ny), i, splitEdges, edgeIndex, maxSearch, len, graphTol);
            double epsRight = SafeProbeOffset(mid, new Vec2d(-nx, -ny), i, splitEdges, edgeIndex, maxSearch, len, graphTol);

            bool inLeft = InUnion(new Vec2d(mx + nx * epsLeft, my + ny * epsLeft));
            bool inRight = InUnion(new Vec2d(mx - nx * epsRight, my - ny * epsRight));
            if (inLeft && !inRight) kept.Add((a, b));
            else if (inRight && !inLeft) kept.Add((b, a));
        }

        var result = AssembleBoundaryFromCoords(kept, graphTol, minArea, out bool hasUnclosed);
        if (hasUnclosed)
            throw new UnclosedBoundaryException();
        return result;
    }

    static SpatialIndex2d<int> BuildSegmentIndex(List<(Vec2d A, Vec2d B)> segments, double tol)
    {
        var idx = new SpatialIndex2d<int>();
        for (int i = 0; i < segments.Count; i++)
            idx.Insert(Bounds2d.FromPoint(segments[i].A).ExpandToInclude(segments[i].B).ExpandBy(tol), i);
        idx.Build();
        return idx;
    }

    /// <summary>
    /// Вычисляет гарантированно безопасное смещение от середины <paramref name="origin"/> вдоль единичного луча
    /// <paramref name="dir"/>: строго половина расстояния до ближайшего пересечения с любым другим атомарным ребром
    /// планарного разбиения. Не перепрыгивает через узкие полосы, зазоры или острые углы любого масштаба.
    /// </summary>
    static double SafeProbeOffset(
        Vec2d origin,
        Vec2d dir,
        int selfIndex,
        List<(Vec2d A, Vec2d B)> splitEdges,
        SpatialIndex2d<int> edgeIndex,
        double maxSearch,
        double segLen,
        double graphTol)
    {
        double minT = Math.Max(1e-15, graphTol * 0.05);
        double bestT = Math.Min(maxSearch, Math.Max(segLen, maxSearch * 0.05));

        // Ищем пересечение в окне [origin, origin + dir * bestT]. Если ни одного ребра ближе bestT нет,
        // то любая точка строго внутри (0, bestT) не пересекает границу.
        var queryBox = Bounds2d.FromPoint(origin)
            .ExpandToInclude(origin.X + dir.X * bestT, origin.Y + dir.Y * bestT)
            .ExpandBy(graphTol);

        foreach (int j in edgeIndex.Query(queryBox))
        {
            if (j == selfIndex) continue;
            var (c, d) = splitEdges[j];
            if (TryRaySegmentHit(origin, dir, c, d, minT, bestT, out double tHit) && tHit < bestT)
                bestT = tHit;
        }

        // Если в первом окне было пересечение, bestT уже точен. Половина расстояния гарантирует
        // строго внутреннее положение пробы относительно соседней грани планарного разбиения.
        return 0.5 * bestT;
    }

    static bool TryRaySegmentHit(Vec2d origin, Vec2d dir, Vec2d c, Vec2d d, double minT, double maxT, out double tHit)
    {
        double sx = d.X - c.X, sy = d.Y - c.Y;
        double denom = dir.X * sy - dir.Y * sx;
        double segLen = Math.Sqrt(sx * sx + sy * sy);
        if (segLen <= 0.0) { tHit = 0; return false; }

        double cx = c.X - origin.X, cy = c.Y - origin.Y;
        if (Math.Abs(denom) <= 1e-13 * segLen)
        {
            // Отрезок почти параллелен лучу: проверяем расстояние от прямой луча и проекции концов.
            double perpC = Math.Abs(dir.X * cy - dir.Y * cx);
            double perpD = Math.Abs(dir.X * (d.Y - origin.Y) - dir.Y * (d.X - origin.X));
            double tol = Math.Max(1e-14, segLen * 1e-11);
            if (perpC <= tol || perpD <= tol)
            {
                double tc = cx * dir.X + cy * dir.Y;
                double td = (d.X - origin.X) * dir.X + (d.Y - origin.Y) * dir.Y;
                double cand = double.PositiveInfinity;
                if (tc > minT && tc < cand) cand = tc;
                if (td > minT && td < cand) cand = td;
                if (cand <= maxT)
                {
                    tHit = cand;
                    return true;
                }
            }
            tHit = 0;
            return false;
        }

        double t = (cx * sy - cy * sx) / denom;
        double u = (cx * dir.Y - cy * dir.X) / denom;
        if (t > minT && t <= maxT && u >= -1e-12 && u <= 1.0 + 1e-12)
        {
            tHit = t;
            return true;
        }
        tHit = 0;
        return false;
    }

    static bool InAny(IReadOnlyList<Polygon2d> polys, Vec2d pt)
    {
        for (int i = 0; i < polys.Count; i++)
        {
            if (polys[i].Bounds.Contains(pt) &&
                Predicates2d.LocateInPolygon(polys[i].Outer, polys[i].Holes, pt, 0.0) == Location2d.Interior)
                return true;
        }
        return false;
    }

    static void CollectRingSegments(Polygon2d poly, List<(Vec2d A, Vec2d B)> dst)
    {
        foreach (var ring in poly.AllRings())
            for (int i = 0; i < ring.Length; i++)
                dst.Add((ring[i], ring[(i + 1) % ring.Length]));
    }

    /// <summary>Расщепляет все отрезки во всех точках взаимных пересечений, касаний и коллинеарных наложений.</summary>
    static List<(Vec2d A, Vec2d B)> SplitAllSegments(List<(Vec2d A, Vec2d B)> segments, double graphTol)
    {
        var index = BuildSegmentIndex(segments, graphTol);

        var splits = new List<double>[segments.Count];
        for (int i = 0; i < segments.Count; i++) splits[i] = [0.0, 1.0];

        static double Project(Vec2d p, Vec2d a, Vec2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            return l2 <= 0 ? 0.0 : ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2;
        }

        for (int i = 0; i < segments.Count; i++)
        {
            var (a, b) = segments[i];
            var box = Bounds2d.FromPoint(a).ExpandToInclude(b).ExpandBy(graphTol);
            foreach (int j in index.Query(box))
            {
                if (j <= i) continue;
                var (c, d) = segments[j];
                if (Predicates2d.TrySegmentProperIntersection(a, b, c, d, out double t, out double u, out _, graphTol * 0.1))
                {
                    splits[i].Add(t);
                    splits[j].Add(u);
                }
                else
                {
                    if (Predicates2d.IsPointOnSegment(c, a, b, graphTol)) splits[i].Add(Math.Clamp(Project(c, a, b), 0.0, 1.0));
                    if (Predicates2d.IsPointOnSegment(d, a, b, graphTol)) splits[i].Add(Math.Clamp(Project(d, a, b), 0.0, 1.0));
                    if (Predicates2d.IsPointOnSegment(a, c, d, graphTol)) splits[j].Add(Math.Clamp(Project(a, c, d), 0.0, 1.0));
                    if (Predicates2d.IsPointOnSegment(b, c, d, graphTol)) splits[j].Add(Math.Clamp(Project(b, c, d), 0.0, 1.0));
                }
            }
        }

        // Единое квантование вершин по graphTol гарантирует совпадение общих вершин и отсутствие дублей.
        var vertMap = new Dictionary<(long, long), Vec2d>();
        var seen = new HashSet<(long, long, long, long)>();
        var result = new List<(Vec2d A, Vec2d B)>();
        (long, long) Key(Vec2d v)
        {
            var k = ((long)Math.Round(v.X / graphTol), (long)Math.Round(v.Y / graphTol));
            if (!vertMap.ContainsKey(k)) vertMap[k] = v;
            return k;
        }

        double tol2 = graphTol * graphTol;
        for (int i = 0; i < segments.Count; i++)
        {
            var (a, b) = segments[i];
            var ts = splits[i];
            ts.Sort();
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                double t0 = ts[k], t1 = ts[k + 1];
                var p0 = new Vec2d(a.X + t0 * (b.X - a.X), a.Y + t0 * (b.Y - a.Y));
                var p1 = new Vec2d(a.X + t1 * (b.X - a.X), a.Y + t1 * (b.Y - a.Y));
                if (p0.DistanceSquaredTo(p1) <= tol2) continue;
                var k0 = Key(p0);
                var k1 = Key(p1);
                if (k0 == k1) continue;
                var uKey = (k0.Item1 < k1.Item1 || (k0.Item1 == k1.Item1 && k0.Item2 <= k1.Item2))
                    ? (k0.Item1, k0.Item2, k1.Item1, k1.Item2)
                    : (k1.Item1, k1.Item2, k0.Item1, k0.Item2);
                if (seen.Add(uKey)) result.Add((vertMap[k0], vertMap[k1]));
            }
        }
        return result;
    }

    static MultiPolygon2d AssembleBoundaryFromCoords(
        List<(Vec2d A, Vec2d B)> edges, double graphTol, double minArea, out bool hasUnclosed)
    {
        var vertMap = new Dictionary<(long, long), Vec2d>();
        var keyEdges = new List<((long X, long Y) A, (long X, long Y) B)>(edges.Count);
        (long X, long Y) Key(Vec2d v)
        {
            var k = ((long)Math.Round(v.X / graphTol), (long)Math.Round(v.Y / graphTol));
            if (!vertMap.ContainsKey(k)) vertMap[k] = v;
            return k;
        }
        foreach (var (a, b) in edges)
        {
            var ka = Key(a);
            var kb = Key(b);
            if (ka != kb) keyEdges.Add((ka, kb));
        }
        return AssemblePolygonsFromBoundary(vertMap, keyEdges, graphTol, minArea, out hasUnclosed);
    }

    /// <summary>
    /// Собирает строго замкнутые контуры из ориентированных граничных рёбер (область всегда слева).
    /// Незамкнутые цепочки никогда не замыкаются хордой — вместо этого выставляется <paramref name="hasUnclosed"/>.
    /// </summary>
    static MultiPolygon2d AssemblePolygonsFromBoundary(
        Dictionary<(long, long), Vec2d> vertMap,
        List<((long X, long Y) A, (long X, long Y) B)> edges,
        double graphTol,
        double minArea,
        out bool hasUnclosed)
    {
        hasUnclosed = false;
        if (edges.Count == 0) return MultiPolygon2d.Empty;

        var outgoing = new Dictionary<(long, long), List<int>>();
        for (int i = 0; i < edges.Count; i++)
        {
            if (!outgoing.TryGetValue(edges[i].A, out var list))
                outgoing[edges[i].A] = list = [];
            list.Add(i);
        }

        var used = new bool[edges.Count];
        var loops = new List<Vec2d[]>();
        for (int start = 0; start < edges.Count; start++)
        {
            if (used[start]) continue;
            var loop = new List<Vec2d>();
            var startKey = edges[start].A;
            int current = start;
            bool closed = false;
            for (int guard = 0; guard <= edges.Count; guard++)
            {
                used[current] = true;
                var (ka, kb) = edges[current];
                loop.Add(vertMap[ka]);
                if (kb == startKey) { closed = true; break; }
                if (!outgoing.TryGetValue(kb, out var candidates)) break;

                int next = -1;
                double bestAngle = double.NegativeInfinity;
                var pa = vertMap[ka];
                var pb = vertMap[kb];
                double du = pb.X - pa.X, dv = pb.Y - pa.Y;
                foreach (int k in candidates)
                {
                    if (used[k]) continue;
                    var pc = vertMap[edges[k].B];
                    double eu = pc.X - pb.X, ev = pc.Y - pb.Y;
                    double angle = Math.Atan2(du * ev - dv * eu, du * eu + dv * ev);
                    if (angle > bestAngle) { bestAngle = angle; next = k; }
                }
                if (next < 0) break;
                current = next;
            }
            if (!closed)
            {
                hasUnclosed = true;
                continue;
            }
            var clean = PolygonOps2d.DedupRing(loop, graphTol, removeCollinear: true);
            if (clean.Length >= 3) loops.Add(clean);
        }

        var outers = new List<(Vec2d[] Ring, Bounds2d Bounds, double Area)>();
        var holes = new List<(Vec2d[] Ring, Bounds2d Bounds)>();
        foreach (var l in loops)
        {
            double a = PolygonOps2d.SignedArea(l);
            var b = Bounds2d.FromPoints(l);
            if (a > minArea) outers.Add((l, b, a));
            else if (a < -minArea) holes.Add((l, b));
        }

        if (outers.Count == 0) return MultiPolygon2d.Empty;

        var outerIdx = new SpatialIndex2d<int>();
        for (int i = 0; i < outers.Count; i++) outerIdx.Insert(outers[i].Bounds.ExpandBy(graphTol), i);
        outerIdx.Build();

        var holeLists = outers.Select(_ => new List<Vec2d[]>()).ToArray();
        foreach (var (holeRing, holeBounds) in holes)
        {
            var probe = holeRing[0];
            int owner = -1;
            double minOwnerArea = double.PositiveInfinity;
            foreach (int oi in outerIdx.Query(holeBounds.ExpandBy(graphTol)))
            {
                if (outers[oi].Area >= minOwnerArea) continue;
                var loc = Predicates2d.LocateInRing(outers[oi].Ring, probe, graphTol);
                if (loc == Location2d.Interior ||
                    (loc == Location2d.Boundary && holeRing.Any(v => Predicates2d.LocateInRing(outers[oi].Ring, v, graphTol) == Location2d.Interior)))
                {
                    minOwnerArea = outers[oi].Area;
                    owner = oi;
                }
            }
            if (owner >= 0) holeLists[owner].Add(holeRing);
        }

        var result = new List<Polygon2d>(outers.Count);
        for (int i = 0; i < outers.Count; i++)
            result.Add(new Polygon2d(outers[i].Ring, holeLists[i].ToArray()));
        return new MultiPolygon2d(result);
    }

    static MultiPolygon2d ShiftBackMulti(MultiPolygon2d multi, double ox, double oy)
    {
        if (multi.IsEmpty) return multi;
        return new MultiPolygon2d(multi.Polygons.Select(p => p.Shifted(ox, oy)).ToArray());
    }
}
