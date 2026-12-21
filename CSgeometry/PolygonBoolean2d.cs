namespace CSgeometry;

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
    /// Использует быстрый путь взаимного уничтожения противоположных общих рёбер для неперекрывающихся КЭ,
    /// с автоматическим переходом на полное планарное разбиение при обнаружении перекрытий.
    /// </summary>
    public static MultiPolygon2d UnaryUnion(IReadOnlyList<Polygon2d> polygons, double snap = 1e-4, double minArea = 1e-10)
    {
        var nonEmpty = polygons.Where(p => !p.IsEmpty).ToList();
        if (nonEmpty.Count == 0) return MultiPolygon2d.Empty;
        if (nonEmpty.Count == 1) return new MultiPolygon2d(nonEmpty);

        // Сдвиг к общему центру
        var totalBounds = Bounds2d.Empty;
        foreach (var p in nonEmpty) totalBounds = totalBounds.ExpandToInclude(p.Bounds);
        double ox = totalBounds.CenterX, oy = totalBounds.CenterY;

        // Быстрый путь: для смежных неперекрывающихся КЭ (типичный SLD-файл на тысячи элементов)
        // внутренние противоположные рёбра взаимно уничтожаются за O(E log E).
        if (TryFastDisjointUnion(nonEmpty, ox, oy, snap, minArea, out var fastResult))
            return fastResult;

        // Общий путь: полное планарное разбиение всех рёбер с расщеплением в пересечениях.
        var shifted = nonEmpty.Select(p => p.Shifted(-ox, -oy)).ToList();
        var merged = UnionPlanar(shifted, Math.Min(snap, 1e-6), minArea);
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
        var shifted = raw.Shifted(-ox, -oy);
        var fixedLocal = UnionPlanar([shifted], snap, minArea);
        if (fixedLocal.IsEmpty) return null;
        var best = fixedLocal.Largest();
        return best is null ? null : best.Shifted(ox, oy);
    }

    // ────────────────────────── Быстрый путь для смежных КЭ SLD ──────────────────────────

    static bool TryFastDisjointUnion(
        List<Polygon2d> polygons, double ox, double oy, double snap, double minArea, out MultiPolygon2d result)
    {
        result = MultiPolygon2d.Empty;

        // 1. Проверяем через STR-индекс отсутствие внутренних перекрытий (только граничное касание).
        var index = new SpatialIndex2d<Polygon2d>();
        var localPolys = new List<Polygon2d>(polygons.Count);
        foreach (var p in polygons)
        {
            var lp = p.Shifted(-ox, -oy);
            localPolys.Add(lp);
            index.Insert(lp.Bounds.ExpandBy(snap), lp);
        }
        index.Build();

        // Для быстрого пути важно отсутствие частичных перекрытий (иначе рёбра нужно расщеплять в точках пересечения).
        // Быстрая проверка на точное совпадение рёбер с противоположными направлениями.
        var edgeCounts = new Dictionary<(long X0, long Y0, long X1, long Y1), int>();
        var vertMap = new Dictionary<(long, long), Vec2d>();
        var allEdges = new List<((long X, long Y) A, (long X, long Y) B)>();

        (long X, long Y) Key(Vec2d v)
        {
            var k = ((long)Math.Round(v.X / snap), (long)Math.Round(v.Y / snap));
            if (!vertMap.ContainsKey(k)) vertMap[k] = v;
            return k;
        }

        // Проверяем, нет ли T-стыков или пересечений между рёбрами через индекс рёбер.
        var segList = new List<(Vec2d A, Vec2d B, int PolyIdx)>();
        var segIndex = new SpatialIndex2d<int>();
        for (int pi = 0; pi < localPolys.Count; pi++)
        {
            var lp = localPolys[pi];
            // Ориентируем локальный полигон: внешний CCW, отверстия CW.
            var norm = new Polygon2d(lp.Outer, lp.Holes, normalizeOrientation: true);
            foreach (var ring in norm.AllRings())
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
                    segIndex.Insert(Bounds2d.FromPoint(a).ExpandToInclude(b).ExpandBy(snap), segId);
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
            var box = Bounds2d.FromPoint(probe).ExpandBy(snap);
            foreach (var other in index.Query(box))
            {
                if (ReferenceEquals(p, other)) continue;
                if (Predicates2d.LocateInPolygon(other.Outer, other.Holes, probe, snap) == Location2d.Interior)
                    return false;
            }
        }

        // Если два полигона имеют строго пересекающиеся рёбра или одинаково направленное ребро (перекрытие) — переходим в общий путь.
        foreach (var kv in edgeCounts)
            if (kv.Value > 1) return false;

        for (int i = 0; i < segList.Count; i++)
        {
            var s1 = segList[i];
            var box = Bounds2d.FromPoint(s1.A).ExpandToInclude(s1.B).ExpandBy(snap);
            foreach (int j in segIndex.Query(box))
            {
                if (j <= i) continue;
                var s2 = segList[j];
                if (s1.PolyIdx == s2.PolyIdx) continue;
                if (Predicates2d.TrySegmentProperIntersection(s1.A, s1.B, s2.A, s2.B, out _, out _, out _, snap))
                    return false;
                // Проверка T-стыка (вершина одного ребра строго внутри другого).
                if (IsInteriorOnSegment(s1.A, s2.A, s2.B, snap) ||
                    IsInteriorOnSegment(s1.B, s2.A, s2.B, snap) ||
                    IsInteriorOnSegment(s2.A, s1.A, s1.B, snap) ||
                    IsInteriorOnSegment(s2.B, s1.A, s1.B, snap))
                    return false;
            }
        }

        // Взаимно уничтожаем пары противоположных рёбер (a->b и b->a).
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

        var localResult = AssemblePolygonsFromBoundary(vertMap, boundary, snap, minArea);
        if (Math.Abs(localResult.Area - sumInputArea) > Math.Max(1e-6, 1e-5 * sumInputArea))
            return false;

        result = ShiftBackMulti(localResult, ox, oy);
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

        var localA = setA.Select(p => p.Shifted(-ox, -oy)).ToList();
        var localB = setB.Select(p => p.Shifted(-ox, -oy)).ToList();

        var segments = new List<(Vec2d A, Vec2d B)>();
        foreach (var p in localA) CollectRingSegments(p, segments);
        foreach (var p in localB) CollectRingSegments(p, segments);

        var splitEdges = SplitAllSegments(segments, snap);
        var kept = new List<(Vec2d A, Vec2d B)>();

        // Классифицируем каждое атомарное ребро по малым пробам слева и справа от середины.
        var allA = localA;
        var allB = localB;
        foreach (var (a, b) in splitEdges)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= snap) continue;
            double eps = Math.Min(Math.Max(snap * 4.0, 1e-7 * Math.Max(1.0, bounds.Diameter)), 0.1 * len);
            double mx = 0.5 * (a.X + b.X), my = 0.5 * (a.Y + b.Y);
            double nx = -dy / len, ny = dx / len;
            var leftPt = new Vec2d(mx + nx * eps, my + ny * eps);
            var rightPt = new Vec2d(mx - nx * eps, my - ny * eps);

            bool inLeft = isUnion
                ? InAny(allA, leftPt, 0.0) || InAny(allB, leftPt, 0.0)
                : InAny(allA, leftPt, 0.0) && InAny(allB, leftPt, 0.0);
            bool inRight = isUnion
                ? InAny(allA, rightPt, 0.0) || InAny(allB, rightPt, 0.0)
                : InAny(allA, rightPt, 0.0) && InAny(allB, rightPt, 0.0);

            if (inLeft && !inRight) kept.Add((a, b));
            else if (inRight && !inLeft) kept.Add((b, a));
        }

        var localResult = AssembleBoundaryFromCoords(kept, snap, minArea);
        return ShiftBackMulti(localResult, ox, oy);
    }

    static MultiPolygon2d UnionPlanar(IReadOnlyList<Polygon2d> localPolys, double snap, double minArea)
    {
        var bounds = Bounds2d.Empty;
        foreach (var p in localPolys) bounds = bounds.ExpandToInclude(p.Bounds);

        var segments = new List<(Vec2d A, Vec2d B)>();
        foreach (var p in localPolys) CollectRingSegments(p, segments);

        var index = new SpatialIndex2d<Polygon2d>();
        foreach (var p in localPolys) index.Insert(p.Bounds.ExpandBy(snap), p);
        index.Build();

        bool InUnion(Vec2d pt)
        {
            foreach (var p in index.Query(Bounds2d.FromPoint(pt)))
                if (Predicates2d.LocateInPolygon(p.Outer, p.Holes, pt, 0.0) == Location2d.Interior)
                    return true;
            return false;
        }

        var splitEdges = SplitAllSegments(segments, snap);
        var kept = new List<(Vec2d A, Vec2d B)>();
        foreach (var (a, b) in splitEdges)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= snap) continue;
            double eps = Math.Min(Math.Max(snap * 4.0, 1e-7 * Math.Max(1.0, bounds.Diameter)), 0.1 * len);
            double mx = 0.5 * (a.X + b.X), my = 0.5 * (a.Y + b.Y);
            double nx = -dy / len, ny = dx / len;
            bool inLeft = InUnion(new Vec2d(mx + nx * eps, my + ny * eps));
            bool inRight = InUnion(new Vec2d(mx - nx * eps, my - ny * eps));
            if (inLeft && !inRight) kept.Add((a, b));
            else if (inRight && !inLeft) kept.Add((b, a));
        }

        return AssembleBoundaryFromCoords(kept, snap, minArea);
    }

    static bool InAny(IReadOnlyList<Polygon2d> polys, Vec2d pt, double tol)
    {
        for (int i = 0; i < polys.Count; i++)
        {
            if (polys[i].Bounds.Contains(pt, tol) &&
                Predicates2d.LocateInPolygon(polys[i].Outer, polys[i].Holes, pt, tol) == Location2d.Interior)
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
    static List<(Vec2d A, Vec2d B)> SplitAllSegments(List<(Vec2d A, Vec2d B)> segments, double snap)
    {
        var index = new SpatialIndex2d<int>();
        for (int i = 0; i < segments.Count; i++)
            index.Insert(Bounds2d.FromPoint(segments[i].A).ExpandToInclude(segments[i].B).ExpandBy(snap), i);
        index.Build();

        var splits = new List<double>[segments.Count];
        for (int i = 0; i < segments.Count; i++) splits[i] = [0.0, 1.0];

        double Project(Vec2d p, Vec2d a, Vec2d b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double l2 = dx * dx + dy * dy;
            return l2 <= 0 ? 0.0 : ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2;
        }

        for (int i = 0; i < segments.Count; i++)
        {
            var (a, b) = segments[i];
            var box = Bounds2d.FromPoint(a).ExpandToInclude(b).ExpandBy(snap);
            foreach (int j in index.Query(box))
            {
                if (j <= i) continue;
                var (c, d) = segments[j];
                if (Predicates2d.TrySegmentProperIntersection(a, b, c, d, out double t, out double u, out _, snap * 0.1))
                {
                    splits[i].Add(t);
                    splits[j].Add(u);
                }
                else
                {
                    // Касания вершина-ребро и коллинеарные перекрытия
                    if (Predicates2d.IsPointOnSegment(c, a, b, snap)) splits[i].Add(Math.Clamp(Project(c, a, b), 0.0, 1.0));
                    if (Predicates2d.IsPointOnSegment(d, a, b, snap)) splits[i].Add(Math.Clamp(Project(d, a, b), 0.0, 1.0));
                    if (Predicates2d.IsPointOnSegment(a, c, d, snap)) splits[j].Add(Math.Clamp(Project(a, c, d), 0.0, 1.0));
                    if (Predicates2d.IsPointOnSegment(b, c, d, snap)) splits[j].Add(Math.Clamp(Project(b, c, d), 0.0, 1.0));
                }
            }
        }

        // Квантуем и дедуплицируем неориентированные атомарные сегменты.
        var seen = new HashSet<(long, long, long, long)>();
        var result = new List<(Vec2d A, Vec2d B)>();
        (long, long) Key(Vec2d v) => ((long)Math.Round(v.X / snap), (long)Math.Round(v.Y / snap));

        for (int i = 0; i < segments.Count; i++)
        {
            var (a, b) = segments[i];
            var ts = splits[i];
            ts.Sort();
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                double t0 = ts[k], t1 = ts[k + 1];
                if (t1 - t0 <= 1e-12) continue;
                var p0 = new Vec2d(a.X + t0 * (b.X - a.X), a.Y + t0 * (b.Y - a.Y));
                var p1 = new Vec2d(a.X + t1 * (b.X - a.X), a.Y + t1 * (b.Y - a.Y));
                var k0 = Key(p0);
                var k1 = Key(p1);
                if (k0 == k1) continue;
                var uKey = (k0.Item1 < k1.Item1 || (k0.Item1 == k1.Item1 && k0.Item2 <= k1.Item2))
                    ? (k0.Item1, k0.Item2, k1.Item1, k1.Item2)
                    : (k1.Item1, k1.Item2, k0.Item1, k0.Item2);
                if (seen.Add(uKey)) result.Add((p0, p1));
            }
        }
        return result;
    }

    static MultiPolygon2d AssembleBoundaryFromCoords(List<(Vec2d A, Vec2d B)> edges, double snap, double minArea)
    {
        var vertMap = new Dictionary<(long, long), Vec2d>();
        var keyEdges = new List<((long X, long Y) A, (long X, long Y) B)>(edges.Count);
        (long X, long Y) Key(Vec2d v)
        {
            var k = ((long)Math.Round(v.X / snap), (long)Math.Round(v.Y / snap));
            if (!vertMap.ContainsKey(k)) vertMap[k] = v;
            return k;
        }
        foreach (var (a, b) in edges)
        {
            var ka = Key(a);
            var kb = Key(b);
            if (ka != kb) keyEdges.Add((ka, kb));
        }
        return AssemblePolygonsFromBoundary(vertMap, keyEdges, snap, minArea);
    }

    /// <summary>
    /// Собирает замкнутые контуры из ориентированных граничных рёбер (область всегда слева).
    /// При касании вершин выбирается самый **правый** поворот от обратного вектора (т. е. самый резкий левый
    /// обход по внутренней границе области — не сливает внешние кольца, касающиеся в одной точке, в одно!).
    /// </summary>
    static MultiPolygon2d AssemblePolygonsFromBoundary(
        Dictionary<(long, long), Vec2d> vertMap,
        List<((long X, long Y) A, (long X, long Y) B)> edges,
        double snap,
        double minArea)
    {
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
            for (int guard = 0; guard <= edges.Count; guard++)
            {
                used[current] = true;
                var (ka, kb) = edges[current];
                loop.Add(vertMap[ka]);
                if (kb == startKey) break;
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
                    // Угол поворота налево от входящего направления (больше => более резкий поворот влево =>
                    // оставляет минимальную область слева, разделяя касающиеся в вершине полигоны!).
                    double angle = Math.Atan2(du * ev - dv * eu, du * eu + dv * ev);
                    if (angle > bestAngle) { bestAngle = angle; next = k; }
                }
                if (next < 0) break;
                current = next;
            }
            var clean = PolygonOps2d.DedupRing(loop, snap, removeCollinear: true);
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

        // Строим STR-индекс внешних контуров для быстрого назначения отверстий.
        var outerIdx = new SpatialIndex2d<int>();
        for (int i = 0; i < outers.Count; i++) outerIdx.Insert(outers[i].Bounds.ExpandBy(snap), i);
        outerIdx.Build();

        var holeLists = outers.Select(_ => new List<Vec2d[]>()).ToArray();
        foreach (var (holeRing, holeBounds) in holes)
        {
            var probe = holeRing[0];
            int owner = -1;
            double minOwnerArea = double.PositiveInfinity;
            foreach (int oi in outerIdx.Query(holeBounds.ExpandBy(snap)))
            {
                if (outers[oi].Area >= minOwnerArea) continue;
                var loc = Predicates2d.LocateInRing(outers[oi].Ring, probe, snap);
                if (loc == Location2d.Interior ||
                    (loc == Location2d.Boundary && holeRing.Any(v => Predicates2d.LocateInRing(outers[oi].Ring, v, snap) == Location2d.Interior)))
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
