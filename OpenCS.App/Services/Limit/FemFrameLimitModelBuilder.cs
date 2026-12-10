using CScore.Fem;
using CScore.Fem.Loads;
using CScore.Planar;
using CSfea.CScoreBridge.Structural;
using CSlimit.Frames;
using OpenCS.Utilites;

namespace OpenCS.Services.Limit;

/// <summary>Положение расчётного участка на исходном КЭ.</summary>
public sealed record FemFrameLimitSegment(string ElementTag, string? MemberTag, double Start);

/// <summary>Модель МПР и соответствие участков исходной FEM-схеме.</summary>
public sealed record FemFrameLimitModel(FrameModel Model, IReadOnlyDictionary<int, FemFrameLimitSegment> Segments,
    IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

/// <summary>Преобразует FEM-схему в стержни с концами в точках разрыва нагрузки.</summary>
public static class FemFrameLimitModelBuilder
{
    const double FractionTolerance = 1e-9;

    public static FemFrameLimitModel Build(FemRcModelInput input,
        IReadOnlyList<(int LoadCaseId, double Factor)> permanent, IReadOnlyList<(int LoadCaseId, double Factor)> reference,
        Func<FemElement, (PlanarVector3 X, PlanarVector3 Y, PlanarVector3 Z), FrameSection?> section)
    {
        var errors = input.Diagnostics.Where(d => d.IsError).Select(d => d.Message).ToList();
        var warnings = input.Diagnostics.Where(d => !d.IsError).Select(d => d.Message).ToList();
        if (input.MeshElements.Count == 0 || input.MeshElements.Any(e => e.ElemType != "beam"))
            errors.Add(Loc.S("FemFrameLimitOnlyBeams"));
        if (input.MeshNodes.Select(n => n.NodeTag).Distinct().Count() != input.MeshNodes.Count ||
            input.MeshElements.Select(e => e.ElemTag).Distinct().Count() != input.MeshElements.Count)
            errors.Add(Loc.S("FemFrameLimitDuplicateTags"));
        var boundary = FemBoundaryResolver.Resolve(input.Nodes, input.MeshNodes, input.MeshElements, input.Supports,
            input.Springs, input.RigidBodies);
        foreach (var d in boundary.Diagnostics) (d.IsError ? errors : warnings).Add(d.Message);
        if (boundary.Springs.Count > 0 || input.RigidBodies.Count > 0 || input.AxisConstraints.Count > 0)
            errors.Add(Loc.S("FemFrameLimitBoundaryUnsupported"));
        var members = input.Members.GroupBy(m => m.ElemTag).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var mesh = new FemLoadMeshContext(input.MeshNodes, input.MeshElements, input.Groups, input.Properties,
            members.ToDictionary(p => p.Key, p => p.Value.RotationDeg, StringComparer.Ordinal));
        var g = FemFrameLimitLoads.Build(input, mesh, members, permanent, errors);
        var q = FemFrameLimitLoads.Build(input, mesh, members, reference, errors);
        var nodes = new List<FrameNode>();
        var bars = new List<FrameMember>();
        var mapping = new Dictionary<int, FemFrameLimitSegment>();
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var e in input.MeshElements.Where(e => e.ElemType == "beam"))
        {
            if (mesh.Geometry(e) is not { IsBar: true } geo || geo.NodeTags[0] == geo.NodeTags[1] ||
                !double.IsFinite(geo.Length) || geo.Length <= 1e-10)
            {
                Error("FemFrameLimitInvalidBar", e.ElemTag);
                continue;
            }
            if (e.Origin == FemMember.MeshSourceImported && !e.BeamRotationDeg.HasValue)
            {
                Error("FemFrameLimitMissingAxes", e.ElemTag);
                continue;
            }
            FrameSection? strength;
            PlanarVector3 localY;
            try
            {
                var axes = BeamLocalAxisConvention.Frame(geo.Points[0], geo.Points[1],
                    FemRcModelAdapter.BeamRotationDeg(e, members));
                localY = axes.Y;
                strength = section(e, axes);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                Error("FemFrameLimitSectionError", e.ElemTag, ex.Message);
                continue;
            }
            if (strength == null)
            {
                Error("FemFrameLimitMissingSection", e.ElemTag);
                continue;
            }

            var gParts = new Pieces(geo, g.Pieces.GetValueOrDefault(e.ElemTag) ?? []);
            var qParts = new Pieces(geo, q.Pieces.GetValueOrDefault(e.ElemTag) ?? []);
            var cuts = Breaks(gParts, qParts);
            var releases = boundary.Releases.GetValueOrDefault(e.ElemTag);
            int i = EndNode(0, 0);
            for (int k = 1; k < cuts.Count; k++)
            {
                double a = cuts[k - 1], b = cuts[k];
                bool last = k == cuts.Count - 1;
                int j = last ? EndNode(1, b) : AddNode(PointAt(geo, b), 0, gParts.ActionAt(b), qParts.ActionAt(b));
                int tag = bars.Count + 1;
                bars.Add(new(tag, i, j, Vector(localY), strength)
                {
                    ReleaseI = k == 1 ? releases.I : 0,
                    ReleaseJ = last ? releases.J : 0,
                    Permanent = gParts.LineOn(a, b), Reference = qParts.LineOn(a, b)
                });
                mapping.Add(tag, new(e.ElemTag, e.SourceMemberTag, a * geo.Length));
                i = j;
            }

            int EndNode(int end, double x)
            {
                string tag = geo.NodeTags[end];
                if (!indices.TryGetValue(tag, out int index))
                {
                    index = AddNode(geo.Points[end], boundary.SupportMasks.GetValueOrDefault(tag),
                        g.Nodes.GetValueOrDefault(tag), q.Nodes.GetValueOrDefault(tag));
                    indices.Add(tag, index);
                }
                var existing = nodes[index];
                nodes[index] = existing with
                {
                    Permanent = Sum(existing.Permanent, gParts.ActionAt(x)),
                    Reference = Sum(existing.Reference, qParts.ActionAt(x))
                };
                return index;
            }
        }
        foreach (var tag in g.Nodes.Keys.Concat(q.Nodes.Keys).Distinct())
            if (!indices.ContainsKey(tag))
                Error("FemFrameLimitLoadWithoutBar", tag);
        return new(new(nodes, bars), mapping, errors, warnings);

        int AddNode(PlanarVector3 at, int fix, FrameAction ga, FrameAction qa)
        {
            int index = nodes.Count;
            nodes.Add(new(index + 1, Vector(at), fix) { Permanent = ga, Reference = qa });
            return index;
        }
        void Error(string key, params object[] values) => errors.Add(string.Format(Loc.S(key), values));
    }

    static PlanarVector3 PointAt(FemElementGeometry g, double x) => g.Points[0] + (g.Points[1] - g.Points[0]) * x;

    static List<double> Breaks(Pieces g, Pieces q)
    {
        var cuts = new List<double> { 0 };
        foreach (var x in g.Breaks.Concat(q.Breaks).Order())
            if (x - cuts[^1] > FractionTolerance && x < 1 - FractionTolerance) cuts.Add(x);
        cuts.Add(1);
        return cuts;
    }

    internal static FrameVector Vector(PlanarVector3 v) => new(v.X, v.Y, v.Z);
    internal static FrameAction Action(PlanarVector3 f, PlanarVector3 m) => new(0.001 * Vector(f), 0.001 * Vector(m));
    internal static FrameAction Sum(FrameAction a, FrameAction b) => new(a.Force + b.Force, a.Moment + b.Moment);

    sealed class Pieces
    {
        readonly List<(double X, FrameAction Action)> _points = [];
        readonly List<(double A, double B, FrameVector QA, FrameVector QB)> _lines = [];
        public IEnumerable<double> Breaks => _points.Select(p => p.X).Concat(_lines.SelectMany(l => new[] { l.A, l.B }));

        public Pieces(FemElementGeometry geo, IReadOnlyList<FemLoadPiece> loads)
        {
            var along = (geo.Points[1] - geo.Points[0]) * (1 / (geo.Length * geo.Length));
            double Fraction(PlanarVector3 p) => Math.Clamp((p - geo.Points[0]).Dot(along), 0, 1);
            foreach (var load in loads)
            {
                if (load is FemPointPiece point) _points.Add((Fraction(point.At), Action(point.F, point.M)));
                if (load is not FemLinePiece line) continue;
                double a = Fraction(line.A), b = Fraction(line.B);
                var qa = 0.001 * Vector(line.QA);
                var qb = 0.001 * Vector(line.QB);
                if (a > b) (a, b, qa, qb) = (b, a, qb, qa);
                if (b - a > FractionTolerance) _lines.Add((a, b, qa, qb));
            }
        }

        public FrameAction ActionAt(double x) => _points.Where(p => Math.Abs(p.X - x) <= FractionTolerance)
            .Aggregate(default(FrameAction), (sum, p) => Sum(sum, p.Action));

        public FrameLineLoad LineOn(double a, double b)
        {
            FrameVector qa = default, qb = default;
            double middle = (a + b) / 2;
            foreach (var l in _lines)
            {
                if (middle < l.A || middle > l.B) continue;
                var d = l.QB - l.QA;
                qa += l.QA + Math.Clamp((a - l.A) / (l.B - l.A), 0, 1) * d;
                qb += l.QA + Math.Clamp((b - l.A) / (l.B - l.A), 0, 1) * d;
            }
            return new(qa, qb);
        }
    }
}
