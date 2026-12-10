using System.Text.Json;
using System.Text.Json.Serialization;
using CScore;
using CScore.ParametricRc;
using Xunit;

namespace CScore.Tests.ParametricRc;

/// <summary>Контурная раскладка «угловые + промежуточные стержни» прямоугольного сечения.</summary>
public sealed class ParametricRcPerimeterTests
{
    static ParametricRcSectionDefinition Column(ParametricPerimeterRebar p) =>
        ParametricRcSectionDefinition.Rectangle(0.40, 0.60) with { LongitudinalMaterialId = 7, PerimeterRebar = p };

    [Fact]
    public void Generate_CornersAndIntermediate_CountsAreaAndPositions()
    {
        // 4 угла Ø20 + по 1 Ø16 сверху/снизу + по 2 Ø16 слева/справа = 4 + 2 + 4 = 10 стержней
        var def = Column(new(0.020, 0.016, 0.04, 1, 2));
        var result = ParametricRcSectionGenerator.Generate(def);

        Assert.Empty(result.Diagnostics);
        var rebar = Assert.Single(result.Section.Areas, a => a.Category == AreaCategory.RebarGroup);
        Assert.Equal(10, rebar.Fibers.Count);
        Assert.Equal(7, rebar.MaterialId);
        double expected = 4 * Math.PI * 0.020 * 0.020 / 4 + 6 * Math.PI * 0.016 * 0.016 / 4;
        Assert.Equal(expected, rebar.Fibers.Sum(f => f.Area), 12);
        Assert.Contains(rebar.Fibers, f => Math.Abs(f.X + 0.16) < 1e-12 && Math.Abs(f.Y + 0.26) < 1e-12 && f.Diameter == 0.020);
        Assert.Contains(rebar.Fibers, f => Math.Abs(f.X) < 1e-12 && Math.Abs(f.Y - 0.26) < 1e-12 && f.Diameter == 0.016);
        Assert.Contains(rebar.Fibers, f => Math.Abs(f.X - 0.16) < 1e-12 && Math.Abs(f.Y + 0.26 / 3) < 1e-12);
    }

    [Fact]
    public void Generate_ZeroIntermediate_OnlyFourCorners()
    {
        var result = ParametricRcSectionGenerator.Generate(Column(new(0.025, 0.016, 0.05, 0, 0)));
        Assert.Empty(result.Diagnostics);
        Assert.Equal(4, result.Section.Areas.Single(a => a.Category == AreaCategory.RebarGroup).Fibers.Count);
    }

    [Fact]
    public void Generate_WithEnabledLayer_Diagnostic()
    {
        var def = Column(new(0.020, 0.016, 0.04, 1, 1)) with
        {
            LowerRebar = ParametricLongitudinalLayer.Physical(2, 0.016, -0.26)
        };
        Assert.Contains(ParametricRcSectionGenerator.Generate(def).Diagnostics, m => m.Contains("несовместима"));
    }

    [Theory]
    [InlineData(0.020, 0.016, 0.005, 1, 1)]   // стержень выходит за грань
    [InlineData(0.020, 0.016, 0.04, 20, 1)]   // не помещаются по ширине
    [InlineData(0.0, 0.016, 0.04, 1, 1)]      // нулевой диаметр
    public void Generate_BadInput_Diagnostic(double dc, double di, double cover, int nw, int nh)
    {
        Assert.NotEmpty(ParametricRcSectionGenerator.Generate(Column(new(dc, di, cover, nw, nh))).Diagnostics);
    }

    [Fact]
    public void Generate_NotRectangle_Diagnostic()
    {
        var tee = ParametricRcSectionDefinition.Tee(0.5, 0.6, 0.2, 0.1) with
        {
            PerimeterRebar = new(0.02, 0.016, 0.04, 1, 1)
        };
        Assert.Contains(ParametricRcSectionGenerator.Generate(tee).Diagnostics, m => m.Contains("прямоугольного"));
    }

