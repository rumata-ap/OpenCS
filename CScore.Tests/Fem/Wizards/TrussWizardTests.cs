using CScore.Fem;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class TrussWizardTests
{
    static TrussWizardParams Pratt(TrussJoints joints = TrussJoints.Pinned) => new()
    {
        Span = 12, Panels = 6, Height = 2, Joints = joints,
        LoadCases =
        [
            new() { Tag = "P", Loads = [new() { Chord = TrussChord.Top, Node = "all", Fz = 10 },
                                        new() { Chord = TrussChord.Bottom, Node = "4", Fx = 2 }] },
            new() { Tag = "S", Loads = [new() { Kind = TrussLoadKind.Distributed, Q = 5 }] },
            new() { Tag = "Q", Loads = [new() { Kind = TrussLoadKind.Distributed, Chord = TrussChord.Bottom, Q = 3, ToNodes = false }] },
        ],
    };

    [Fact]
    public void Nodes_BottomThenTop_SupportsAtChordEnds()
    {
        var m = TrussWizard.Generate(Pratt());
        Assert.Equal(14, m.Nodes.Count);
        Assert.Equal(Enumerable.Range(1, 14).Select(i => i.ToString()), m.Nodes.Select(n => n.NodeTag));
        Assert.Equal((0.0, 0.0), (m.Nodes[0].X, m.Nodes[0].Z));
        Assert.Equal((12.0, 2.0), (m.Nodes[13].X, m.Nodes[13].Z));
        Assert.Equal(BeamSupportPresets.PinnedFixed, m.Nodes[0].DofMask);
        Assert.Equal(BeamSupportPresets.PinnedSliding, m.Nodes[6].DofMask);
        Assert.Equal(2, m.Nodes.Count(n => n.DofMask != 0));
    }

    [Fact]
    public void Members_TagsRolesReleases()
    {
        var m = TrussWizard.Generate(Pratt());
        Assert.Equal(25, m.Members.Count);
        Assert.Equal(["BC1", "BC6", "TC1", "TC6", "W1", "W2"], new[] { 0, 5, 6, 11, 12, 13 }.Select(i => m.Members[i].ElemTag));
        Assert.Equal("[1,8]", m.Members[12].NodeIdsJson);      // W1 — стойка на опоре, снизу вверх
        Assert.Equal("[8,2]", m.Members[13].NodeIdsJson);      // W2 — раскос панели 1: верх у опоры → низ
        Assert.Equal(TrussWizard.RoleChord, m.MemberRoles["TC3"]);
        Assert.Equal(TrussWizard.RoleWeb, m.MemberRoles["W7"]);
        Assert.All(m.Members, x => Assert.Equal((TrussWizard.InPlaneHinge, TrussWizard.InPlaneHinge), (x.ReleaseI, x.ReleaseJ)));
        Assert.All(TrussWizard.Generate(Pratt(TrussJoints.Rigid)).Members, x => Assert.False(x.HasReleases));
        var cc = TrussWizard.Generate(Pratt(TrussJoints.ContinuousChords));
        Assert.All(cc.Members.Where(x => x.ElemTag.StartsWith('W')), x => Assert.Equal((32, 32), (x.ReleaseI ?? 0, x.ReleaseJ ?? 0)));
        Assert.All(cc.Members.Where(x => !x.ElemTag.StartsWith('W')), x => Assert.False(x.HasReleases));
    }

    [Fact]
    public void PointHinges_AddToRigidMode()
    {
        var p = Pratt(TrussJoints.Rigid);
        p.HingedMembers = ["tc2"];
        p.HingedNodes = ["2"];                            // узел нижнего пояса x = 2: BC1 (J), BC2 (I), W3 (I), W2 (J)
        var m = TrussWizard.Generate(p).Members.ToDictionary(x => x.ElemTag);
        Assert.Equal((32, 32), (m["TC2"].ReleaseI ?? 0, m["TC2"].ReleaseJ ?? 0));
        Assert.Equal((0, 32), (m["BC1"].ReleaseI ?? 0, m["BC1"].ReleaseJ ?? 0));
        Assert.Equal((32, 0), (m["BC2"].ReleaseI ?? 0, m["BC2"].ReleaseJ ?? 0));
        Assert.Equal((32, 0), (m["W3"].ReleaseI ?? 0, m["W3"].ReleaseJ ?? 0));
        Assert.Equal((0, 32), (m["W2"].ReleaseI ?? 0, m["W2"].ReleaseJ ?? 0));
        Assert.Equal(5, m.Values.Count(x => x.HasReleases));
    }

    [Fact]
    public void Loads_NodesSummed_DistributedToNodesOrMembers()
    {
        var m = TrussWizard.Generate(Pratt());
        var p = m.NodeLoads.Where(l => l.LoadCaseId == m.LoadCases[0].Id).ToList();
        Assert.Equal(8, p.Count);
        Assert.Equal(-70_000, p.Sum(l => l.Fz), 6);
        Assert.Equal(2_000, p.Single(l => l.NodeId == m.Nodes[3].Id).Fx, 6);
        var s = m.NodeLoads.Where(l => l.LoadCaseId == m.LoadCases[1].Id).ToList();
        Assert.Equal(7, s.Count);
        Assert.Equal(-60_000, s.Sum(l => l.Fz), 6);                       // 5 кН/м × 12 м
        Assert.Equal(-5_000, s.Single(l => l.NodeId == m.Nodes[7].Id).Fz, 6);   // крайний узел — половина панели
        var q = m.MemberLoads.Where(l => l.LoadCaseId == m.LoadCases[2].Id).ToList();
        Assert.Equal(6, q.Count);
        Assert.All(q, l => Assert.Equal((-3_000.0, -3_000.0, "global"), (l.QzStart, l.QzEnd, l.CoordinateSystem)));
        Assert.DoesNotContain(m.NodeLoads, l => l.LoadCaseId == m.LoadCases[2].Id);
        Assert.Equal(0.5, m.MeshBarStepM);
    }
}
