using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class FrameWizardSketchTests
{
    static FrameWizardParams P() => new()
    {
        Spans = [6, 4], Storeys = [4, 3], ConsoleRight = 1.5, Joints = FrameJoints.Pinned,
        LoadCases =
        [
            new() { Tag = "q", Loads = [new() { Storey = "2", Q = 10 }] },
            new() { Tag = "W", Loads = [new() { Kind = FrameLoadKind.Node, Storey = "all", Axis = "1", Fx = 5, My = 2 }] },
        ],
    };

    [Fact]
    public void Geometry_MembersSupportsHingesDimensions()
    {
        var s = FrameWizardSketch.Build(P(), 0);
        Assert.True(s.IsPlane);
        Assert.Equal((0.0, 11.5, 0.0, 7.0), (s.UMin, s.UMax, s.VMin, s.VMax));
        Assert.Equal(12, s.Items.OfType<SketchMember>().Count());
        Assert.Equal([0.0, 6, 10], s.Items.OfType<SketchSupport>().Select(x => x.U));
        Assert.All(s.Items.OfType<SketchSupport>(), x => Assert.Equal(SketchSupportGlyph.Fixed, x.Glyph));
        Assert.Equal(8, s.Items.OfType<SketchHinge>().Count());
        Assert.Equal([6.0, 4, 1.5], s.Items.OfType<SketchDimension>().Where(d => d.Row == 0).Select(d => d.Value));
        Assert.Equal([4.0, 3], s.Items.OfType<SketchDimensionV>().Where(d => d.Col == 0).Select(d => d.Value));
        Assert.Equal(7, Assert.Single(s.Items.OfType<SketchDimensionV>(), d => d.Col == 1).Value);
    }

    [Fact]
    public void Loads_DistributedOnTopStorey_NodeForcesAtLevels()
    {
        var q = FrameWizardSketch.Build(P(), 0);
        Assert.Equal([new SketchDistributed(0, 6, 10, 10, 7), new(6, 10, 10, 10, 7), new(10, 11.5, 10, 10, 7)],
            q.Items.OfType<SketchDistributed>());
        var w = FrameWizardSketch.Build(P(), 1);
        Assert.Contains(new SketchPoint(0, SketchPointKind.ForceU, 5, 4), w.Items.OfType<SketchPoint>());
        Assert.Contains(new SketchPoint(0, SketchPointKind.ForceU, 5, 7), w.Items.OfType<SketchPoint>());
        Assert.Contains(new SketchPoint(0, SketchPointKind.Moment, -2, 7), w.Items.OfType<SketchPoint>());
        Assert.Empty(FrameWizardSketch.Build(P(), 9).Items.OfType<SketchPoint>());
    }

    [Fact]
    public void PinnedBase_PinnedGlyph_NoHingesWhenRigid()
    {
        var p = P();
        p.Joints = FrameJoints.Rigid;
        p.BaseSupport = FrameBaseSupport.Pinned;
        var s = FrameWizardSketch.Build(p, 0);
        Assert.All(s.Items.OfType<SketchSupport>(), x => Assert.Equal(SketchSupportGlyph.Pinned, x.Glyph));
        Assert.Empty(s.Items.OfType<SketchHinge>());
    }
}
