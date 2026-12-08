using CSlimit.Lp;
using CSlimit.Plates;
using Xunit;
using Xunit.Abstractions;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

/// <summary>Перекрёстная проверка: одна и та же ЛП плиты решается Clarabel и HiGHS, λ совпадает до 1e-6.
/// Узор задан явно и без сгущения — сравниваются решатели, а не ход отсева узоров.</summary>
public class PlateLimitSolverCrossCheckTests(ITestOutputHelper output)
{
    void Compare(string name, PlateLimitModel model, double h)
    {
        var opt = new PlateLimitOptions(h, MeshPattern.CrissCross) { Adaptive = false };
        var c = PlateLimitSolver.Solve(model, opt, PlateLimitSolver.ClarabelLp);
        var g = PlateLimitSolver.Solve(model, opt, PlateLimitSolver.HighsLp);
        output.WriteLine($"{name}: Clarabel λ = {c.Lambda:G10} (ЛП {c.SolverTime.TotalSeconds:F2} с), HiGHS λ = {g.Lambda:G10} (ЛП {g.SolverTime.TotalSeconds:F2} с), переменных {c.Variables}");
        Assert.Equal(PlateLimitStatus.Ok, c.Status);
        Assert.Equal(PlateLimitStatus.Ok, g.Status);
        Assert.True(Math.Abs(c.Lambda / g.Lambda - 1) <= 1e-6, $"{name}: Clarabel {c.Lambda:G10} против HiGHS {g.Lambda:G10}");
    }

    [Fact]
    public void SimplySupportedSquare() =>
        Compare("шарнирный квадрат l/16", Rect(1, 1, All(EdgeSupport.Simple), PlateMoments.Isotropic(1, 1)), 1.0 / 16);

    [Fact]
    public void FreeEdgesOnColumns()
    {
        var m = Rect(12, 12, All(EdgeSupport.Free), PlateMoments.Isotropic(39.2, 39.2));
        foreach (double x in new[] { 0.0, 6, 12 })
            foreach (double y in new[] { 0.0, 6, 12 })
                m.Columns.Add(ColumnTrace.Rectangle(x, y, 0.5, 0.5));
        Compare("плита 12 × 12 на колоннах, h = 0,5", m, 0.5);
    }
}
