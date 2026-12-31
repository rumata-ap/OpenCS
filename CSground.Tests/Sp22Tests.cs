using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;
using Xunit;

namespace CSground.Tests;

public class Sp22Tests
{
    static VirtualLayer Soil(double top, double bottom, double e = 20, int id = 1) => new()
    {
        AbsTop = top,
        AbsBot = bottom,
        DepthFrom = 2 - top,
        DepthTo = 2 - bottom,
        Name = "",
        Color = "",
        IgeId = id,
        Props = new() { ["RoII"] = 20, ["E"] = e, ["Nu"] = .3, ["CII"] = 10, ["FiII"] = 20 }
    };

    [Fact]
    public void CollapseProfileUsesNetStressAndStopsAtHc()
    {
        var report = LayerCase(GroundCalcKind.Sp22Settlement, new(), Soil(2,-40));
        Assert.Equal(2, report.CollapseWidth);
        Assert.Equal(150, report.CollapsePressure);
        var profile = report.CollapseProfile!;
        Assert.Equal(report.Layers.Length + 1, profile.Length);
        Assert.Equal(150, profile[0].Total, 8);
        Assert.Equal(report.Hc, profile[^1].Z);
        for (int i = 0; i < report.Layers.Length; i++)
        {
            var r = report.Layers[i];
            Assert.Equal(r.SigmaG + r.SigmaP - r.SigmaY, profile[i+1].Total, 8);
        }
        Assert.Null(LayerCase(GroundCalcKind.Sp22Settlement,
            new(SettlementModel: SettlementModel.FedorovskyBezvolev), Soil(2,-40)).CollapseProfile);
    }

    [Fact]
    public void CollapseProfilePreservesThinLensAndReturnsToSameSoil()
    {
        var report = LayerCase(GroundCalcKind.Sp22Settlement, new(),
            Soil(2,-.31), Soil(-.31,-.34,id:2), Soil(-.34,-40));
        var profile = report.CollapseProfile!;
        Assert.Equal(40,profile[0].Gravity,9);
        Assert.Equal(150,profile[0].Total,9);
        Assert.Equal("1",profile[0].Soil);
        Assert.Equal("2",profile.Single(x=>Math.Abs(x.Z-.31)<1e-9).Soil);
        Assert.Equal("1",profile.Single(x=>Math.Abs(x.Z-.34)<1e-9).Soil);
        Assert.All(profile,x=>Assert.Equal(40+20*x.Z,x.Gravity,8));
    }

    static Sp22Column Column(params VirtualLayer[] layers) => new(
        new() { ZTop = 2, Layers = layers.ToList() }, 0, 2, 2, new());

    static GroundReport LayerCase(GroundCalcKind kind, Sp22Options options, params VirtualLayer[] layers)
        => LayerCaseWith(kind, options, 5, 2, layers);

