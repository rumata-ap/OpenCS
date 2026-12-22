using CSground.Calculations.Sp24;
using CSground.Domain;
using Xunit;

namespace CSground.Tests;

public sealed class DrivenPileCapacityTests
{
    [Fact]
    public void LocalValuesTakePriorityOverIgeAndSurviveStructuralEdit()
    {
        var ige = new GroundIge { IL = 0.3, Ke = 0.9,
            Sp24PropsJson = """{"SoilKind":4,"VoidRatioE0":0.65,"PlasticityPercent":5}""" };
        ige.SetStructuralProps(20, 1);
        var layer = new GroundBoreLayer();
        Assert.Equal(new PileSoil(PileSoilKind.SandyLoam, null, 0.3, 0.65, 5), PileProfile.Resolve(ige, layer));
        layer.PropsJson = """{"il":0.1,"Ke":0.7,"Ip":3}""";
        Assert.Equal(new PileSoil(PileSoilKind.SandyLoam, null, 0.1, 0.7, 3), PileProfile.Resolve(ige, layer));
    }

    [Fact]
    public void DoesNotGuessKindOrSilentlyIgnoreSpecialConditions()
    {
        var ige = new GroundIge();
        var layer = new GroundBoreLayer();
        Assert.Throws<ArgumentException>(() => PileProfile.Resolve(ige, layer));
        ige.Sp24PropsJson = """{"SoilKind":1,"SandDensity":0,"OverrideR":1}""";
        Assert.Throws<NotSupportedException>(() => PileProfile.Resolve(ige, layer));
        ige.Sp24PropsJson = """{"SoilKind":1,"SandDensity":0}""";
        Assert.Equal(Sand, PileProfile.Resolve(ige, layer));
    }

    [Fact]
    public void TraceRetainsBothInterpolationAxes()
    {
        var soil = new PileSoil(PileSoilKind.Clay, IL: 0.35, VoidRatio: 0.7);
        var r = DrivenPileResistance.Lookup(soil, 9, true);
        var q = r.Interpolation;
        Assert.Equal(0.5, q.ColumnFraction, 8);
        Assert.Equal(2.0 / 3, q.DepthFraction, 8);
        Assert.Equal((3300 + 2200) / 2.0, q.Row1);
        Assert.Equal((3500 + 2400) / 2.0, q.Row2);
        Assert.Equal(2750 + 200 * 2.0 / 3, r.TableKpa, 8);
    }

    [Theory]
    [InlineData(-5, -2)]
    [InlineData(-3, 0)]
    [InlineData(3, 0)]
    [InlineData(7.1, 4.1)]
    public void ReferenceLevel(double rise, double datum) =>
        Assert.Equal(datum, new PilePlanning(rise).DatumM, 8);

    [Fact]
    public void CutAndColumnLimit()
    {
        var r = DrivenPileCapacity.Calculate(new(), 0, [new(1, 0, 12, Sand)], 100, 1, false, new(-4));
        Assert.Equal(4, r.Slices.First().TopM);
        Assert.Equal(9, r.TableTipM);
        var col = DrivenPileCapacity.Calculate(new(), 0, [new(1, 0, 12, Sand)], 500, 1, true);
        Assert.Equal(990 / 1.6, col.AllowableKn, 8);
        Assert.Equal(col.AllowableKn / 9.80665, col.AllowableTf, 8);
        Assert.Equal(600, DrivenPileCapacity.Calculate(new(), 0, [new(1, 0, 12, Sand)], 610, 1.1, true).AllowableKn);
    }

    [Fact]
    public void FillRequiresSettlementAndPreservesInterfaces()
    {
        double[] z = [0, 0.3, 2.8, 6.9, 12];
        double[] il = [1, 0, 0.43, 0.26];
        var layers = il.Select((v, i) => new PileLayer(i+1, z[i], z[i+1],
            new(PileSoilKind.Loam, IL: v, VoidRatio: 0.7))).ToArray();
        DrivenPileResult Run(PilePlanning p) => DrivenPileCapacity.Calculate(
            new() { LengthM = 16, SizeA = 0.4, SizeB = 0.4 }, -6.6, layers, 0, 1, false, p);
        var plan = new PilePlanning(7.1, 0.2, new(9, -7.1, 0, Sand), UseFirstRow: true);
        Assert.Equal("settlement", Assert.Throws<ArgumentException>(() => Run(plan)).ParamName);
        // Профиль осадки и состав насыпи синтетические.
        var r = Run(plan with { LimitMm = 100, Settlements = [new(0, 90), new(17, 10)] });
        Assert.Equal(13.5, r.TableTipM, 8);
        Assert.Equal(4478, r.R.Kpa, 8);
        Assert.Equal(8.5, r.DragDepthM, 8);
        Assert.Equal(16, r.Slices.Sum(x => x.ThicknessM), 8);
        foreach (var boundary in z.Take(4).Append(1.4))
            Assert.Contains(r.Slices, x => Math.Abs(x.BottomM - boundary) < 1e-8);
        Assert.All(r.Slices, x =>
        {
            Assert.InRange(x.ThicknessM, 1e-9, 0.2000001);
            Assert.Equal(x.MidDepthM < 1.4, x.ForceKn < 0);
        });
    }

