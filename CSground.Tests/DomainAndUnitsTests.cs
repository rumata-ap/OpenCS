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

    [Fact]
    public void Foundation_PileGridParams_RoundtripsWithoutLosingOtherJsonKeys()
    {
        var f = new GroundFoundation { ParamsJson = "{\"custom\":42}" };
        Assert.Null(f.GetPileGridParams());

        f.SetPileGridParams(new GroundPileGridParams
        {
            OriginX = 1.5,
            OriginY = -2.5,
            Nx = 2,
            Ny = 3,
            StepX = 1.5,
            StepY = 1.8,
            AngleDeg = 30.0,
            LengthM = 12.0,
            SizeA = 0.35,
            SizeB = 0.35
        });

        Assert.Contains("\"custom\":42", f.ParamsJson);
        var loaded = f.GetPileGridParams();
        Assert.NotNull(loaded);
        Assert.Equal(1.5, loaded.OriginX, 4);
        Assert.Equal(-2.5, loaded.OriginY, 4);
        Assert.Equal(2, loaded.Nx);
        Assert.Equal(3, loaded.Ny);
        Assert.Equal(1.5, loaded.StepX, 4);
        Assert.Equal(1.8, loaded.StepY, 4);
        Assert.Equal(30.0, loaded.AngleDeg, 4);
        Assert.Equal(12.0, loaded.LengthM, 4);
        Assert.Equal(0.35, loaded.SizeA, 4);
    }

    [Fact]
    public void RoundLoadDisplay_PreservesExactKnTfCycles()
    {
        var nKn = 980.665;
        var mxKn = 98.0665;

        for (var i = 0; i < 5; i++)
        {
            var nTf = GroundUnits.RoundLoadDisplay(GroundUnits.KnToTf(nKn));
            var mxTf = GroundUnits.RoundLoadDisplay(GroundUnits.KnToTf(mxKn));
            Assert.Equal(100.0, nTf);
            Assert.Equal(10.0, mxTf);

            nKn = GroundUnits.RoundLoadDisplay(GroundUnits.TfToKn(nTf));
            mxKn = GroundUnits.RoundLoadDisplay(GroundUnits.TfToKn(mxTf));
            Assert.Equal(980.665, nKn);
            Assert.Equal(98.0665, mxKn);
        }
    }
}
