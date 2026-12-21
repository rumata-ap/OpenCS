using CSgeometry;
using Xunit;

namespace CSground.Tests;

public class PolygonBooleanGapTests
{
    static Polygon2d Box(double l, double b, double r, double t) =>
        new([new(l, b), new(r, b), new(r, t), new(l, t)]);

    [Fact]
    public void SldUnion_OffsetRectanglesAcrossNarrowGap_PreservesArea()
    {
        var a = Box(0, 0, 100, 100);
        var b = Box(100.00001, 10, 200, 110);
        // При привязке с шагом 0,1 мм допускаем изменение площади на величину узкой полосы.
        var union = PolygonBoolean2d.UnaryUnion([a, b], snap: 1e-4);
        Assert.InRange(union.Area, a.Area + b.Area - 0.02, a.Area + b.Area + 0.02);
    }

    [Fact]
    public void SldIntersection_OverlapHundredTimesWiderThanSnap_PreservesStrip()
    {
        var a = Box(0, 0, 100, 1);
        var b = Box(99.99999, 0, 200, 1);
        var intersection = PolygonBoolean2d.Intersection(a, b, snap: 1e-7);
        Assert.Equal(0.00001, intersection.Area, 9);
    }
}
