using System.Diagnostics;
using CSfea.Materials;
using Xunit.Abstractions;

namespace CSfea.Tests;

/// <summary>Ручной замер в Release. Время выполнения не является условием прохождения тестов.</summary>
public class MaterialsBenchmark(ITestOutputHelper output)
{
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
