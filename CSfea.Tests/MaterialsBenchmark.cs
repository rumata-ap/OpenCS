using System.Diagnostics;
using CSfea.Materials;
using Xunit.Abstractions;

namespace CSfea.Tests;

/// <summary>Ручной замер в Release. Время выполнения не является условием прохождения тестов.</summary>
public class MaterialsBenchmark(ITestOutputHelper output)
{
    [Fact]
    public void BudarinSeries()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_MATERIAL_BENCH") != "1") return;
        var model = new BudarinPlasticity(30000, .2, 30, 3, 35, -75, .4, .15, .08, .00275, 2, .000001);
        const int count = 50000;
        foreach (var (name, strain) in new (string, Strain6)[]
        {
            ("elastic", new(-1e-5, 0, 0)),
            ("shear", new(-.0003, 0, 0, .0015)),
            ("comp", new(-.0015, -.0014, -.0014))
        })
        {
            var times = new double[7];
            var expected = model.Evaluate(strain, model.Initial);
            Assert.True(expected.Success);
            for (int run = -1; run < times.Length; run++)
            {
                double sum = 0;
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                {
                    var step = model.Evaluate(strain, model.Initial);
                    if (!step.Success) throw new InvalidOperationException();
                    sum += step.Effective.Xx;
                }
                if (run >= 0) times[run] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
                Assert.InRange(Math.Abs(sum / count - expected.Effective.Xx), 0, 1e-8);
            }
            Array.Sort(times);
            output.WriteLine($"Budarin {name} ns={times[3]:F2} [{times[0]:F2}, {times[^1]:F2}] iterations={expected.Iterations}");
        }
    }

    [Fact]
    public void EvaluateSeries()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_MATERIAL_BENCH") != "1") return;
        var model = new DruckerPrager(30000, 0, .47, .1, 1);
        Strain6[] cases = [new(-1e-5, 0, 0), new(-.001, 0, 0), new(.0001, .0001, .0001)];
        output.WriteLine($".NET {Environment.Version}");
        foreach (bool tangent in new[] { false, true })
        foreach (string name in new[] { "elastic", "smooth", "apex", "mixed" })
        {
            Strain6[] inputs = name switch
            {
                "elastic" => [cases[0]],
                "smooth" => [cases[1]],
                "apex" => [cases[2]],
                _ => cases
            };
            var times = new double[7];
            double reference = Run(model, inputs, tangent);
            for (int i = 0; i < times.Length; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                double sum = Run(model, inputs, tangent);
                times[i] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / Count;
                Assert.Equal(reference, sum);
            }
            Array.Sort(times);
            output.WriteLine($"{name} D={tangent} ns={times[3]:F2} [{times[0]:F2}, {times[^1]:F2}] sum={reference:R}");
        }
    }

    private const int Count = 1_000_000;

    private static double Run(DruckerPrager model, Strain6[] inputs, bool tangent)
    {
        Span<double> d = stackalloc double[36];
        double sum = 0;
        for (int i = 0; i < Count; ++i)
        {
            var r = model.Evaluate(inputs[i % inputs.Length], default, tangent ? d : default);
            if (r.Status != Status.Success) throw new InvalidOperationException(r.Status.ToString());
            sum += r.Stress.Xx + (tangent ? d[1] : 0);
        }
        return sum;
    }
}
