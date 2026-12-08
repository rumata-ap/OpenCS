using CScore.Fem;
using CScore.Fem.Loads;
using CScore.Planar;
using CSlimit.Geometry;
using CSlimit.Plates;

namespace OpenCS.Services.Limit;

/// <summary>
/// Эталонная нагрузка плиты МПР по выражению постановки (спека среза 1, «Нагрузки»): берётся только составляющая по
/// нормали плиты (вниз — положительно). Нагрузки на КЭ разбираются тем же правилом, что у переноса на узлы
/// (<see cref="FemElementLoadPieces"/>): площадь КЭ — многоугольник с постоянным давлением (у неравномерной — среднее),
/// КЭ с одним давлением объединяются; нагрузка «на зону» — своим многоугольником; погонные — ломаными; силы — точками.
/// Единицы схемы — Н, Па; CSlimit — кН, кПа.
/// </summary>
public static class FemPlateLimitLoads
{
    /// <summary>Отрезков на неравномерную погонную нагрузку (кусочно-постоянное приближение трапеции).</summary>
    const int TrapezoidPieces = 8;

    public static void Apply(FemLimitSchemaData data, FemLimitPlate plate, IReadOnlyList<FemMember> parts)
    {
        var d = plate.Diagnostics;
        var model = plate.Model;
        var down = plate.Down;
        var partTags = parts.Select(m => m.ElemTag).ToHashSet(StringComparer.Ordinal);
        var mesh = new FemLoadMeshContext(data.MeshNodes, data.Elements, data.Groups, data.SelfWeight);
        var plateElements = data.Elements.Where(e => e.SourceMemberTag is { } t && partTags.Contains(t)).ToList();
        var plateElementTags = plateElements.Select(e => e.ElemTag).ToHashSet(StringComparer.Ordinal);
        var cases = data.LoadCases.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());

        var surfaces = new List<(IReadOnlyList<Pt> Polygon, double Q)>();   // кПа
        double inPlane = 0, normal = 0;
        bool nonUniform = false, nodeMoments = false;
        var ignored = new List<string>();

        double Normal(PlanarVector3 v)
        {
            double qn = v.Dot(down);
            normal += Math.Abs(qn);
            inPlane += (v - down * qn).Length;
            return qn;
        }

        void Piece(FemLoadPiece piece)
        {
            switch (piece)
            {
                case FemSurfacePiece s:
                {
                    var q = s.Q.Select(Normal).ToList();
                    if (q.Max() - q.Min() > 1e-9 * Math.Max(1, q.Max(Math.Abs))) nonUniform = true;
                    double mean = q.Average() / 1000;
                    if (mean == 0) break;
                    var poly = s.Geometry.Contour.Select(i => plate.ToLocal(s.Geometry.Points[i])).ToList();
                    if (Geom2D.SignedArea(poly) < 0) poly.Reverse();
                    surfaces.Add((poly, mean));
                    break;
                }
                case FemLinePiece l:
                {
                    double qa = Normal(l.QA) / 1000, qb = Normal(l.QB) / 1000;
                    Pt a = plate.ToLocal(l.A), b = plate.ToLocal(l.B);
                    if (Math.Abs(qa - qb) <= 1e-9 * Math.Max(1, Math.Abs(qa)))
                    {
                        if (qa != 0) model.LineLoads.Add(new LineLoad([a, b], qa));
                        break;
                    }
                    for (int k = 0; k < TrapezoidPieces; k++)
                    {
                        double t0 = (double)k / TrapezoidPieces, t1 = (double)(k + 1) / TrapezoidPieces, tm = (t0 + t1) / 2;
                        model.LineLoads.Add(new LineLoad([a + t0 * (b - a), a + t1 * (b - a)], qa + (qb - qa) * tm));
                    }
                    break;
                }
                case FemPointPiece f:
                {
                    double p = Normal(f.F) / 1000;
                    if (f.M.Length > 0) nodeMoments = true;
                    if (p != 0) model.PointLoads.Add(new PointLoad(plate.ToLocal(f.At), p));
                    break;
                }
            }
        }