    static GroundReport LayerCaseWith(GroundCalcKind kind, Sp22Options options, int group, double dl,
        params VirtualLayer[] layers)
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 3, X = 0, Y = 0, Dl = dl };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 900, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var bore = new VirtualBorehole { ZTop = 2, Layers = layers.ToList(),
            NaturalColumn = new() { ZTop = 2, Layers = [Soil(2, -40)] } };
        return ShallowCalculation.Run(kind, f, new(), site, [new() { Id = 1, GroundTypeIdx = group }],
            (_, _) => bore, [], options);
    }

    [Theory]
    // Обводнённые толщины от DL до FL, от FL до слабого слоя и в первом метре под ним.
    [InlineData(null, 0, 0, 0)]
    [InlineData(1.5, 1.5, .5, 1)]
    [InlineData(0d, 0, .5, 1)]
    [InlineData(-.25, 0, .25, 1)]
    [InlineData(-.5, 0, 0, 1)]
    [InlineData(-.75, 0, 0, .75)]
    [InlineData(-2d, 0, 0, 0)]
    public void Water_SeparatesNaturalUnloadingAndDesignResistance(double? wl, double upper, double middle, double lower)
    {
        var top = Soil(2, 0);
        top.Props["RoII"] = 18;
        var weak = Soil(-.5, -40);
        weak.Props["RoII"] = 22;
        weak.Props["CII"] = 5;
        var bore = new VirtualBorehole { ZTop = 2, Wl = wl, Layers = [Soil(2, -.5), weak],
            NaturalColumn = new() { ZTop = 2, Wl = wl, Layers = [top, Soil(0, -40)] } };
        var column = new Sp22Column(bore, 0, 2, 2, new());
        double removed = 36 - 9.81 * upper;
        double over = 40 - 9.81 * upper;
        double cover = 10 - 9.81 * middle;
        double below = 21 - 9.81 * (middle + Math.Max(0, lower - .5));
        var r = column.Check(new(), new(), 2, 1, 100, 100, 100, 100, false);
        Assert.Equal(below, r.GammaBelow, 8);
        Assert.Equal(over / 2, r.GammaAbove, 8);
        Assert.Equal(1.4 * (.51 * 2 * below + 3.06 * over + 5.66 * 7.5), r.R, 8);

        var rows = column.Settle(2, 100, _ => 100, _ => 1);
        var roof = Assert.Single(rows, row => row.Z == .5);
        Assert.Equal(removed, roof.SigmaY, 8);
        Assert.Equal(removed + cover, roof.SigmaG, 8);
        foreach (double? side in new double?[] { null, 15 })
        {
            var check = new Sp22Column(bore, 0, 2, 2, new() { SideGamma = side });
            var row = Assert.Single(check.CheckWeakLayers(new(), new(), [new() { Id = 1, GroundTypeIdx = 1 }],
                rows, 2, 2, 400, _ => 100, default).Rows);
            Assert.Equal(100 + cover, row.SigmaZ, 8);
            double above = (side * 2 ?? over) + cover;
            Assert.Equal(1.4 * (.51 * 2 * (22 - 9.81 * lower) + 3.06 * above + 5.66 * 5), row.Rz!.Value, 8);
        }
    }

    [Theory]
    [InlineData(9)]
    [InlineData(9.81)]
    public void Water_InvalidSubmergedLayerCannotBeMaskedByAdjacentSoil(double gamma)
    {
        var thin = Soil(-.25, -.3);
        thin.Props["RoII"] = gamma;
        var bore = new VirtualBorehole { ZTop = 2, Wl = -.27, Layers = [Soil(2, -.25), thin, Soil(-.3, -40)] };
        var column = new Sp22Column(bore, 0, 2, 2, new());
        var error = Assert.Throws<GroundInputException>(() => column.Check(new(), new(), 2, 1, 100, 100, 100, 100, false));
        Assert.Same(thin, error.FailedLayer);
        Assert.Equal("RoII", error.FailedProperty);
        Assert.Throws<GroundInputException>(() => column.Settle(2, 100, _ => 100, _ => 1));
    }

    [Fact]
    public void WeakLayer_SideWeightCannotUseNegativeEmbedment()
    {
        var upper = Soil(2, -1);
        upper.Props["CII"] = 40;
        var error = Assert.Throws<GroundInputException>(() => LayerCaseWith(GroundCalcKind.Sp22Settlement,
            new() { SideGamma = 18 }, 8, -.5, upper, Soil(-1, -30)));
        Assert.Equal("GroundCalcGeometry", error.Message);
    }

    [Fact]
    public void WeakLayer_StripWaterNeighborAndThinMissingLayer()
    {
        var f = new GroundFoundation { Id = 1, Kind = GroundFoundationKind.Strip, Fl = 0, B = 2, L = 20, X = 0, Y = 0 };
        var other = new GroundFoundation { Id = 2, Fl = 0, B = 2, L = 2, X = 3, Y = 0 };
        var weak = Soil(-.8, -3);
        weak.Props["FiII"] = weak.Props["CII"] = 0;
        var thin = Soil(-3, -3.001);
        thin.Props.Remove("CII");
        WeakLayerCheck Solve(bool neighbor)
        {
            var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
                new Dictionary<int, List<GroundFoundation>> { [1] = neighbor ? [f, other] : [f] },
                new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 6000, InFoot = true }],
                    [2] = [new() { N = 600, InFoot = true }] }, new Dictionary<int, List<GroundPile>>());
            return ShallowCalculation.Run(GroundCalcKind.Sp22Settlement, f, new(), site,
                [new() { Id = 1, GroundTypeIdx = 8 }], (_, _) => new() { ZTop = 2, Wl = 1,
                    Layers = [Soil(2, -.8), weak, thin, Soil(-3.001, -60)] }, [], new()).WeakLayers!;
        }
        var alone = Solve(false).Rows[0];
        var check = Solve(true);
        var row = check.Rows[0];
        Assert.Equal(WeakStatus.Failed, check.Status);
        Assert.Equal(WeakStatus.Missing, check.Rows[1].Status);
        Assert.Equal(3, check.Rows[1].Z, 8);
        Assert.Equal(150 * .881, row.OwnP, 7);
        Assert.Equal(Math.Sqrt(6000 / (150 * .881) + 81) - 9, row.Bz!.Value, 7);
        Assert.Equal(alone.Bz, row.Bz);
        Assert.True(row.SigmaZ > alone.SigmaZ);
        Assert.Equal(56 - 1.8 * 9.81, row.SigmaG, 7);
        Assert.Equal(1.1 * (56 - 1.8 * 9.81), row.Rz!.Value, 7);
    }

    [Fact]
    public void WeakLayer_HminAtRoofExtendsOnlyForLowModulus()
    {
        var upper = Soil(2, -1);
        upper.Props["CII"] = 40;
        var lower = Soil(-1, -30);
        GroundReport Solve(double e)
        {
            lower.Props["E"] = e;
            var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };
            var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
                new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
                new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 120, InFoot = true }] },
                new Dictionary<int, List<GroundPile>>());
            return ShallowCalculation.Run(GroundCalcKind.Sp22Settlement, f, new(), site,
                [new() { Id = 1, GroundTypeIdx = 8 }], (_, _) => new() { ZTop = 2, Layers = [upper, lower] }, [], new());
        }
        Assert.Equal(1, Solve(8).Hc, 8);
        Assert.Empty(Solve(8).WeakLayers!.Rows);
        Assert.Equal(WeakStatus.Passed, Assert.Single(Solve(7).WeakLayers!.Rows).Status);
    }

    [Fact]
    public void WeakLayer_BasePassesButProjectLayerFailsAboveSevenMpa()
    {
        var upper = Soil(2, -1);
        upper.Props["CII"] = 50;
        upper.Props["RoII"] = 18;
        var lower = Soil(-1, -30, 15);
        lower.Props["FiII"] = lower.Props["CII"] = 0;
        var direct = LayerCase(GroundCalcKind.Sp22RP, new(), upper, lower);
        Assert.True(direct.Resistance!.MeanOk);
        Assert.Contains("GeoLooseSand", direct.Warnings);
        var report = LayerCase(GroundCalcKind.Sp22Settlement, new() { UniformKpa = 12, SideGamma = 17 }, upper, lower);
        var row = Assert.Single(report.WeakLayers!.Rows);
        Assert.Equal(WeakStatus.Failed, row.Status);
        Assert.Equal(1, row.Z);
        Assert.Equal(60, row.SigmaG, 7);
        Assert.Equal(52, row.Rz!.Value, 7);
        Assert.Equal(Math.Sqrt(900 / (row.SigmaP - 12) + .25) - .5, row.Bz!.Value, 7);
        Assert.Equal(52 - (row.SigmaP - row.SigmaY + 60), row.Margin!.Value, 7);
    }

    [Fact]
    public void WeakLayer_IncompleteAndUnsupportedAreDistinctFromNoCandidate()
    {
        var upper = Soil(2, -1);
        var lower = Soil(-1, -30);
        WeakLayerCheck Check(Sp22Options o) =>
            LayerCase(GroundCalcKind.Sp22Settlement, o, upper, lower).WeakLayers!;
        Assert.Equal(WeakStatus.NotApplicable, Check(new()).Status);
        Assert.Equal(WeakStatus.Unsupported, Check(new() { ContactAtPreparation = true }).Status);
        lower.Props.Remove("CII");
        Assert.Equal(WeakStatus.Missing, Check(new()).Status);
        lower.Props["CII"] = 9;
        lower.Props["FiII"] = 25;
        Assert.Equal(WeakStatus.Review, Check(new()).Status);
    }

    [Fact]
    public void WeakLayer_RepeatedRoofsAndInsufficientDepthForConditionalFooting()
    {
        var upper = Soil(2, -.55);
        var repeat = Soil(-1, -1.5);
        upper.Props["CII"] = repeat.Props["CII"] = 40;
        var report = LayerCase(GroundCalcKind.Sp22Settlement, new(), upper, Soil(-.55, -1),
            repeat, Soil(-1.5, -12), Soil(-12, -30));
        var check = report.WeakLayers!;
        Assert.Equal(WeakStatus.Review, check.Status);
        Assert.All(check.Rows, r => Assert.Equal("GeoLooseSand", r.Issue));
        Assert.Equal(new[] { .55, 1.5 }, check.Rows.Select(r => r.Z));
        var shallow = LayerCase(GroundCalcKind.Sp22Settlement, new(), upper, Soil(-.55, -1),
            repeat, Soil(-1.5, -report.Hc - .05));
        Assert.Equal(WeakStatus.Missing, shallow.WeakLayers!.Status);
        Assert.Equal("GroundCalcDepth", shallow.WeakLayers.Rows[1].Issue);
    }

    [Fact]
    public void WeakLayer_BelowHcIgnoredAndBackfillNeedsSideWeightOnlyForRz()
    {
        var upper = Soil(2, -1);
        upper.Props["CII"] = 40;
        var deep = Soil(-10, -30);
        deep.Props.Remove("FiII");
        var report = LayerCase(GroundCalcKind.Sp22Settlement, new() { BackfillKpa = 0 },
            upper, Soil(-1, -10), deep);
        Assert.True(report.Hc < 10);
        Assert.Equal("GeoOverburden", Assert.Single(report.WeakLayers!.Rows).Issue);
        var complete = LayerCase(GroundCalcKind.Sp22Settlement, new() { BackfillKpa = 0, SideGamma = 18 },
            upper, Soil(-1, -10), deep);
        Assert.Equal(report.Layers, complete.Layers);
        Assert.Equal(WeakStatus.Review, complete.WeakLayers!.Status);
    }

    [Fact]
    public void Tables_InterpolateAndRespectDomainOrder()
    {
        Assert.Equal((1d, 1d), Sp22Tables.Conditions(5, 1.5));
        Assert.Equal((1.25, 1.1), Sp22Tables.Conditions(6, 1.5));
        Assert.Equal(1.3, Sp22Tables.Conditions(1, 2.75).C2, 8);
        Assert.Equal(.535, Sp22Tables.M(20.5).Mg, 8);
        Assert.Equal(.375, Sp22Tables.Alpha(2, 1.2), 8);
        Assert.Equal(.106, Sp22Tables.Alpha(12, 10), 8);
        Assert.Equal(.28, Sp22Tables.Ke(2, false), 8);
    }

    [Fact]
    public void Resistance_Formula57AndBasement()
    {
        var f = new GroundFoundation { Basement = true, Db = 3, Hs = .5, Hcf = .4, Ycf = 25 };
        var r = Column(Soil(2, -10)).Check(f, new(), 2, 6, 400, 0, 410, 460, true);
        Assert.Equal(1.25 * (.51 * 2 * 20 + 3.06 * 20 + 2.06 * 2 * 20 + 5.66 * 10), r.R, 6);
        Assert.False(r.MeanOk);
        Assert.False(r.EdgeOk);
        Assert.False(r.FullContact);
    }

    [Fact]
    public void Excavation_SecondaryBranchAndMinimumThickness()
    {
        var rows = Column(Soil(2, -10)).Settle(4, 20, _ => 20, _ => 1);
        Assert.Equal(2, rows[^1].Z, 7);
        Assert.Equal(.32, rows.Sum(t => t.SiMm), 7);
        Assert.Equal(.91 / 20000 * .5 * 100 / 8, Sp22Column.Tilt(rows, 100, 4, 4), 9);
    }

    [Theory]
    [InlineData(-5, 5)]
    [InlineData(-15, 8)]
    public void WeakLayer_StopsAtBottomOrPointTwo(double bottom, double expected)
    {
        var rows = Column(Soil(2, -2), Soil(-2, bottom, 7), Soil(bottom, -20)).Settle(4, 40, _ => 40, _ => 1);
        Assert.Equal(expected, rows[^1].Z, 5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Probe_MissingPropertiesRespectReachedLayers(bool failAbove)
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 900, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var upper = Soil(2, 0);
        upper.Props.Remove("E");
        if (failAbove) upper.Props.Remove("RoII");
        var deep = Soil(-1.1, -8);
        deep.Props.Remove("E");
        deep.Props.Remove("Nu");
        var error = Assert.Throws<GroundInputException>(() => ShallowCalculation.Probe(f, site,
            (_, _) => new() { ZTop = 2, Layers = [upper, Soil(0, -1.1), deep] }, [], new(), new(.2, .3)));
        var issue = Assert.Single(error.SoilIssues);
        Assert.Equal(new Point2d(.2, .3), issue.Point);
        Assert.Equal(failAbove ? 2 : -1.1, issue.Top);
        Assert.Equal(failAbove ? new[] { "RoII" } : ["E", "Nu"], issue.Properties);
    }

    [Fact]
    public void Settlement_LongFoundationChecksTiltGrid()
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 22, X = 0, Y = 0 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 900, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var soil = Soil(2, -15);
        soil.Props.Remove("Nu");
        var error = Assert.Throws<GroundInputException>(() => ShallowCalculation.Run(
            GroundCalcKind.Sp22Settlement, f, new(), site, [], (_, _) => new() { ZTop = 2, Layers = [soil] }, [], new()));
        Assert.Equal(81, error.SoilIssues.Count);
        Assert.Equal(81, error.SoilIssues.Select(i => i.Point).Distinct().Count());
    }

    [Fact]
    public void UnexploredDepth_Blocks()
    {
        Assert.Throws<GroundInputException>(() => Column(Soil(2, -1)).Settle(4, 100, _ => 100, _ => 1));
    }

    [Fact]
    public void Polygon_IntegralMatchesTableAndNumericalQuadrature()
    {
        Point2d[] ring = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)];
        double center = BoussinesqStressField.Integral(ring, 0, 0, 2);
        Assert.InRange(center, .3355, .3365);
        double total = 0;
        for (int i = 0; i < 200; i++)
            for (int j = 0; j < 200; j++)
            {
                double x = (i + .5) * .01 - 1, y = (j + .5) * .01 - 1;
                double r2 = (x - .3) * (x - .3) + (y + .1) * (y + .1) + 1;
                total += (100 + 10 * x + 20 * y) * 3 / (2 * Math.PI * Math.Pow(r2, 2.5)) * .0001;
            }
        Assert.InRange(Math.Abs(total - BoussinesqStressField.Integral(ring, .3, -.1, 1, 101, 10, 20)), 0, .002);
        Assert.Equal(center, BoussinesqStressField.Integral(ring.Reverse().ToArray(), 0, 0, 2), 9);
    }

    [Fact]
    public void Pasternak_HomogeneousAndLayered_Equations80To89()
    {
        var m = new PasternakMethod(false);
        var one = m.Compute(0, 0, [new(3, 18000, .3)]);
        Assert.Equal(18000 / (3 * (1 - 2 * .09)), one.C1, 7);
        Assert.Equal(18000 * 3 / (6 * 1.3), one.C2, 7);
        var two = m.Compute(0, 0, [new(2, 12000, .3), new(3, 24000, .35)]);
        double chi = 2 * (1 - 2 * .09) / (1 - 2 * .35 * .35) * 2 / 3;
        Assert.Equal((24000 / 1.3 * (3 + 3 * chi + chi * chi) + 72000 / 1.35) / (6 * Math.Pow(1 + chi, 2)), two.C2, 7);
    }

    [Fact]
    public void CornerPoint_Table58_AndDifferentBaseElevations()
    {
        Point2d[] ring = [new(0,0), new(2,0), new(2,2), new(0,2)];
        var patch = new ContactPressurePatch(1,1,"",GroundFoundationKind.Column,1,ring,[],95,1,1,4,100,100,100,0,0,400,false);
        var field = new BoussinesqStressField([patch]);
        Assert.Equal(0, field.At(0,0,96));
        // (5.20): ζ = z/b = 2, η = 1. В таблице α округлено до 0,001.
        Assert.InRange(Math.Abs(field.At(0,0,91)-100*Sp22Tables.Alpha(2,1)/4),0,.013);
        // (5.21): точка снаружи, четыре прямоугольника. Вырожденные углы имеют нулевой вклад.
        double Expected(double a,double b) => BoussinesqStressField.Integral(
            [new(0,0),new(a,0),new(a,b),new(0,b)],0,0,4,100);
        Assert.Equal(Expected(3,3)-Expected(3,1)-Expected(1,3)+Expected(1,1),field.At(-1,-1,91),9);
    }

    [Fact]
    public void Cross_UsesUpdatedReactionsAndReportsLimit()
    {
        Moduli[] Update(IReadOnlyList<Moduli> x) => [new(300 - x[0].C1 / 2, 80)];
        var r = CrossIteration.Run([new(100, 50)], Update);
        Assert.True(r.Converged);
        Assert.InRange(r.Field[0].C1, 199.9, 200.1);
        Assert.False(CrossIteration.Run([new(100, 50)], Update, limit: 1).Converged);
    }

    [Fact]
    public void Cross_ReplacesElementPressureAndPreservesNeighbor()
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };
        var other = new GroundFoundation { Id = 2, Fl = 0, B = 2, L = 2, X = 3, Y = 0 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f, other] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 600, InFoot = true }], [2] = [new() { N = 600, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var mesh = site.Foundations[0] with { SourceKind = LoadFieldSourceKind.FemReactions };
        site = site with { Foundations = [mesh, site.Foundations[1]] };
        GroundReport Calculate(SiteLoadField input)
        {
            Assert.Equal(2, input.AllPatches.Count);
            Assert.Equal(600, input.AllPatches.Single(p => p.FoundationId == 2).ForceN);
            return ShallowCalculation.Run(GroundCalcKind.SubgradeField, f, new(), input, [],
                (_, _) => new() { ZTop = 2, Layers = [Soil(2, -30)] }, [], new());
        }
        var result = CrossIteration.Solve(site, 1, _ => [100], Calculate, relaxation: 1);
        Assert.True(result.Converged);
        Assert.Equal(2, result.Iterations);
        Assert.Equal(150, mesh.Patches[0].PressureAvg);
    }

    [Fact]
    public void Probe_ReusesCenterAndCellStressAtDifferentBaseElevations()
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };
        var other = new GroundFoundation { Id = 2, Fl = -1, B = 2, L = 2, X = 3, Y = 0 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f, other] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 600, InFoot = true }], [2] = [new() { N = 600, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        VirtualBorehole Bore(double x, double y) => new() { ZTop = 2, Layers = [Soil(2, -30)] };
        var options = new Sp22Options(Grid: 3);
        var report = ShallowCalculation.Run(GroundCalcKind.SubgradeField, f, new(), site, [], Bore, [], options);
        var center = ShallowCalculation.Probe(f, site, Bore, [], options, new(0, 0));
        Assert.Equal(report.Layers, center.Rows);
        var p = report.Points[^1];
        var edge = ShallowCalculation.Probe(f, site, Bore, [], options, new(p.X, p.Y));
        Assert.Equal(p.Smm, edge.SpMm, 10);
        Assert.Equal(p.Hc, edge.Hc);
        Assert.NotEqual(center.SpMm, edge.SpMm);
        Assert.True(ShallowCalculation.Probe(f, site, Bore, [], options, new(1, 1)).SpMm > 0);
        Assert.Equal("GroundCalcDepth", Assert.Throws<GroundInputException>(() =>
            ShallowCalculation.Probe(f, site, (_, _) => new() { ZTop = 2, Layers = [Soil(2, -.1)] },
                [], options, new(0, 0))).Message);
        Assert.Equal("GrOutsideFoot", Assert.Throws<GroundInputException>(() =>
            ShallowCalculation.Probe(f, site, Bore, [], options, new(2, 0))).Message);
    }

    [Fact]
    public void SiteInteraction_NeighborChangesSettlementAndTilt()
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };
        var other = new GroundFoundation { Id = 2, Fl = 0, B = 2, L = 2, X = 3, Y = 0 };
        GroundReport Solve(bool neighbor)
        {
            var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
                new Dictionary<int, List<GroundFoundation>> { [1] = neighbor ? [f, other] : [f] },
                new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 600, InFoot = true }], [2] = [new() { N = 600, InFoot = true }] },
                new Dictionary<int, List<GroundPile>>());
            return ShallowCalculation.Run(GroundCalcKind.SubgradeField, f, new(), site, [],
                (_, _) => new() { ZTop = 2, Layers = [Soil(2, -30)] }, [], new(Grid: 3));
        }
        var a = Solve(false); var b = Solve(true);
        Assert.Equal(9, a.Points.Length);
        Assert.Equal(9, a.FieldCells!.Length);
        Assert.All(a.FieldCells,cell=>Assert.Equal(4,cell.Outer.Length));
        Assert.Equal(-1,a.FieldCells[0].Outer[0].X,9);
        Assert.Equal(1,a.FieldCells[^1].Outer[2].Y,9);
        Assert.Equal(0, a.TiltX!.Value, 9);
        Assert.True(b.Smm > a.Smm && b.TiltX > 0);
        Assert.Equal(0, b.TiltY!.Value, 9);
    }

    [Fact]
    public void BoussinesqStressField_LinearPatches_FarFieldGroupingMatchesDirect()
    {
        var patches = new List<ContactPressurePatch>();
        int id = 1;
        for (int ix = 0; ix < 8; ix++)
            for (int iy = 0; iy < 8; iy++)
            {
                double x0 = -2.0 + 0.5 * ix, y0 = -2.0 + 0.5 * iy;
                double x1 = x0 + 0.5, y1 = y0 + 0.5;
                Point2d[] ring = [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];
                double cx = 0.5 * (x0 + x1), cy = 0.5 * (y0 + y1);
                double qAvg = 120 + 20 * cx + 10 * cy;
                double gx = 20, gy = 10;
                double area = 0.25;
                patches.Add(new(1, 1, "F1", GroundFoundationKind.Raft, id++, ring, [], 0.0,
                    cx, cy, area, qAvg, qAvg - 7.5, qAvg + 7.5, gx, gy, area * qAvg, false));
            }

        var field = new BoussinesqStressField(patches);
        foreach (var (x, y, tol) in new[] { (25.0, 8.0, 1e-2), (60.0, 20.0, 5e-3) })
            foreach (double z in new[] { 2.0, 6.0, 15.0 })
            {
                double grouped = field.At(x, y, -z);
                double direct = 0;
                foreach (var p in patches)
                {
                    double q = p.PressureAvg + p.GradientX * (x - p.CentroidX) + p.GradientY * (y - p.CentroidY);
                    direct += BoussinesqStressField.Integral(p.OuterRing, x, y, z, q, p.GradientX, p.GradientY);
                }
                Assert.True(direct > 0);
                Assert.True(Math.Abs(grouped - direct) / direct < tol, $"x={x}, z={z}: grouped={grouped}, direct={direct}");
            }
    }

    [Fact]
    public void FoundationPlateParams_RoundTrip_PreservesOtherParamsJsonKeys()
    {
        var f = new GroundFoundation { Id = 1, Name = "П1" };
        f.SetPileGridParams(new GroundPileGridParams { Nx = 3, Ny = 4 });
        f.SetLoadFieldParams(new GroundFoundationFieldParams { ExcludeFromInteraction = true });
        f.SetPlateParams(new GroundFoundationPlateParams { PlateEMPa = 30000, PlateNu = 0.22 });

        Assert.Equal(3, f.GetPileGridParams()!.Nx);
        Assert.True(f.GetLoadFieldParams().ExcludeFromInteraction);
        var plate = f.GetPlateParams();
        Assert.NotNull(plate);
        Assert.Equal(30000, plate!.PlateEMPa);
        Assert.Equal(0.22, plate.PlateNu);

        f.SetPlateParams(null);
        Assert.Null(f.GetPlateParams());
        Assert.Equal(3, f.GetPileGridParams()!.Nx);
    }

    [Fact]
    public void Shashkin_MultilayerModuli_HomogeneousLimit_Exact()
    {
        double e = 20000, nu = 0.35, hLayer = 2.0;
        var layers = Enumerable.Repeat(new BedLayer(hLayer, e, nu), 5).ToArray();
        double totalH = 10.0;
        double eOed = e * (1 - nu) / ((1 + nu) * (1 - 2 * nu));
        double g = e / (2 * (1 + nu));

        var sh = new PasternakMethod(false, SubgradeFormula.Shashkin).Compute(0, 0, layers);
        var pa = new PasternakMethod(false, SubgradeFormula.Pasternak).Compute(0, 0, layers);

        Assert.Equal(eOed / totalH, sh.C1, 8);
        Assert.Equal(g * totalH / 3.0, sh.C2, 8);
        Assert.True(sh.C1 > pa.C1);
        Assert.Equal(pa.C2, sh.C2, 8); // Для однородного слоя ψ линейна одинаково, G·H/3 совпадает
    }

    [Fact]
    public void ShashkinUnfolding_SatisfiesBoundaryConditionsAndHookeLaw()
    {
        BedLayer[] layers = [new(3.0, 15000, 0.35), new(5.0, 30000, 0.30)];
        double w0 = 0.015; // 15 мм
        double p = 200.0;  // кПа
        var rows = ShashkinUnfolding.Compute(layers, w0, p, gradX: 0.002, gradY: -0.001, stepM: 0.02);

        Assert.Equal(0.0, rows[0].Z, 9);
        Assert.Equal(8.0, rows[^1].Z, 9);
        Assert.Equal(w0 * 1000.0, rows[0].WMm, 9);
        Assert.Equal(0.0, rows[^1].WMm, 9);
        Assert.Equal(p, rows[0].SigmaZpKpa, 9);
        Assert.Equal(p * 0.35 / 0.65, rows[0].SigmaXKpa, 6);
        Assert.True(rows[0].TauXzKpa > 0 && rows[0].TauYzKpa < 0);
        Assert.Equal(0.0, rows[^1].TauXzKpa, 9);

        // Проверка тождества закона Гука: ∫ (σzp(z) / E_oed(z)) dz == w0.
        double integratedMm = 0;
        for (int i = 1; i < rows.Length; i++)
        {
            double avgSig = 0.5 * (rows[i - 1].SigmaZpKpa + rows[i].SigmaZpKpa);
            // Для границы между слоями берём E_oed подслоя (z ∈ [z_{i-1}, z_i]): rows[i-1].EoedKpa.
            integratedMm += 1000.0 * rows[i].H * avgSig / rows[i - 1].EoedKpa;
        }
        Assert.InRange(Math.Abs(integratedMm - w0 * 1000.0), 0, 1e-4);
    }

    [Fact]
    public void FedorovskyBezvolev_StructuralStrengthAndRockCutoff()
    {
        // (1) В упругой зоне (σz <= pc при Δpc = 50 кПа) осадка строго равна μ = 1/EeRatio от первичной.
        var boreHighPc = new VirtualBorehole
        {
            ZTop = 0,
            Layers = [new VirtualLayer
            {
                IgeId = 1, Name = "Глина", Color = "", DepthFrom = 0, DepthTo = 40, AbsTop = 0, AbsBot = -40,
                Props = new() { ["E"] = 20, ["Nu"] = 0.35, ["RoII"] = 18, ["DeltaPc"] = 500, ["StructuralR"] = 1 }
            }]
        };
        var boreZeroPc = new VirtualBorehole
        {
            ZTop = 0,
            Layers = [new VirtualLayer
            {
                IgeId = 1, Name = "Глина", Color = "", DepthFrom = 0, DepthTo = 40, AbsTop = 0, AbsBot = -40,
                Props = new() { ["E"] = 20, ["Nu"] = 0.35, ["RoII"] = 18, ["DeltaPc"] = 0, ["StructuralR"] = 1 }
            }]
        };
        var optsFb = new Sp22Options(EeRatio: 8.0, SettlementModel: SettlementModel.FedorovskyBezvolev);
        double Stress(double z) => 100.0 * Sp22Tables.Alpha(2 * z / 2.0, 1.0);
        double sElastic = new Sp22Column(boreHighPc, 0, 0, 0, optsFb).Settle(2.0, 100.0, Stress, _ => 0).Sum(r => r.SiMm);
        double sPlastic = new Sp22Column(boreZeroPc, 0, 0, 0, optsFb).Settle(2.0, 100.0, Stress, _ => 0).Sum(r => r.SiMm);
        Assert.InRange(sPlastic / sElastic, 7.95, 8.05);

        // (2) Кровля скального слоя (E > 100 МПа) на глубине 4 м останавливает Hc.
        var boreRock = new VirtualBorehole
        {
            ZTop = 0,
            Layers =
            [
                new VirtualLayer { IgeId = 1, Name = "Глина", Color = "", DepthFrom = 0, DepthTo = 4, AbsTop = 0, AbsBot = -4, Props = new() { ["E"] = 20, ["Nu"] = 0.35, ["RoII"] = 18, ["DeltaPc"] = 0, ["StructuralR"] = 1 } },
                new VirtualLayer { IgeId = 2, Name = "Скала", Color = "", DepthFrom = 4, DepthTo = 30, AbsTop = -4, AbsBot = -30, Props = new() { ["E"] = 250, ["Nu"] = 0.25, ["RoII"] = 25, ["DeltaPc"] = 0, ["StructuralR"] = 1 } }
            ]
        };
        var rockRows = new Sp22Column(boreRock, 0, 0, 0, optsFb).Settle(2.0, 300.0, z => 300.0 * Sp22Tables.Alpha(2 * z / 2.0, 1.0), _ => 0);
        Assert.Equal(4.0, rockRows[^1].Z, 6);

        // (3) Без скалы критерий 10% глубже 50%-го критерия СП 22.
        var sp22Rows = new Sp22Column(boreZeroPc, 0, 0, 0, new Sp22Options(EeRatio: 8.0, SettlementModel: SettlementModel.Sp22))
            .Settle(2.0, 200.0, z => 200.0 * Sp22Tables.Alpha(2 * z / 2.0, 1.0), _ => 0);
        var fbRows = new Sp22Column(boreZeroPc, 0, 0, 0, optsFb)
            .Settle(2.0, 200.0, z => 200.0 * Sp22Tables.Alpha(2 * z / 2.0, 1.0), _ => 0);
        Assert.True(fbRows[^1].Z > sp22Rows[^1].Z);
    }

    [Fact]
    public void GroundIge_StructuralProps_RoundTripAndDefaults()
    {
        var clay = new GroundIge { GroundTypeIdx = 7 };
        var sand = new GroundIge { GroundTypeIdx = 2 };
        Assert.Equal(50.0, clay.EffectiveDeltaPcKpa());
        Assert.Equal(0.0, sand.EffectiveDeltaPcKpa());
        Assert.Equal(1.0, clay.EffectiveStructuralR());

        clay.SetStructuralProps(75.0, 1.15);
        Assert.Equal(75.0, clay.EffectiveDeltaPcKpa());
        Assert.Equal(1.15, clay.EffectiveStructuralR());
    }
}
