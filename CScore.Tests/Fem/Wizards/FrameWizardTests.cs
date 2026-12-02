using CScore.Fem;
using CScore.Fem.Editing;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class FrameWizardTests
{
    static FrameWizardParams TwoByTwo() => new()
    {
        Spans = [6, 4], Storeys = [4, 3], ConsoleRight = 1.5,
        LoadCases =
        [
            new() { Tag = "Пол", Kind = FemWizardLoadCaseKind.ShortTerm, Loads = [new() { Q = 10 }] },
            new() { Tag = "W", Kind = FemWizardLoadCaseKind.Wind, SelfWeight = true,
                Loads = [new() { Kind = FrameLoadKind.Node, Storey = "all", Axis = "1", Fx = 5 },
                         new() { Kind = FrameLoadKind.Node, Storey = "2", Axis = "1", Fz = 2, My = 3 }] },
        ],
    };

    [Fact]
    public void Nodes_LevelByLevel_LeftToRight()
    {
        var m = FrameWizard.Generate(TwoByTwo());
        Assert.Equal(11, m.Nodes.Count);
        Assert.Equal(Enumerable.Range(1, 11).Select(i => i.ToString()), m.Nodes.Select(n => n.NodeTag));
        Assert.Equal([(0.0, 0.0), (6, 0), (10, 0), (0, 4), (6, 4), (10, 4), (11.5, 4), (0, 7), (6, 7), (10, 7), (11.5, 7)],
            m.Nodes.Select(n => (n.X, n.Z)));
        Assert.All(m.Nodes, n => Assert.Equal(0, n.Y));
        Assert.Equal([63, 63, 63, 0, 0, 0, 0, 0, 0, 0, 0], m.Nodes.Select(n => n.DofMask));
    }

    [Fact]
    public void Members_ColumnsThenBeams_WithRoles()
    {
        var m = FrameWizard.Generate(TwoByTwo());
        Assert.Equal(["C1", "C2", "C3", "C4", "C5", "C6", "B1", "B2", "B3", "B4", "B5", "B6"], m.Members.Select(x => x.ElemTag));
        Assert.Equal("[1,4]", m.Members[0].NodeIdsJson);
        Assert.Equal("[6,10]", m.Members[5].NodeIdsJson);
        Assert.Equal("[4,5]", m.Members[6].NodeIdsJson);
        Assert.Equal("[6,7]", m.Members[8].NodeIdsJson);
        Assert.Equal(FrameWizard.RoleColumn, m.MemberRoles["C4"]);
        Assert.Equal(FrameWizard.RoleBeam, m.MemberRoles["B6"]);
        Assert.All(m.Members, x => Assert.False(x.HasReleases));
    }

    [Fact]
    public void PinnedJoints_ReleaseSpanBeamEnds_NotConsoles()
    {
        var p = TwoByTwo();
        p.Joints = FrameJoints.Pinned;
        var m = FrameWizard.Generate(p);
        foreach (var tag in new[] { "B1", "B2", "B4", "B5" })
        {
            var b = m.Members.Single(x => x.ElemTag == tag);
            Assert.Equal((MemberReleasesSummary.Hinge, MemberReleasesSummary.Hinge), (b.ReleaseI, b.ReleaseJ));
        }
        Assert.False(m.Members.Single(x => x.ElemTag == "B3").HasReleases);
        Assert.All(m.Members.Where(x => x.ElemTag[0] == 'C'), c => Assert.False(c.HasReleases));
    }

    [Fact]
    public void PinnedBase_FreesInPlaneRotationOnly()
    {
        var p = TwoByTwo();
        p.BaseSupport = FrameBaseSupport.Pinned;
        Assert.All(FrameWizard.Generate(p).Nodes.Take(3), n => Assert.Equal(FemBoundaryDofs.All & ~BeamSupportPresets.Ry, n.DofMask));
    }

    [Fact]
    public void Loads_DistributedOnEveryBeam_NodeSummed()
    {
        var m = FrameWizard.Generate(TwoByTwo());
        Assert.Equal(2, m.LoadCases.Count);
        Assert.Equal((1.0, "wind"), (m.LoadCases[1].SelfWeightFactor!.Value, m.LoadCases[1].LoadType));
        var dist = m.MemberLoads.Where(l => l.LoadCaseId == m.LoadCases[0].Id).ToList();
        Assert.Equal(6, dist.Count);
        Assert.All(dist, l =>
        {
            Assert.Equal(("global", "uniform"), (l.CoordinateSystem, l.DistributionType));
            Assert.Equal((-10000.0, -10000.0), (l.QzStart, l.QzEnd));
        });
        var nodes = m.NodeLoads.Where(l => l.LoadCaseId == m.LoadCases[1].Id).ToList();
        Assert.Equal(2, nodes.Count);
        var top = nodes.Single(l => l.NodeId == m.Nodes.Single(n => n.NodeTag == "8").Id);
        Assert.Equal((5000.0, -2000.0, 3000.0), (top.Fx, top.Fz, top.My));
        Assert.Equal(5000, nodes.Single(l => l.NodeId == m.Nodes.Single(n => n.NodeTag == "4").Id).Fx);
    }

    [Fact]
    public void Deterministic()
    {
        string A() => System.Text.Json.JsonSerializer.Serialize(FrameWizard.Generate(TwoByTwo()));
        Assert.Equal(A(), A());
    }
}
