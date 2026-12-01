using System.Text.Json;
using CScore.Fem;
using CScore.Fem.Wizards;
using Xunit;
using static CScore.Fem.Wizards.BeamSupportPresets;

namespace CScore.Tests.Fem.Wizards;

public class BeamWizardTests
{
    static BeamLoadCaseParams Case(string tag, params BeamLoadParams[] loads) => new() { Tag = tag, Loads = [.. loads] };

    static void Near(double expected, double actual) => Assert.Equal(expected, actual, 9);

    [Fact]
    public void SingleSpan_NodesMembersMasksAndUniformLoad()
    {
        var p = new BeamWizardParams { Spans = [6], LoadCases = [Case("q", new BeamLoadParams { Q1 = 10 })] };
        var m = BeamWizard.Generate(p);

        Assert.Equal(["1", "2"], m.Nodes.Select(n => n.NodeTag));
        Assert.Equal([0.0, 6.0], m.Nodes.Select(n => n.X));
        Assert.Equal(PinnedFixed | PlaneLock, m.Nodes[0].DofMask);
        Assert.Equal(PinnedSliding | PlaneLock, m.Nodes[1].DofMask);
        var b = Assert.Single(m.Members);
        Assert.Equal(("B1", "beam", "[1,2]", -1), (b.ElemTag, b.ElemType, b.NodeIdsJson, b.Id));
        Assert.Equal(BeamWizard.RoleBeam, m.MemberRoles["B1"]);
        Assert.Equal(0.5, m.MeshBarStepM);

        var lc = Assert.Single(m.LoadCases);
        Assert.Equal((-1, "q", FemSp20Types.Permanent), (lc.Id, lc.Tag, lc.Sp20Type));
        var ml = Assert.Single(m.MemberLoads);
        Assert.Equal(("global", "uniform", -1, -1), (ml.CoordinateSystem, ml.DistributionType, ml.MemberId, ml.LoadCaseId));
        Assert.Equal((0.0, 0.0), (ml.StartOffsetM, ml.EndOffsetM));
        Assert.Equal((-10000.0, -10000.0), (ml.QzStart, ml.QzEnd)); // q вниз → −Z, Н/м
    }

    [Fact]
    public void PointLoad_SplitsSpan_AndAllSegmentsGetDistributed()
    {
        var p = new BeamWizardParams
        {
            Spans = [3, 3], ConsoleRight = 1.5,
            LoadCases = [Case("A", new() { Q1 = 2 }, new() { Kind = BeamLoadKind.Point, Span = "2", X = 1, Fz = 5, My = 3 })],
        };
        var m = BeamWizard.Generate(p);

        Assert.Equal([0.0, 3, 4, 6, 7.5], m.Nodes.Select(n => n.X));
        Assert.Equal(0, m.Nodes[2].DofMask);  // узел под силой — не опора
        Assert.Equal(0, m.Nodes[4].DofMask);  // конец консоли
        Assert.Equal(["B1", "B2", "B3", "B4"], m.Members.Select(x => x.ElemTag));
        Assert.Equal(4, m.MemberLoads.Count);
        Assert.All(m.MemberLoads, l => Assert.Equal(-2000, l.QzStart));
        var nl = Assert.Single(m.NodeLoads);
        Assert.Equal((m.Nodes[2].Id, -5000.0, 3000.0), (nl.NodeId, nl.Fz, nl.My));
    }

    [Fact]
    public void PartialTrapezoid_CutByNode_InterpolatesAndOffsets()
    {
        var p = new BeamWizardParams
        {
            Spans = [6],
            LoadCases =
            [
                Case("T", new BeamLoadParams { Span = "1", From = 1, To = 4, Q1 = 0, Q2 = 6 }),
                Case("P", new BeamLoadParams { Kind = BeamLoadKind.Point, Span = "1", X = 2, Fz = 1 }),
            ],
        };
        var m = BeamWizard.Generate(p);
        var t = m.MemberLoads.Where(l => l.LoadCaseId == m.LoadCases[0].Id).ToList();
        Assert.Equal(2, t.Count);
        Assert.Equal("trapezoidal", t[0].DistributionType);
        Near(1, t[0].StartOffsetM); Near(0, t[0].EndOffsetM);
        Near(0, t[0].QzStart); Near(-2000, t[0].QzEnd);
        Near(0, t[1].StartOffsetM); Near(2, t[1].EndOffsetM);
        Near(-2000, t[1].QzStart); Near(-6000, t[1].QzEnd); // q от 0 до 6 на 1…4 м: в x = 2 — 2, в x = 4 — 6
    }