    [Theory]
    [InlineData(1.9, 0, 0)]
    [InlineData(2, -0.4, -5)]
    [InlineData(5, -0.4, -5)]
    [InlineData(5.1, -1, -5)]
    public void BuriedPeat(double rise, double factor, double peat)
    {
        var r = DrivenPileCapacity.Calculate(new(), -1,
            [new(1, 0, 2, Sand), new(2, 2, 3, new(PileSoilKind.Peat)), new(3, 3, 15, Sand)],
            0, 1, false, new(rise, Fill: new(4, -rise, 0, Sand), UseFirstRow: true));
        Assert.True(r.PeatRule);
        Assert.Equal(factor, r.Slices[0].Fi.Factor);
        Assert.Equal(peat, r.Slices.Single(x => x.IgeId == 2).Fi.Kpa);
        Assert.True(r.Slices.Last().ForceKn > 0);
    }

    [Fact]
    public void PeatBelowTipCannotBypassSettlementCheck()
    {
        PileLayer[] profile = [new(1, 0, 12, Sand), new(2, 12, 14, new(PileSoilKind.Peat))];
        DrivenPileResult Run(PilePlanning p) => DrivenPileCapacity.Calculate(new(), 0, profile, 0, 1, false, p);
        Assert.Equal("settlement", Assert.Throws<ArgumentException>(() => Run(new(1.01))).ParamName);
        Assert.Equal("settlement", Assert.Throws<ArgumentException>(() => Run(new(OtherDrag: true))).ParamName);
        Assert.Equal(0, Run(new(1)).DragDepthM);
        Assert.Equal("shallow", Assert.Throws<ArgumentException>(() => Run(new(StepM: 0.2))).ParamName);
        Assert.Throws<ArgumentException>(() => Run(new(StepM: 2.01)));
        var p = new PilePlanning(OtherDrag: true, LimitMm: 80, Settlements: [new(0, 40), new(10, 0)]);
        Assert.Equal(0, Run(p).DragDepthM);
        Assert.Throws<ArgumentException>(() => Run(p with { Settlements = [new(0, 80), new(9, 0)] }));
        Assert.Throws<ArgumentException>(() => Run(p with { Settlements = [new(0, 40), new(10, 41)] }));
        var r = Run(p with { Settlements = [new(0, 80), new(10, 50)] });
        Assert.False(r.Passed);
        Assert.Equal(0, r.AllowableKn);
        Assert.All(r.Slices, x => Assert.True(x.ForceKn < 0));
    }

    [Fact]
    public void EquivalentSurchargeDoesNotMoveDatum()
    {
        var r = DrivenPileCapacity.Calculate(new(), 0,
            [new(1, 0, 2, Sand), new(2, 2, 3, new(PileSoilKind.Peat)), new(3, 3, 12, Sand)],
            0, 1, false, new(EquivalentFillM: 4));
        Assert.Equal(0, r.DatumM);
        Assert.Equal(10, r.TableTipM);
        Assert.Equal(-14, r.Slices[0].Fi.Kpa, 8);
        Assert.Equal(-5, r.Slices[1].Fi.Kpa);
    }

    static readonly PileSoil Sand = new(PileSoilKind.MediumSand, PileSandDensity.Medium);

    [Fact]
    public void BoreUsesAdjustedMouthAndExcludesFreeLength()
    {
        var bore = new GroundBore
        {
            ZTop = 100, Dz = -1,
            Layers = [new() { IgeId = 3, DepthFrom = 0, DepthTo = 14 }]
        };
        var pile = new GroundPile { ZTip = 89, LengthM = 11 };
        var result = DrivenPileCapacity.CalculateAtBore(pile, bore, _ => Sand, 100, 1, false);
        Assert.Equal(10, result.TipDepthM);
        Assert.Equal(3, result.TipIgeId);
        Assert.Equal(990, result.FdKn, 9);
        pile.ZHead = 101;
        Assert.Throws<ArgumentException>(() =>
            DrivenPileCapacity.CalculateAtBore(pile, bore, _ => Sand, 100, 1, false));
    }

    [Theory]
    [InlineData(600, true, 1.4, true)]
    [InlineData(601, true, 1.6, false)]
    [InlineData(601, false, 1.4, true)]
    [InlineData(0, true, 1.4, true)]
    public void SquareInSand_ChecksBothSidesOfEquation72(double n, bool column, double gamma, bool passed)
    {
        var result = DrivenPileCapacity.Calculate(new(), 0, [new(1, 0, 15, Sand)], n, 1.1, column);
        // R = 4000, A = 0,09; 1,2 × 2 × (35 + 48 + 56 + 60 + 63,5) = 630.
        Assert.Equal(360, result.TipKn, 9);
        Assert.Equal(630, result.ShaftKn, 9);
        Assert.Equal(990, result.FdKn, 9);
        Assert.Equal(gamma, result.GammaCg);
        Assert.Equal(1.1 * n, result.DemandKn);
        Assert.Equal(990 / gamma, result.ResistanceKn, 9);
        Assert.Equal(passed, result.Passed);
    }

