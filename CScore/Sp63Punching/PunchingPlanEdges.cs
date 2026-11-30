namespace CScore.Sp63Punching;

/// <summary>
/// Результат отбора краёв и отверстий плиты у узла: края (не более двух, с соседних сторон), отверстия (обход против
/// часовой стрелки), индексы петель-отверстий во входном списке и число отброшенных участков края.
/// </summary>
public sealed record PunchingPlanEdgesResult(IReadOnlyList<PunchingSlabEdge> Edges, IReadOnlyList<PunchingHole> Holes,
    IReadOnlyList<int> HoleLoops, int SkippedEdges);

/// <summary>
/// Края и отверстия плиты по её петлям в осях узла — общий отбор для поиска узлов по МКЭ-схеме и для импорта плана из DXF.
/// </summary>
public static class PunchingPlanEdges
{
    /// <summary>
    /// Отбор по петлям в осях узла: петля против часовой стрелки — внешний контур (его участки — кандидаты в края),
    /// по часовой — отверстие. Край учитывается ближе <paramref name="edgeInfluence"/>·h0 к площади, отверстие — ближе
    /// <paramref name="holeInfluence"/>·h; с капителью пределы шире (у колонны — от её грани, за капителью — от грани
    /// капители). Краёв не больше двух, с соседних сторон; у стены — только со сторон, допустимых п. 6.3.8.
    /// </summary>
    public static PunchingPlanEdgesResult Find(IReadOnlyList<IReadOnlyList<PlanPoint>> loops, PunchingLoadArea area,
        PunchingWall? wall, PunchingCapital? capital, double h, double h0, double edgeInfluence, double holeInfluence)
    {
        var areaPoly = PunchingContourBuilder.AreaPolygon(area);
        // Внутренняя точка площади: у стены — центр площадки передачи нагрузки (край может проходить через начало осей).
        var inner = wall is { } jw ? PunchingWallGeometry.LoadCenter(jw) : default;
        var holes = new List<PunchingHole>();
        var holeLoops = new List<int>();
        var candidates = new List<(PunchingSlabEdge Edge, double Dist)>();
        double edgeLimit = edgeInfluence * h0, holeLimit = holeInfluence * h;
        if (capital is { } cap)
        {
            // С капителью: у колонны — 6(h + hc), за капителью — от её грани; ядро решает по каждой проверке.
            double overhang = PunchingContourBuilder.AreaPolygon(cap.Area).Max(p => Math.Max(Math.Abs(p.X + cap.Offset.X), Math.Abs(p.Y + cap.Offset.Y)));
            edgeLimit = Math.Max(edgeLimit, edgeInfluence * h0 + overhang);
            holeLimit = Math.Max(holeInfluence * (h + cap.Hc), holeInfluence * h + overhang);
        }
        for (int li = 0; li < loops.Count; li++)
        {
            var loop = loops[li];
            if (loop.Count < 3) continue;
            double sa = SignedArea(loop);
            if (sa < 0)
            {
                if (PolygonDistance(areaPoly, loop) < holeLimit)
                {
                    holes.Add(new PunchingHole(Enumerable.Reverse(loop).ToList()));
                    holeLoops.Add(li);
                }
                continue;
            }
            foreach (var (a, b) in MergeCollinear(loop))
            {
                double dist = SegmentPolygonDistance(a, b, areaPoly);
                if (dist >= edgeLimit) continue;
                var dir = (b - a).Normalized();
                var inward = new PlanPoint(-dir.Y, dir.X);
                var edge = new PunchingSlabEdge(a, inward);
                if (edge.SignedDistance(inner) <= 0) continue;
                // У стены края — только со сторон, где их допускает п. 6.3.8: у торца — за торцом и вдоль стены,
                // у угла — снаружи (с прочих сторон край отделён стеной и на контур не влияет).
                if (wall is { } w && !WallEdgeSide(w, SideOf(edge.InwardNormal))) continue;
                candidates.Add((edge, dist));
            }
        }

        var chosen = new List<PunchingSlabEdge>();
        var sides = new List<PlanPoint>();
        int skipped = 0;
        foreach (var (edge, _) in candidates.OrderBy(x => x.Dist))
        {
            var side = SideOf(edge.InwardNormal);
            if (chosen.Count >= 2 || sides.Any(s => s.Dot(side) > 0.5 || s.Dot(side) < -0.5)) { skipped++; continue; }
            chosen.Add(edge);
            sides.Add(side);
        }
        return new PunchingPlanEdgesResult(chosen, holes, holeLoops, skipped);
    }

