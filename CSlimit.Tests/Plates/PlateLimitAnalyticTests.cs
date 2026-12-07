using CSlimit.Plates;
using Xunit;
using Xunit.Abstractions;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

public class PlateLimitAnalyticTests(ITestOutputHelper output)
{
    static readonly EdgeSupport S = EdgeSupport.Simple, C = EdgeSupport.Clamped;

    double[] Sequence(Func<double, PlateLimitModel> model, double b)
    {
        var values = new[] { b / 8, b / 16, b / 32 }.Select(h => Solve(model(h), h).Lambda).ToArray();
        output.WriteLine(string.Join(" → ", values.Select(v => v.ToString("F4"))));
        for (int i = 1; i < values.Length; i++)
            Assert.True(values[i] <= values[i - 1] * (1 + 1e-9), $"при сгущении растёт: {values[i - 1]} → {values[i]}");
        return values;
    }

    [Fact]
    public void Rectangle2x1_Johansen()
    {
        double exact = JohansenRect(2, 1, 1);
        var v = Sequence(_ => Rect(2, 1, All(S), PlateMoments.Isotropic(1, 1)), 1);
        output.WriteLine($"Йохансен {exact:F4}");
        Assert.All(v, x => Assert.True(x >= 0.98 * exact, $"{x} < 0,98·{exact}"));
        Assert.InRange(v[^1], 0.97 * exact, 1.03 * exact);
    }

    [Fact]
    public void Orthotropic_Affinity()
    {
        double mu = 0.5;
        double exact = JohansenRect(1 / Math.Sqrt(mu), 1, 1);
        var v = Sequence(_ => Rect(1, 1, All(S), new PlateMoments(1, mu, 1, mu)), 1);
        output.WriteLine($"аффинность {exact:F4}");
        Assert.All(v, x => Assert.True(x >= 0.98 * exact, $"{x} < 0,98·{exact}"));
        Assert.InRange(v[^1], 0.97 * exact, 1.03 * exact);
    }

    [Fact]
    public void ClampedSquare_Fox()
    {
        var v = Sequence(_ => Rect(1, 1, All(C), PlateMoments.Isotropic(1, 1)), 1);
        Assert.All(v, x => Assert.True(x >= 42.85 * (1 - 1e-6), $"{x} ниже точного 42,85"));
        Assert.True(v[^1] <= 45, $"h = l/32: {v[^1]} > 45");
    }
}
