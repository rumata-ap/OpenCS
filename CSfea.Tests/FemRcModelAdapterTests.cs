using System.Text.Json;
using CScore;
using CScore.Fem;
using CSfea.CScoreBridge;
using CSfea.CScoreBridge.Structural;

namespace CSfea.Tests;

/// <summary>Адаптер схемы FEM OpenCS → <see cref="RcStructuralModel"/> (CSfea, срез 4в).</summary>
[HarnessChecks]
public class FemRcModelAdapterTests
{
    private const double E = 30e9, G = 12.5e9, A = 0.15, Iy = 3.125e-3, Iz = 1.125e-3, J = 2.8e-3;

    [Fact]
    public static void RunAll()
    {
        RunShellContourAndAxes();
        RunShellWithoutSection();
        RunBoundary();
        RunCantileverMemberLoads();
        RunReleasedBeamLoad();
        RunFixedBeamSpanLoadEndForces();
        RunMeshLoadsAndSelfWeight();
        RunKinematicAndMissingCases();
        RunKinematicSettlement();
        RunNodeLoadOnMergedNode();
    }

    /// <summary>Упругие свойства: стержни — прямоугольник 0,3 × 0,5, пластины — E, ν 0,2, h 0,2; удельный вес 25 кН/м³.</summary>
    private sealed class Props : IFemElementStiffnessSource
    {
        public FemShellStiffness? Shell(FemElement e) => e.ElemType == "shell" && e.StiffnessNum != 0 ? new(E, 0.2, 0.2) : null;
        public FemBarStiffness? Bar(FemElement e) => e.ElemType == "beam" && e.StiffnessNum != 0 ? new(E, G, A, Iy, Iz, J) : null;
        public double? UnitWeight(FemElement e) => e.StiffnessNum == 0 ? null : 25e3;
        public bool IsWithoutStiffness(FemElement e) => e.ElemType == "beam" && e.StiffnessNum == 0;
        public double? BarArea(FemElement e) => e.ElemType == "beam" ? A : null;
    }

    private static FemMeshNode N(int tag, double x, double y, double z = 0, string? source = null) =>
        new() { NodeTag = tag.ToString(), X = x, Y = y, Z = z, SourceNodeTag = source };

    private static FemElement El(int tag, string type, int[] nodes, string? member = null) => new()
    {
        ElemTag = tag.ToString(), ElemType = type, NodeIdsJson = JsonSerializer.Serialize(nodes), SourceMemberTag = member,
        ThicknessM = type == "shell" ? 0.2 : null,
    };

    private static FemRcStage Stage(params int[] cases) => new("S", cases.Select(c => (c, 1.0)).ToList());