    /// <summary>Край с этой стороны узла стены учитывается: у торца — кроме −x (за стеной), у угла — только −x и −y.</summary>
    public static bool WallEdgeSide(PunchingWall wall, PlanPoint side)
        => wall.Kind == PunchingWallKind.End ? side.X > -0.5 : side.X < -0.5 || side.Y < -0.5;

    /// <summary>Сторона площади (±x, ±y), на которой лежит край с внутренней нормалью <paramref name="inward"/>.</summary>
    public static PlanPoint SideOf(PlanPoint inward)
    {
        var o = new PlanPoint(-inward.X, -inward.Y);
        return Math.Abs(o.X) >= Math.Abs(o.Y) ? new PlanPoint(Math.Sign(o.X), 0) : new PlanPoint(0, Math.Sign(o.Y));
    }

    /// <summary>Площадь многоугольника со знаком: &gt; 0 — обход против часовой стрелки.</summary>
    public static double SignedArea(IReadOnlyList<PlanPoint> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++) a += p[i].Cross(p[(i + 1) % p.Count]);
        return a / 2;
    }

    /// <summary>Отрезки петли с объединением соседних почти коллинеарных (отклонение до 2°).</summary>
    public static List<(PlanPoint A, PlanPoint B)> MergeCollinear(IReadOnlyList<PlanPoint> loop)
    {
        int m = loop.Count;
        var segs = Enumerable.Range(0, m).Select(i => (A: loop[i], B: loop[(i + 1) % m]))
            .Where(s => (s.B - s.A).Length > 1e-9).ToList();
        if (segs.Count == 0) return [];
        double cosTol = Math.Cos(2 * Math.PI / 180);
        bool Same((PlanPoint A, PlanPoint B) p, (PlanPoint A, PlanPoint B) q) =>
            (p.B - p.A).Normalized().Dot((q.B - q.A).Normalized()) >= cosTol;
        // Начать с излома, чтобы прямой участок не разрезался на стыке начала петли.
        int start = Enumerable.Range(0, segs.Count).FirstOrDefault(i => !Same(segs[(i - 1 + segs.Count) % segs.Count], segs[i]), 0);
        var result = new List<(PlanPoint, PlanPoint)>();
        var cur = segs[start];
        for (int k = 1; k <= segs.Count; k++)
        {
            var s = segs[(start + k) % segs.Count];
            if (k < segs.Count && Same(cur, s)) { cur = (cur.A, s.B); continue; }
            result.Add(cur);
            cur = s;
        }
        return result;
    }

    /// <summary>Точка внутри выпуклого многоугольника (против часовой) или на границе в допуске.</summary>
    public static bool ContainsConvex(IReadOnlyList<PlanPoint> poly, PlanPoint q, double tol)
    {
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var d = poly[(i + 1) % poly.Count] - a;
            double len = d.Length;
            if (len < 1e-15) continue;
            if (d.Cross(q - a) / len < -tol) return false;
        }
        return true;
    }

    /// <summary>Расстояние от точки до отрезка.</summary>
    public static double PointSegment(PlanPoint p, PlanPoint a, PlanPoint b)
    {
        var ab = b - a;
        double l2 = ab.Dot(ab);
        double t = l2 > 0 ? Math.Clamp((p - a).Dot(ab) / l2, 0, 1) : 0;
        return (p - (a + t * ab)).Length;
    }

    static bool SegmentsCross(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint d)
    {
        double d1 = (b - a).Cross(c - a), d2 = (b - a).Cross(d - a), d3 = (d - c).Cross(a - c), d4 = (d - c).Cross(b - c);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    /// <summary>Расстояние от отрезка до выпуклого многоугольника (0 — касается или пересекает).</summary>
    public static double SegmentPolygonDistance(PlanPoint a, PlanPoint b, IReadOnlyList<PlanPoint> poly)
    {
        if (ContainsConvex(poly, a, 0) || ContainsConvex(poly, b, 0)) return 0;
        double d = double.MaxValue;
        for (int i = 0; i < poly.Count; i++)
        {
            var p = poly[i]; var q = poly[(i + 1) % poly.Count];
            if (SegmentsCross(a, b, p, q)) return 0;
            d = Math.Min(d, Math.Min(PointSegment(p, a, b), Math.Min(PointSegment(a, p, q), PointSegment(b, p, q))));
        }
        return d;
    }

    /// <summary>Расстояние от выпуклой площади до контура <paramref name="other"/> (по его сторонам).</summary>
    public static double PolygonDistance(IReadOnlyList<PlanPoint> area, IReadOnlyList<PlanPoint> other)
    {
        double d = double.MaxValue;
        for (int j = 0; j < other.Count; j++)
            d = Math.Min(d, SegmentPolygonDistance(other[j], other[(j + 1) % other.Count], area));
        return d;
    }
}
