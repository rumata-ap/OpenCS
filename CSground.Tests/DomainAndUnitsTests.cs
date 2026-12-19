using CSground.Domain;
using CSground.Normatives;
using Xunit;

namespace CSground.Tests;

public class DomainAndUnitsTests
{
    [Fact]
    public void UnitConversions_RoundtripAccurately()
    {
        Assert.Equal(9.80665, GroundUnits.TfToKn(1.0), 6);
        Assert.Equal(1.0, GroundUnits.KnToTf(9.80665), 6);
        Assert.Equal(98.0665, GroundUnits.TfPerM2ToKpa(10.0), 4);
        Assert.Equal(10.0, GroundUnits.KpaToTfPerM2(98.0665), 4);
        Assert.Equal(19.6133, GroundUnits.TfPerM3ToKnPerM3(2.0), 4);
        Assert.Equal(2.0, GroundUnits.KnPerM3ToTfPerM3(19.6133), 4);
        Assert.Equal(9.80665, GroundUnits.TfPerM2ToMpa(1000.0), 5);
        Assert.Equal(1000.0, GroundUnits.MpaToTfPerM2(9.80665), 3);
    }

    [Fact]
    public void IgePresets_UseSiUnitsAndValidPoissonRatio()
    {
        Assert.NotEmpty(IgePresets.All);
        Assert.All(IgePresets.All, p =>
        {
            Assert.InRange(p.RoII, 10.0, 30.0);
            Assert.InRange(p.Ys, 15.0, 30.0);
            Assert.InRange(p.Nu, 0.25, 0.42);
            Assert.True(p.E > 0);
        });
    }

    [Fact]
    public void BoreLayerDepthBuilder_ThicknessAndElevationModes_MatchDepthMode()
    {
        var layers = new List<GroundBoreLayer>
        {
            new() { SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = 2.5 },
            new() { SortOrder = 1, IgeId = 2, DepthFrom = 2.5, DepthTo = 6.0 }
        };
        var rows = BoreLayerDepthBuilder.ToRows(layers, zTop: 120.0);
        Assert.Equal(120.0, rows[0].ElevTop, 4);
        Assert.Equal(117.5, rows[0].ElevBottom, 4);
        Assert.Equal(3.5, rows[1].Thickness, 4);

        BoreLayerDepthBuilder.ApplyFromThickness(layers, [1.5, 4.0]);
        Assert.Equal(0.0, layers[0].DepthFrom, 4);
        Assert.Equal(1.5, layers[0].DepthTo, 4);
        Assert.Equal(1.5, layers[1].DepthFrom, 4);
        Assert.Equal(5.5, layers[1].DepthTo, 4);

        BoreLayerDepthBuilder.ApplyFromElevations(layers, 120.0, [118.0, 113.0]);
        Assert.Equal(0.0, layers[0].DepthFrom, 4);
        Assert.Equal(2.0, layers[0].DepthTo, 4);
        Assert.Equal(2.0, layers[1].DepthFrom, 4);
        Assert.Equal(7.0, layers[1].DepthTo, 4);
    }

    [Fact]
    public void IgePalette_ColorRefRoundtrip()
    {
        var colorRef = IgePalette.ToColorRef("#123456");
        Assert.Equal(0x00563412u, colorRef);
        Assert.Equal("#123456", IgePalette.FromColorRef(colorRef));
        Assert.Equal("#AABBCC", IgePalette.NormalizeHex("abc"));
    }

    [Fact]
    public void EnumDbCodes_Roundtrip()
    {
        foreach (var k in Enum.GetValues<GroundFoundationKind>())
            Assert.Equal(k, GroundEnumCodes.ParseFoundationKind(k.ToDbCode()));
        foreach (var k in Enum.GetValues<GroundCalcKind>())
            Assert.Equal(k, GroundEnumCodes.ParseCalcKind(k.ToDbCode()));
        foreach (var k in Enum.GetValues<GroundPileType>())
            Assert.Equal(k, GroundEnumCodes.ParsePileType(k.ToDbCode()));
        foreach (var k in Enum.GetValues<GroundPileSectionShape>())
            Assert.Equal(k, GroundEnumCodes.ParsePileSectionShape(k.ToDbCode()));
        foreach (var k in Enum.GetValues<GroundPileWorkingMode>())
            Assert.Equal(k, GroundEnumCodes.ParsePileWorkingMode(k.ToDbCode()));
        foreach (var k in Enum.GetValues<GroundPlanningKind>())
            Assert.Equal(k, GroundEnumCodes.ParsePlanningKind(k.ToDbCode()));
        foreach (var k in Enum.GetValues<GroundCalcTargetType>())
            Assert.Equal(k, GroundEnumCodes.ParseCalcTargetType(k.ToDbCode()));
    }
}