    /// <summary>Q4 «1 2 4 3» → контур; ось x — угол осей выдачи и поворот в оси армирования; дедупликация сечений.</summary>
    private static void RunShellContourAndAxes()
    {
        TestHarness.Section("FemRcModelAdapter: контур Q4 и оси сечения пластины");
        // Квадрат A(0,0) B(1,0) C(1,1) D(0,1): узлы 1=A 2=B 3=C 4=D, хранение «1 2 4 3» = [A, B, D, C].
        var nodes = new[] { N(1, 0, 0), N(2, 1, 0), N(3, 1, 1), N(4, 0, 1), N(5, 2, 0), N(6, 2, 1) };
        var e1 = El(1, "shell", [1, 2, 4, 3]);
        e1.LocalAxisAngleDeg = 90;
        var e2 = El(2, "shell", [2, 5, 3, 6]);
        var e3 = El(3, "shell", [2, 5, 3]);
        var steel = BridgeTestSections.LinearSteel(30_000);
        var diag = steel.GetDiagramms(DiagrammType.L2)![CalcType.N];
        var mats = new PlateSectionMaterials { ConcreteDiagram = diag, RebarDiagram = diag };
        var plate = new PlateSection { H = 0.2, NLayers = 8 };
        var rebar = new FemRcPlateSection(new PlateElementSection(plate, "П1", "k1", null) { ForceAngleDeg = 30 }, mats, "m");
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = nodes, MeshElements = [e1, e2, e3], LoadCases = [], Stages = [], Properties = new Props(),
            PlateSection = e => e.ElemTag == "1" ? null : rebar,
        });
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        var s1 = r.Model.Shells.Single(s => s.Id == 1);
        TestHarness.Check("контур 1 2 3 4", s1.NodeIds.SequenceEqual(new[] { 1, 2, 3, 4 }), string.Join(" ", s1.NodeIds));
        TestHarness.CheckRel("ось x с углом 90° — глобальная Y", s1.SectionAxisX![1], 1.0, 1e-12);
        TestHarness.Check("пластина 1 упругая", s1.Section.Elastic != null && s1.Section.Plate == null);
        var s2 = r.Model.Shells.Single(s => s.Id == 2);
        // Ось выдачи — X1 (узел 2 → 5 = +X); оси армирования — повёрнуты на −30°.
        TestHarness.CheckRel("ось армирования cos 30°", s2.SectionAxisX![0], Math.Cos(Math.PI / 6), 1e-12);
        TestHarness.CheckRel("ось армирования −sin 30°", s2.SectionAxisX![1], -0.5, 1e-12);
        TestHarness.Check("одно ЖБ-сечение на два КЭ", ReferenceEquals(s2.Section, r.Model.Shells.Single(s => s.Id == 3).Section));
        TestHarness.Check("узлов 6", r.Model.Nodes.Count == 6);
        // сечение без слоёв армирования — бетонные пластины, не «с армированием»
        var info = r.Diagnostics.Single(d => d.Code == "shell_reinforced").Message;
        TestHarness.Check("сводка: бетонных без слоёв 2", info.Contains("без слоёв армирования: 2") && !info.Contains("с армированием"), info);
    }

    private static void RunShellWithoutSection()
    {
        TestHarness.Section("FemRcModelAdapter: пластина без сечения — ошибка");
        var e = El(1, "shell", [1, 2, 3]);
        e.StiffnessNum = 0;
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = [N(1, 0, 0), N(2, 1, 0), N(3, 0, 1)], MeshElements = [e], LoadCases = [], Stages = [],
            Properties = new Props(),
        });
        TestHarness.Check("ошибка shell_no_section", r.HasErrors && r.Diagnostics.Any(d => d.Code == "shell_no_section"));

        TestHarness.Section("FemRcModelAdapter: стержень без жёсткости в источнике — вне модели, без ошибки");
        var analog = El(2, "beam", [3, 4]);
        analog.StiffnessNum = 0;
        var lc = new FemLoadCase { Id = 1, Tag = "с. в.", SelfWeightFactor = 1 };
        var a = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = [N(1, 0, 0), N(2, 1, 0), N(3, 0, 1), N(4, 0, 1, 2)], MeshElements = [El(1, "shell", [1, 2, 3]), analog],
            LoadCases = [lc], Stages = [Stage(1)], Properties = new Props(),
        });
        TestHarness.Check("нет ошибок", !a.HasErrors);
        TestHarness.Check("стержень не в модели, узел 4 тоже", a.Model.Beams.Count == 0 && a.Model.Nodes.All(n => n.Id != 4));
        TestHarness.Check("предупреждение beam_without_stiffness",
            a.Diagnostics.Any(d => d.Code == "beam_without_stiffness" && !d.IsError && d.SourceKeys!.SequenceEqual(["2"])));
        TestHarness.Check("с. в. без пропусков", a.Diagnostics.All(d => d.Code != "self_weight_skipped"));

        // С сечением CScore (команда «Создать сечения стержней…» для проверок) аналог тоже вне модели — иначе линейный
        // расчёт падал («Мирная», 18.11): упругих свойств у него нет, а жёсткость стены вошла бы дважды.
        var cross = new FemRcBeamCross(BridgeTestSections.RectSteel(0.25, 0.474, 30_000), "cs-analog", 1);
        var withCross = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = [N(1, 0, 0), N(2, 1, 0), N(3, 0, 1), N(4, 0, 1, 2)], MeshElements = [El(1, "shell", [1, 2, 3]), analog],
            LoadCases = [lc], Stages = [Stage(1)], Properties = new Props(), BeamSection = _ => cross,
        });
        TestHarness.Check("аналог с сечением CScore — вне модели, без ошибки",
            !withCross.HasErrors && withCross.Model.Beams.Count == 0
            && withCross.Diagnostics.Any(d => d.Code == "beam_without_stiffness" && d.SourceKeys!.SequenceEqual(["2"])));
    }

    /// <summary>Опора КонЭ через исходный узел, опора и пружина сетки, жёсткое тело, шарнир конца КЭ.</summary>
    private static void RunBoundary()
    {
        TestHarness.Section("FemRcModelAdapter: граничные условия");
        var fem = new[] { new FemNode { Id = 1, NodeTag = "1", DofMask = 0x3F } };
        var nodes = new[] { N(10, 0, 0, 0, "1"), N(11, 3, 0, 0), N(12, 6, 0, 0), N(13, 6, 0, 1), N(14, 3, 0, 0) };
        var beam = El(1, "beam", [10, 11]);
        var beam2 = El(2, "beam", [11, 12]);
        beam2.ReleaseJ = 0b11_0000;
        var spring = new FemSpring { NodeTag = "12" };
        spring.SetStiffnesses([0, 0, 5e6, 0, 0, 0]);
        var body = new FemRigidBody { MasterNodeTag = "12" };
        body.SetSlaveNodeTags(["13"]);
        // Объединение по Z узла 11 и совпадающего с ним узла 14 (ЛИРА, документ 5).
        var coupling = new FemRigidBody { MasterNodeTag = "11", Mask = 0b000100, Kind = FemRigidBodyKinds.Coupled, SourceElemTag = "1" };
        coupling.SetSlaveNodeTags(["14"]);
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = nodes, MeshElements = [beam, beam2], Nodes = fem, LoadCases = [], Stages = [], Properties = new Props(),
            Supports = [new FemMeshNodeSupport { NodeTag = "11", Mask = 0b011 }], Springs = [spring], RigidBodies = [body, coupling],
        });
        TestHarness.Check("объединение 11 → 14 — равные DOF по Z",
            r.Model.RigidBodies.Single(x => x.EqualDofs) is { Master: 11, Mask: 0b000100 } c && c.Slaves.SequenceEqual(new[] { 14 }));
        var linksMesh = RcStructuralMeshBuilder.Build(r.Model, new LinearRcSectionFactory()).Mesh.Links!;
        TestHarness.Check("сетка CSfea: связь объединения без поворотного члена",
            linksMesh.Links.Count(l => l.EqualDofs) == 1 && linksMesh.Links.Count(l => !l.EqualDofs) == 1);
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        TestHarness.Check("опора КонЭ на узле 10", r.Model.Supports.Any(s => s.NodeId == 10 && s.Mask == 0x3F));
        TestHarness.Check("опора сетки на узле 11", r.Model.Supports.Any(s => s.NodeId == 11 && s.Mask == 0b011));
        TestHarness.Check("пружина Z узла 12", r.Model.Springs.Single() == new RcSpring(12, 2, 5e6));
        TestHarness.Check("жёсткое тело 12 → 13", r.Model.RigidBodies.Single(x => !x.EqualDofs) is { Master: 12 } b && b.Slaves.SequenceEqual(new[] { 13 }));
        TestHarness.Check("узел 13 в модели", r.Model.Nodes.Any(n => n.Id == 13));
        TestHarness.Check("шарнир конца J", r.Model.Beams.Single(x => x.Id == 2).ReleaseJ == 0b11_0000);
        var y = r.Model.Beams[0].RefVec!;
        TestHarness.Check("местная Y горизонтального стержня — глобальная Z", Math.Abs(y[2] - 1) < 1e-12);
    }

    // Консоль своей схемы: КонЭ 1 (узлы 1 → 2, L = 4 м), 4 КЭ.
    private static FemRcModelInput Cantilever(IReadOnlyList<FemMemberLoad> loads, double rotationDeg = 0)
    {
        var fem = new[]
        {
            new FemNode { Id = 1, NodeTag = "1", X = 0, DofMask = 0x3F },
            new FemNode { Id = 2, NodeTag = "2", X = 4 },
        };
        var member = new FemMember { Id = 7, ElemTag = "1", ElemType = "beam", NodeIdsJson = "[1,2]", RotationDeg = rotationDeg };
        var nodes = Enumerable.Range(0, 5).Select(i => N(i + 1, i, 0, 0, i == 0 ? "1" : i == 4 ? "2" : null)).ToArray();
        var elements = Enumerable.Range(0, 4).Select(i => El(i + 1, "beam", [i + 1, i + 2], "1")).ToArray();
        return new FemRcModelInput
        {
            MeshNodes = nodes, MeshElements = elements, Nodes = fem, Members = [member], Properties = new Props(),
            LoadCases = [new FemLoadCase { Id = 1, Tag = "q" }], MemberLoads = loads, Stages = [Stage(1)],
        };
    }

    private static double TipUz(FemRcModelResult r)
    {
        var build = RcStructuralMeshBuilder.Build(r.Model, new LinearRcSectionFactory());
        var u = build.Mesh.SolveLinear(build.Combination(r.Model.Stages[0].Loads), build.Bc);
        return u[build.Dof(5, 2)];
    }

    /// <summary>
    /// Нагрузки КонЭ на консоли: частичная равномерная, сосредоточенная внутри КЭ, местная при повороте сечения —
    /// прогиб конца точен (эрмитовы КЭ с согласованными силами точны в узлах).
    /// </summary>
    private static void RunCantileverMemberLoads()
    {
        TestHarness.Section("FemRcModelAdapter: нагрузки КонЭ на консоли");
        const double l = 4, q = 10e3, p = 7e3;
        double ei = E * Iz; // вертикальная нагрузка вдоль местной Y (вверх) — изгиб вокруг местной Z

        // Частичная равномерная [0,7; 2,6] м — внутри КЭ и через узлы.
        var partial = new FemMemberLoad
        {
            LoadCaseId = 1, MemberId = 7, CoordinateSystem = "global", DistributionType = "uniform",
            StartOffsetM = 0.7, EndOffsetM = l - 2.6, QzStart = -q, QzEnd = -q,
        };
        var r = FemRcModelAdapter.Adapt(Cantilever([partial]));
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        double Tip(double a, double b) => q / (6 * ei) * (l * b * b * b - Math.Pow(b, 4) / 4 - l * a * a * a + Math.Pow(a, 4) / 4);
        TestHarness.CheckRel("ΣFz стадии", r.StageTotals[0].Fz, -q * 1.9, 1e-12);
        TestHarness.CheckRel("прогиб конца от частичной нагрузки", -TipUz(r), Tip(0.7, 2.6), 1e-9);

        // Сосредоточенная в 1,3 м — внутри КЭ 2.
        var point = new FemMemberLoad
        {
            LoadCaseId = 1, MemberId = 7, CoordinateSystem = "global", DistributionType = "point", StartOffsetM = 1.3, QzStart = -p,
        };
        r = FemRcModelAdapter.Adapt(Cantilever([point]));
        TestHarness.CheckRel("прогиб конца от силы", -TipUz(r), p * 1.3 * 1.3 * (3 * l - 1.3) / (6 * ei), 1e-9);

        // Трапеция по всей длине в местных осях: −y местная при повороте сечения 0 — вниз по глобальной Z.
        var trap = new FemMemberLoad
        {
            LoadCaseId = 1, MemberId = 7, CoordinateSystem = "local", DistributionType = "trapezoidal",
            QyStart = -q, QyEnd = 0,
        };
        r = FemRcModelAdapter.Adapt(Cantilever([trap]));
        // Треугольная нагрузка q·(1 − x/L), максимум у заделки: δ = qL⁴/30EI.
        TestHarness.CheckRel("прогиб конца от местной трапеции", -TipUz(r), q * Math.Pow(l, 4) / (30 * ei), 1e-9);

        // Поворот сечения на 90°: местная −y — горизонтальная, вертикального прогиба нет.
        r = FemRcModelAdapter.Adapt(Cantilever([trap], 90));
        TestHarness.CheckLess("при повороте 90° прогиб по Z ≈ 0", Math.Abs(TipUz(r)), 1e-12);
    }

    /// <summary>Балка с заделкой и шарнирным концом: нагрузка КонЭ → концевые силы КЭ, реакции 5qL/8 и 3qL/8.</summary>
    private static void RunReleasedBeamLoad()
    {
        TestHarness.Section("FemRcModelAdapter: нагрузка на стержень с шарниром");
        const double l = 4, q = 10e3;
        var input = Cantilever([new FemMemberLoad
        {
            LoadCaseId = 1, MemberId = 7, CoordinateSystem = "global", DistributionType = "uniform", QzStart = -q, QzEnd = -q,
        }]);
        // Один КЭ на всю длину, шарнир (My, Mz) у конца J, опора по поступательным DOF узла 5.
        var single = El(1, "beam", [1, 5], "1");
        single.ReleaseJ = 0b11_0000;
        input = new FemRcModelInput
        {
            MeshNodes = input.MeshNodes.Where(n => n.NodeTag is "1" or "5").ToList(), MeshElements = [single],
            Nodes = input.Nodes, Members = input.Members, Properties = input.Properties, LoadCases = input.LoadCases,
            MemberLoads = input.MemberLoads, Stages = input.Stages,
            Supports = [new FemMeshNodeSupport { NodeTag = "5", Mask = 0b111 }],
        };
        var r = FemRcModelAdapter.Adapt(input);
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        TestHarness.Check("нагрузка — концевыми силами КЭ", r.Model.LoadCases[0].BeamEnds.Count == 1 && r.Model.LoadCases[0].Nodal.Count == 0);
        var build = RcStructuralMeshBuilder.Build(r.Model, new LinearRcSectionFactory());
        var f = build.Combination(r.Model.Stages[0].Loads);
        var u = build.Mesh.SolveLinear(f, build.Bc);
        var react = build.Mesh.ComputeReactions(u, build.Bc, fExternal: f);
        TestHarness.CheckRel("реакция шарнирного конца 3qL/8", react[build.Dof(5, 2)], 3 * q * l / 8, 1e-9);
        TestHarness.CheckRel("реакция заделки 5qL/8", react[build.Dof(1, 2)], 5 * q * l / 8, 1e-9);
    }

    /// <summary>
    /// Балка с заделками по концам из одного КЭ, равномерная нагрузка на КЭ сетки: перемещений нет, усилия концов — одни
    /// закреплённые силы пролётной нагрузки (Q = qL/2, M = qL²/12). Сверка CSfea с ЛИРОЙ 13.10: нагрузка на стержни без
    /// шарниров уходила в узлы, и усилия концов были K·d без них (у колонн N постоянен по длине вопреки с. в.).
    /// </summary>
    private static void RunFixedBeamSpanLoadEndForces()
    {
        TestHarness.Section("FemRcModelAdapter: пролётная нагрузка в усилиях концов стержня без шарниров");
        const double l = 4, q = 10e3;
        var load = new FemElementLoad { LoadCaseId = 1, LoadKind = FemElementLoadKinds.Uniform, Axis = "z" };
        load.SetTargetTags(["1"]);
        load.SetValues([-q]);
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = [N(1, 0, 0), N(2, l, 0)], MeshElements = [El(1, "beam", [1, 2])], Properties = new Props(),
            LoadCases = [new FemLoadCase { Id = 1, Tag = "q" }], ElementLoads = [load], Stages = [Stage(1)],
            Supports = [new FemMeshNodeSupport { NodeTag = "1", Mask = 0b111111 }, new FemMeshNodeSupport { NodeTag = "2", Mask = 0b111111 }],
        });
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        TestHarness.Check("нагрузка — концевыми силами КЭ", r.Model.LoadCases[0].BeamEnds.Count == 1 && r.Model.LoadCases[0].Nodal.Count == 0);
        TestHarness.CheckRel("ΣFz стадии = −qL", r.StageTotals[0].Fz, -q * l, 1e-12);
        var f = RcLinearAnalysis.Run(r.Model).Cases[0].Fields;
        var b = f.BeamForces;
        TestHarness.CheckLess("N = 0", Math.Abs(b[0]) + Math.Abs(b[6]), 1e-6);
        TestHarness.CheckRel("|Q| начала = qL/2", Math.Abs(b[1]) + Math.Abs(b[2]), q * l / 2, 1e-9);
        TestHarness.CheckRel("|Q| конца = qL/2", Math.Abs(b[7]) + Math.Abs(b[8]), q * l / 2, 1e-9);
        TestHarness.CheckRel("|M| начала = qL²/12", Math.Abs(b[4]) + Math.Abs(b[5]), q * l * l / 12, 1e-9);
        TestHarness.CheckRel("|M| конца = qL²/12", Math.Abs(b[10]) + Math.Abs(b[11]), q * l * l / 12, 1e-9);
        TestHarness.CheckRel("равновесие КЭ: |Q начала + Q конца| = qL", Math.Abs(b[1] + b[2] + b[7] + b[8]), q * l, 1e-9);
    }

    /// <summary>Нагрузка на пластины и собственный вес сеточного уровня — ΣF стадии = q·A + γ·h·A.</summary>
    private static void RunMeshLoadsAndSelfWeight()
    {
        TestHarness.Section("FemRcModelAdapter: нагрузки сеточного уровня и собственный вес");
        var nodes = new[] { N(1, 0, 0), N(2, 2, 0), N(3, 0, 3), N(4, 2, 3) };
        var load = new FemElementLoad { LoadCaseId = 1, LoadKind = FemElementLoadKinds.Uniform, Axis = "z" };
        load.SetTargetTags(["1"]);
        load.SetValues([-5e3]);
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = nodes, MeshElements = [El(1, "shell", [1, 2, 3, 4])], Properties = new Props(),
            LoadCases = [new FemLoadCase { Id = 1, Tag = "q", SelfWeightFactor = 1.1 }], ElementLoads = [load],
            Stages = [new FemRcStage("S", [(1, 2.0)])],
        });
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        TestHarness.CheckRel("ΣFz = 2·(q + 1,1·γh)·A", r.StageTotals[0].Fz, 2 * (-5e3 - 1.1 * 25e3 * 0.2) * 6, 1e-12);
    }

    private static void RunKinematicAndMissingCases()
    {
        TestHarness.Section("FemRcModelAdapter: кинематика — ошибки; отсутствующие загружения");
        var input = Cantilever([]);
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = input.MeshNodes, MeshElements = input.MeshElements,
            Nodes = [.. input.Nodes, new FemNode { Id = 3, NodeTag = "3", X = 10 }], Members = input.Members,
            Properties = input.Properties, LoadCases = input.LoadCases,
            KinematicLoads =
            [
                new FemKinematicLoad { LoadCaseId = 1, NodeId = 3, Dof = 3, Value = 0.01 },
                new FemKinematicLoad { LoadCaseId = 1, NodeId = 2, Dof = 7, Value = 0.01 },
                new FemKinematicLoad { LoadCaseId = 1, NodeId = 2, Dof = 1, Value = 0.01 },
                new FemKinematicLoad { LoadCaseId = 1, NodeId = 2, Dof = 1, Value = 0.02 },
            ],
            Stages = [Stage(1), Stage(9), new FemRcStage("пусто", [])],
        });
        var codes = r.Diagnostics.Where(d => d.IsError).Select(d => d.Code).ToHashSet();
        TestHarness.Check("кинематика больше не «не поддерживается»", !codes.Contains("kinematic_not_supported"));
        TestHarness.Check("узел схемы без узла сетки", codes.Contains("kinematic_node_not_in_mesh"), string.Join(", ", codes));
        TestHarness.Check("DOF вне 1…6", codes.Contains("kinematic_dof_invalid"), string.Join(", ", codes));
        TestHarness.Check("повтор DOF узла в загружении", codes.Contains("kinematic_duplicate"), string.Join(", ", codes));
        TestHarness.Check("нет загружения", codes.Contains("stage_load_case_missing"));
        TestHarness.Check("пустая стадия", codes.Contains("stage_empty"));
    }

    /// <summary>
    /// Свободный узел схемы 3 с силой в 0,4 мм от конца консоли (узел схемы 2 → узел сетки 5): сетка слила их точки, у
    /// узла сетки источник — 2; сила узла 3 идёт в узел сетки 5 по положению, информационное сообщение вместо ошибки.
    /// </summary>
    private static void RunNodeLoadOnMergedNode()
    {
        TestHarness.Section("FemRcModelAdapter: узловая нагрузка узла схемы, слитого сеткой с соседним");
        var input = Cantilever([]);
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = input.MeshNodes, MeshElements = input.MeshElements,
            Nodes = [.. input.Nodes, new FemNode { Id = 3, NodeTag = "3", X = 4.0004 }], Members = input.Members,
            Properties = input.Properties, LoadCases = input.LoadCases, Stages = input.Stages,
            NodeLoads = [new FemNodeLoad { LoadCaseId = 1, NodeId = 3, Fz = -1e3 }],
        });
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        var nodal = r.Model.LoadCases.Single(c => c.Id == 1).Nodal;
        TestHarness.Check("сила в узле сетки 5", nodal.Count == 1 && nodal[0].NodeId == 5 && nodal[0].Force[2] == -1e3,
            string.Join("; ", nodal.Select(n => $"{n.NodeId}: {n.Force[2]}")));
        TestHarness.Check("сообщение schema_node_mesh_by_position",
            r.Diagnostics.Any(d => d.Code == "schema_node_mesh_by_position" && !d.IsError && d.SourceKeys!.SequenceEqual(["3"])));
    }

    /// <summary>
    /// Консоль L = 4 с заданным прогибом конца δ (узел схемы 2 → узел сетки 5, Dof 3 → DOF 2): RcPrescribed с DOF − 1;
    /// линейный расчёт — сила в конце R_z = 3EIδ/L³ и момент заделки M_y = L·R_z = 3EIδ/L² (равновесие моментов вокруг y),
    /// вертикальный изгиб — вокруг местной Z (EIz, как в <see cref="RunCantileverMemberLoads"/>).
    /// </summary>
    private static void RunKinematicSettlement()
    {
        TestHarness.Section("FemRcModelAdapter: кинематика → заданное перемещение и линейный расчёт");
        const double l = 4, delta = -0.012;
        var input = Cantilever([]);
        var r = FemRcModelAdapter.Adapt(new FemRcModelInput
        {
            MeshNodes = input.MeshNodes, MeshElements = input.MeshElements, Nodes = input.Nodes, Members = input.Members,
            Properties = input.Properties, LoadCases = input.LoadCases, Stages = input.Stages,
            KinematicLoads = [new FemKinematicLoad { LoadCaseId = 1, NodeId = 2, Dof = 3, Value = delta }],
        });
        TestHarness.Check("нет ошибок", !r.HasErrors, string.Join("; ", r.Report));
        var pre = r.Model.LoadCases.Single(c => c.Id == 1).Prescribed;
        TestHarness.Check("RcPrescribed(5, 2, δ)", pre.Count == 1 && pre[0] == new RcPrescribed(5, 2, delta),
            string.Join(", ", pre));
        if (r.HasErrors) return;
        var run = RcLinearAnalysis.Run(r.Model);
        var build = run.Build;
        var u = run.Cases[0].U;
        TestHarness.CheckRel("uz конца = δ", u[build.Dof(5, 2)], delta, 1e-12);
        TestHarness.CheckRel("uz середины = δ·(3ξ² − ξ³)/2 при ξ = ½", u[build.Dof(3, 2)], delta * (3 * 0.25 - 0.125) / 2, 1e-9);
        var f = run.Cases[0].Fields;
        double[] Reaction(int node)
        {
            int k = Array.IndexOf(f.ReactionNodeIds, node);
            return k < 0 ? new double[6] : f.Reactions.Skip(6 * k).Take(6).ToArray();
        }
        double ei = E * Iz;
        TestHarness.CheckRel("R_z конца = 3EIδ/L³", Reaction(5)[2], 3 * ei * delta / (l * l * l), 1e-9);
        TestHarness.CheckRel("R_z заделки = −3EIδ/L³", Reaction(1)[2], -3 * ei * delta / (l * l * l), 1e-9);
        TestHarness.CheckRel("M_y заделки = 3EIδ/L²", Reaction(1)[4], 3 * ei * delta / (l * l), 1e-9);
    }
}
