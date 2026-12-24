using CSgeometry;
using CSground.Geometry;
using Xunit;

namespace CSground.Tests;

public class EarthworksTests
{
    static readonly Polygon2d Box = new([new(3,3),new(7,3),new(7,7),new(3,7)]);

    [Fact]
    public void PitProfileIntersectsInclinedTerrainAndAccountsForMargin()
    {
        var cut = Earthworks.PitProfile(Square(x => 2+x/5), Box, 1, 0.5, 1,
            [new(0,5),new(10,5)]);
        Assert.Equal(1.5/1.2, cut.Lines.Min(s => s.D0), 7);
        Assert.Equal(10, cut.Lines.Max(s => s.D1), 7);
        Assert.Equal(5, cut.Lines.Where(s => s.Z0 == 1 && s.Z1 == 1).Sum(s => s.D1-s.D0), 7);
        Assert.Single(cut.Crests); // Справа съёмка заканчивается раньше бровки.
        Assert.Equal(2.25, cut.Crests[0].Z, 7);
    }

    [Fact]
    public void VerticalWallsOnBrokenPathWithCourtyard()
    {
        var limit = new Polygon2d(Box.Outer, [[new(4,4),new(4,6),new(6,6),new(6,4)]]);
        var cut = Earthworks.PitProfile(Square(_ => 5), limit, 2, 0, 0,
            [new(0,5),new(5,5),new(5,10)]);
        Assert.Equal(new double[]{3,4,6,7}, cut.Crests.Select(c => Math.Round(c.D,6)));
        Assert.Equal(4, cut.Lines.Count(s => s.D0 == s.D1));
        Assert.Equal(2, cut.Lines.Sum(s => s.D1-s.D0), 7);
        Assert.Empty(Earthworks.PitProfile(Square(_ => 1), Box, 2, 0, 1,
            [new(0,5),new(10,5)]).Lines);
    }

    [Fact]
    public void UnionKeepsDeepestBottomAndCountsCoincidentPitsOnce()
    {
        var right = new Polygon2d([new(5,3),new(9,3),new(9,7),new(5,7)]);
        Earthworks.Excavation[] pits = [new(Box,3), new(right,2), new(Box,3)];
        var map = Earthworks.Union(Square(_ => 5), pits, 1.3);
        Assert.Equal(24, map.Total.Area, 7);
        Assert.Equal(64, map.Total.Cut, 7);
        Assert.Equal(64, map.Cells.Sum(c => c.Volume.Cut), 7);
        Assert.Equal(64, Earthworks.Union(Square(_ => 5), pits.Reverse().ToArray(), 3).Total.Cut, 7);
        Assert.Equal(0, map.Uncovered, 7);
    }

    [Fact]
    public void UnionSplitsCrossingSlopesAtTheirIntersection()
    {
        Polygon2d Rect(double x) => new([new(x,4),new(x+2,4),new(x+2,6),new(x,6)]);
        var map = Earthworks.Union(Square(_ => 2), [new(Rect(2),0,0,1),new(Rect(6),0,0,1)], 2);
        // При подъёме h сечение состоит из двух квадратов со стороной 2+2h.
        // С h=1 пересечение имеет площадь (2h-2)(2h+2).
        Assert.Equal(2*104d/3 - 16d/3, map.Total.Cut, 7);
        Assert.Equal(60, map.Total.Area, 7);
        Assert.Equal(map.Total.Cut-16, map.SlopeCut, 7);
    }

