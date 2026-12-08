using CScore.Fem;
using CScore.Fem.Loads;
using CScore.Planar;
using CSlimit.Geometry;
using CSlimit.Plates;

namespace OpenCS.Services.Limit;

/// <summary>Отрезок опоры в осях плиты: шарнир (w = 0) или защемление (ещё и поворот вокруг оси отрезка).</summary>
internal readonly record struct FemLimitSupportSegment(Pt A, Pt B, bool Clamped, string Source);

internal sealed class FemLimitSupportSet
{
    public List<FemLimitSupportSegment> Segments { get; } = [];
}

public static partial class FemPlateLimitModelBuilder
{
    /// <summary>Полуширина жёсткой полосы, которой моделируется защемлённая линия внутри плиты, м.</summary>
    const double ClampStripHalfWidth = 5e-4;

    static FemLimitPlate Supports(FemLimitSchemaData data, FemLimitPlate plate, List<FemMember> parts,
        Dictionary<int, PlanarRegion> regions, FemLimitSupportSet set)
    {
        var d = plate.Diagnostics;
        var n = plate.Frame.LocalZ;
        var partTags = parts.Select(m => m.ElemTag).ToHashSet(StringComparer.Ordinal);
        bool InPlane(PlanarVector3 g) => Math.Abs(plate.Offset(g)) <= Tol;

        // 1. Линейные связи граней и линий своих КонЭ.
        var elastic = new List<string>();
        foreach (var s in data.LineSupports.Where(s => partTags.Contains(s.MemberTag)))
        {
            var a = new PlanarVector3(s.X1, s.Y1, s.Z1);
            var b = new PlanarVector3(s.X2, s.Y2, s.Z2);
            if (!InPlane(a) || !InPlane(b)) continue;
            if (!TranslationFixed(s.Mask, n))
            {
                if (s.Stiffnesses.Any(k => k != 0)) elastic.Add($"{s.MemberTag}#{s.StartVertex}");
                continue;
            }
            var t = (b - a).Normalize();
            set.Segments.Add(new(plate.ToLocal(a), plate.ToLocal(b), RotationFixed(s.Mask, t), $"линейная связь «{s.MemberTag}»"));
        }
        if (elastic.Count > 0)
            d.Add(new("limit_elastic_edge_ignored",
                $"Упругие линейные связи без закрепления по нормали не учитываются (оценка с запасом): {FemLoadTargets.Sample(elastic)}.", false));

        // 2. Стены, пересекающие плоскость плиты.
        foreach (var w in data.Members.Where(m => m.Kind == "wall" && m.PlanarRegionId is int id && regions.ContainsKey(id)))
        {
            var r = regions[w.PlanarRegionId!.Value];
            var loop = OpenLoop(r.RequireHull()).Select(q =>
            {
                var g = PlanarBoundaryFrameConverter.ToGlobalPoint(r.Frame, q);
                var l = plate.ToLocal(g);
                return new PlanarVector3(l.X, l.Y, plate.Offset(g));
            }).ToList();
            if (PlanarWallTraces.IntersectWithPlane(loop, Tol) is { } seg)
                set.Segments.Add(new(new Pt(seg.A.U, seg.A.V), new Pt(seg.B.U, seg.B.V), false, $"стена «{w.ElemTag}»"));
        }

        // 3. Разметка краёв: участки контуров, лежащие на отрезках опор; остальные отрезки — внутри плиты.
        var outer = SplitLoop(plate.Model.Outer.Points, set.Segments);
        var holes = plate.Model.Holes.Select(h => SplitLoop(h.Points, set.Segments)).ToList();
        var model = new PlateLimitModel
        {
            Outer = outer, Holes = holes, Moments = plate.Model.Moments,
        };
        foreach (var s in set.Segments.Where(s => !OnLoops(s, plate.Model)))
        {
            if (!s.Clamped) model.Walls.Add(new WallTrace(s.A, s.B));
            else model.Columns.Add(new ColumnTrace(Strip(s.A, s.B, ClampStripHalfWidth)));
        }

        // 4. Колонны — следы стержней, входящих в плиту (случай А примыканий); рёбра (случай Б) не учитываются.
        var options = new RigidJunctionOptions(data.JunctionAngleDeg, Tol);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var assumed = new List<string>();
        var ribs = new List<string>();
        var byTag = data.Members.GroupBy(m => m.ElemTag, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var r = regions[part.PlanarRegionId!.Value];
            RigidJunctionTraceSet traces;
            try { traces = FemRigidJunctions.Build(r, data.Nodes, data.Members, data.SectionOutline, options); }
            catch (InvalidOperationException ex) { d.Add(new("limit_column_trace", $"Следы колонн плиты «{part.ElemTag}»: {ex.Message}", false)); continue; }
            foreach (var trace in traces.Traces)
            {
                if (trace.Case != RigidJunctionCase.Column) { ribs.AddRange(trace.MemberTags); continue; }
                string key = trace.MasterNodeTag ?? string.Join(",", trace.MemberTags);
                if (!seen.Add(key)) continue;
                foreach (var piece in trace.Pieces)
                {
                    var poly = piece.Select(q => plate.ToLocal(PlanarBoundaryFrameConverter.ToGlobalPoint(r.Frame, new PlanarVector3(q.U, q.V, 0)))).ToList();
                    if (Math.Abs(Geom2D.SignedArea(poly)) > 1e-10) model.Columns.Add(new ColumnTrace(poly));
                }
                assumed.AddRange(trace.MemberTags.Where(t => byTag.TryGetValue(t, out var m)
                    && (m.CrossSectionId is not int sid || data.SectionOutline(sid) == null)));
            }
        }
        if (assumed.Count > 0)
            d.Add(new("limit_column_assumed_outline",
                $"У колонн нет сечения с контуром — след принят квадратом {FemRigidJunctions.AssumedOutlineSideM * 100:0} × {FemRigidJunctions.AssumedOutlineSideM * 100:0} см; задайте сечение: от размера следа зависит λ. {FemLoadTargets.Sample(assumed.Distinct().ToList())}.",
                false, assumed.Distinct().ToArray()));
        if (ribs.Count > 0)
            d.Add(new("limit_ribs_ignored", $"Рёбра (стержни в плоскости плиты) не учтены — λ для плиты без рёбер: {FemLoadTargets.Sample(ribs.Distinct().ToList())}.",
                false, ribs.Distinct().ToArray()));

        // 5. Точечные опоры: узлы схемы и узлы сетки в плите с закреплённым перемещением по нормали.
        var points = new List<Pt>();
        bool rotations = false;
        void AddPoint(PlanarVector3 g, int mask)
        {
            if (!InPlane(g) || !TranslationFixed(mask, n)) return;
            var q = plate.ToLocal(g);
            if (!plate.Contains(q, Tol) || model.Columns.Any(c => Geom2D.InsideOrOn(q, c.Polygon, Tol))) return;
            if (points.Any(x => (x - q).Length <= Tol)) return;
            points.Add(q);
            rotations |= (mask & 0b111000) != 0;
        }
        foreach (var node in data.Nodes.Where(x => x.DofMask != 0)) AddPoint(new PlanarVector3(node.X, node.Y, node.Z), node.DofMask);
        var meshNodes = data.MeshNodes.GroupBy(x => x.NodeTag, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var s in data.MeshSupports.Where(s => !(s.Origin ?? "").StartsWith(FemLineSupportResolver.OriginPrefix, StringComparison.Ordinal)))
            if (meshNodes.TryGetValue(s.NodeTag, out var mn)) AddPoint(new PlanarVector3(mn.X, mn.Y, mn.Z), s.Mask);
        model.PointSupports.AddRange(points);
        if (rotations)
            d.Add(new("limit_point_rotation_ignored", "Закреплённые повороты точечных опор не учитываются (оценка с запасом).", false));

        // 6. Пружины в узлах плиты — не учитываются; если других опор нет — упругое основание.
        int springs = data.Springs.Count(s => meshNodes.TryGetValue(s.NodeTag, out var mn)
            && InPlane(new PlanarVector3(mn.X, mn.Y, mn.Z)) && plate.Contains(plate.ToLocal(new PlanarVector3(mn.X, mn.Y, mn.Z)), Tol));
        bool supported = model.Outer.Edges.Any(e => e != EdgeSupport.Free) || model.Holes.Any(h => h.Edges.Any(e => e != EdgeSupport.Free))
            || model.Walls.Count > 0 || model.Columns.Count > 0 || model.PointSupports.Count > 0;
        if (springs > 0 && !supported)
            d.Add(new("limit_elastic_foundation", $"Плита «{plate.Tag}» опирается только на пружины ({springs}) — МПР для плиты на упругом основании не применим.", true));
        else if (springs > 0)
            d.Add(new("limit_springs_ignored", $"Пружины в узлах плиты ({springs}) не учитываются (оценка с запасом).", false));

        var result = new FemLimitPlate
        {
            Tag = plate.Tag, MemberTags = plate.MemberTags, Frame = plate.Frame, Down = plate.Down, Model = model, Area = plate.Area,
        };
        result.Diagnostics.AddRange(d);
        return result;
    }

