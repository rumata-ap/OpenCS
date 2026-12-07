using CSlimit.Lp;
using CSlimit.Plates;
using Xunit;

namespace CSlimit.Tests.Plates;

internal static class PlateCases
{
    public static readonly HighsLinearProgramSolver Lp = PlateLimitSolver.DefaultLp;

    public static PlateLimitResult Solve(PlateLimitModel m, double h)
    {
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(h), Lp);
        Assert.True(r.Status == PlateLimitStatus.Ok, $"{r.Status}: {string.Join("; ", r.Messages)}");
        return r;
    }

    public static EdgeSupport[] All(EdgeSupport s) => [s, s, s, s];

    /// <summary>Прямоугольник a (по x) × b (по y), равномерная эталонная q.</summary>
    public static PlateLimitModel Rect(double a, double b, EdgeSupport[] sides, PlateMoments mom, double q = 1) => new()
    {
        Outer = PlateLoop.Rectangle(0, 0, a, b, sides),
        Moments = mom,
        AreaLoads = q == 0 ? new List<AreaLoad>() : new List<AreaLoad> { new(q) },
    };

    /// <summary>Йохансен: шарнирный прямоугольник a × b (a ≥ b), изотропный: q = 24m / (b²(√(3 + r²) − r)²), r = b/a.</summary>
    public static double JohansenRect(double a, double b, double m)
    {
        double r = b / a, k = Math.Sqrt(3 + r * r) - r;
        return 24 * m / (b * b * k * k);
    }

    /// <summary>Шарнирный квадрат l с центральным отверстием c × c, схема четырёх трапеций.</summary>
    public static double HoleFormula(double l, double c, double m) =>
        8 * m * (l - c) / l / (l * l / 3 - c * c + 2 * c * c * c / (3 * l));
}