    [Fact]
    public void Json_RoundTrip_AndOldRecordWithoutField()
    {
        var opt = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() },
        };
        var def = Column(new(0.020, 0.016, 0.04, 1, 2));
        var back = JsonSerializer.Deserialize<ParametricRcSectionDefinition>(JsonSerializer.Serialize(def, opt), opt)!;
        Assert.Equal(def.PerimeterRebar, back.PerimeterRebar);

        var legacy = JsonSerializer.Deserialize<ParametricRcSectionDefinition>(
            JsonSerializer.Serialize(ParametricRcSectionDefinition.Rectangle(0.3, 0.5), opt)
                .Replace(",\"perimeterRebar\":null", ""), opt)!;
        Assert.Null(legacy.PerimeterRebar);
    }

    [Fact]
    public void GetPerimeterBars_UsesPerEdgeFields()
    {
        var d = ParametricRcSectionDefinition.Rectangle(0.3, 0.5) with
        {
            PerimeterRebar = new ParametricPerimeterRebar(0.02, 0.016, 0.04, 0, 0)
            {
                TopCount = 2, BottomCount = 1, LeftCount = 1, RightCount = 1,
                TopIntermediateDiameterM = 0.025,
                BottomIntermediateDiameterM = 0.012,
                LeftIntermediateDiameterM = 0.018,
                RightIntermediateDiameterM = 0.014,
            },
        };

        var bars = ParametricRcSectionGenerator.GetPerimeterBars(d);

        Assert.Equal(4 + 2 + 1 + 1 + 1, bars.Count);
        Assert.Equal(2, bars.Count(b => Math.Abs(b.Y - 0.21) < 1e-9 && Math.Abs(b.DiameterM - 0.025) < 1e-9));
        Assert.Equal(1, bars.Count(b => Math.Abs(b.Y + 0.21) < 1e-9 && Math.Abs(b.DiameterM - 0.012) < 1e-9));
        Assert.Equal(1, bars.Count(b => Math.Abs(b.X + 0.11) < 1e-9 && Math.Abs(b.DiameterM - 0.018) < 1e-9));
        Assert.Equal(1, bars.Count(b => Math.Abs(b.X - 0.11) < 1e-9 && Math.Abs(b.DiameterM - 0.014) < 1e-9));
    }

    [Fact]
    public void GetPerimeterBars_NullFields_FallBackToLegacy()
    {
        var d = ParametricRcSectionDefinition.Rectangle(0.3, 0.5) with
        {
            PerimeterRebar = new ParametricPerimeterRebar(0.02, 0.016, 0.04, 2, 1),
        };

        var bars = ParametricRcSectionGenerator.GetPerimeterBars(d);

        Assert.Equal(4 + 2 * 2 + 2 * 1, bars.Count);
    }

    [Fact]
    public void Generate_PerEdgeFields_MixedDiameters()
    {
        // 4 угла Ø20 + 2 Ø25 сверху + 1 Ø12 снизу + 1 Ø18 слева + 1 Ø14 справа
        var def = Column(new(0.020, 0.016, 0.04, 0, 0)
        {
            TopCount = 2, BottomCount = 1, LeftCount = 1, RightCount = 1,
            TopIntermediateDiameterM = 0.025,
            BottomIntermediateDiameterM = 0.012,
            LeftIntermediateDiameterM = 0.018,
            RightIntermediateDiameterM = 0.014,
        });

        var result = ParametricRcSectionGenerator.Generate(def);

        Assert.Empty(result.Diagnostics);
        var rebar = Assert.Single(result.Section.Areas, a => a.Category == AreaCategory.RebarGroup);
        Assert.Equal(9, rebar.Fibers.Count);
        Assert.Equal(2, rebar.Fibers.Count(f => Math.Abs(f.Y - 0.26) < 1e-9 && Math.Abs(f.Diameter - 0.025) < 1e-12));
        Assert.Equal(1, rebar.Fibers.Count(f => Math.Abs(f.Y + 0.26) < 1e-9 && Math.Abs(f.Diameter - 0.012) < 1e-12));
        Assert.Equal(1, rebar.Fibers.Count(f => Math.Abs(f.X + 0.16) < 1e-9 && Math.Abs(f.Diameter - 0.018) < 1e-12));
        Assert.Equal(1, rebar.Fibers.Count(f => Math.Abs(f.X - 0.16) < 1e-9 && Math.Abs(f.Diameter - 0.014) < 1e-12));
    }

    [Fact]
    public void Generate_PerEdgeBadInput_Diagnostic()
    {
        var negativeCount = Column(new(0.020, 0.016, 0.04, 0, 0) { TopCount = -1 });
        Assert.NotEmpty(ParametricRcSectionGenerator.Generate(negativeCount).Diagnostics);

        var zeroDiameter = Column(new(0.020, 0.016, 0.04, 0, 0) { LeftIntermediateDiameterM = 0.0 });
        Assert.NotEmpty(ParametricRcSectionGenerator.Generate(zeroDiameter).Diagnostics);
    }
}
