using CScore.Sp63Punching;
using Xunit;

namespace CScore.Tests.Sp63Punching;

/// <summary>Отбор краёв и отверстий плиты по петлям плана в осях узла (общий для МКЭ-поиска и импорта DXF).</summary>
public class PunchingPlanEdgesTests
{
    static IReadOnlyList<PlanPoint> Rect(double x0, double y0, double x1, double y1, bool ccw = true)
    {
        var p = new List<PlanPoint> { new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1) };
        if (!ccw) p.Reverse();
        return p;
    }

    static readonly PunchingLoadArea Column = new PunchingLoadArea.Rectangle(0.4, 0.4);

    [Fact]
    public void Угол_плиты_даёт_два_края_и_отверстие()
    {
        // Колонна 0,4×0,4 в начале; плита от (−0,5; −0,5); отверстие 0,6×0,8 с центром (0,9; 0).
        var loops = new List<IReadOnlyList<PlanPoint>> { Rect(-0.5, -0.5, 10, 10), Rect(0.6, -0.4, 1.2, 0.4, ccw: false) };
        var r = PunchingPlanEdges.Find(loops, Column, null, null, 0.2, 0.16, 6, 6);
        Assert.Equal(2, r.Edges.Count);
        Assert.Contains(r.Edges, e => e.InwardNormal.X > 0.99);
        Assert.Contains(r.Edges, e => e.InwardNormal.Y > 0.99);
        Assert.Single(r.Holes);
        Assert.Equal([1], r.HoleLoops);
        Assert.True(PunchingPlanEdges.SignedArea(r.Holes[0].Polygon) > 0);
        Assert.Equal(0, r.SkippedEdges);
    }

    [Fact]
    public void Далёкий_край_учитывается_только_при_толстой_плите()
    {
        // Край −x на 0,3 от грани, край +y на 2,0: при h0 = 0,16 предел 0,96 м, при h0 = 0,36 — 2,16 м.
        var loops = new List<IReadOnlyList<PlanPoint>> { Rect(-0.5, -10, 10, 2.2) };
        Assert.Single(PunchingPlanEdges.Find(loops, Column, null, null, 0.2, 0.16, 6, 6).Edges);
        Assert.Equal(2, PunchingPlanEdges.Find(loops, Column, null, null, 0.4, 0.36, 6, 6).Edges.Count);
    }

    [Fact]
    public void Противоположные_края_отбрасываются()
    {
        // Узкая полоса: края −x и +x на 0,3 — с противоположных сторон учитывается один ближайший.
        var loops = new List<IReadOnlyList<PlanPoint>> { Rect(-0.5, -10, 0.6, 10) };
        var r = PunchingPlanEdges.Find(loops, Column, null, null, 0.2, 0.16, 6, 6);
        Assert.Single(r.Edges);
        Assert.Equal(1, r.SkippedEdges);
    }

    [Fact]
    public void У_торца_стены_край_за_стеной_не_учитывается()
    {
        // Торец: стена уходит в −x; край −x за стеной не влияет, край +x за торцом — учитывается.
        var wall = new PunchingWall(PunchingWallKind.End, 0.2);
        var area = new PunchingLoadArea.Polygon(PunchingWallGeometry.AreaPolygon(wall, 0.16));
        var loops = new List<IReadOnlyList<PlanPoint>> { Rect(-0.3, -10, 0.3, 10) };
        var r = PunchingPlanEdges.Find(loops, area, wall, null, 0.2, 0.16, 6, 6);
        Assert.All(r.Edges, e => Assert.True(e.InwardNormal.X < -0.99));
    }
}
