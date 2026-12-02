using Xunit;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;

namespace CScore.Tests.Fem.Wizards;

public class TrussWizardSketchTests
{
    static TrussWizardParams Pratt() => new()
    {
        Span = 12, Panels = 6, Height = 1.5,
        LoadCases =
        [
            new() { Tag = "S", Loads = [new() { Kind = TrussLoadKind.Distributed, Chord = TrussChord.Top, Q = 6 }] },
            new() { Tag = "F", Loads = [new() { Chord = TrussChord.Bottom, Node = "3", Fz = 10, Fx = 2 }] },
        ],
    };

    [Fact]
    public void Pratt_MembersSupportsLabelsDimensions()
    {
        var p = Pratt();
        var t = TrussWizard.Layout(p);
        var s = TrussWizardSketch.Build(p, 0);
        Assert.True(s.IsPlane);
        Assert.Equal((0.0, 12.0, 0.0, 1.5), (s.UMin, s.UMax, s.VMin, s.VMax));
        Assert.Equal(t.Bars.Count, s.Items.OfType<SketchMember>().Count());
        var sup = s.Items.OfType<SketchSupport>().ToList();
        Assert.Equal([(0.0, SketchSupportGlyph.Pinned), (12.0, SketchSupportGlyph.Roller)], sup.Select(x => (x.U, x.Glyph)));
        var nodes = s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node).ToList();
        Assert.Equal(t.Nodes.Count, nodes.Count);
        Assert.True(Assert.Single(nodes, l => l.Text == "1").Below);              // узел 1 — нижний пояс
        Assert.Contains(s.Items.OfType<SketchLabel>(), l => l.Kind == SketchLabelKind.Member && l.Text == "W1");
        Assert.Equal(Enumerable.Repeat(2.0, 6), s.Items.OfType<SketchDimension>().Where(d => d.Row == 0).Select(d => d.Value));
        Assert.Equal(12, Assert.Single(s.Items.OfType<SketchDimension>(), d => d.Row == 1).Value);
        Assert.Equal(1.5, Assert.Single(s.Items.OfType<SketchDimensionV>()).Value);
    }

    [Fact]
    public void PinnedJoints_OneHingePerNode()
    {
        var s = TrussWizardSketch.Build(Pratt(), 0);
        var hinges = s.Items.OfType<SketchHinge>().ToList();
        Assert.Equal(TrussWizard.Layout(Pratt()).Nodes.Count, hinges.Count);
        Assert.All(hinges, h => Assert.Equal((0.0, 0.0), (h.DU, h.DV)));
    }

    [Fact]
    public void ContinuousChords_HingesAtWebEndsOnly_PlusPointHinges()
    {
        var p = Pratt();
        p.Joints = TrussJoints.ContinuousChords;
        var t = TrussWizard.Layout(p);
        int webEnds = 2 * t.Bars.Count(b => b.Kind == TrussBarKind.Web);
        var s = TrussWizardSketch.Build(p, 0);
        Assert.Equal(webEnds, s.Items.OfType<SketchHinge>().Count());
        Assert.All(s.Items.OfType<SketchHinge>(), h => Assert.Equal(1, Math.Sqrt(h.DU * h.DU + h.DV * h.DV), 9));
        p.Joints = TrussJoints.Rigid;
        p.HingedMembers = ["BC2"];
        Assert.Equal(2, TrussWizardSketch.Build(p, 0).Items.OfType<SketchHinge>().Count());
    }

    [Fact]
    public void Loads_BandOverTopChord_NodeForcesAtTarget()
    {
        var p = Pratt();
        Assert.Equal(new SketchDistributed(0, 12, 6, 6, 1.5), Assert.Single(TrussWizardSketch.Build(p, 0).Items.OfType<SketchDistributed>()));
        var f = TrussWizardSketch.Build(p, 1).Items.OfType<SketchPoint>().ToList();
        Assert.Contains(new SketchPoint(4, SketchPointKind.ForceV, 10, 0), f);   // 3-й узел нижнего пояса, x = 4
        Assert.Contains(new SketchPoint(4, SketchPointKind.ForceU, 2, 0), f);
        Assert.Empty(TrussWizardSketch.Build(p, 9).Items.OfType<SketchPoint>());
    }

    [Fact]
    public void Molodechno24_EdgeDimensionsAndRidge()
    {
        var p = new TrussWizardParams { LoadCases = [new() { Tag = "S" }] };
        TrussWizardPresets.ApplyMolodechno(p, 24);
        var s = TrussWizardSketch.Build(p, 0);
        var row0 = s.Items.OfType<SketchDimension>().Where(d => d.Row == 0).Select(d => d.Value).ToList();
        Assert.Equal(1.5, row0[0], 9);                     // опоры сверху: нижний пояс начинается в 1,5 м
        Assert.Equal(1.5, row0[^1], 9);
        Assert.Equal(24, row0.Sum(), 9);
        Assert.Equal(2.24, s.VMax, 9);
        Assert.Equal([1.04, 2.24], s.Items.OfType<SketchDimensionV>().OrderBy(d => d.Col).Select(d => Math.Round(d.Value, 9)));
    }
}
