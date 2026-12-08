using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

public class YieldLineSimplifierTests
{
    [Fact]
    public void Straight_TwoPoints()
    {
        var pts = Enumerable.Range(0, 10).Select(i => new Pt(i * 0.5, i * 0.25)).ToList();
        var s = YieldLineSimplifier.Simplify(pts);
        Assert.Equal([pts[0], pts[^1]], s);
    }

    [Fact]
    public void RightAngle_Kept()
    {
        Pt[] pts = [new(0, 0), new(1, 0), new(2, 0), new(2, 1), new(2, 2)];
        Assert.Equal([new Pt(0, 0), new Pt(2, 0), new Pt(2, 2)], YieldLineSimplifier.Simplify(pts));
    }

    [Fact]
    public void Zigzag45_Unchanged()
    {
        Pt[] pts = [new(0, 0), new(1, 1), new(2, 1), new(3, 2), new(4, 2)];
        Assert.Equal(pts, YieldLineSimplifier.Simplify(pts));
    }

    [Fact]
    public void Closed_StaysClosed()
    {
        Pt[] pts = [new(0, 0), new(1, 0), new(2, 0), new(2, 2), new(0, 2), new(0, 1), new(0, 0)];
        var s = YieldLineSimplifier.Simplify(pts);
        Assert.Equal(s[0], s[^1]);
        Assert.Equal(5, s.Count); // (0,0) (2,0) (2,2) (0,2) (0,0)
    }

    [Fact]
    public void SimplySupportedSquare_DiagonalsAreStraight()
    {
        var r = Solve(Rect(4, 4, All(EdgeSupport.Simple), PlateMoments.Isotropic(1, 1)), 0.25);
        var main = r.YieldLines.Where(l => l.WorkShare > 0.05).ToList();
        Assert.NotEmpty(main);
        Assert.All(main, l => Assert.Equal(2, YieldLineSimplifier.Simplify(l).Points.Count));
    }
}
