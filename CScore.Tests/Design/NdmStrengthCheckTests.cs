using CScore;
using CScore.Design;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>
/// Тесты критерия прочности точки по НДМ (п. 8.1.30 СП 63.13330).
/// </summary>
public class NdmStrengthCheckTests
{
    [Fact]
    public void Evaluate_RectangleWithRebar_ReturnsConvergedAndRatios()
    {
        var section = RebarDesignTestSections.RectWithTopBottom(0.5, 0.3, 0.016);
        var r = NdmStrengthCheck.Evaluate(section,
            new LoadItem { N = -500, Mx = -100, My = 0 }, CalcType.C, ten: false);

        Assert.True(r.Converged, $"невязка {r.Residual}");
        Assert.True(r.StrengthOk);
        Assert.InRange(r.Utilization, 0.05, 1.0);
        Assert.True(r.EpsConcreteUlt < 0);
        Assert.True(r.EpsRebarUlt > 0);
    }
}
