using Xunit;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using static CScore.Fem.Wizards.BeamSupportPresets;

namespace CScore.Tests.Fem.Wizards;

public class BeamWizardSketchTests
{
    static BeamWizardParams TwoSpans() => new()
    {
        Spans = [6, 4], ConsoleRight = 1.5, Supports = [Fixed, PinnedSliding, PinnedSliding],
        LoadCases =
        [
            new() { Tag = "A", Loads = [new() { Q1 = 10 }, new() { Kind = BeamLoadKind.Point, Span = "2", X = 1, Fz = 5, My = 2 }] },
            new() { Tag = "B", Loads = [new() { Span = "1", From = 1, To = 3, Q1 = 2, Q2 = 4 }] },
        ],
    };

    [Fact]
    public void Geometry_BeamSupportsDimensions()
    {
        var s = BeamWizardSketch.Build(TwoSpans(), 0, SketchView.XZ);
        Assert.Equal((0.0, 11.5), (s.UMin, s.UMax));
        Assert.Equal(new SketchBeam(0, 11.5), Assert.Single(s.Items.OfType<SketchBeam>()));
        Assert.Equal([SketchSupportGlyph.Fixed, SketchSupportGlyph.Roller, SketchSupportGlyph.Roller],
            s.Items.OfType<SketchSupport>().Select(x => x.Glyph));
        var dims = s.Items.OfType<SketchDimension>().ToList();
        Assert.Equal([6.0, 4, 1.5], dims.Where(d => d.Row == 0).Select(d => d.Value));
        Assert.Equal(11.5, Assert.Single(dims, d => d.Row == 1).Value);
    }

    [Fact]
    public void Loads_OfSelectedCase_InView()
    {
        var a = BeamWizardSketch.Build(TwoSpans(), 0, SketchView.XZ);
        Assert.Equal(3, a.Items.OfType<SketchDistributed>().Count()); // all → три участка
        var points = a.Items.OfType<SketchPoint>().ToList();
        Assert.Contains(new SketchPoint(7, SketchPointKind.ForceV, 5), points);
        Assert.Contains(new SketchPoint(7, SketchPointKind.Moment, -2), points); // +My — по часовой на экране XZ

        var b = BeamWizardSketch.Build(TwoSpans(), 1, SketchView.XZ);
        Assert.Equal(new SketchDistributed(1, 3, 2, 4), Assert.Single(b.Items.OfType<SketchDistributed>()));
        Assert.Empty(BeamWizardSketch.Build(TwoSpans(), 5, SketchView.XZ).Items.OfType<SketchDistributed>());
    }

    [Fact]
    public void XyView_ShowsHorizontalLoadsAndYSupports()
    {
        var p = TwoSpans();
        p.Spatial = true;
        p.Supports = [Tx | Ty | Tz | Rx, Tz, Ty | Tz];
        p.LoadCases[0].Loads.Add(new() { Direction = BeamLoadDirection.Y, Q1 = 3 });
        p.LoadCases[0].Loads.Add(new() { Kind = BeamLoadKind.Point, Span = "1", X = 3, Fy = 1, Mx = 4 });
        var s = BeamWizardSketch.Build(p, 0, SketchView.XY);
        Assert.Equal([SketchSupportGlyph.Pinned, SketchSupportGlyph.Roller],
            s.Items.OfType<SketchSupport>().Select(x => x.Glyph)); // средняя опора по Y свободна — без глифа
        Assert.Equal(3, s.Items.OfType<SketchDistributed>().Count());
        Assert.All(s.Items.OfType<SketchDistributed>(), d => Assert.Equal(-3, d.Q1)); // +Y — от оси вверх по виду
        Assert.Contains(new SketchPoint(3, SketchPointKind.Torque, 4), s.Items.OfType<SketchPoint>());
        Assert.Contains(new SketchPoint(3, SketchPointKind.ForceV, -1), s.Items.OfType<SketchPoint>());
    }

    [Fact]
    public void PlaneMode_XzSupportGlyphs_IgnoreOutOfPlaneLocks()
    {
        var p = new BeamWizardParams { Spans = [6], LoadCases = [new() { Tag = "A" }] };
        var s = BeamWizardSketch.Build(p, 0, SketchView.XZ);
        Assert.Equal([SketchSupportGlyph.Pinned, SketchSupportGlyph.Roller], s.Items.OfType<SketchSupport>().Select(x => x.Glyph));
    }

    [Fact]
    public void PlaneMode_NoTorque()
    {
        var p = new BeamWizardParams
        {
            Spans = [6],
            LoadCases = [new() { Tag = "A", Loads = [new() { Kind = BeamLoadKind.Point, Span = "1", X = 3, Mx = 4 }] }],
        };
        Assert.Empty(BeamWizardSketch.Build(p, 0, SketchView.XZ).Items.OfType<SketchPoint>());
    }
}