    /// <summary>Перемещение по направлению <paramref name="dir"/> закреплено маской (биты 0–2: X, Y, Z).</summary>
    public static bool TranslationFixed(int mask, PlanarVector3 dir) => Covered(mask, 0, dir);

    /// <summary>Поворот вокруг оси <paramref name="axis"/> закреплён маской (биты 3–5: UX, UY, UZ).</summary>
    public static bool RotationFixed(int mask, PlanarVector3 axis) => Covered(mask, 3, axis);

    static bool Covered(int mask, int shift, PlanarVector3 v)
    {
        double[] c = [v.X, v.Y, v.Z];
        for (int i = 0; i < 3; i++)
            if (Math.Abs(c[i]) > 1e-6 && (mask & (1 << (shift + i))) == 0) return false;
        return true;
    }

    /// <summary>Контур, разбитый концами отрезков опор, лежащими на его сторонах; условие участка — по отрезку опоры, на
    /// котором лежит его середина (защемление сильнее шарнира).</summary>
    static PlateLoop SplitLoop(IReadOnlyList<Pt> loop, List<FemLimitSupportSegment> segs)
    {
        var pts = new List<Pt>();
        for (int i = 0; i < loop.Count; i++)
        {
            Pt a = loop[i], b = loop[(i + 1) % loop.Count];
            pts.Add(a);
            var d = b - a;
            double len2 = Geom2D.Dot(d, d);
            var inner = segs.SelectMany(s => new[] { s.A, s.B })
                .Where(q => Geom2D.DistanceToSegment(q, a, b) <= Tol)
                .Select(q => (T: Geom2D.Dot(q - a, d) / len2, Q: q))
                .Where(x => x.T * Math.Sqrt(len2) > Tol && (1 - x.T) * Math.Sqrt(len2) > Tol)
                .OrderBy(x => x.T).ToList();
            foreach (var (_, q) in inner)
                if ((pts[^1] - q).Length > Tol) pts.Add(a + Geom2D.Dot(q - a, d) / len2 * d);
        }
        var edges = new EdgeSupport[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            Pt a = pts[i], b = pts[(i + 1) % pts.Count], mid = 0.5 * (a + b);
            var on = segs.Where(s => (s.B - s.A).Length > Tol && Geom2D.DistanceToSegment(mid, s.A, s.B) <= Tol
                && Geom2D.DistanceToLine(a, s.A, s.B) <= Tol && Geom2D.DistanceToLine(b, s.A, s.B) <= Tol).ToList();
            edges[i] = on.Count == 0 ? EdgeSupport.Free : on.Any(s => s.Clamped) ? EdgeSupport.Clamped : EdgeSupport.Simple;
        }
        return new PlateLoop(pts, edges);
    }

    /// <summary>Отрезок лежит на стороне внешнего контура или отверстия.</summary>
    static bool OnLoops(FemLimitSupportSegment s, PlateLimitModel m)
    {
        var mid = 0.5 * (s.A + s.B);
        bool On(IReadOnlyList<Pt> loop) => Enumerable.Range(0, loop.Count).Any(i =>
        {
            Pt a = loop[i], b = loop[(i + 1) % loop.Count];
            return Geom2D.DistanceToSegment(mid, a, b) <= Tol && Geom2D.DistanceToLine(s.A, a, b) <= Tol && Geom2D.DistanceToLine(s.B, a, b) <= Tol;
        });
        return On(m.Outer.Points) || m.Holes.Any(h => On(h.Points));
    }

    /// <summary>Прямоугольник вокруг отрезка с полушириной <paramref name="half"/> (против часовой стрелки).</summary>
    static IReadOnlyList<Pt> Strip(Pt a, Pt b, double half)
    {
        var d = b - a;
        double l = d.Length;
        var n = new Pt(-d.Y / l * half, d.X / l * half);
        return [a - n, b - n, b + n, a + n];
    }
}
