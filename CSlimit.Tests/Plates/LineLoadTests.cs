using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

/// <summary>Погонная нагрузка (LineLoad): полоса l × b, шарнирные короткие стороны, свободные длинные.
/// Шарнир под нагрузкой на расстоянии a: q·b·1 = m·b·(1/a + 1/(l − a)) → q = m·l / (a·(l − a)).</summary>
public class LineLoadTests
{
    const double L = 6, B = 2, M = 10, H = 0.25;
    static readonly EdgeSupport F = EdgeSupport.Free, S = EdgeSupport.Simple;

    static PlateLimitModel Strip(params LineLoad[] loads)
    {
        var m = new PlateLimitModel
        {
            Outer = PlateLoop.Rectangle(0, 0, L, B, [F, S, F, S]),
            Moments = PlateMoments.Isotropic(M, M),
        };
        m.LineLoads.AddRange(loads);
        return m;
    }

    static double Exact(double a) => M * L / (a * (L - a));

    [Theory]
    [InlineData(3.0)]
    [InlineData(2.0)]
    public void AcrossStrip_Analytic(double a)
    {
        double q = Solve(Strip(new LineLoad([new(a, 0), new(a, B)], 1)), H).Lambda;
        Assert.InRange(q, Exact(a) * 0.999, Exact(a) * 1.001);
    }

    [Fact]
    public void Polyline_SameAsTwoSegments()
    {
        double one = Solve(Strip(new LineLoad([new(2, 0), new(2, 1), new(2, B)], 1)), H).Lambda;
        double two = Solve(Strip(new LineLoad([new(2, 0), new(2, 1)], 1), new LineLoad([new(2, 1), new(2, B)], 1)), H).Lambda;
        Assert.Equal(one, two, 1e-6 * one);
        Assert.InRange(one, Exact(2) * 0.999, Exact(2) * 1.001);
    }

    [Fact]
    public void Validator_LineOutsidePlate()
    {
        var m = Strip(new LineLoad([new(10, 0), new(10, B)], 1));
        Assert.Contains(PlateLimitModelValidator.Validate(m, H), e => e.Contains("Погонная нагрузка 1"));
        var one = Strip(new LineLoad([new(1, 1)], 1));
        Assert.Contains(PlateLimitModelValidator.Validate(one, H), e => e.Contains("Погонная нагрузка 1"));
    }

    /// <summary>Нагрузка по обоим свободным краям — как балка с погонной 2q: 2q·L²/8 = m·B → q = 4m·B/L².</summary>
    [Fact]
    public void AlongFreeEdges_BeamMechanism()
    {
        double q = Solve(Strip(new LineLoad([new(0, 0), new(L, 0)], 1), new LineLoad([new(0, B), new(L, B)], 1)), H).Lambda;
        double exact = 4 * M * B / (L * L);
        Assert.InRange(q, exact * 0.999, exact * 1.001);
    }

    [Fact]
    public void OnlyOnSupportedEdge_NoWork()
    {
        var r = PlateLimitSolver.Solve(Strip(new LineLoad([new(0, 0), new(0, B)], 1)), new PlateLimitOptions(H), PlateCases.Lp);
        Assert.NotEqual(PlateLimitStatus.Ok, r.Status);
        Assert.Contains(r.Messages, s => s.Contains("закреплённые точки"));
    }
}
