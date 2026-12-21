using CSground.Calculations.Sp22;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

public class GroundResultMapTests
{
    static GroundResultMap Map(GroundField field)
    {
        PasternakNode N(double x, double y, double w, double? p) => new(x, y, w, p, 12, 0, p.HasValue ? 1 : 0, 0);
        PasternakReport mesh = new([N(0, 0, 0, 0), N(2, 0, 2, 1), N(0, 2, 4, 2), N(2, 2, -1, null)],
            [new(0, 1, 2, true, 10, 20), new(1, 3, 2, false, 30, 20)], 1, 1, 0, 1, 0, 0, 1, 0, 0, 0, 0);
        return new(new(new(), null, [], 0, 0, null, null, [], [], mesh), field);
    }

    [Fact]
    public void LinearOnlyInsideTriangles()
    {
        var map = Map(GroundField.Wmm);
        Assert.Equal(1.5, map.Probe(.5, .5, 0)!.Value);
        Assert.Equal(ProbeKind.Interpolated, map.Probe(.5, .5, 0)!.Kind);
        Assert.Equal(ProbeKind.Node, map.Probe(0, 0, 0)!.Kind);
        Assert.Null(map.Probe(-1, 0, 0));
        Assert.Equal(-1, map.Min.Value);
        Assert.Equal(4, map.Max.Value);
        Assert.Equal(3, map.Edges.Count(e => e.Plate));
        Assert.Equal(4, map.Edges.Count(e => e.Outer));
    }

    [Fact]
    public void PointField_NoTriangulationOrExtrapolation()
    {
        GroundReport report = new(new(), null, [], 0, 0, null, null, [new(3, 5, 10, 12, 4, 8, 2)], []);
        var map = new GroundResultMap(report, GroundField.Smm);
        Assert.Equal(ProbeKind.Center, map.Probe(3.1, 5, .2)!.Kind);
        Assert.Null(map.Probe(3.1, 5, 0));
        Assert.Empty(map.Faces);
    }

    [Fact]
    public void Idw_SharedEdge_UsesDistanceAndRetainsCenters()
    {
        GroundReport r = new(new(), null, [], 0, 0, null, null,
            [new(.5, .5, 0, 10, 1, 1, 1), new(2, .5, 0, 20, 1, 1, 1)], [])
        {
            FieldCells = [new([new(0,0),new(1,0),new(1,1),new(0,1)],[]),
                new([new(1,0),new(3,0),new(3,1),new(1,1)],[])]
        };
        var m = new GroundResultMap(r, GroundField.Smm);
        Assert.True(m.CanSmooth);
        m.Smooth = true;
        var edge = m.Probe(1, .5, 0)!;
        Assert.Equal(ProbeKind.Idw, edge.Kind);
        Assert.Equal((10 / .5 + 20 / 1.25) / (1 / .5 + 1 / 1.25), edge.Value, 8);
        Assert.Equal(ProbeKind.Center, m.Probe(.5, .5, 0)!.Kind);
        Assert.Equal(20, m.Max.Value);
        Assert.Null(m.Probe(4, 0, 0));
        m.Smooth = false;
        Assert.Equal(20, m.Probe(1.01, .5, 0)!.Value);
    }

    [Fact]
    public void Idw_DoesNotMixCellsTouchingAtOneCorner()
    {
        GroundReport r = new(new(), null, [], 0, 0, null, null,
            [new(.5, .5, 0, 10, 1, 1, 1), new(1.5, 1.5, 0, 50, 1, 1, 1)], [])
        {
            FieldCells = [new([new(0,0),new(1,0),new(1,1),new(0,1)],[]),
                new([new(1,1),new(2,1),new(2,2),new(1,2)],[])]
        };
        var m = new GroundResultMap(r, GroundField.Smm) { Smooth = true };
        Assert.Equal(10, m.Probe(.9, .95, 0)!.Value, 9);
        Assert.Equal(50, m.Probe(1.1, 1.1, 0)!.Value, 9);
        Assert.Null(m.Probe(.5, 1.5, 0));
    }

    [Fact]
    public void StoredCell_RespectsHole_AndReturnsCenter()
    {
        GroundReport report = new(new(), null, [], 0, 0, null, null, [new(.25, .25, 10, 12, 4, 8, 2)], [])
        {
            FieldCells = [new([new(0,0),new(2,0),new(2,2),new(0,2)],
                [[new(.5,.5),new(1.5,.5),new(1.5,1.5),new(.5,1.5)]])]
        };
        var map = new GroundResultMap(report, GroundField.Smm);
        Assert.Equal(.25, map.Probe(1.9, 1.9, 0)!.X);
        Assert.Null(map.Probe(1, 1, 0));
        Assert.Null(map.Probe(3, 3, 0));
    }

    [Fact]
    public void AreaOutsidePlate_HasNoGapOrPlateDisplacement()
    {
        var map = Map(GroundField.ContactKpa);
        Assert.Null(map.Probe(2, 2, 0));
        Assert.Null(map.Probe(1.75, 1.75, 0));
        Assert.Equal(1.5, map.Probe(1, 1, 0)!.Value);
    }

    [Fact]
    public void IsolineThroughVertex_AndConstantFace()
    {
        var face = Map(GroundField.Wmm).Faces[0];
        var line = GroundResultMap.Contour(face, 2)!.Value;
        Assert.Equal(2, line.A.X + line.B.X);
        Assert.Equal(1, line.A.Y + line.B.Y);
        Assert.Null(GroundResultMap.Contour(Map(GroundField.C2).Faces[0], 20));
        Assert.Null(GroundResultMap.Contour(face, 0));
    }

    [Fact]
    public void ContactAndReactions_RespectSupport()
    {
        Assert.Null(Map(GroundField.ContactKpa).Probe(1.5, 1.5, 0));
        Assert.Equal(0, Map(GroundField.ContactKpa).Probe(0, 0, 0)!.Value);
        Assert.Null(Map(GroundField.ReactionKn).Probe(.5, .5, 0));
        Assert.Equal(12, Map(GroundField.ReactionKn).Probe(.01, .01, .1)!.Value);
        var cells = Map(GroundField.C1);
        Assert.Equal(10, cells.Probe(1, 1, 0)!.Value);
        Assert.Equal(30, cells.Probe(1.5, 1.5, 0)!.Value);
        Assert.Equal(ProbeKind.Cell, cells.Probe(0, 0, 0)!.Kind);
        Assert.Equal(20, Map(GroundField.C2).Min.Value);
    }
}
