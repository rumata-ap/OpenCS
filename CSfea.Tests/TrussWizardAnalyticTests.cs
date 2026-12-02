using System.Text.Json;
using CScore.Fem;
using CScore.Fem.Wizards;
using CSfea.CScoreBridge.Structural;
using CSfea.Core;

namespace CSfea.Tests;

/// <summary>Мастер фермы (срез 3) против метода сечений: модель мастера → сетка → линейный CSfea.</summary>
public class TrussWizardAnalyticTests
{
    const double E = 2.06e11, Rel = 1e-6;

    sealed class Props : IFemElementStiffnessSource
    {
        public FemShellStiffness? Shell(FemElement e) => null;
        public FemBarStiffness? Bar(FemElement e) => new(E, E / 2.6, 2e-3, 1e-6, 1e-6, 2e-6);
        public double? UnitWeight(FemElement e) => null;
        public bool IsWithoutStiffness(FemElement e) => false;
        public double? BarArea(FemElement e) => 2e-3;
    }

    sealed record Run(RcSecantStepFields F, FemWizardModel M, List<FemMeshNode> Nodes, List<FemElement> Elements);

    static Run Solve(TrussWizardParams p, int caseIndex = 0)
    {
        var m = TrussWizard.Generate(p);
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
        return new(run.LastConvergedFields()!, m, meshNodes, elements);
    }

    /// <summary>Продольная сила КонЭ, кН (со знаком конечного усилия КЭ у конца I первого КЭ КонЭ).</summary>
    static double Axial(Run r, string member)
    {
        var first = FemMemberGroup.ParseTags(r.M.Members.Single(x => x.ElemTag == member).NodeIdsJson)[0];
        string start = r.Nodes.Single(n => n.SourceNodeTag == first).NodeTag;
        foreach (var e in r.Elements.Where(e => e.SourceMemberTag == member))
        {
            var ends = JsonSerializer.Deserialize<int[]>(e.NodeIdsJson)!;
            if (ends[0].ToString() != start) continue;
            int o = Array.IndexOf(r.F.BeamIds, int.Parse(e.ElemTag)) * RcSecantStepFields.BeamForceComponents;
            return r.F.BeamForces[o] / 1e3;
        }
        throw new InvalidOperationException($"{member}: нет первого КЭ");
    }

    static double SumRz(Run r) => Enumerable.Range(0, r.F.ReactionNodeIds.Length).Sum(i => r.F.Reactions[6 * i + 2]) / 1e3;

    static TrussLoadCaseParams TopNodes(double p, string node = "all") =>
        new() { Tag = "P", Loads = [new() { Chord = TrussChord.Top, Node = node, Fz = p }] };

    [Fact]
    public void Pratt_MethodOfSections()
    {
        var r = Solve(new() { Span = 12, Panels = 6, Height = 2, LoadCases = [TopNodes(10)] });
        Assert.Equal(40, Math.Abs(Axial(r, "BC3")), Rel * 40);
        Assert.Equal(45, Math.Abs(Axial(r, "TC3")), Rel * 45);
        Assert.True(Axial(r, "BC3") * Axial(r, "TC3") < 0);
        Assert.Equal(5 * Math.Sqrt(2), Math.Abs(Axial(r, "W6")), Rel * 10);
        Assert.Equal(25 * Math.Sqrt(2), Math.Abs(Axial(r, "W2")), Rel * 40);
        Assert.Equal(70, SumRz(r), Rel * 70);
    }

    [Fact]
    public void Triangle_RidgeForce()
    {
        var r = Solve(new()
        {
            Outline = TrussOutline.Triangular, Span = 6, Panels = 2, RidgeHeight = 2, LoadCases = [TopNodes(10, "2")],
        });
        Assert.Equal(7.5, Math.Abs(Axial(r, "BC1")), Rel * 10);
        Assert.Equal(10 * Math.Sqrt(13) / 4, Math.Abs(Axial(r, "TC1")), Rel * 10);
        Assert.Equal(0, Axial(r, "W1"), Rel * 10);
    }

