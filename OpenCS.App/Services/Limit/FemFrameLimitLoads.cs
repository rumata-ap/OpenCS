using System.Globalization;
using CScore.Fem;
using CScore.Fem.Loads;
using CScore.Planar;
using CSfea.CScoreBridge.Structural;
using CSlimit.Frames;
using OpenCS.Utilites;
using static OpenCS.Services.Limit.FemFrameLimitModelBuilder;

namespace OpenCS.Services.Limit;

/// <summary>Узловые нагрузки и точные погонные части одного выражения нагрузки стержневой схемы.</summary>
internal sealed class FemFrameLimitLoads
{
    public Dictionary<string, List<FemLoadPiece>> Pieces { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, FrameAction> Nodes { get; } = new(StringComparer.Ordinal);

    public static FemFrameLimitLoads Build(FemRcModelInput input, FemLoadMeshContext mesh,
        IReadOnlyDictionary<string, FemMember> members, IReadOnlyList<(int LoadCaseId, double Factor)> terms, List<string> errors)
    {
        var result = new FemFrameLimitLoads();
        var factors = terms.GroupBy(t => t.LoadCaseId).ToDictionary(g => g.Key, g => g.Sum(t => t.Factor));
        foreach (var id in factors.Where(p => p.Value == 0).Select(p => p.Key).ToArray()) factors.Remove(id);
        if (factors.Count == 0) return result;
        var cases = input.LoadCases.ToDictionary(l => l.Id);
        foreach (var (id, factor) in factors)
        {
            if (!cases.TryGetValue(id, out var lc) || !double.IsFinite(factor) || FemSp20Types.IsImperfection(lc))
            {
                Error("FemFrameLimitInvalidCase", lc?.Tag ?? id.ToString(CultureInfo.InvariantCulture));
                continue;
            }
            if (lc.SelfWeightFactor is not { } weight || weight == 0) continue;
            foreach (var e in input.MeshElements)
            {
                var parts = FemElementLoadPieces.SelfWeight(factor * weight, e, mesh);
                if (parts.Count == 0 && (mesh.Geometry(e) is not { } geometry ||
                    FemElementLoadNodalizer.SelfWeightIntensity(e, geometry, mesh.SelfWeight) is null))
                    Error("FemFrameLimitSelfWeightMissing", e.ElemTag);
                result.Add(e.ElemTag, parts);
            }
        }
        if (input.KinematicLoads.Any(l => factors.ContainsKey(l.LoadCaseId)) ||
            input.MeshNodeKinematicLoads.Any(l => factors.ContainsKey(l.LoadCaseId)))
            errors.Add(Loc.S("FemFrameLimitKinematicUnsupported"));

        var byId = input.Nodes.ToDictionary(n => n.Id);
        var byTag = input.Nodes.ToDictionary(n => n.NodeTag, StringComparer.Ordinal);
        var map = new FemSchemaNodeMeshMap(input.MeshNodes, input.Nodes);
        foreach (var load in input.NodeLoads)
        {
            if (!factors.TryGetValue(load.LoadCaseId, out double k)) continue;
            if (byId.TryGetValue(load.NodeId, out var node) && map.FindFirst(node.NodeTag) is { } tag)
                result.Add(tag, new(k * load.Fx, k * load.Fy, k * load.Fz), new(k * load.Mx, k * load.My, k * load.Mz));
            else Error("FemFrameLimitLoadWithoutBar", node?.NodeTag ?? load.NodeId.ToString(CultureInfo.InvariantCulture));
        }
        foreach (var load in input.MeshNodeLoads)
            if (factors.TryGetValue(load.LoadCaseId, out double k))
                result.Add(load.MeshNodeTag, new(k * load.Fx, k * load.Fy, k * load.Fz), new(k * load.Mx, k * load.My, k * load.Mz));

        foreach (var load in input.ElementLoads)
        {
            if (!factors.TryGetValue(load.LoadCaseId, out double k)) continue;
            var diagnostics = new List<FemValidationDiagnostic>();
            foreach (var e in FemLoadTargets.Resolve(load, mesh, diagnostics))
            {
                var parts = FemElementLoadPieces.Of(load, e, mesh, k);
                if (parts.Count == 0 || parts.Any(p => p is not (FemLinePiece or FemPointPiece)))
                    Error("FemFrameLimitInvalidElementLoad", e.ElemTag, load.Id);
                else result.Add(e.ElemTag, parts);
            }
            errors.AddRange(diagnostics.Select(d => d.Message));
        }

        var frames = new Dictionary<string, (PlanarVector3 X, PlanarVector3 Y, PlanarVector3 Z)>(StringComparer.Ordinal);
        foreach (var group in input.MemberLoads.Where(l => factors.ContainsKey(l.LoadCaseId)).GroupBy(l => l.LoadCaseId))
        {
            double k = factors[group.Key];
            var parts = FemMemberLoadSegmenter.Segment(input.MeshNodes, input.MeshElements, input.Nodes, input.Members, group.ToList());
            errors.AddRange(parts.Errors.Select(e => e.Message));
            foreach (var p in parts.Distributed)
                if (mesh.Geometry(mesh.ElementsByTag[p.MeshElementTag]) is { } bar)
                    result.Add(p.MeshElementTag, [new FemLinePiece(Point(bar, p.AOverL), Point(bar, p.BOverL),
                        Global(p.QAtA, p.CoordinateSystem, p.MemberTag) * k, Global(p.QAtB, p.CoordinateSystem, p.MemberTag) * k)]);
            foreach (var p in parts.InElements)
                if (mesh.Geometry(mesh.ElementsByTag[p.MeshElementTag]) is { } bar)
                    result.Add(p.MeshElementTag, [new FemPointPiece(Point(bar, p.XOverL),
                        Global(p.Force, p.CoordinateSystem, p.MemberTag) * k, default)]);
            foreach (var p in parts.OnNodes)
                result.Add(p.MeshNodeTag, Global(p.Force, p.CoordinateSystem, p.MemberTag) * k,
                    Global(p.Moment, p.CoordinateSystem, p.MemberTag) * k);
        }
        return result;

        PlanarVector3 Global(PlanarVector3 v, string coordinateSystem, string tag)
        {
            if (!coordinateSystem.Equals("local", StringComparison.OrdinalIgnoreCase)) return v;
            if (!frames.TryGetValue(tag, out var frame))
            {
                if (members.TryGetValue(tag, out var m) && m.Node1 is { } i && m.Node2 is { } j &&
                    byTag.TryGetValue(i.ToString(CultureInfo.InvariantCulture), out var a) &&
                    byTag.TryGetValue(j.ToString(CultureInfo.InvariantCulture), out var b))
                    try
                    {
                        frame = BeamLocalAxisConvention.Frame(new(a.X, a.Y, a.Z), new(b.X, b.Y, b.Z), m.RotationDeg);
                        frames.Add(tag, frame);
                    }
                    catch (InvalidOperationException) { }
                if (!frames.ContainsKey(tag))
                {
                    Error("FemFrameLimitMissingAxes", tag);
                    return default;
                }
            }
            return frame.X * v.X + frame.Y * v.Y + frame.Z * v.Z;
        }

        void Error(string key, params object[] values) => errors.Add(string.Format(Loc.S(key), values));
    }

    static PlanarVector3 Point(FemElementGeometry bar, double x) => bar.Points[0] + (bar.Points[1] - bar.Points[0]) * x;

    void Add(string tag, IReadOnlyList<FemLoadPiece> parts)
    {
        if (parts.Count == 0) return;
        if (!Pieces.TryGetValue(tag, out var existing)) Pieces[tag] = existing = [];
        existing.AddRange(parts);
    }

    void Add(string tag, PlanarVector3 force, PlanarVector3 moment)
    {
        var sum = Sum(Nodes.GetValueOrDefault(tag), Action(force, moment));
        if (sum == default) Nodes.Remove(tag);
        else Nodes[tag] = sum;
    }
}