        var nodesById = data.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var (lcId, factor) in data.Terms)
        {
            if (factor == 0 || !cases.TryGetValue(lcId, out var lc)) continue;
            if (lc.SelfWeightFactor is { } k && k != 0)
                foreach (var e in plateElements)
                    foreach (var piece in FemElementLoadPieces.SelfWeight(k * factor, e, mesh)) Piece(piece);

            foreach (var load in data.ElementLoads.Where(l => l.LoadCaseId == lcId))
            {
                if (load.TargetKind == FemLoadTargetKinds.Region && load.LoadKind == FemElementLoadKinds.Uniform && load.Geometry.Count >= 3
                    && load.TargetTags.Any(partTags.Contains))
                {
                    // зона: своим многоугольником (проекция вдоль Z на плиту), а не целыми КЭ с центром в ней
                    var any = FemLoadTargets.Resolve(load, mesh, []).FirstOrDefault(e => plateElementTags.Contains(e.ElemTag));
                    if (any == null || mesh.Geometry(any) is not { } g) continue;
                    if (FemElementLoadNodalizer.Direction(load, g, null) is not { } dir || load.Values.Count < 1) continue;
                    double q = Normal(dir * (load.Values[0] * factor)) / 1000;
                    if (q == 0) continue;
                    var poly = load.Geometry.Select(v => plate.ToLocal(OnPlane(plate, v.X, v.Y))).ToList();
                    if (Geom2D.SignedArea(poly) < 0) poly.Reverse();
                    model.AreaLoads.Add(new AreaLoad(q, poly));
                    continue;
                }
                foreach (var e in FemLoadTargets.Resolve(load, mesh, []))
                {
                    if (!plateElementTags.Contains(e.ElemTag))
                    {
                        if (mesh.Geometry(e) is { IsBar: true }) ignored.Add("нагрузки на стержни");
                        continue;
                    }
                    foreach (var piece in FemElementLoadPieces.Of(load, e, mesh, factor)) Piece(piece);
                }
            }

            foreach (var load in data.MeshNodeLoads.Where(l => l.LoadCaseId == lcId))
                if (mesh.NodesByTag.TryGetValue(load.MeshNodeTag, out var mn))
                    NodeForce(new PlanarVector3(mn.X, mn.Y, mn.Z), new PlanarVector3(load.Fx, load.Fy, load.Fz) * factor,
                        new PlanarVector3(load.Mx, load.My, load.Mz));
            foreach (var load in data.NodeLoads.Where(l => l.LoadCaseId == lcId))
                if (nodesById.TryGetValue(load.NodeId, out var node))
                    NodeForce(new PlanarVector3(node.X, node.Y, node.Z), new PlanarVector3(load.Fx, load.Fy, load.Fz) * factor,
                        new PlanarVector3(load.Mx, load.My, load.Mz));
            if (data.MemberLoads.Any(l => l.LoadCaseId == lcId)) ignored.Add("нагрузки на стержни");
            if (data.KinematicLoads.Any(l => l.LoadCaseId == lcId)) ignored.Add("кинематические нагрузки");
        }

        void NodeForce(PlanarVector3 at, PlanarVector3 f, PlanarVector3 m)
        {
            if (Math.Abs(plate.Offset(at)) > FemPlateLimitModelBuilder.Tol) return;
            var q = plate.ToLocal(at);
            if (!plate.Contains(q, FemPlateLimitModelBuilder.Tol)) return;
            Piece(new FemPointPiece(at, f, m));
        }

        AddSurfaces(plate, surfaces);
        // Сумма эталонной нагрузки — по разбивке после расчёта (FemPlateLimitRunner.ReferenceTotal): учитывает обрезку контуром.
        if (model.AreaLoads.Count == 1 && model.AreaLoads[0].Polygon is null && model.PointLoads.Count == 0 && model.LineLoads.Count == 0)
            plate.ReferenceQ = model.AreaLoads[0].Q;

        if (normal > 0 && inPlane > 0.01 * normal)
            d.Add(new("limit_inplane_load_ignored",
                $"Составляющие нагрузки в плоскости плиты не учитываются (чистый изгиб): {inPlane / (normal + inPlane) * 100:0.#} % суммы.", false));
        if (nonUniform)
            d.Add(new("limit_nodal_pressure_mean", "Неравномерное давление на КЭ заменено средним по КЭ.", false));
        if (nodeMoments)
            d.Add(new("limit_node_moments_ignored", "Сосредоточенные моменты в узлах не учитываются.", false));
        foreach (var what in ignored.Distinct())
            d.Add(new("limit_load_ignored", $"В эталонной нагрузке есть {what} — в МПР плиты они не учитываются.", false));
    }

    /// <summary>Многоугольники КЭ с одним давлением объединяются; дыра объединения — та же нагрузка со знаком минус.
    /// Если единственная группа покрывает всю плиту — нагрузка «по всей плите» (без многоугольника).</summary>
    static void AddSurfaces(FemLimitPlate plate, List<(IReadOnlyList<Pt> Polygon, double Q)> surfaces)
    {
        var model = plate.Model;
        foreach (var group in surfaces.GroupBy(s => Math.Round(s.Q, 9)))
        {
            double q = group.First().Q;
            var (outlines, error) = PlanarOutlineUnion.Union(group.Select(s => s.Polygon).ToList(), FemPlateLimitModelBuilder.Tol * 1e-3);
            if (error != null)
            {
                // перекрывающиеся КЭ (две нагрузки одного значения на одни КЭ) — без объединения
                foreach (var s in group) model.AreaLoads.Add(new AreaLoad(s.Q, s.Polygon));
                continue;
            }
            foreach (var o in outlines)
            {
                double area = Geom2D.SignedArea(o.Outer) + o.Holes.Sum(h => Geom2D.SignedArea(h));
                bool whole = outlines.Count == 1 && o.Holes.Count == 0 && model.Holes.Count == 0
                    && Math.Abs(area - plate.Area) <= 1e-6 * plate.Area;
                if (whole) { model.AreaLoads.Add(new AreaLoad(q)); continue; }
                model.AreaLoads.Add(new AreaLoad(q, o.Outer));
                foreach (var h in o.Holes) model.AreaLoads.Add(new AreaLoad(-q, h));
            }
        }
    }

    /// <summary>Точка плоскости плиты над (x, y) — проекция вдоль Z.</summary>
    static PlanarVector3 OnPlane(FemLimitPlate plate, double x, double y)
    {
        var n = plate.Frame.LocalZ;
        var o = plate.Frame.Origin;
        double z = Math.Abs(n.Z) < 1e-12 ? o.Z : o.Z - ((x - o.X) * n.X + (y - o.Y) * n.Y) / n.Z;
        return new PlanarVector3(x, y, z);
    }

}