    static SurfaceMesh Square(Func<double,double> h, bool flip = false, double x = 0)
    {
        Point2d[] p = [new(x,0), new(x+10,0), new(x+10,10), new(x,10)];
        Triangle2d T(int a,int b,int c) => new()
        {
            A=p[a], B=p[b], C=p[c], Za=h(p[a].X), Zb=h(p[b].X), Zc=h(p[c].X)
        };
        return flip ? new([T(0,1,3),T(1,2,3)]) : new([T(0,1,2),T(0,2,3)]);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3.7)]
    [InlineData(20)]
    public void Wedge(double step)
    {
        var map = Earthworks.Grade(Square(_ => 5), Square(x => x,true),step);
        Assert.Equal(125,map.Total.Fill,7);
        Assert.Equal(125,map.Total.Cut,7);
        Assert.Equal(100,map.Cells.Sum(c => c.Volume.Area),7);
        Assert.Equal(125,map.Cells.Sum(c => c.Volume.Fill),7);
        Assert.Equal(125,map.Cells.Sum(c => c.Volume.Cut),7);
        Assert.Equal(-5,map.Marks[new(0,0)],7);
    }

    [Fact]
    public void PartialOverlap()
    {
        var map = Earthworks.Grade(Square(_ => 3),Square(_ => 5,true,4),2);
        Assert.Equal(80,map.Uncovered,7);
        Assert.Equal(120,map.Total.Fill,7);
        Assert.Equal(0,map.Total.Cut);
    }

    [Fact]
    public void CourtyardAndBottomAboveTerrain()
    {
        var boundary = new Polygon2d([new(0,0),new(12,0),new(12,10),new(0,10)],
            [[new(2,2),new(2,4),new(4,4),new(4,2)]]);
        var map = Earthworks.Pit(Square(x => x),boundary,5,2);
        Assert.Equal(20,map.Uncovered,7);
        Assert.Equal(96,map.Total.Area,7);
        Assert.Equal(125,map.Total.Cut,7);
        Assert.Equal(0,map.Total.Fill);
        Assert.Equal(192,Earthworks.Pit(Square(_ => 7),boundary,5,2).Total.Cut,7);
    }

    [Fact]
    public void ConcaveBoundaryAndCoincidentSurfaces()
    {
        var boundary = new Polygon2d([new(0,0),new(10,0),new(10,4),new(4,4),new(4,10),new(0,10)]);
        var map = Earthworks.Grade(Square(x => x),Square(x => x,true),3,boundary);
        Assert.Equal(64,map.Total.Area,7);
        Assert.Equal(0,map.Uncovered,7);
        Assert.Equal(0,map.Total.Cut);
        Assert.Equal(0,map.Total.Fill);
        Assert.Equal(64,map.Cells.Sum(c => c.Volume.Area),7);
        Assert.DoesNotContain(new Vec2d(6,6),map.Marks.Keys);
    }

    [Fact]
    public void NoOverlapAndInvalidStep()
    {
        var source = Square(_ => 100);
        var target = Square(_ => 90,true,12);
        var map = Earthworks.Grade(source,target,5);
        Assert.Empty(map.Cells);
        Assert.Equal(200,map.Uncovered,7);
        Assert.Throws<ArgumentOutOfRangeException>(() => Earthworks.Grade(source,target,0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3.7)]
    public void SlopedPit_FrustumAndOverlap(double step)
    {
        var limit = new Polygon2d([new(4,4),new(6,4),new(6,6),new(4,6)]);
        var source = Square(_ => 2);
        var map = Earthworks.Pit(source,limit,0,step,1,1);
        Assert.Equal(16,map.Floor!.Area,7);
        Assert.Equal(64,map.Total.Area,7);
        Assert.Equal(224.0/3,map.Total.Cut,7);
        Assert.Equal(map.Total.Cut-32,map.SlopeCut,7);
        Assert.Equal(32,map.Crest.Sum(s => s.A.DistanceTo(s.B)),7);
        Assert.False(map.IncompleteSlopes);
        Assert.Equal(map.Total.Cut,map.Cells.Sum(c => c.Volume.Cut),7);
        Assert.True(map.Overlaps(Earthworks.Pit(source,limit.Shifted(3,0),0,step)));
        Assert.False(map.Overlaps(Earthworks.Pit(source,limit.Shifted(5,0),0,step)));
    }

    [Fact]
    public void SlopedPit_CourtyardAndPartialCoverage()
    {
        var limit = new Polygon2d([new(1,1),new(9,1),new(9,9),new(1,9)],
            [[new(3,3),new(7,3),new(7,7),new(3,7)]]);
        var map = Earthworks.Pit(Square(_ => 1),limit,0,2,0,1);
        Assert.Equal(96,map.Total.Area,7);
        Assert.Equal(72,map.Total.Cut,7);
        Assert.Equal(60,Earthworks.Pit(Square(_ => 1),limit,0,2,0.25).Total.Area,7);
        Assert.Throws<ArgumentException>(() => Earthworks.Pit(Square(_ => 1),limit,0,2,2));
        Assert.True(Earthworks.Pit(Square(_ => 3),limit,0,2,0,1).IncompleteSlopes);
    }

    [Fact]
    public void SlopedPit_CrestFollowsTerrain()
    {
        var limit = new Polygon2d([new(3,3),new(7,3),new(7,7),new(3,7)]);
        var map = Earthworks.Pit(Square(x => x/5),limit,0,1,0,1);
        Assert.Equal(1.4,map.MaxDepth,7);
        Assert.Equal(5,map.DepthBands.Select(p => p.Sign).Distinct().Count());
        Assert.Equal(map.Total.Area,map.DepthBands.Sum(p => Math.Abs(PolygonOps2d.SignedArea(p.Ring))),7);
        Assert.Equal(8.75,map.Crest.Max(s => s.A.X),7);
        Assert.Equal(2.5,map.Crest.Min(s => s.A.X),7);
    }

    [Fact]
    public void BentProfileWithGap()
    {
        var mesh = new SurfaceMesh([..Square(x => x).Triangles,..Square(x => x,false,15).Triangles]);
        var profile = TerrainProfile.Trace(mesh,[new(-5,5),new(20,5),new(20,10)]);
        Assert.Equal(5,profile.First().D0,7);
        Assert.Equal(30,profile.Last().D1,7);
        Assert.Equal(20,profile.Last().Z1,7);
        Assert.DoesNotContain(profile,s => s.D0 < 20 && s.D1 > 15);
    }
}
