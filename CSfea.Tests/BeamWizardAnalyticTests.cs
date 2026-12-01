using System.Text.Json;
using CScore.Fem;
using CScore.Fem.Wizards;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;

namespace CSfea.Tests;

/// <summary>
/// Мастер балки (мастера схем, срез 1) против аналитики: модель мастера → сетка → линейный CSfea. Сдвиг подавлен
/// (G = 10⁶·E) — сверка с теорией Эйлера–Бернулли; знак: вертикальная нагрузка мастера «вниз» даёт прогиб −Z.
/// </summary>
public class BeamWizardAnalyticTests
{
    const double E = 30e9, G = 1e6 * E, A = 0.16, I = 0.4 * 0.4 * 0.4 * 0.4 / 12, J = 2 * I;
    const double Rel = 1e-4;

    sealed class Props : IFemElementStiffnessSource
    {
        public FemShellStiffness? Shell(FemElement e) => null;
        public FemBarStiffness? Bar(FemElement e) => e.ElemType == "beam" ? new(E, G, A, I, I, J) : null;
        public double? UnitWeight(FemElement e) => null;
        public bool IsWithoutStiffness(FemElement e) => false;
        public double? BarArea(FemElement e) => A;
    }

    sealed record Run(RcSecantStepFields F, List<FemMeshNode> Nodes, List<FemElement> Elements);

    static Run Solve(BeamWizardParams p, int caseIndex = 0)
    {
        var m = BeamWizard.Generate(p);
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

    static string MeshTagAt(Run r, double x) => r.Nodes.Single(n => Math.Abs(n.X - x) < 1e-9).NodeTag;

    /// <summary>Компонента <paramref name="c"/> силы КЭ в узле сетки с абсциссой x: конец j КЭ слева, у левого края — конец i.</summary>
    static double ForceAt(Run r, double x, int c)
    {
        string tag = MeshTagAt(r, x);
        int Offset(FemElement e, int end) =>
            Array.IndexOf(r.F.BeamIds, int.Parse(e.ElemTag)) * RcSecantStepFields.BeamForceComponents + 6 * end + c;
        foreach (var e in r.Elements)
            if (JsonSerializer.Deserialize<int[]>(e.NodeIdsJson)![1].ToString() == tag) return r.F.BeamForces[Offset(e, 1)];
        var first = r.Elements.First(e => JsonSerializer.Deserialize<int[]>(e.NodeIdsJson)![0].ToString() == tag);
        return r.F.BeamForces[Offset(first, 0)];
    }

    static double Bending(Run r, double x) => Math.Sqrt(Math.Pow(ForceAt(r, x, 4), 2) + Math.Pow(ForceAt(r, x, 5), 2));

    static double Uz(Run r, double x)
    {
        int k = Array.IndexOf(r.F.NodeIds, int.Parse(MeshTagAt(r, x)));
        return r.F.Displacements[k * RcSecantStepFields.NodeComponents + 2];
    }

    static BeamLoadCaseParams Case(params BeamLoadParams[] loads) => new() { Tag = "A", Loads = [.. loads] };

    [Fact]
    public void SimpleSpan_UniformLoad_MomentAndDeflection()
    {
        const double L = 6, q = 10; // кН/м
        var r = Solve(new BeamWizardParams { Spans = [L], LoadCases = [Case(new BeamLoadParams { Q1 = q })] });
        double qn = q * 1000, w = 5 * qn * Math.Pow(L, 4) / (384 * E * I);
        Assert.Equal(qn * L * L / 8, Bending(r, L / 2), Rel * qn * L * L);
        Assert.Equal(-w, Uz(r, L / 2), Rel * w);
    }

    [Fact]
    public void TwoSpans_SupportMoment_qL2over8()
    {
        const double L = 6, q = 10;
        var r = Solve(new BeamWizardParams { Spans = [L, L], LoadCases = [Case(new BeamLoadParams { Q1 = q })] });
        Assert.Equal(q * 1000 * L * L / 8, Bending(r, L), Rel * q * 1000 * L * L);
    }

    [Fact]
    public void Cantilever_RootMomentAndTipDeflection()
    {
        const double L = 3, q = 10;
        var r = Solve(new BeamWizardParams
        {
            Spans = [], ConsoleRight = L, Supports = [BeamSupportPresets.Fixed],
            LoadCases = [Case(new BeamLoadParams { Span = "right", Q1 = q })],
        });
        double qn = q * 1000, w = qn * Math.Pow(L, 4) / (8 * E * I);
        Assert.Equal(qn * L * L / 2, Bending(r, 0), Rel * qn * L * L);
        Assert.Equal(-w, Uz(r, L), Rel * w);
    }

    [Fact]
    public void PointLoadOffCentre_MomentFab_over_L()
    {
        const double L = 6, a = 2, F = 20;
        var r = Solve(new BeamWizardParams
        {
            Spans = [L], LoadCases = [Case(new BeamLoadParams { Kind = BeamLoadKind.Point, Span = "1", X = a, Fz = F })],
        });
        Assert.Equal(F * 1000 * a * (L - a) / L, Bending(r, a), Rel * F * 1000 * L);
    }

    [Fact]
    public void Spatial_HorizontalLoadAndTorque()
    {
        const double L = 6, q = 10, T = 12;
        var r = Solve(new BeamWizardParams
        {
            Spans = [L], Spatial = true,
            LoadCases = [Case(new() { Direction = BeamLoadDirection.Y, Q1 = q },
                new() { Kind = BeamLoadKind.Point, Span = "1", X = L / 2, Mx = T })],
        });
        Assert.Equal(q * 1000 * L * L / 8, Bending(r, L / 2), Rel * q * 1000 * L * L);
        // Обе опоры закрепляют кручение: в каждой половине крутящий момент T/2.
        Assert.Equal(T * 1000 / 2, Math.Abs(ForceAt(r, 0.5, 3)), Rel * T * 1000);
        Assert.Equal(T * 1000 / 2, Math.Abs(ForceAt(r, L - 0.5, 3)), Rel * T * 1000);
    }
}
