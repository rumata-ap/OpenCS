using System.Text.Json;
using CScore.Fem;
using CScore.Fem.Wizards;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;

namespace CSfea.Tests;

/// <summary>
/// Мастер рамы (мастера схем, срез 2) против табличных формул П-рамы (Клейнлогель): модель мастера → сетка → линейный
/// CSfea. Колонны I₀, ригели 2·I₀, h = 4, L = 6, k = (I_р/I_к)·(h/L); сдвиг подавлен (G = 10⁶E), осевая жёсткость
/// велика — теория Эйлера без продольных деформаций. Формулы проверены независимым расчётом матрицей жёсткости.
/// </summary>
public class FrameWizardAnalyticTests
{
    const double E = 30e9, G = 1e6 * E, A = 100, I0 = 0.4 * 0.4 * 0.4 * 0.4 / 12;
    const double H = 4, L = 6, K = 2 * H / L;
    const double Rel = 1e-3;

    sealed class Props : IFemElementStiffnessSource
    {
        public FemShellStiffness? Shell(FemElement e) => null;
        public FemBarStiffness? Bar(FemElement e)
        {
            double i = e.SourceMemberTag!.StartsWith('C') ? I0 : 2 * I0;
            return new(E, G, A, i, i, 2 * i);
        }
        public double? UnitWeight(FemElement e) => null;
        public bool IsWithoutStiffness(FemElement e) => false;
        public double? BarArea(FemElement e) => A;
    }

    sealed record Run(RcSecantStepFields F, List<FemMeshNode> Nodes, List<FemElement> Elements);