    [Fact]
    public void RoundInClay_InterpolatesBothCoordinatesAndAppliesPorosityOnlyToShaft()
    {
        var clay = new PileSoil(PileSoilKind.Clay, IL: 0.35, VoidRatio: 0.59);
        var pile = new GroundPile { SectionShape = GroundPileSectionShape.Round, SizeA = 0.4, LengthM = 6 };
        var r = DrivenPileCapacity.Calculate(pile, 0, [new(7, 0, 10, clay)], 650, 1, true);
        // Среднее четырёх значений R = (2800 + 2000 + 3300 + 2200) / 4.
        Assert.Equal(2575, r.R.Kpa, 8);
        Assert.Equal(2575 * Math.PI * 0.04, r.TipKn, 8);
        Assert.Equal(Math.PI * 0.4 * 2 * (19 + 30 + 34.5) * 1.15, r.ShaftKn, 8);
        Assert.Equal(1.4, r.GammaCg);
    }

    [Fact]
    public void LayerBoundariesAndBuriedHead_ClipContactAndKeepNaturalDepths()
    {
        var pile = new GroundPile { LengthM = 6, SizeB = 0.4 };
        var r = DrivenPileCapacity.Calculate(pile, 1,
            [new(1, 0, 3.5, Sand), new(2, 3.5, 9, new(PileSoilKind.FineSand, PileSandDensity.DenseBySounding))],
            500, 1, false);
        Assert.Equal(7, r.TipDepthM);
        Assert.Equal(2, r.TipIgeId);
        Assert.Equal(3.5, r.PenetrationM);
        Assert.Equal(0.12, r.AreaM2);
        Assert.Equal(1.4, r.PerimeterM);
        Assert.Equal(2400 * 2.3, r.R.Kpa);
        Assert.Equal(new double[] { 2, 3.25, 4.5, 6.25 }, r.Slices.Select(s => s.MidDepthM));
        Assert.Equal(1.3, r.Slices[2].Fi.Factor);
        Assert.Equal(6, r.Slices.Sum(s => s.ThicknessM));
    }

    [Theory]
    [InlineData(-0.2, 35)]
    [InlineData(0.2, 35)]
    [InlineData(0.3, 23)]
    [InlineData(0.4, 15)]
    [InlineData(0.5, 12)]
    [InlineData(1, 2)]
    public void Table73_ClayColumnsFollowPrintedHeader(double il, double expected)
    {
        var soil = new PileSoil(PileSoilKind.Loam, IL: il, VoidRatio: 0.5);
        Assert.Equal(expected, DrivenPileResistance.Lookup(soil, 1, false).Kpa);
    }

    [Fact]
    public void SandyLoam_Note7UsesSiltySandForBothTables()
    {
        var soil = new PileSoil(PileSoilKind.SandyLoam, VoidRatio: 0.79, PlasticityPercent: 4);
        Assert.Equal(1500, DrivenPileResistance.Lookup(soil, 10, true).Kpa);
        Assert.Equal(34, DrivenPileResistance.Lookup(soil, 10, false).Kpa);
    }

    [Theory]
    [InlineData(0.99, false)]
    [InlineData(2.99, true)]
    [InlineData(40.01, true)]
    public void NoDepthExtrapolation(double depth, bool tip) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DrivenPileResistance.Lookup(Sand, depth, tip));

    [Fact]
    public void RejectsUnsupportedAndIncompleteInputs()
    {
        DrivenPileResult Run(GroundPile pile, params PileLayer[] profile) =>
            DrivenPileCapacity.Calculate(pile, 0, profile, 100, 1, false);
        Assert.Throws<NotSupportedException>(() => Run(new() { PileType = GroundPileType.Bored }));
        Assert.Throws<NotSupportedException>(() => Run(new() { WorkingMode = GroundPileWorkingMode.EndBearing }));
        Assert.Throws<NotSupportedException>(() => Run(new() { GammaCf = 0.5 }));
        Assert.Throws<ArgumentException>(() => Run(new(), new PileLayer(1, 0, 9, Sand)));
        Assert.Throws<ArgumentException>(() => Run(new(), new(1, 0, 4, Sand), new(2, 5, 12, Sand)));
        Assert.Throws<ArgumentException>(() => Run(new(), new(1, 0, 9.5, Sand), new(2, 9.5, 12, Sand)));
        Assert.Throws<ArgumentException>(() => Run(new(), new(1, 0, 10, Sand), new(2, 10, 12, Sand)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(new(),
            new PileLayer(1, 0, 12, new(PileSoilKind.Clay, IL: 0.61, VoidRatio: 0.7))));
    }
}
