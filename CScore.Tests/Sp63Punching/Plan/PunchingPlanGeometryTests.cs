using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;
using Xunit;

namespace CScore.Tests.Sp63Punching.Plan;

public class PunchingPlanGeometryTests
{
    [Fact]
    public void Точка_во_впадине_Г_контура_снаружи()
    {
        var l = new List<PlanPoint> { new(0, 0), new(3, 0), new(3, 1), new(1, 1), new(1, 3), new(0, 3) };
        Assert.True(PunchingPlanGeometry.Inside(l, new PlanPoint(0.5, 2)));
        Assert.False(PunchingPlanGeometry.Inside(l, new PlanPoint(2, 2)));
    }

    [Theory]
    [InlineData(120, 30)]
    [InlineData(-50, 40)]
    [InlineData(45, 45)]
    [InlineData(-45, 45)]
    [InlineData(90, 0)]
    public void Угол_к_четверти(double deg, double expected) =>
        Assert.Equal(expected, PunchingPlanGeometry.NormalizeQuarter(deg), 9);

    [Fact]
    public void Повёрнутый_прямоугольник()
    {
        var c = new PlanPoint(2, 1);
        var p = new[] { (-0.2, -0.3), (0.2, -0.3), (0.2, 0.3), (-0.2, 0.3) }
            .Select(v => c + PunchingPlanGeometry.Rotate(new PlanPoint(v.Item1, v.Item2), 30)).ToList();
        Assert.True(PunchingPlanGeometry.TryRectangle(p, out var center, out var angle, out var a, out var b));
        Assert.Equal(2, center.X, 9); Assert.Equal(1, center.Y, 9);
        Assert.Equal(30, angle, 6);
        Assert.Equal(0.4, a, 9); Assert.Equal(0.6, b, 9);
        var trap = new List<PlanPoint> { new(0, 0), new(1, 0), new(0.8, 1), new(0.2, 1) };
        Assert.False(PunchingPlanGeometry.TryRectangle(trap, out _, out _, out _, out _));
    }

    [Fact]
    public void Рамка_туда_и_обратно()
    {
        var f = new PunchingPlanFrame(10, 5, 15);
        var w = new PlanPoint(12.5, 7.25);
        var back = f.ToWorld(f.ToFrame(w));
        Assert.Equal(w.X, back.X, 9); Assert.Equal(w.Y, back.Y, 9);
        Assert.Equal(1, f.ToFrame(f.ToWorld(new PlanPoint(1, 0))).X, 9);
    }
}