    static Run Solve(FrameWizardParams p, int caseIndex = 0)
    {
        var m = FrameWizard.Generate(p);
        var (meshNodes, elements) = FemMeshDiscretizer.Discretize(1, m.Nodes, m.Members, m.MeshBarStepM);
        var supports = m.Nodes.Where(n => n.DofMask != 0).Select(n => new FemMeshNodeSupport
        {
            NodeTag = meshNodes.Single(x => x.SourceNodeTag == n.NodeTag).NodeTag, Mask = n.DofMask,
        }).ToList();
        var lc = m.LoadCases[caseIndex];
        var adapted = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = meshNodes, MeshElements = elements, Properties = new Props(), Nodes = m.Nodes, Members = m.Members,
            Supports = supports, LoadCases = m.LoadCases, MemberLoads = m.MemberLoads, NodeLoads = m.NodeLoads,
            Stages = [new FemRcStage("S", [(lc.Id, 1.0)])],
        });
        Assert.False(adapted.HasErrors, string.Join("; ", adapted.Report));
        var run = RcSecantAnalysis.Run(adapted.Model, new RcSecantOptions
        {
            PhysicallyLinear = true, Solver = new SecantPicardOptions { TolDisplacement = 1e-12 },
        });
        Assert.True(run.Result.Completed, run.Result.Message ?? "");
        return new(run.LastConvergedFields()!, meshNodes, elements);
    }

    /// <summary>Смещение усилий конца КЭ КонЭ <paramref name="member"/>, примыкающего к узлу сетки (x; z).</summary>
    static int EndOffset(Run r, string member, double x, double z)
    {
        string tag = r.Nodes.Single(n => Math.Abs(n.X - x) < 1e-9 && Math.Abs(n.Z - z) < 1e-9).NodeTag;
        foreach (var e in r.Elements.Where(e => e.SourceMemberTag == member))
        {
            var ends = JsonSerializer.Deserialize<int[]>(e.NodeIdsJson)!;
            int end = ends[0].ToString() == tag ? 0 : ends[1].ToString() == tag ? 1 : -1;
            if (end >= 0) return Array.IndexOf(r.F.BeamIds, int.Parse(e.ElemTag)) * RcSecantStepFields.BeamForceComponents + 6 * end;
        }
        throw new InvalidOperationException($"{member}: нет узла ({x}; {z})");
    }

    /// <summary>Изгибающий момент КонЭ в его узле сетки (x; z), Н·м.</summary>
    static double Bending(Run r, string member, double x, double z)
    {
        int o = EndOffset(r, member, x, z);
        return Math.Sqrt(Math.Pow(r.F.BeamForces[o + 4], 2) + Math.Pow(r.F.BeamForces[o + 5], 2));
    }

    static FrameWizardParams Portal(FrameBaseSupport support, FrameJoints joints, params FrameLoadCaseParams[] cases) => new()
    {
        Spans = [L], Storeys = [H], BaseSupport = support, Joints = joints, LoadCases = [.. cases],
    };

    static FrameLoadCaseParams Q(double q) => new() { Tag = "q", Loads = [new() { Q = q }] };
    static FrameLoadCaseParams HForce(double h) =>
        new() { Tag = "H", Loads = [new() { Kind = FrameLoadKind.Node, Storey = "1", Axis = "1", Fx = h }] };

    [Fact]
    public void FixedPortal_HorizontalForce_Kleinlogel()
    {
        var r = Solve(Portal(FrameBaseSupport.Fixed, FrameJoints.Rigid, HForce(10)));
        double hh = 10e3 * H / 2;
        Assert.Equal(hh * (3 * K + 1) / (6 * K + 1), Bending(r, "C1", 0, 0), Rel * hh);
        Assert.Equal(hh * 3 * K / (6 * K + 1), Bending(r, "C1", 0, H), Rel * hh);
    }

    [Fact]
    public void PinnedPortal_UniformLoad_Kleinlogel()
    {
        var r = Solve(Portal(FrameBaseSupport.Pinned, FrameJoints.Rigid, Q(10)));
        double ql2 = 10e3 * L * L, mb = ql2 / (4 * (2 * K + 3));
        Assert.Equal(mb, Bending(r, "B1", 0, H), Rel * ql2);
        Assert.Equal(ql2 / 8 - mb, Bending(r, "B1", L / 2, H), Rel * ql2);
        Assert.Equal(0, Bending(r, "C1", 0, 0), Rel * ql2);
    }

    [Fact]
    public void FixedPortal_UniformLoad_Kleinlogel()
    {
        var r = Solve(Portal(FrameBaseSupport.Fixed, FrameJoints.Rigid, Q(10)));
        double ql2 = 10e3 * L * L;
        Assert.Equal(ql2 / (6 * (K + 2)), Bending(r, "B1", L, H), Rel * ql2);
        Assert.Equal(ql2 / (12 * (K + 2)), Bending(r, "C2", L, 0), Rel * ql2);
    }

    [Fact]
    public void PinnedJoints_SimpleBeamOnCantileverColumns()
    {
        var p = Portal(FrameBaseSupport.Fixed, FrameJoints.Pinned, Q(10), HForce(10));
        var q = Solve(p, 0);
        Assert.Equal(10e3 * L * L / 8, Bending(q, "B1", L / 2, H), Rel * 10e3 * L * L);
        Assert.Equal(0, Bending(q, "B1", 0, H), Rel * 10e3 * L * L);
        var h = Solve(p, 1);
        Assert.Equal(10e3 * H / 2, Bending(h, "C1", 0, 0), Rel * 10e3 * H);
        Assert.Equal(10e3 * H / 2, Bending(h, "C2", L, 0), Rel * 10e3 * H);
    }

    [Fact]
    public void TwoStoreysTwoSpans_VerticalEquilibrium()
    {
        var r = Solve(new FrameWizardParams { Spans = [6, 4], Storeys = [4, 3], ConsoleLeft = 1, LoadCases = [Q(10)] });
        double sum = new[] { 1.0, 7, 11 }.Sum(x => Math.Abs(r.F.BeamForces[EndOffset(r, Column(x), x, 0)]));
        Assert.Equal(10e3 * 2 * 11, sum, 1e-6 * 10e3 * 22);

        static string Column(double x) => x switch { 1 => "C1", 7 => "C2", _ => "C3" };
    }
}
