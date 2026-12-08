using System.Diagnostics;
using CSlimit.Plates;
using Xunit;
using Xunit.Abstractions;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

/// <summary>Плита «Плита_упругое» (Георгий, 10.10.2026): 18 × 18 м, края свободны, колонны 500 × 500 по осям 0/6/12/18,
/// m = m′ = 39,2 кН·м/м. Ручной МПР 11.10: веер 18,2–18,7 кПа, полоса с защемлёнными колоннами 20,7 кПа.</summary>
public class PlitaUprugoeMeasurementTests(ITestOutputHelper output)
{
    static PlateLimitModel Model()
    {
        var m = Rect(18, 18, All(EdgeSupport.Free), PlateMoments.Isotropic(39.2, 39.2)); // q = 1 кПа → λ в кПа
        foreach (double x in new[] { 0.0, 6, 12, 18 })
            foreach (double y in new[] { 0.0, 6, 12, 18 })
                m.Columns.Add(ColumnTrace.Rectangle(x, y, 0.5, 0.5));
        return m;
    }

    void Measure(double h)
    {
        var sw = Stopwatch.StartNew();
        var r = Solve(Model(), h);
        sw.Stop();
        output.WriteLine($"h = {h} м: предельная нагрузка {r.Lambda:F2} кПа; вершин {r.Mesh!.Vertices.Length}, переменных {r.Variables}, ограничений {r.Constraints}");
        output.WriteLine($"узор {r.Variant!.Name}; всего {sw.Elapsed.TotalSeconds:F1} с (узоры параллельно)");
        foreach (var v in r.Variants)
        {
            output.WriteLine($"  {v.Variant!.Name}: {v.Lambda:F3} кПа, разбивка {v.DiscretizationTime.TotalSeconds:F1} с, ЛП {v.SolverTime.TotalSeconds:F1} с, всего {v.TotalTime.TotalSeconds:F1} с");
            foreach (var s in v.RefinementSteps) output.WriteLine("    " + s);
        }
        foreach (var l in r.YieldLines.Take(12))
            output.WriteLine($"  {(l.Sign > 0 ? "снизу" : "сверху")}: L = {l.Length:F2} м, доля работы {l.WorkShare:P1}, {l.Points[0]} … {l.Points[^1]}");
        Assert.InRange(r.Lambda, 10, 20.7 * 1.001); // выше 20,7 — ошибка постановки (спека)
    }

    [Fact]
    public void H025() => Measure(0.25);

    [Fact, Trait("Category", "Slow")]
    public void H0125() => Measure(0.125);

    /// <summary>Основной режим (Auto) с Clarabel и с HiGHS: λ, время ЛП (сумма по узорам и ступеням) и полное.</summary>
    [Theory, Trait("Category", "Slow")]
    [InlineData(0.25)]
    [InlineData(0.125)]
    public void ClarabelVsHighs(double h)
    {
        foreach (var (name, lp) in new (string, CSlimit.Lp.ILinearProgramSolver)[]
                     { ("Clarabel", PlateLimitSolver.DefaultLp), ("HiGHS ipm", PlateLimitSolver.HighsLp) })
        {
            var sw = Stopwatch.StartNew();
            var r = PlateLimitSolver.Solve(Model(), new PlateLimitOptions(h), lp);
            sw.Stop();
            double lpTime = r.Variants.Sum(v => v.SolverTime.TotalSeconds);
            output.WriteLine($"h = {h} м, {name}: λ = {r.Lambda:F3} кПа, ЛП {lpTime:F2} с, всего {sw.Elapsed.TotalSeconds:F2} с, " +
                $"переменных {r.Variables}, {(r.RefinementSteps.Any(s => s.Contains("равномерно")) ? "равномерно" : "сгущение")}");
            Assert.Equal(PlateLimitStatus.Ok, r.Status);
        }
    }
}
