using System.Text.Json;
using CScore.Fem;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;

namespace CSfea.Tests;

/// <summary>
/// Шарниры концов КонЭ (мастера схем, срез 0): КонЭ с <see cref="FemMember.ReleaseI"/>/<see cref="FemMember.ReleaseJ"/> →
/// <see cref="FemMeshDiscretizer"/> → <see cref="FemRcModelAdapter"/> → линейный расчёт CSfea против аналитики.
/// Балка 2 × 6 м с силами P в серединах пролётов: с шарниром над средней опорой — две разрезные балки (момент над
/// опорой 0, в пролёте PL/4, статически определимо — точно); без шарнира — неразрезная (опорный момент 3PL/16).
/// </summary>
public class MemberReleaseAnalyticTests
{
    const double E = 30e9, G = 12.5e9, A = 0.16, I = 0.4 * 0.4 * 0.4 * 0.4 / 12, J = 2 * I, L = 6.0, P = 10e3;

    sealed class Props : IFemElementStiffnessSource
    {
        public FemShellStiffness? Shell(FemElement e) => null;
        public FemBarStiffness? Bar(FemElement e) => e.ElemType == "beam" ? new(E, G, A, I, I, J) : null;
        public double? UnitWeight(FemElement e) => null;
        public bool IsWithoutStiffness(FemElement e) => false;
        public double? BarArea(FemElement e) => A;
    }

    /// <summary>Узлы 1 (0), 2 (L/2), 3 (L), 4 (3L/2), 5 (2L); КонЭ «1» 1→3 и «2» 3→5; сетка — шаг 0,5 м.</summary>
    static (RcSecantStepFields Fields, List<FemMeshNode> Nodes, List<FemElement> Elements) Run(int? releaseJOfFirst)
    {
        var nodes = new[] { 0, L / 2, L, 1.5 * L, 2 * L }
            .Select((x, i) => new FemNode { Id = i + 1, NodeTag = (i + 1).ToString(), X = x }).ToList();
        var members = new List<FemMember>
        {
            new() { ElemTag = "1", ElemType = "beam", NodeIdsJson = "[1,3]", TargetMeshLengthM = 0.5, ReleaseJ = releaseJOfFirst },
            new() { ElemTag = "2", ElemType = "beam", NodeIdsJson = "[3,5]", TargetMeshLengthM = 0.5 },
        };
        var (meshNodes, elements) = FemMeshDiscretizer.Discretize(1, nodes, members, null);
        string Tag(string source) => meshNodes.Single(n => n.SourceNodeTag == source).NodeTag;

        // Плоская задача XZ: Y и кручение закреплены во всех опорах, X — в первой.
        const int x = 1, y = 2, z = 4, ux = 8;
        var supports = new List<FemMeshNodeSupport>
        {
            new() { NodeTag = Tag("1"), Mask = x | y | z | ux },
            new() { NodeTag = Tag("3"), Mask = y | z | ux },
            new() { NodeTag = Tag("5"), Mask = y | z | ux },
        };
        var load = new FemLoadCase { Id = 1, Tag = "P" };
        var input = new FemRcModelInput
        {
            MeshNodes = meshNodes, MeshElements = elements, Properties = new Props(), Nodes = nodes, Members = members,
            Supports = supports, LoadCases = [load],
            MeshNodeLoads =
            [
                new() { LoadCaseId = 1, MeshNodeTag = Tag("2"), Fz = -P },
                new() { LoadCaseId = 1, MeshNodeTag = Tag("4"), Fz = -P },
            ],
            Stages = [new FemRcStage("S", [(1, 1.0)])],
        };
        var adapted = FemRcModelAdapter.Adapt(input);
        Assert.False(adapted.HasErrors, string.Join("; ", adapted.Report));
        var run = RcSecantAnalysis.Run(adapted.Model, new RcSecantOptions
        {
            PhysicallyLinear = true, Solver = new SecantPicardOptions { TolDisplacement = 1e-10 },
        });
        Assert.True(run.Result.Completed, run.Result.Message ?? "");
        return (run.LastConvergedFields()!, meshNodes, elements);
    }

    /// <summary>Изгибающий момент КЭ на конце (0 — i, 1 — j), Н·м: √(My² + Mz²).</summary>
    static double Moment(RcSecantStepFields f, FemElement e, int end)
    {
        int k = Array.IndexOf(f.BeamIds, int.Parse(e.ElemTag));
        Assert.True(k >= 0, $"нет стержня {e.ElemTag} в результатах");
        int o = k * RcSecantStepFields.BeamForceComponents + 6 * end;
        return Math.Sqrt(f.BeamForces[o + 4] * f.BeamForces[o + 4] + f.BeamForces[o + 5] * f.BeamForces[o + 5]);
    }

