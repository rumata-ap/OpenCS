using CSlimit.Geometry;
using Xunit;

namespace CSlimit.Tests.Geometry;

public class Geom2DTests
{
    static readonly Pt[] Square = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];

    [Fact]
    public void Area_Inside_Distance()
    {
        Assert.Equal(1.0, Geom2D.SignedArea(Square), 12);
        Assert.True(Geom2D.InsidePolygon(new(0.5, 0.5), Square));
        Assert.False(Geom2D.InsidePolygon(new(1.5, 0.5), Square));
        Assert.Equal(0.25, Geom2D.DistanceToBoundary(new(0.5, 0.25), Square), 12);
        Assert.True(Geom2D.InsideOrOn(new(1, 0.5), Square, 1e-9));
    }

    [Fact]
    public void ProperCross_IgnoresTouchingEnds()
    {
        Assert.True(Geom2D.ProperlyCross(new(0, 0), new(1, 1), new(0, 1), new(1, 0), 1e-12));
        Assert.False(Geom2D.ProperlyCross(new(0, 0), new(1, 0), new(1, 0), new(1, 1), 1e-12));
        Assert.False(Geom2D.ProperlyCross(new(0, 0), new(1, 0), new(2, 0), new(3, 0), 1e-12));
    }

    [Fact]
    public void SelfIntersection_BowTieAndTouch()
    {
        Assert.True(Geom2D.SelfIntersects([new(0, 0), new(1, 1), new(1, 0), new(0, 1)], 1e-9));
        Assert.False(Geom2D.SelfIntersects(Square, 1e-9));
        // вершина (0,5; 0) касается стороны (0;0)–(1;0)
        Assert.True(Geom2D.SelfIntersects([new(0, 0), new(1, 0), new(1, 1), new(0.5, 0), new(0, 1)], 1e-9));
    }
}
