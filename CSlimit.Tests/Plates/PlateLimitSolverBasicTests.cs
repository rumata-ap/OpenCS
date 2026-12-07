using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;
using Xunit.Abstractions;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

public class PlateLimitSolverBasicTests(ITestOutputHelper output)
{
    static readonly EdgeSupport F = EdgeSupport.Free, S = EdgeSupport.Simple, C = EdgeSupport.Clamped;

    [Fact]
    public void Strip_SimplySupported_8m()
    {
        var r = Solve(Rect(1, 1, [F, S, F, S], PlateMoments.Isotropic(1, 1)), 1.0 / 8);
        Assert.Equal(8, r.Lambda, 8 * 1e-3);
    }

    [Fact]
    public void Strip_Clamped_16m()
    {
        var r = Solve(Rect(1, 1, [F, C, F, C], PlateMoments.Isotropic(1, 1)), 1.0 / 8);
        Assert.Equal(16, r.Lambda, 16 * 1e-3);
        Assert.Equal(1.0, r.YieldLines.Where(l => l.Sign > 0).Sum(l => l.Length), 1e-6);
        Assert.Equal(2.0, r.YieldLines.Where(l => l.Sign < 0).Sum(l => l.Length), 1e-6);
    }

    [Fact]
    public void Square_SimplySupported_24m_Diagonals()
    {
        var r = Solve(Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1)), 1.0 / 8);
        Assert.Equal(24, r.Lambda, 24 * 1e-3);
        Assert.Equal(2 * Math.Sqrt(2), r.YieldLines.Where(l => l.Sign > 0).Sum(l => l.Length), 2 * Math.Sqrt(2) * 1e-2);
        Assert.Equal(1.0, r.YieldLines.Sum(l => l.WorkShare), 1e-6);
    }

    [Fact]
    public void Zone_CoveringWholePlate_DoublesCapacity()
    {
        var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        m.Zones.Add(new RebarZoneMoments([new(0, 0), new(1, 0), new(1, 1), new(0, 1)], PlateMoments.Isotropic(2, 2)));
        Assert.Equal(48, Solve(m, 1.0 / 8).Lambda, 48 * 1e-3);
    }

    [Fact]
    public void PointLoad_Center_Between2piAnd8()
    {
        double prev = double.PositiveInfinity;
        foreach (double h in new[] { 1.0 / 8, 1.0 / 16, 1.0 / 32 })
        {
            var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 0), q: 0);
            m.PointLoads.Add(new PointLoad(new(0.5, 0.5), 1));
            double p = Solve(m, h).Lambda;
            output.WriteLine($"h = 1/{1 / h:F0}: P = {p:F4}·m (2π = {2 * Math.PI:F4}, 8)");
            Assert.InRange(p, 2 * Math.PI * (1 - 1e-6), 8 * 1.001);
            Assert.True(p <= prev * (1 + 1e-6), $"h = {h}: {p} > {prev}"); // допуск ipm
            prev = p;
        }
    }

    [Fact]
    public void OneSimpleEdge_RotatesFreely_ZeroCapacity()
    {
        var r = PlateLimitSolver.Solve(Rect(1, 1, [S, F, F, F], PlateMoments.Isotropic(1, 1)), new PlateLimitOptions(0.25), PlateCases.Lp);
        Assert.Equal(PlateLimitStatus.ZeroCapacity, r.Status);
        Assert.Contains(r.Messages, s => s.Contains("без излома"));
    }

    [Fact]
    public void ColumnCoveringPlate_NoMechanism()
    {
        var m = Rect(1, 1, All(F), PlateMoments.Isotropic(1, 1));
        m.Columns.Add(ColumnTrace.Rectangle(0.5, 0.5, 2, 2));
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.25), PlateCases.Lp);
        Assert.Equal(PlateLimitStatus.NoMechanism, r.Status);
    }

    [Fact]
    public void InvalidModel_ReturnsMessages_NoException()
    {
        var m = Rect(1, 1, All(F), PlateMoments.Isotropic(1, 1));
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.25), PlateCases.Lp);
        Assert.Equal(PlateLimitStatus.InvalidModel, r.Status);
        Assert.Contains(r.Messages, s => s.Contains("не закреплена"));
    }
}