    static double MomentAt(RcSecantStepFields f, List<FemMeshNode> nodes, List<FemElement> elements, string sourceTag, string memberTag)
    {
        string tag = nodes.Single(n => n.SourceNodeTag == sourceTag).NodeTag;
        foreach (var e in elements.Where(e => e.SourceMemberTag == memberTag))
        {
            var ids = JsonSerializer.Deserialize<int[]>(e.NodeIdsJson)!;
            if (ids[0].ToString() == tag) return Moment(f, e, 0);
            if (ids[1].ToString() == tag) return Moment(f, e, 1);
        }
        throw new InvalidOperationException($"КонЭ {memberTag} не примыкает к узлу {sourceTag}");
    }

    [Fact]
    public void HingeOverMiddleSupport_TwoSimpleSpans()
    {
        var (f, nodes, elements) = Run(MemberReleasesHinge);
        // Шарнир на конце J первого КонЭ: момент там ноль, а второй пролёт над опорой стыкуется с шарниром — тоже ноль.
        Assert.True(MomentAt(f, nodes, elements, "3", "1") < 1e-6 * P * L);
        Assert.True(MomentAt(f, nodes, elements, "3", "2") < 1e-6 * P * L);
        Assert.Equal(P * L / 4, MomentAt(f, nodes, elements, "2", "1"), 1e-6 * P * L);
        Assert.Equal(P * L / 4, MomentAt(f, nodes, elements, "4", "2"), 1e-6 * P * L);
    }

    [Fact]
    public void WithoutHinge_ContinuousBeam()
    {
        var (f, nodes, elements) = Run(null);
        // Неразрезная балка: опорный момент 3PL/16 (с учётом сдвига Тимошенко — в пределах 1 %).
        Assert.Equal(3 * P * L / 16, MomentAt(f, nodes, elements, "3", "1"), 0.01 * 3 * P * L / 16);
    }

    /// <summary>
    /// Треугольная ферма пролётом 6 м и высотой 2 м, все стержни с шарнирами (My, Mz на обоих концах, T на конце I), сила P
    /// в коньке. Узлы без вращательной жёсткости CSfea закрепляет сам. Пояс: N = (P/2)/tg α = 0,75 P (растяжение),
    /// скаты: (P/2)/sin α = P·√13/4 (сжатие); моменты ≈ 0.
    /// </summary>
    [Fact]
    public void HingedTriangleTruss_AxialForcesByStatics()
    {
        var nodes = new List<FemNode>
        {
            new() { Id = 1, NodeTag = "1", X = 0 },
            new() { Id = 2, NodeTag = "2", X = 6 },
            new() { Id = 3, NodeTag = "3", X = 3, Z = 2 },
        };
        const int pin = 0b110000;
        FemMember Bar(string tag, string ids) => new()
        {
            ElemTag = tag, ElemType = "beam", NodeIdsJson = ids, ReleaseI = pin | 0b001000, ReleaseJ = pin,
        };
        var members = new List<FemMember> { Bar("1", "[1,2]"), Bar("2", "[1,3]"), Bar("3", "[3,2]") };
        var (meshNodes, elements) = FemMeshDiscretizer.Discretize(1, nodes, members, null);
        string Tag(string source) => meshNodes.Single(n => n.SourceNodeTag == source).NodeTag;
        var input = new FemRcModelInput
        {
            MeshNodes = meshNodes, MeshElements = elements, Properties = new Props(), Nodes = nodes, Members = members,
            Supports = [new() { NodeTag = Tag("1"), Mask = 1 | 2 | 4 }, new() { NodeTag = Tag("2"), Mask = 2 | 4 }],
            LoadCases = [new FemLoadCase { Id = 1, Tag = "P" }],
            MeshNodeLoads = [new() { LoadCaseId = 1, MeshNodeTag = Tag("3"), Fz = -P }],
            Stages = [new FemRcStage("S", [(1, 1.0)])],
        };
        var adapted = FemRcModelAdapter.Adapt(input);
        Assert.False(adapted.HasErrors, string.Join("; ", adapted.Report));
        var run = RcSecantAnalysis.Run(adapted.Model, new RcSecantOptions
        {
            PhysicallyLinear = true, Solver = new SecantPicardOptions { TolDisplacement = 1e-10 },
        });
        Assert.True(run.Result.Completed, run.Result.Message ?? "");
        var f = run.LastConvergedFields()!;

        double N(string member)
        {
            var e = elements.Single(x => x.SourceMemberTag == member);
            int k = Array.IndexOf(f.BeamIds, int.Parse(e.ElemTag));
            return Math.Abs(f.BeamForces[k * RcSecantStepFields.BeamForceComponents]);
        }
        Assert.Equal(0.75 * P, N("1"), 1e-6 * P);
        Assert.Equal(P * Math.Sqrt(13) / 4, N("2"), 1e-6 * P);
        Assert.Equal(P * Math.Sqrt(13) / 4, N("3"), 1e-6 * P);
        Assert.All(elements, e => Assert.True(Moment(f, e, 0) < 1e-6 * P && Moment(f, e, 1) < 1e-6 * P));
    }

    const int MemberReleasesHinge = 0b110000;
}