    [Fact]
    public void Warren_MethodOfSections()
    {
        var r = Solve(new() { Lattice = TrussLattice.Triangular, Span = 8, Panels = 4, Height = 2, LoadCases = [TopNodes(10)] });
        Assert.Equal(10, Math.Abs(Axial(r, "BC2")), Rel * 10);
        Assert.Equal(10, Math.Abs(Axial(r, "TC1")), Rel * 10);
        Assert.Equal(20, SumRz(r), Rel * 20);
    }

    public static TheoryData<TrussOutline, TrussLattice, TrussChord, TrussJoints> Variants()
    {
        var d = new TheoryData<TrussOutline, TrussLattice, TrussChord, TrussJoints>();
        foreach (var o in Enum.GetValues<TrussOutline>())
            foreach (var l in Enum.GetValues<TrussLattice>())
                foreach (var s in Enum.GetValues<TrussChord>())
                    foreach (var j in Enum.GetValues<TrussJoints>())
                    {
                        var p = new TrussWizardParams { Outline = o, Lattice = l, Supports = s, Joints = j, Panels = 6,
                            LoadCases = [new() { Tag = "Q", Loads = [new() { Kind = TrussLoadKind.Distributed, Q = 10 }] }] };
                        if (TrussWizardValidator.Validate(p).Count == 0) d.Add(o, l, s, j);
                    }
        return d;
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void AllVariants_Solve_VerticalEquilibrium(TrussOutline o, TrussLattice l, TrussChord s, TrussJoints j)
    {
        var p = new TrussWizardParams
        {
            Outline = o, Lattice = l, Supports = s, Joints = j, Panels = 6,
            LoadCases = [new() { Tag = "Q", Loads = [new() { Kind = TrussLoadKind.Distributed, Q = 10, ToNodes = false }] }],
        };
        var r = Solve(p);
        var t = TrussWizard.Layout(p);
        double top = t.Bars.Where(b => b.Kind == TrussBarKind.TopChord)
            .Sum(b => Math.Sqrt(Math.Pow(t.Nodes[b.B].X - t.Nodes[b.A].X, 2) + Math.Pow(t.Nodes[b.B].Z - t.Nodes[b.A].Z, 2)));
        Assert.Equal(10 * top, SumRz(r), 1e-6 * 10 * top);
    }

    [Theory]
    [InlineData(TrussJoints.Rigid)]
    [InlineData(TrussJoints.ContinuousChords)]
    public void RigidOrContinuous_ChordForceClose(TrussJoints joints)
    {
        var r = Solve(new() { Span = 12, Panels = 6, Height = 2, Joints = joints, LoadCases = [TopNodes(10)] });
        Assert.Equal(40, Math.Abs(Axial(r, "BC3")), 0.03 * 40);
    }

    /// <summary>Таблицы усилий от единичных нагрузок серии 1.460.3-23.98 вып. 1 (листы КМ-60…КМ-62), загружение № 1:
    /// S0 в узлах верхнего пояса, 0,5·S0 в крайних. Оси: 1040 мм на опоре, уклон 0,1; усилия в долях S0, растяжение «+»,
    /// в таблице округлены до 0,1.</summary>
    public static TheoryData<double, int, double, double[], double[], double[]> MolodechnoSeries() => new()
    {
        { 18, 12, 1.94, [-3.2, -6.5, -7.2, -7.2, -6.5, -3.2], [5.6, 7.3, 7.0, 7.3, 5.6],
          [3.8, -3.3, 1.3, -1.2, -0.3, 0.3, 0.3, -0.3, -1.2, 1.3, -3.3, 3.8] },
        { 24, 16, 2.24, [-4.4, -9.6, -11.3, -11.2, -11.2, -11.3, -9.6, -4.4], [7.8, 10.9, 11.6, 10.7, 11.6, 10.9, 7.8],
          [5.4, -4.6, 2.3, -2.1, 0.6, -0.5, -0.8, 0.7, 0.7, -0.8, -0.5, 0.6, -2.1, 2.3, -4.6, 5.4] },
        { 30, 20, 2.54, [-5.7, -12.6, -15.5, -16.2, -15.5, -15.5, -16.2, -15.5, -12.6, -5.7],
          [10.0, 14.6, 16.2, 16.0, 14.8, 16.0, 16.2, 14.6, 10.0],
          [6.9, -5.9, 3.4, -3.1, 1.3, -1.3, -0.2, 0.2, -1.2, 1.2, 1.2, -1.2, 0.2, -0.2, -1.3, 1.3, -3.1, 3.4, -5.9, 6.9] },
    };

    [Theory]
    [MemberData(nameof(MolodechnoSeries))]
    public void Molodechno_MatchesSeriesTable(double span, int panels, double ridge, double[] top, double[] bottom, double[] web)
    {
        int last = panels / 2 + 1;
        var r = Solve(new()
        {
            Outline = TrussOutline.Gable, Lattice = TrussLattice.Triangular, Supports = TrussChord.Top,
            Span = span, Panels = panels, Height = 1.04, RidgeHeight = ridge,
            LoadCases = [new() { Tag = "S0", Loads = [
                new() { Chord = TrussChord.Top, Node = "all", Fz = 1 },
                new() { Chord = TrussChord.Top, Node = "1", Fz = -0.5 },
                new() { Chord = TrussChord.Top, Node = last.ToString(), Fz = -0.5 }] }],
        });
        double tension = Math.Sign(Axial(r, "BC1"));      // знак растяжения в конечных усилиях КЭ
        // Таблица дана с одним знаком после запятой; отдельные значения отличаются от точного решения метода сечений
        // на единицу разряда: B2 фермы 18 м — (2,5·4,5 − 1,5)/1,49·√1,01 = 6,576 против 6,5; P5, P12 фермы 24 м —
        // 0,4996 (моменты относительно пересечения B3 и H2, x = −10,4 м) против 0,6. Допуск — одна единица разряда.
        const double Tol = 0.11;
        var rows = top.Select((v, i) => ($"TC{i + 1}", v)).Concat(bottom.Select((v, i) => ($"BC{i + 1}", v)))
            .Concat(web.Select((v, i) => ($"W{i + 1}", v)))
            .Select(x => (Tag: x.Item1, Table: x.v, Fem: tension * Axial(r, x.Item1))).ToList();
        var bad = rows.Where(x => Math.Abs(x.Table - x.Fem) > Tol).Select(x => $"{x.Tag}: {x.Table} / {x.Fem:F3}").ToList();
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        if (span == 18) Assert.Equal(-6.5763, tension * Axial(r, "TC2"), 1e-4);
        else if (span == 24) Assert.Equal(0.4996, tension * Axial(r, "W5"), 1e-4);
        Assert.Equal(panels / 2, SumRz(r), 1e-6 * panels);       // Rл + Rпр
    }

    [Fact]
    public void Molodechno_ContinuousChords_Symmetric()
    {
        var r = Solve(new()
        {
            Outline = TrussOutline.Gable, Lattice = TrussLattice.Triangular, Supports = TrussChord.Top,
            Joints = TrussJoints.ContinuousChords, Span = 18, Panels = 12, Height = 1.04, RidgeHeight = 1.94,
            LoadCases = [TopNodes(10)],
        });
        Assert.Equal(70, SumRz(r), Rel * 70);
        Assert.Equal(Math.Abs(Axial(r, "W1")), Math.Abs(Axial(r, "W12")), 1e-6);
    }

    [Fact]
    public void RigidWithAllNodesHinged_EqualsPinned()
    {
        var r = Solve(new()
        {
            Span = 12, Panels = 6, Height = 2, Joints = TrussJoints.Rigid,
            HingedNodes = [.. Enumerable.Range(1, 14).Select(i => i.ToString())], LoadCases = [TopNodes(10)],
        });
        Assert.Equal(40, Math.Abs(Axial(r, "BC3")), Rel * 40);
        Assert.Equal(25 * Math.Sqrt(2), Math.Abs(Axial(r, "W2")), Rel * 40);
    }
}
