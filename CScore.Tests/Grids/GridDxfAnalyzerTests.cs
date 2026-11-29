using CScore.Grids;
using Xunit;

namespace CScore.Tests.Grids;

public class GridDxfAnalyzerTests
{
    static GridDxfOptions Opt => new(new HashSet<string> { "A" }, new HashSet<string> { "T" }, new HashSet<string> { "L" }, 0.001);
    static GridDxfSegment Seg(double x1, double y1, double x2, double y2, double z = 0) => new("A", x1, y1, z, x2, y2, z);
    static GridDxfText Label(double x, double y, string t, bool attr = false) => new("T", x, y, 0, t, attr);

    static (List<GridDxfSegment>, List<GridDxfText>) Square() => (
        [Seg(0, -1000, 0, 7000), Seg(6000, -1000, 6000, 3000), Seg(6000, 3000, 6000, 7000),
         Seg(-1000, 0, 7000, 0), Seg(-1000, 6000, 7000, 6000)],
        [Label(0, -1300, "1"), Label(6000, -1300, "2"), Label(-1300, 0, "А"), Label(-1300, 6000, "Б")]);

    [Fact]
    public void MergesCollinearAndNamesByNearestText()
    {
        var (s, t) = Square();
        var r = GridDxfAnalyzer.Analyze(s, t, Opt);
        Assert.Equal(4, r.Grid!.Axes.Count);
        Assert.Empty(r.Issues);
        var two = r.Grid.Axes.Single(a => a.Name == "2");
        Assert.Equal(6, two.X1, 6);
        Assert.Equal(8, Math.Abs(two.Y2 - two.Y1), 6);
    }

    [Fact]
    public void RejectsAxesAboveZero()
    {
        var (s, t) = Square();
        s.Add(Seg(0, 3000, 6000, 3000, z: 3000));
        var r = GridDxfAnalyzer.Analyze(s, t, Opt);
        Assert.Null(r.Grid);
        Assert.Equal("axes_not_at_zero", r.Issues.Single().Code);
    }

    [Fact]
    public void RotatedPlanGivesOriginAndAngle()
    {
        var (s, t) = Square();
        double a = Math.PI / 6, c = Math.Cos(a), n = Math.Sin(a);
        (double, double) R(double x, double y) => (10000 + x * c - y * n, 5000 + x * n + y * c);
        var rs = s.Select(q => { var (x1, y1) = R(q.X1, q.Y1); var (x2, y2) = R(q.X2, q.Y2); return Seg(x1, y1, x2, y2); }).ToList();
        var rt = t.Select(q => { var (x, y) = R(q.X, q.Y); return q with { X = x, Y = y }; }).ToList();
        var g = GridDxfAnalyzer.Analyze(rs, rt, Opt).Grid!;
        Assert.Equal(30, g.RotationDeg, 6);
        Assert.Equal(10, g.X0, 6);
        Assert.Equal(5, g.Y0, 6);
        Assert.Equal(6, g.Axes.Single(x => x.Name == "2").X1, 6);
    }

    [Fact]
    public void AttributeWinsOverPlainText()
    {
        var (s, t) = Square();
        t.Add(Label(0, -1600, "7", attr: true));
        var g = GridDxfAnalyzer.Analyze(s, t, Opt).Grid!;
        Assert.Contains(g.Axes, a => a.Name == "7");
        Assert.DoesNotContain(g.Axes, a => a.Name == "1");
    }

    [Fact]
    public void LevelsTakeZFromTextAndWarnOnMismatch()
    {
        var (s, t) = Square();
        t.Add(new("L", 0, 0, 3000, "+3,000"));
        t.Add(new("L", 500, 0, 3000, "+3,000"));
        t.Add(new("L", 0, 0, 7200, "Кровля"));
        t.Add(new("L", 0, 0, 10000, "+9,000"));
        var r = GridDxfAnalyzer.Analyze(s, t, Opt);
        Assert.Equal([3, 7.2, 10], r.Grid!.Levels.Select(l => Math.Round(l.Z, 9)));
        Assert.Equal(["+3,000", "Кровля", "+9,000"], r.Grid.Levels.Select(l => l.Name));
        Assert.Equal("level_value_mismatch", r.Issues.Single().Code);
    }

    [Fact]
    public void LevelsOnlyWhenNoAxisLayers()
    {
        var options = Opt with { AxisLayers = new HashSet<string>() };
        var r = GridDxfAnalyzer.Analyze([], [new("L", 0, 0, 3000, "+3,000")], options);
        Assert.Empty(r.Grid!.Axes);
        Assert.Single(r.Grid.Levels);
    }
}