    [Fact]
    public void LeftConsole_ShiftsSupports()
    {
        var p = new BeamWizardParams { Spans = [6], ConsoleLeft = 2, LoadCases = [Case("A")] };
        var m = BeamWizard.Generate(p);
        Assert.Equal([0.0, 2, 8], m.Nodes.Select(n => n.X));
        Assert.Equal(0, m.Nodes[0].DofMask);
        Assert.NotEqual(0, m.Nodes[1].DofMask);
    }

    [Fact]
    public void Plane_DropsYComponents_SpatialKeepsThem()
    {
        var p = new BeamWizardParams
        {
            Spans = [6],
            LoadCases = [Case("A", new() { Direction = BeamLoadDirection.Y, Q1 = 4 },
                new() { Kind = BeamLoadKind.Point, Span = "1", X = 3, Fy = 1, Mx = 2, Mz = 3 })],
        };
        var plane = BeamWizard.Generate(p);
        Assert.Empty(plane.MemberLoads);
        Assert.Empty(plane.NodeLoads);

        p.Spatial = true;
        var space = BeamWizard.Generate(p);
        Assert.Equal(2, space.MemberLoads.Count); // сила в x = 3 делит пролёт на два КонЭ
        Assert.All(space.MemberLoads, l => Assert.Equal((4000.0, 0.0), (l.QyStart, l.QzStart)));
        var nl = Assert.Single(space.NodeLoads);
        Assert.Equal((1000.0, 2000.0, 3000.0), (nl.Fy, nl.Mx, nl.Mz));
        Assert.Equal(PinnedFixed, space.Nodes[0].DofMask); // без PlaneLock
    }

    [Fact]
    public void LoadCaseFields_FromKindGammaSelfWeight()
    {
        var p = new BeamWizardParams
        {
            Spans = [6],
            LoadCases = [new() { Tag = " S ", Kind = FemWizardLoadCaseKind.Snow, GammaF = 1.4, SelfWeight = true }],
        };
        var lc = Assert.Single(BeamWizard.Generate(p).LoadCases);
        Assert.Equal(("S", FemSp20Types.ShortTerm, "snow", (double?)1.4, (double?)1.0),
            (lc.Tag, lc.Sp20Type, lc.LoadType, lc.GammaFUnfav, lc.SelfWeightFactor));
    }

    [Fact]
    public void SamePointTwice_SumsIntoOneNodeLoad()
    {
        var p = new BeamWizardParams
        {
            Spans = [6],
            LoadCases = [Case("A", new() { Kind = BeamLoadKind.Point, Span = "1", X = 3, Fz = 1 },
                new() { Kind = BeamLoadKind.Point, Span = "1", X = 3, Fz = 2 })],
        };
        Assert.Equal(-3000, Assert.Single(BeamWizard.Generate(p).NodeLoads).Fz);
    }

    [Fact]
    public void ZeroLoads_AreSkipped()
    {
        var p = new BeamWizardParams
        {
            Spans = [6], LoadCases = [Case("A", new() { Q1 = 0 }, new() { Kind = BeamLoadKind.Point, Span = "1", X = 1 })],
        };
        var m = BeamWizard.Generate(p);
        Assert.Empty(m.MemberLoads);
        Assert.Empty(m.NodeLoads);
        Assert.Equal(2, m.Nodes.Count); // нулевая сила не делит пролёт
    }

    [Fact]
    public void Deterministic()
    {
        var p = new BeamWizardParams
        {
            Spans = [4, 5], ConsoleLeft = 1,
            LoadCases = [Case("A", new() { Q1 = 1 }, new() { Kind = BeamLoadKind.Point, Span = "2", X = 2.5, Fz = 1 })],
        };
        static string Dump(FemWizardModel m) =>
            JsonSerializer.Serialize(new { m.Nodes, m.Members, m.LoadCases, m.MemberLoads, m.NodeLoads });
        Assert.Equal(Dump(BeamWizard.Generate(p)), Dump(BeamWizard.Generate(p)));
    }

    [Fact]
    public void InvalidParams_Throw() =>
        Assert.Throws<ArgumentException>(() => BeamWizard.Generate(new BeamWizardParams { Spans = [] }));
}
