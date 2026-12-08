using CScore;
using OpenCS.Services;
using OpenCS.Services.Limit;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>Предельные моменты сечения плиты при чистом изгибе (МПР, срез 1, задача 5).</summary>
public sealed class FemPlateLimitMomentsTests(ITestOutputHelper output)
{
    const double H = 0.2, D = 0.012, Step = 0.2, Cover = 0.03;
    static readonly double As = Math.PI * D * D / 4 / Step; // ⌀12/200, м²/м

    static readonly Material Concrete = MaterialCatalog.CreateHeavyConcrete("B20")!;
    static readonly Material Rebar = MaterialCatalog.CreateRebar("A500")!;

    /// <summary>⌀12/200 в обеих гранях: x — крайние ряды, y — вторые от грани.</summary>
    static List<PlateRebarLayer> Layers(bool top = true, bool bottom = true)
    {
        double zx = H / 2 - Cover - D / 2, zy = zx - D;
        var l = new List<PlateRebarLayer>();
        if (bottom) l.Add(new PlateRebarLayer { Name = "низ", Asx = As, Asy = As, Zsx = -zx, Zsy = -zy });
        if (top) l.Add(new PlateRebarLayer { Name = "верх", Asx = As, Asy = As, Zsx = zx, Zsy = zy });
        return l;
    }

    static PlateSection Section(List<PlateRebarLayer> layers) => new() { H = H, RebarLayers = layers };

    /// <summary>Ручной расчёт: x = Rs·As/(Rb·b) ≤ 2a′ → сжатая арматура не учитывается (п. 8.1.13), m = Rs·As·(h₀ − x/2).</summary>
    static double Hand(double h0)
    {
        double rb = Math.Abs(Concrete.GetChars(CalcType.C)!.Fc), rs = Math.Abs(Rebar.GetChars(CalcType.C)!.Ft);
        double x = rs * As / rb;
        return rs * As * (h0 - x / 2);
    }

    [Fact]
    public void Formulas_MatchHandCalculation()
    {
        var m = FemPlateLimitMoments.Compute(Section(Layers()), Layers(), Concrete, Rebar, CalcType.C, PlateLimitMomentModel.Formulas);
        double h0x = H - Cover - D / 2, h0y = h0x - D;
        output.WriteLine($"m_x⁺ = {m.MxPos:F2}, m_y⁺ = {m.MyPos:F2}, m_x⁻ = {m.MxNeg:F2}, m_y⁻ = {m.MyNeg:F2} кН·м/м; " +
            $"ручной: x {Hand(h0x):F2}, y {Hand(h0y):F2}");
        Assert.Equal(Hand(h0x), m.MxPos, 0.005 * Hand(h0x));
        Assert.Equal(Hand(h0y), m.MyPos, 0.005 * Hand(h0y));
        Assert.Equal(m.MxPos, m.MxNeg, 1e-9);
        Assert.Equal(m.MyPos, m.MyNeg, 1e-9);
        Assert.InRange(m.MxPos, 35, 42); // ориентир «Плита_упругое» 39,2 кН·м/м
    }

    [Fact]
    public void FaceWithoutRebar_Zero()
    {
        var layers = Layers(top: false);
        var m = FemPlateLimitMoments.Compute(Section(layers), layers, Concrete, Rebar, CalcType.C, PlateLimitMomentModel.Formulas);
        Assert.True(m.MxPos > 0);
        Assert.Equal(0, m.MxNeg);
        Assert.Equal(0, m.MyNeg);
    }

    [Fact]
    public void Ndm_CloseToFormulas()
    {
        var f = FemPlateLimitMoments.Compute(Section(Layers()), Layers(), Concrete, Rebar, CalcType.C, PlateLimitMomentModel.Formulas);
        var n = FemPlateLimitMoments.Compute(Section(Layers()), Layers(), Concrete, Rebar, CalcType.C, PlateLimitMomentModel.Ndm);
        output.WriteLine($"НДМ: m_x⁺ = {n.MxPos:F2}, m_x⁻ = {n.MxNeg:F2}; формулы {f.MxPos:F2}");
        // НДМ учитывает ряд у сжатой грани, который при x ≈ 21 мм лежит ниже нейтральной оси и растянут (x: 36 мм,
        // y: 48 мм от грани); формулы по п. 8.1.13 его исключают. Замер: x +1,5 %, y +6,6 %.
        foreach (var (fv, nv) in new[] { (f.MxPos, n.MxPos), (f.MxNeg, n.MxNeg), (f.MyPos, n.MyPos), (f.MyNeg, n.MyNeg) })
            Assert.InRange(nv, fv * 0.999, fv * 1.10);
    }

    [Fact]
    public void Cache_OneComputationPerLayout()
    {
        var cache = new FemPlateLimitMomentCache(Concrete, Rebar, CalcType.C, PlateLimitMomentModel.Formulas);
        var s = Section(Layers());
        var a = cache.Get(s, Layers());
        var b = cache.Get(s, Layers());
        cache.Get(s, Layers(top: false));
        Assert.Equal(a, b);
        Assert.Equal(2, cache.Computed);
    }
}
