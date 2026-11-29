using CScore.Grids;
using Xunit;

namespace CScore.Tests.Grids;

public class CoordinateGridTests
{
    [Fact]
    public void Steps_ParsesRepeatsAndCommas()
    {
        Assert.True(GridBuilder.TryParseSteps("6; 3*7,2; 4.5", out var s, out _));
        Assert.Equal([6, 7.2, 7.2, 7.2, 4.5], s);
        Assert.False(GridBuilder.TryParseSteps("6; abc", out _, out var bad));
        Assert.Equal("abc", bad);
        Assert.False(GridBuilder.TryParseSteps("-6", out _, out _));
    }

    [Fact]
    public void Letters_SkipForbiddenAndDouble()
    {
        Assert.Equal("Ж", GridNaming.Letter(6));
        Assert.Equal("И", GridNaming.Letter(7));
        Assert.Equal("Я", GridNaming.Letter(21));
        Assert.Equal("АА", GridNaming.Letter(22));
    }

    [Theory]
    [InlineData(0, "0,000")]
    [InlineData(7.2, "+7,200")]
    [InlineData(-3.3, "-3,300")]
    public void LevelLabel(double z, string text) => Assert.Equal(text, GridNaming.Level(z));

    [Fact]
    public void Orthogonal_DigitsGoAlongSideWithMoreAxes()
    {
        var g = GridBuilder.Orthogonal([6, 6, 6], [5]);
        Assert.Equal(["1", "2", "3", "4"], g.Where(a => a.X1 == a.X2).OrderBy(a => a.X1).Select(a => a.Name));
        var h = GridBuilder.Orthogonal([5], [6, 6, 6]);
        Assert.Equal(["1", "2", "3", "4"], h.Where(a => a.Y1 == a.Y2).OrderBy(a => a.Y1).Select(a => a.Name));
    }

    [Fact]
    public void ToOwner_RotatesThenShifts()
    {
        var g = new CoordinateGrid { X0 = 10, Y0 = 20, Z0 = 1, RotationDeg = 90 };
        var p = g.ToOwner(2, 0, 3);
        Assert.Equal(10, p.X, 9);
        Assert.Equal(22, p.Y, 9);
        Assert.Equal(4, p.Z, 9);
    }

    [Fact]
    public void Intersect_ParallelIsNull()
    {
        var a = new GridAxis(Guid.NewGuid(), "1", 0, 0, 0, 10);
        var b = new GridAxis(Guid.NewGuid(), "А", -1, 5, 3, 5);
        Assert.Equal((0, 5), CoordinateGrid.Intersect(a, b));
        Assert.Null(CoordinateGrid.Intersect(a, a with { X1 = 6, X2 = 6 }));
    }

    [Fact]
    public void Validate_ReportsDuplicates()
    {
        var g = new CoordinateGrid { Name = "К1" };
        g.Axes.Add(new(Guid.NewGuid(), "1", 0, 0, 0, 1));
        g.Axes.Add(new(Guid.NewGuid(), "1", 1, 0, 1, 0));
        Assert.Contains("axis_name_duplicate", g.Validate());
        Assert.Contains("axis_zero_length", g.Validate());
    }
}
