using CScore;
using Xunit;

namespace CScore.Tests;

/// <summary>Проверки передачи эффективных напряжений в расчёт жёсткости сечения.</summary>
public sealed class SectionStiffnessCalculatorTests
{
    [Fact]
    public void Compute_UsesEffectiveStressCallbackForRebar()
    {
        var section = SectionCutFixtures.BuildReinforcedRectangle(0.3, 0.6);
        var plane = new Kurvature { e0 = 0.001, ky = 0.0, kz = 0.0 };
        section.SetEps(plane, CalcType.N, ten: false);

        var plain = SectionStiffnessCalculator.Compute(section, plane, CalcType.N, ten: false);
        var corrected = SectionStiffnessCalculator.Compute(
            section, plane, CalcType.N, ten: false,
            effectiveStressKpaByFiber: fiber => fiber.Y < 0.0
                ? fiber.Sig / 0.5
                : fiber.Sig);

        Assert.NotNull(plain);
        Assert.NotNull(corrected);
        Assert.True(corrected.Value.EA_kN > plain.Value.EA_kN);
        Assert.True(corrected.Value.Yc_mm < plain.Value.Yc_mm);
    }

    [Fact]
    public void Compute_MapsStiffnessesToSectionAxesXAndY()
    {
        // Широкая плита 1.0×0.2 (ширина по x, высота по y): изгиб вокруг x (∫E·y²·dA)
        // существенно мягче изгиба вокруг y (∫E·x²·dA).
        var section = SectionCutFixtures.BuildReinforcedRectangle(1.0, 0.2, 5, 5);
        var plane = new Kurvature { e0 = 0.001, ky = 0.0, kz = 0.0 };

        var result = SectionStiffnessCalculator.Compute(section, plane, CalcType.N, ten: false);

        Assert.NotNull(result);
        var value = result.Value;
        Assert.True(value.EIx0_kNm2 < value.EIy0_kNm2);
        Assert.True(value.EIxc_kNm2 < value.EIyc_kNm2);
        Assert.True(value.EIxel_kNm2 < value.EIyel_kNm2);
        Assert.Equal(value.EIxc_kNm2 / value.EIxel_kNm2, value.PhiEIx, 6);
    }
}
