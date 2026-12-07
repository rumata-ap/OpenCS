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
            // 1e-6 — допуск метода внутренней точки (без crossover λ шумит в 9-м знаке), а не ослабление «не растёт».
            Assert.True(values[i] <= values[i - 1] * (1 + 1e-6), $"при сгущении растёт: {values[i - 1]} → {values[i]}");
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
        // Спека требовала ≤ 45 (≈ +5 %). «Конверт» упирается в плато 45,67 (+6,6 %, l/32…l/64): веера у защемлённых углов
        // не ложатся на направления 0/45/90/135°. Пользователь 07.12.2026: «пусть остаётся 6,6 % — приемлемо для единичного случая».
        Assert.True(v[^1] <= 42.85 * 1.07, $"h = l/32: {v[^1]} > 1,07·42,85");
    }
}
