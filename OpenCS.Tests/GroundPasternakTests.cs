using System.Text.Json;
using CSground.Calculations;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Interpolation;
using CSground.Loads;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

public class GroundPasternakTests
{
    static VirtualBorehole Column(double x, double y) => new()
    {
        ZTop = 3,
        Layers = [new VirtualLayer
        {
            Name="",Color="",IgeId=1,DepthFrom=0,DepthTo=50,AbsTop=3,AbsBot=-47,
            Props=new(){["E"]=20,["Nu"]=.3,["RoII"]=18}
        }]
    };

    static PasternakReport Solve(GroundFoundation f, double? neighborZ = null, double? e = null,
        int grid = 10, double moment = 0, double padding = 6)
    {
        var other = new GroundFoundation { Id = 2, Fl = neighborZ, B = 2, L = 2, X = 2.5, Y = 0 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = neighborZ == null ? [f] : [f, other] },
            new Dictionary<int, List<GroundFoundationLoad>>
            {
                [1] = [new() { N = 1000, My = moment, InFoot = true }],
                [2] = [new() { N = 500, InFoot = true }]
            }, new Dictionary<int, List<GroundPile>>());
        var settings = new Sp22Options(2, Grid: grid, Pasternak: new(10000, 10000, e, .2, .3, padding));
        var profile = neighborZ == null ? null : ShallowCalculation.Run(GroundCalcKind.SubgradeField,
            f, new(), site, [], Column, [], settings);
        return PasternakAnalysis.Run(f, site, settings, profile, Column).Coupled!;
    }

    static GroundFoundation Square() => new() { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };

    [Fact]
    public void OverlappingFloors_LShapeIntegratesOnlyExposedExtension()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        b.Structures.Add(new() { Id = 2, SiteId = 1, Name = "B" });
        b.PlanningByStructure[2] = [];
        void Rectangle(int id, int x0, int y0, int x1, int y1)
        {
            foreach (var (x,y) in new[] { (x0,y0),(x1,y0),(x1,y1),(x0,y1) })
                b.PlanningByStructure[id].Add(new() { StructureId = id, X = x, Y = y, Z = 3 });
            b.Pits.Add(new(id,id,id.ToString(),false,0,0,0,1));
        }
        Rectangle(1,-2,-2,2,2);
        Rectangle(2,1,0,4,2);
        var (_,r) = GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,
            new() { PitIds = [1,2] });
        foreach (var row in r.Layers)
        {
            double square = CSground.Calculations.Subgrade.BoussinesqStressField.Integral(
                [new(-2,-2),new(2,-2),new(2,2),new(-2,2)],0,0,row.Z);
            double extension = CSground.Calculations.Subgrade.BoussinesqStressField.Integral(
                [new(2,0),new(4,0),new(4,2),new(2,2)],0,0,row.Z);
            Assert.Equal(54 * (square+extension),row.SigmaY,7);
        }
    }

    [Fact]
    public void SelectedPitUnion_UsesActualPlanForSettlementFieldAndProbe()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        foreach (var (x,y) in new[] { (-2,-2),(2,-2),(2,2),(-2,2) })
            b.PlanningByStructure[1].Add(new() { StructureId = 1, X = x, Y = y, Z = 3 });
        b.Pits.Add(new(7,1,"A",false,0,0,1,2));
        b.Pits.Add(new(8,1,"B",false,0,0,0,1));
        var options = new Sp22Options(Grid:3) { PitIds = [7,8] };
        var (saved,r) = GroundCalculationService.Calculate(b,1,GroundCalcKind.SubgradeField,options);
        var single = GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,
            options with { PitIds = [7] }).Report;
        Assert.Equal(single.Layers,r.Layers);
        Assert.Equal(new BaseStress(0,54,225,54), r.AtBase);
        Assert.Equal(r.AtBase, System.Text.Json.JsonSerializer.Deserialize<GroundReport>(saved.ResultJson)!.AtBase);
        Assert.Equal(single.AtBase, r.AtBase);
        Assert.Equal(54 * Sp22Tables.Alpha(r.Layers[0].Z/2,1),r.Layers[0].SigmaY,7);
        var equivalent = GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,new(PitMargin:1)).Report;
        Assert.Equal(equivalent.Layers,r.Layers);
        saved.Id = 42;
        b.CalcResults.Add(saved);
        Assert.Equal(r.Layers,GroundCalculationService.Probe(b,b,42,new(0,0)).Rows);
        b.Pits.Add(new(9,1,"C",false,1,0,0,2));
        Assert.Equal(saved.InputSnapshotJson,GroundCalculationService.Snapshot(b,options));
        b.Pits[0] = b.Pits[0] with { Bottom = -1 };
        Assert.NotEqual(saved.InputSnapshotJson,GroundCalculationService.Snapshot(b,options));
        Assert.Equal("GroundPitLevel",Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,options)).Message);
        b.Pits.RemoveAt(0);
        foreach (var v in b.PlanningByStructure[1]) v.X += 2;
        Assert.Equal("GroundPitCoverage",Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,options with { PitIds = [8] })).Message);
    }

    [Fact]
    public void PartialContact_Grid11_CoversPressureEdgeWithoutChangingSamples()
    {
        var bundle = MakeBundle([Square()], new() { [1] = [new() { N = 900, My = 450, InFoot = true }] });
        var (saved, r) = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.SubgradeField, new(2, Grid: 11));
        double edge = r.FieldBoundary!.Outer.Min(p => p.X);
        Assert.Equal(-.5, edge, 8);
        Assert.True(r.FieldCells![0].Outer.Min(p => p.X) > edge);
        var map = new GroundResultMap(r, GroundField.LocalC1);
        Assert.True(map.SeparateBoundary);
        Assert.Equal(-1, map.Footprint!.Outer.Min(p => p.X), 8);
        var legacy = GroundResultMap.RestoreGeometry(r with { Footprint = null }, saved, bundle);
        Assert.Equal(r.Footprint!.Outer, legacy.Footprint!.Outer);
        Assert.NotNull(map.Probe(edge + .01, 0, 0));
        map.Smooth = true;
        var hit = map.Probe(edge + .01, 0, 0);
        Assert.NotNull(hit);
        Assert.InRange(hit.Value, r.Points.Min(p => p.C1), r.Points.Max(p => p.C1));
        Assert.Null(map.Probe(edge - .01, 0, 0));
        Assert.Equal(r.Points.Length, map.Samples.Length);
        Assert.True(r.FieldCells[0].Outer.Min(p => p.X) > edge);
    }

    [Fact]
    public void LegacyField_ClippedGridHasOnlySavedCells()
    {
        var bundle=MakeBundle([Square()],new() { [1]=[new(){N=900,My=450,InFoot=true}] });
        var (saved,r)=GroundCalculationService.Calculate(bundle,1,GroundCalcKind.SubgradeField,new(2,Grid:10));
        Assert.True(r.Points.Length<100);
        var restored=GroundResultMap.RestoreGeometry(r with {FieldCells=null,FieldBoundary=null},saved,bundle);
        Assert.Equal(r.Points.Length,restored.FieldCells!.Length);
        Assert.Equal(r.FieldBoundary!.Outer,restored.FieldBoundary!.Outer);
    }

    [Fact]
    public void LegacyField_RecoversOnlyMatchingGeometry()
    {
        var f=Square();
        f.AlfaDeg=30;
        var bundle=MakeBundle([f],new() { [1]=[new(){N=600,InFoot=true}] });
        var (saved,r)=GroundCalculationService.Calculate(bundle,1,GroundCalcKind.SubgradeField,new(2,Grid:3));
        var legacy=r with { FieldCells=null,FieldBoundary=null };
        var restored=GroundResultMap.RestoreGeometry(legacy,saved,bundle);
        Assert.Equal(9,restored.FieldCells!.Length);
        Assert.Same(r.Points,restored.Points);
        Assert.Null(GroundResultMap.RestoreGeometry(legacy with {Points=legacy.Points.Reverse().ToArray()},saved,bundle).FieldCells);
        saved.InputSnapshotJson="{}";
        Assert.Null(GroundResultMap.RestoreGeometry(legacy,saved,bundle).FieldCells);
    }

    [Fact]
    public void RigidDisk_BookChapterII_17()
    {
        var f = Square();
        f.ContourJson = JsonSerializer.Serialize(Enumerable.Range(0, 128)
            .Select(i => new[] { Math.Cos(i * Math.PI / 64), Math.Sin(i * Math.PI / 64) }));
        var r = Solve(f, grid: 20, padding: 8);
        // Пастернак, приложение: при ξ₀=1 K₀=0,4210, K₁=0,6019.
        double expected = 1000 * 1000 / (Math.PI * 10000 * (1 + 2 * .6019 / .4210));
        Assert.InRange(r.MeanWmm / expected, .985, 1.015);
        Assert.InRange(r.OutsideKn / 1000, .73, .75);
        Assert.InRange(r.DomainChange, 0, .001);
        Assert.Equal(1000, r.InsideKn + r.OutsideKn, 6);
        Assert.Equal(1000, r.ContactKn, 6);
        Assert.Contains(r.Cells, t => !t.Plate);
    }

    [Fact]
    public void Plate_FlexibilityAndLoadTransfer()
    {
        var rigid = Solve(Square());
        var flexible = Solve(Square(), e: 30000);
        var plate = flexible.Nodes.Where(t => t.Area > 0).ToArray();
        Assert.True(plate.Max(t => t.Wmm) - plate.Min(t => t.Wmm) > .05);
        Assert.True(flexible.MeanWmm > rigid.MeanWmm);
        Assert.Equal(1000, flexible.ContactKn, 5);
        Assert.InRange(flexible.Residual, 0, 1e-7);
        var eccentric = Solve(Square(), moment: 100);
        Assert.Equal(100, Math.Abs(eccentric.Nodes.Sum(p => p.X * p.AppliedKn)), 4);
        Assert.Equal(100, Math.Abs(eccentric.Nodes.Where(p => p.Area > 0).Sum(p => p.X * p.ReactionKn)), 4);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Neighbors_AppliedExactlyOnce(double level)
    {
        var reference = Solve(Square());
        var r = Solve(Square(), level);
        Assert.Equal(level == 0 ? 1500 : 1000, r.AppliedKn, 5);
        Assert.Equal(1000, r.ContactKn, 5);
        Assert.Equal(level != 0, r.Nodes.Any(t => t.BackgroundMm > 0));
        Assert.True(r.MeanWmm > reference.MeanWmm);
        Assert.True(r.TiltX > 0);
        Assert.True(r.Balance < 1e-7);
    }

    [Fact]
    public void Ring_HoleHasSoilOnly()
    {
        var f = Square();
        f.ContourJson = "[[-1,-1],[1,-1],[1,1],[-1,1]]";
        f.ParamsJson = JsonSerializer.Serialize(new
        {
            sldMesh = new CSground.Formats.Sld.SldMesh([],
            [[new(-.4, -.4), new(.4, -.4), new(.4, .4), new(-.4, .4)]])
        });
        var r = Solve(f);
        Assert.Equal(4 - .64, r.Nodes.Sum(n => n.Area), 6);
        Assert.Contains(r.Nodes, n => Math.Abs(n.X) < .3 && Math.Abs(n.Y) < .3 && n.Area == 0 && n.Wmm > 0);
    }

    [Fact]
    public void LiftOff_EccentricFooting_ZeroTensionAndMomentPreservedInReplaceReactions()
    {
        var f = Square();
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>>
            {
                [1] = [new() { N = 1000, My = 650, InFoot = true }]
            }, new Dictionary<int, List<GroundPile>>());
        var settings = new Sp22Options(2, Grid: 12, Pasternak: new(10000, 10000, null, .2, .3, 6, AllowLiftOff: true));
        var report = PasternakAnalysis.Run(f, site, settings, null, Column);
        var r = report.Coupled!;

        Assert.True(r.LiftOffEnabled);
        Assert.True(r.LiftOffRatio > 0.05);
        Assert.True(r.ContactIterations >= 2);
        Assert.True(r.MomentBalance < 1e-4);
        Assert.All(r.Nodes.Where(n => n.Area > 0), n => Assert.True(n.ContactKpa >= -1e-5));
        Assert.Contains(r.Nodes, n => n.Area > 0 && !n.InContact && n.GapMm > 0.01);

        // Перенос реакций в СП 22 не блокируется при физическом отрыве и сохраняет и силу, и моменты.
        var revised = GroundCalculationService.ReplaceReactions(site, f, r);
        var patches = revised.Foundations.Single(t => t.FoundationId == f.Id).Patches;
        Assert.NotEmpty(patches);
        Assert.All(patches, p => Assert.True(p.PressureMin >= -1e-4));

        double sumN = patches.Sum(p => p.ForceN);
        double sumMy = 0, sumMx = 0;
        foreach (var p in patches)
        {
            var m = PolygonMoments.Compute(p.OuterRing, p.Holes);
            sumMy += p.ForceN * m.CentroidX + m.Iyy * p.GradientX + m.Ixy * p.GradientY;
            sumMx += p.ForceN * m.CentroidY + m.Ixy * p.GradientX + m.Ixx * p.GradientY;
        }
        double refMy = r.Nodes.Where(n => n.Area > 0).Sum(n => n.X * n.Area * Math.Max(0, n.ContactKpa!.Value));
        double refMx = r.Nodes.Where(n => n.Area > 0).Sum(n => n.Y * n.Area * Math.Max(0, n.ContactKpa!.Value));
        Assert.InRange(Math.Abs(sumN - 1000) / 1000, 0, 1e-4);
        Assert.InRange(Math.Abs(sumMy - refMy) / 2000, 0, 1e-4);
        Assert.InRange(Math.Abs(sumMx - refMx) / 2000, 0, 1e-4);
    }

    [Fact]
    public void DeepNeighbor_BelowTargetHc_ProducesBackgroundSettlementAndTilt()
    {
        var f = Square(); // Fl = 0, 2x2, N = 400 => свой Hc ~ 2.5 м (до Z = -2.5 м)
        var deep = new GroundFoundation { Id = 2, Fl = -6, B = 4, L = 4, X = 3.0, Y = 0 };
        var siteRef = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 400, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var siteWithDeep = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f, deep] },
            new Dictionary<int, List<GroundFoundationLoad>>
            {
                [1] = [new() { N = 400, InFoot = true }],
                [2] = [new() { N = 4000, InFoot = true }]
            }, new Dictionary<int, List<GroundPile>>());
        var settings = new Sp22Options(2, Grid: 10, Pasternak: new(10000, 10000, null, .2, .3, 6));
        var profRef = ShallowCalculation.Run(GroundCalcKind.SubgradeField, f, new(), siteRef, [], Column, [], settings);
        var profDeep = ShallowCalculation.Run(GroundCalcKind.SubgradeField, f, new(), siteWithDeep, [], Column, [], settings);

        var rRef = PasternakAnalysis.Run(f, siteRef, settings, profRef, Column).Coupled!;
        var rDeep = PasternakAnalysis.Run(f, siteWithDeep, settings, profDeep, Column).Coupled!;

        Assert.True(rDeep.Nodes.Max(n => n.BackgroundMm) > 0.5,
            $"Expected deep neighbor background settlement > 0.5 mm, got {rDeep.Nodes.Max(n => n.BackgroundMm)}");
        Assert.True(rDeep.MeanWmm > rRef.MeanWmm + 0.5);
        Assert.True(rDeep.TiltX > 0);
    }

    [Fact]
    public void Overturning_ProducesGroundCalcOverturning()
    {
        var f = Square();
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>>
            {
                [1] = [new() { N = 1000, My = 0, InFoot = true }]
            }, new Dictionary<int, List<GroundPile>>());
        // Патч на полном контуре [-1, 1] с большим градиентом => равнодействующая за контуром (опрокидывание).
        var patch = site.Foundations[0].Patches[0] with
        {
            GradientX = 1500, // Iyy = 4/3 => My = 2000 кН·м => e = 2.0 > 1.0 м
            PressureMin = -1250,
            PressureMax = 1750
        };
        var overturningSite = site with
        {
            AllPatches = [patch],
            Foundations = [site.Foundations[0] with { Patches = [patch] }]
        };
        var settings = new Sp22Options(2, Grid: 8, Pasternak: new(10000, 10000, null, .2, .3, 6, AllowLiftOff: true));
        var ex = Assert.Throws<GroundInputException>(() => PasternakAnalysis.Run(f, overturningSite, settings, null, Column));
        Assert.Equal("GroundCalcOverturning", ex.Issue.MessageKey);
    }

    [Theory]
    [InlineData(GroundCalcKind.Sp22Settlement, 5)]
    [InlineData(GroundCalcKind.Sp22RP, 1)]
    public void MissingSoil_ReportsOnlyPropertiesUsedByCalculation(GroundCalcKind kind, int count)
    {
        var f = Square();
        f.Name = "F-7";
        var b = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        var soil = b.Iges.Single();
        soil.Code = "S-12";
        soil.GroundTypeIdx = 0;
        soil.RoII = soil.E = soil.Nu = soil.CII = null;
        var error = Assert.Throws<GroundInputException>(() => GroundCalculationService.Calculate(b, 1, kind, new()));
        Assert.Equal("GroundCalcSoil", error.Message);
        Assert.Equal(count, error.SoilIssues.Select(i => i.Point).Distinct().Count());
        Assert.All(error.SoilIssues, i =>
        {
            Assert.Equal("F-7", i.Foundation);
            Assert.Contains("S-12", i.Layer);
            Assert.True(i.Top > i.Bottom);
        });
        var keys = error.SoilIssues.SelectMany(i => i.Properties).ToHashSet();
        Assert.True(keys.SetEquals(kind == GroundCalcKind.Sp22RP
            ? ["RoII", "CII", "GroundTypeIdx"] : ["RoII", "E", "Nu"]));
    }

    [Fact]
    public void DesignVariant_DraftAndUncoveredSharedAreaCannotBeCalculated()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        var shared = new GroundWork(GroundWorkKind.Replace, Top:0, Bottom:-1, MaterialId:1,
            Outline:[new(-1,-1),new(.99,-1),new(.99,1),new(-1,1)]) { RequiredIds=[1] };
        b.Variants.Add(new(id,"A",[shared]) { Draft=true });
        var options = new Sp22Options { VariantId=id };
        string Error() => Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,options)).Message;
        Assert.Equal("GeoDraftBlocked",Error());
        b.Variants[0] = b.Variants[0] with { Draft=false };
        Assert.Equal("GeoUncovered",Error());
    }

    [Theory]
    [InlineData(PreparationMaterial.Concrete)]
    [InlineData(PreparationMaterial.CrushedStone)]
    public void Preparation_ResistanceAndWeakRoofUseDifferentWidths(PreparationMaterial material)
    {
        var f = Square();
        f.D1 = 2;
        var b = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        var pad = new GroundWork(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "X");
        b.Variants.Add(new(id, "A", [pad]));
        var o = new Sp22Options { VariantId = id, ContactAtPreparation = true, Preparation = material, SideGamma = 19 };
        GroundReport Run(GroundCalcKind kind, Sp22Options options) =>
            GroundCalculationService.Calculate(b, 1, kind, options).Report;
        var r = Run(GroundCalcKind.Sp22RP, o).Resistance!;
        Assert.Equal(225, r.P, 6);
        Assert.Equal(2.1, r.D1, 6);
        // Табл. 5.5, φ = 20°. 1,3 (0,51 × 2,2 × 18 + 3,06 × 2,1 × 19 + 5,66 × 15).
        Assert.Equal(295.347, r.R, 5);
        Assert.Throws<GroundInputException>(() => Run(GroundCalcKind.Sp22RP, o with { SideGamma = null }));
        Assert.Throws<GroundInputException>(() => Run(GroundCalcKind.Sp22RP, o with { ContactAtPreparation = false }));
        b.Iges.Add(new() { Id = 2, E = 40, Nu = .25, RoII = 20, FiII = 30, CII = 30, GroundTypeIdx = 2 });
        b.Variants[0] = new(id, "A", [pad, new(GroundWorkKind.Replace, FoundationId: 1, Top: -.1, Bottom: -.9, MaterialId: 2)]);
        Assert.Equal((30 * .8 + 20 * .3) / 1.1, Run(GroundCalcKind.Sp22RP, o).Resistance!.Phi, 6);
        var report = Run(GroundCalcKind.Sp22Settlement, o);
        var roof = Assert.Single(report.WeakLayers!.Rows);
        Assert.Equal(.8, roof.Z, 6);
        Assert.Equal(900, roof.N, 6);
        Assert.Equal(180, roof.OwnP, 6);
        Assert.Equal(Math.Sqrt(5), roof.Bz!.Value, 6);
        // Боковое давление 19 × 2,1 + 20 × 0,8. Повторной поправки к bz нет.
        Assert.Equal(359.425435, roof.Rz!.Value, 5);
        // Вода на 0,4 м ниже контакта. γ′ до контакта задан независимо.
        b.Bores[0].Wl = -.5;
        var wet = Run(GroundCalcKind.Sp22Settlement, o);
        var wetRoof = Assert.Single(wet.WeakLayers!.Rows);
        double expected = 1.3 * (.51 * Math.Sqrt(5) * (18 - 9.81) +
            3.06 * (19 * 2.1 + 20 * .8 - 9.81 * .4) + 5.66 * 15);
        Assert.Equal(expected, wetRoof.Rz!.Value, 5);
        Assert.Equal(18 * 3.9 - 9.81 * .4, wetRoof.SigmaG, 6);
        Assert.Equal(18 * 2.1, wet.AtBase!.SigmaY, 6);
        b.Bores[0].Wl = null;
        var plain = Run(GroundCalcKind.Sp22Settlement, o with { Preparation = default });
        Assert.Equal(WeakStatus.Unsupported, plain.WeakLayers!.Status);
        Assert.Equal(plain.Layers, report.Layers);
        Assert.Equal(plain.Hc, report.Hc);
        Assert.Equal(plain.Smm, report.Smm);
        Assert.Equal(2.1 * 18, report.AtBase!.SigmaY, 6);
        Assert.NotEqual(GroundCalculationService.Snapshot(b, o),
            GroundCalculationService.Snapshot(b, o with { Preparation = default }));
        f.Basement = true;
        Assert.Equal("GeoPreparationInvalid", Assert.Throws<GroundInputException>(() =>
            Run(GroundCalcKind.Sp22RP, o)).Message);
        Assert.Equal("GeoPreparationInvalid", Assert.Throws<GroundInputException>(() =>
            Run(GroundCalcKind.Sp22Settlement, o)).Message);
    }

    [Theory]
    [InlineData(9.7, 4.95)]
    [InlineData(9.8, 5)]
    [InlineData(9.9, 5.01)]
    public void Preparation_WidthThresholdAndWater(double width, double h)
    {
        var f = Square();
        f.B = width;
        f.L = 12;
        f.D1 = 2;
        var b = MakeBundle([f], new() { [1] = [new() { N = 12000, InFoot = true }] });
        b.Bores[0].Wl = -1.1;
        b.Iges.Add(new() { Id = 2, E = 40, Nu = .25, RoII = 20, FiII = 30, CII = 30, GroundTypeIdx = 2 });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [
            new(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "X"),
            new(GroundWorkKind.Replace, FoundationId: 1, Top: -.1, Bottom: -2.1, MaterialId: 2)]));
        var o = new Sp22Options { VariantId = id, ContactAtPreparation = true, Preparation = PreparationMaterial.Concrete, SideGamma = 17 };
        var r = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, o).Report.Resistance!;
        // Координаты контура хранятся с одинарной точностью.
        Assert.Equal(17, r.GammaAbove);
        Assert.Equal((40 + 18 * (h - 2) - 9.81 * (h - 1)) / h, r.GammaBelow, 6);
        Assert.Equal(20 + 20 / h, r.Phi, 6);
        Assert.Equal(15 + 30 / h, r.Cohesion, 6);
        Assert.Equal(width <= 9.8 ? 1 : .2 + 8 / 10.1, r.Kz, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preparation_TransferFromTopOrConfirmedBottom(bool inFoot)
    {
        var f = Square();
        f.D1 = 2;
        f.H = 1;
        var load = new GroundFoundationLoad { N = inFoot ? 900 : 740, InFoot = inFoot,
            Mx = inFoot ? 44 : 0, My = inFoot ? 88 : 0, Qx = 80, Qy = 40 };
        var b = MakeBundle([f], new() { [1] = [load] });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "X")]));
        var o = new Sp22Options { VariantId = id, ContactAtPreparation = true, Preparation = PreparationMaterial.Concrete, SideGamma = 19 };
        GroundReport Run(GroundCalcKind kind) => GroundCalculationService.Calculate(b, 1, kind, o).Report;
        var r = Run(GroundCalcKind.Sp22RP).Resistance!;
        Assert.Equal(225, r.P, 6);
        Assert.Equal(291, r.Edge, 6);
        Assert.Equal(324, r.Max, 6);
        Assert.Equal(126, r.Min, 6);
        Assert.Equal(225, Run(GroundCalcKind.Sp22Settlement).AtBase!.SigmaP, 6);
        if (!inFoot)
        {
            f.H = null;
            Assert.Equal("GeoTransferHeight", Assert.Throws<GroundInputException>(() => Run(GroundCalcKind.Sp22RP)).Message);
            f.H = 1;
        }
        load.My = inFoot ? 310 : 175;
        Assert.Throws<GroundInputException>(() => Run(GroundCalcKind.Sp22RP));
        Assert.Throws<GroundInputException>(() => Run(GroundCalcKind.Sp22Settlement));
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(60.00001, true)]
    [InlineData(61, true)]
    public void Preparation_LowResistanceRequiresPressureRatio(double moment, bool failed)
    {
        var f = Square();
        f.D1 = 1;
        var b = MakeBundle([f], new() { [1] = [new() { N = 300, My = moment, InFoot = true }] });
        b.Iges[0].CII = 3;
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "X")]));
        var o = new Sp22Options { VariantId = id, ContactAtPreparation = true, Preparation = PreparationMaterial.Concrete, SideGamma = 19 };
        var report = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, o).Report;
        Assert.True(report.Resistance is { R: < 150, FullContact: true, EdgeOk: true });
        Assert.Equal(failed, report.Warnings.Contains("GeoLowRatio"));
    }

    [Fact]
    public void Preparation_NeighborOnlyDoesNotChangeTargetBaseOrWidth()
    {
        var f = Square();
        f.D1 = 2;
        f.Fl = .00004;
        var neighbor = Square();
        neighbor.Id = 2;
        neighbor.X = 5;
        var b = MakeBundle([f, neighbor], new()
        {
            [1] = [new() { N = 900, InFoot = true }],
            [2] = [new() { N = 600, InFoot = true }]
        });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Preparation, FoundationId: 2, Thickness: .2, Grade: "X")]));
        var o = new Sp22Options { VariantId = id, ContactAtPreparation = true, SideGamma = 19 };
        var r = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, o).Report;
        Assert.Equal(2, r.Resistance!.D1, 10);
        Assert.Equal(2, r.ResistanceWidth!.Value);
        Assert.Null(r.PreparationThickness);
        var s = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, o).Report;
        Assert.Equal(.00004, s.AtBase!.Fl);
        Assert.NotEqual(WeakStatus.Unsupported, s.WeakLayers!.Status);
        Assert.Throws<GroundInputException>(() => GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP,
            o with { Preparation = PreparationMaterial.Concrete }));
    }

    [Fact]
    public void DesignVariant_SettlementUsesOriginalWeightAndNewStiffness()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        b.Iges.Add(new() { Id = 2, E = 40, Nu = .25, RoII = 21 });
        var id = Guid.NewGuid();
        var replacement = new GroundWork(GroundWorkKind.Replace, FoundationId: 1, Bottom: -.55, Top: -.1, MaterialId: 2);
        b.Variants.Add(new(id, "А", [replacement, new(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "B7.5")]));
        var options = new Sp22Options { VariantId = id };
        Assert.Equal("GeoContactRequired", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, options)).Message);
        options = options with { ContactAtPreparation = true };
        var (saved,r) = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, options);
        Assert.Equal(WeakStatus.Unsupported, r.WeakLayers!.Status);
        Assert.Equal("GeoContactRequired", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, options)).Message);
        Assert.Equal(-.1, r.AtBase!.Fl, 7);
        Assert.Equal(3.1*18, r.AtBase.SigmaY, 7);
        Assert.Equal(40000, r.Layers[0].E);
        Assert.Equal(3.3*18, r.Layers[0].SigmaG, 7);
        Assert.Equal(.45, r.Layers.TakeWhile(x => x.E == 40000).Sum(x => x.H), 7);
        Assert.Equal(0, b.AllFoundations.Single().Fl);
        saved.Id = 1;
        b.CalcResults.Add(saved);
        Assert.Equal(r.Layers, GroundCalculationService.Probe(b,b,1,new(0,0)).Rows);
        b.Variants.Add(new(Guid.NewGuid(),"Б",[replacement]));
        Assert.Equal(saved.InputSnapshotJson, GroundCalculationService.Snapshot(b,options));
        b.Variants[0] = b.Variants[0] with { Works = [replacement] };
        Assert.NotEqual(saved.InputSnapshotJson, GroundCalculationService.Snapshot(b,options));
    }

    [Fact]
    public void DesignVariant_PreparationKeepsPlanningElevationInFieldAndProbe()
    {
        var f = Square();
        f.D1 = 2;
        var b = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "B7.5")]));
        var options = new Sp22Options(Grid: 3) { VariantId = id, ContactAtPreparation = true };
        var (saved, report) = GroundCalculationService.Calculate(b, 1, GroundCalcKind.SubgradeField, options);
        Assert.Equal(2.1 * 18, report.AtBase!.SigmaY, 7);
        saved.Id = 1;
        b.CalcResults.Add(saved);
        Assert.Equal(report.Layers, GroundCalculationService.Probe(b, b, 1, new(0, 0)).Rows);
    }

    [Theory]
    [InlineData(.3)]
    [InlineData(2)]
    public void AutomaticBackfill_SlopingSurveyAndContactCut(double step)
    {
        var f = Square();
        var b = MakeBundle([f], new() { [1] = [] });
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        var variant = new GeologyVariant(Guid.NewGuid(), "A", [
            new(GroundWorkKind.Excavation, Outline: ring, Bottom: -1),
            new(GroundWorkKind.Backfill, Outline: ring, MaterialId: 1)]);
        var slope = CSground.Geometry.FanTriangulator.Triangulate(ring, [1,3,3,1]);
        var design = new DesignGeology(variant, b.Iges, [], b.PlanningByStructure, [f], new(null, slope));
        var plan = design.Schedule(f, b.Columns(null), [ShallowCalculation.UnloadingRectangle(f, 1)], step);
        Assert.Equal(24, plan.Volume, 8);
        Assert.Equal(432, plan.Force, 8);
        Assert.All(plan.Cells, c => Assert.Equal(18*(2+c.Center.X/2), c.Pressure, 8));
        b.Iges[0].RoII = null;
        design = new DesignGeology(variant, b.Iges, [], b.PlanningByStructure, [f], new(null, slope));
        var error = Assert.Throws<GroundInputException>(() =>
            design.Schedule(f, b.Columns(null), [ShallowCalculation.UnloadingRectangle(f, 1)], step));
        Assert.Equal("GeoWeight", error.Message);
        Assert.NotNull(error.ContactError);
    }

    [Fact]
    public void AutomaticBackfill_VariableSurfaceCrossingContactConverges()
    {
        var f = Square();
        var b = MakeBundle([f], new() { [1] = [] });
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        var variant = new GeologyVariant(Guid.NewGuid(), "A", [
            new(GroundWorkKind.Excavation, Outline: ring, Bottom: -2),
            new(GroundWorkKind.Backfill, Outline: ring, MaterialId: 1)]);
        var mesh = CSground.Geometry.FanTriangulator.Triangulate(ring, ring.Select(p => p.X + 1d/3).ToArray());
        var design = new DesignGeology(variant, b.Iges, [], b.PlanningByStructure, [f], new(null, mesh));
        // Интеграл max(0, x + 1/3) по квадрату за вычетом подошвы.
        foreach (double step in new[] { .5, .25, .125 })
        {
            var plan = design.Schedule(f, b.Columns(null), [ShallowCalculation.UnloadingRectangle(f, 1)], step);
            Assert.InRange(Math.Abs(plan.Volume - 82d/9), 0, .12*step*step);
            Assert.Equal(18*plan.Volume, plan.Force, 8);
        }
    }

    [Fact]
    public void AutomaticBackfill_BelowContactNeedsNoWeight()
    {
        var f = Square();
        var b = MakeBundle([f], new() { [1] = [] });
        b.Iges[0].RoII = null;
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        var variant = new GeologyVariant(Guid.NewGuid(), "A", [
            new(GroundWorkKind.Excavation, Outline: ring, Bottom: -1),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 0, MaterialId: 1)]);
        var design = new DesignGeology(variant, b.Iges, [], b.PlanningByStructure, [f], new(null, null));
        var plan = design.Schedule(f, b.Columns(null), [ShallowCalculation.UnloadingRectangle(f, 1)], 1);
        Assert.Equal(0, plan.Force);
        Assert.Equal(0, plan.Volume);
        Assert.All(plan.Cells, c => Assert.Empty(c.Layers));
    }

    [Fact]
    public void AutomaticBackfill_SlopedPitConvergesToIntegratedWetVolume()
    {
        var f = Square();
        var b = MakeBundle([f], new() { [1] = [] });
        b.Bores[0].Wl = 1.5;
        foreach (var (x,y) in new[] { (-1,-1),(1,-1),(1,1),(-1,1) })
            b.PlanningByStructure[1].Add(new() { StructureId = 1, X = x, Y = y, Z = 3 });
        CSground.Geometry.Point2d[] ring = [new(-4,-4), new(4,-4), new(4,4), new(-4,4)];
        var variant = new GeologyVariant(Guid.NewGuid(), "A", [
            new(GroundWorkKind.Excavation, PitId: 1),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 3, MaterialId: 1)]);
        var mesh = CSground.Geometry.FanTriangulator.Triangulate(ring, [3,3,3,3]);
        var design = new DesignGeology(variant, b.Iges, [new(1,1,"A",false,0,0,1,1)],
            b.PlanningByStructure, [f], new(mesh, null));
        // Горизонтальное сечение на высоте z имеет площадь (2+2z)² − 4.
        double previous = double.PositiveInfinity;
        foreach (double step in new[] { .5, .25, .125 })
        {
            var plan = design.Schedule(f, b.Columns(null), [ShallowCalculation.UnloadingRectangle(f, 3)], step);
            double error = Math.Abs(plan.Force - (18*72 - 9.81*13.5));
            Assert.True(error < previous / 3, $"h={step}, V={plan.Volume}, N={plan.Force}");
            previous = error;
        }
        Assert.InRange(previous, 0, 1);
    }

    [Fact]
    public void AutomaticBackfill_IntegratesActualStagesAndWaterOnce()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        b.Bores[0].Wl = 1.5;
        b.Iges.Add(new() { Id = 2, RoII = 20 });
        var id = Guid.NewGuid();
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        CSground.Geometry.Point2d[] right = [new(0,-2), new(2,-2), new(2,2), new(0,2)];
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Outline: ring, Bottom: 0),
            new(GroundWorkKind.Fill, Outline: ring, Top: .25, MaterialId: 1, Margin: 0),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 1, MaterialId: 1),
            new(GroundWorkKind.Backfill, Outline: right, Top: 2, MaterialId: 2),
            new(GroundWorkKind.Backfill, Outline: right, Top: 2, MaterialId: 2)]));
        var opts = new Sp22Options(Grid: 3, PitMargin: 1) { VariantId = id, BackfillStep = .6 };
        var plan = GroundCalculationService.PreviewBackfill(b, 1, opts);
        double q = .75 * (18 - 9.81), second = 20 - .5 * 9.81;
        Assert.Equal(12, plan.Area, 8);
        Assert.Equal(15, plan.Volume, 8);
        Assert.Equal(12*q + 6*second, plan.Force, 8);
        Assert.All(plan.Cells, c => Assert.Equal(c.Center.X > 0 ? 2 : 1, c.Layers.Length));
        // Нижняя засыпка от +0,25 до +1 м на 12 м², верхняя до +2 м на 6 м².
        foreach (var (wl, wetVolume) in new (double?, double)[]
            { (null, 0), (-1, 0), (0, 0), (.5, 3), (1, 9), (1.5, 12), (3, 15) })
        {
            b.Bores[0].Wl = wl;
            var schedule = GroundCalculationService.PreviewBackfill(b, 1, opts);
            Assert.Equal(wetVolume, schedule.Cells.Sum(c => c.Area * c.Layers.Sum(l => l.Wet)), 8);
            Assert.Equal(282 - 9.81 * wetVolume, schedule.Force, 8);
        }
        b.Bores[0].Wl = 1.5;
        var outside = GroundCalculationService.PreviewBackfill(b, 1, opts with { PitMargin = .5 });
        Assert.Equal(7, outside.OutsideArea, 8);
        foreach (var bad in new[] { opts with { BackfillKpa = 0 }, opts with { UniformKpa = 10 } })
            Assert.Equal("GeoDuplicate", Assert.Throws<GroundInputException>(() =>
                GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, bad)).Message);
    }

    [Fact]
    public void AutomaticBackfill_ComparisonMatchesReportsAndStopsBeforeInvalidSettlement()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Outline: ring, Bottom: 0),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 2, MaterialId: 1)]));
        var opts = new Sp22Options(Grid: 3, PitMargin: 1) { VariantId = id, BackfillStep = .7 };
        var pair = GroundCalculationService.CompareBackfill(b, 1, opts);
        Assert.Equal(.35, pair.Fine!.Step);
        Assert.Equal(24, pair.Fine.Volume, 8);
        Assert.Equal(432, pair.Coarse.Force, 8);
        double Full(GroundCalcKind kind, double step) => GroundCalculationService.Calculate(b, 1, kind,
            opts with { BackfillStep = step }).Report.Layers.Sum(r => r.SiMm);
        Assert.Equal(Full(GroundCalcKind.Sp22Settlement, .7), pair.CoarseMm);
        Assert.Equal(Full(GroundCalcKind.SubgradeField, .35), pair.FineMm);
        var outside = GroundCalculationService.CompareBackfill(b, 1, opts with { PitMargin = .5 });
        Assert.Equal(7, outside.Fine!.OutsideArea, 8);
        Assert.Null(outside.CoarseMm);
        Assert.Null(outside.FineMm);
        var limited = GroundCalculationService.CompareBackfill(b, 1, opts with { BackfillStep = .025 });
        Assert.Null(limited.Fine);
        Assert.Null(limited.CoarseMm);
        Assert.Throws<OperationCanceledException>(() => GroundCalculationService.CompareBackfill(b, 1, opts, new(true)));
        Assert.Throws<GroundInputException>(() => GroundCalculationService.CompareBackfill(b, 1, opts with { UniformKpa = 1 }));
        Assert.Empty(b.CalcResults);
    }

    [Fact]
    public void DesignVariant_SideWeightAndBackfillAreIndependent()
    {
        var f = Square();
        f.D1 = 2;
        var b = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Outline: ring, Bottom: 0),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 2, MaterialId: 1)]));
        var options = new Sp22Options(Grid: 3, PitMargin: 1) { VariantId = id };
        var side = options with { SideGamma = 17 };
        var r = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, side).Report.Resistance!;
        Assert.Equal(17, r.GammaAbove);
        Assert.Equal(18, r.GammaBelow);
        Assert.Equal(225, r.P);
        var auto = options with { BackfillStep = .7 };
        var (snapshot, computed) = GroundCalculationService.Calculate(b, 1, GroundCalcKind.SubgradeField, auto);
        snapshot.Id = 2;
        b.CalcResults.Add(snapshot);
        Assert.Equal(computed.Layers, GroundCalculationService.Probe(b, b, 2, new(0,0)).Rows);
        Assert.Equal("GeoOutsideAuto", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, auto with { PitMargin = .9 })).Message);
        var fill = options with { BackfillKpa = 36 };
        var (saved, report) = GroundCalculationService.Calculate(b, 1, GroundCalcKind.SubgradeField, fill);
        Assert.Equal(report.Smm, computed.Smm, 7);
        Assert.Equal(report.Layers[0].SigmaP, computed.Layers[0].SigmaP, 7);
        Assert.Equal(432, computed.Schedule!.Force, 7);
        Assert.DoesNotContain("GeoOutsidePit", report.Warnings);
        Assert.Equal(12, report.BackfillArea!.Value, 7);
        var row = report.Layers[0];
        double Influence(double a) => CSground.Calculations.Subgrade.BoussinesqStressField.Integral(
            [new(-a,-a),new(a,-a),new(a,a),new(-a,a)], 0, 0, row.Z);
        Assert.Equal(225 * Sp22Tables.Alpha(row.Z, 1) + 36 * (Influence(2) - Influence(1)), row.SigmaP, 7);
        Assert.Equal(54, report.AtBase!.SigmaG, 7);
        Assert.Equal(36, report.AtBase.SigmaY, 7);
        Assert.Equal(225, report.AtBase.SigmaP, 7);
        saved.Id = 1;
        b.CalcResults.Add(saved);
        Assert.Equal(report.Layers, GroundCalculationService.Probe(b, b, 1, new(0,0)).Rows);
    }

    [Theory]
    [InlineData(2, 36)]
    [InlineData(3, 54)]
    [InlineData(4, 54)]
    public void DesignVariant_GradingSeparatesNaturalStressUnloadingAndBlanketLoad(double depth, double removed)
    {
        var f = Square();
        f.D1 = depth;
        var b = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, FoundationId: 1, Bottom: 0)]));
        var opts = new Sp22Options { VariantId = id, UniformKpa = 12 };
        var (saved, report) = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, opts);
        Assert.Equal(54, report.AtBase!.SigmaG, 7);
        Assert.Equal(removed, report.AtBase.SigmaY, 7);
        Assert.Equal(237, report.AtBase.SigmaP, 7);
        foreach (var row in report.Layers)
        {
            double alpha = Sp22Tables.Alpha(row.Z, 1);
            Assert.Equal(225 * alpha + 12, row.SigmaP, 7);
            Assert.Equal(removed * alpha, row.SigmaY, 7);
            Assert.Equal(54 + row.Z * 18, row.SigmaG, 7);
        }
        Assert.NotEqual(saved.InputSnapshotJson, GroundCalculationService.Snapshot(b, opts with { UniformKpa = null }));
    }

    [Fact]
    public void DesignVariant_BackfillRequiresDecisionAndCountsOverlapsOnce()
    {
        var other = Square();
        other.Id = 2;
        other.X = 3;
        var b = MakeBundle([Square(), other], new()
        {
            [1] = [new() { N = 900, InFoot = true }], [2] = [new() { N = 900, InFoot = true }]
        });
        var id = Guid.NewGuid();
        GroundWork Zone(double left, double right) => new(GroundWorkKind.Backfill, Top: 3, MaterialId: 1,
            Outline: [new(left,-2),new(right,-2),new(right,2),new(left,2)]);
        b.Variants.Add(new(id, "A", [Zone(-2,3) with { Kind = GroundWorkKind.Excavation, Bottom = 0 },
            Zone(2,5) with { Kind = GroundWorkKind.Excavation, Bottom = 0 }, Zone(-2,3), Zone(2,5)]));
        var opts = new Sp22Options { VariantId = id };
        GroundReport Run(double? q) => GroundCalculationService.Calculate(b, 1,
            GroundCalcKind.Sp22Settlement, opts with { BackfillKpa = q }).Report;
        Assert.Equal("GeoLoadInvalid", Assert.Throws<GroundInputException>(() => Run(null)).Message);
        Assert.Equal("GeoLoadInvalid", Assert.Throws<GroundInputException>(() => Run(-1)).Message);
        Assert.Equal("GeoOverburden", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, opts)).Message);
        var zero = Run(0);
        var full = Run(54);
        Assert.Contains("GeoOutsidePit", full.Warnings);
        Assert.Equal("GeoBackfillBed", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, GroundCalcKind.Pasternak, opts)).Message);
        Assert.Equal(20, full.BackfillArea!.Value, 7);
        Assert.Equal(zero.AtBase, full.AtBase);
        Assert.True(full.Smm > zero.Smm);
        Assert.Equal(zero.Layers[0].SigmaY, full.Layers[0].SigmaY);
        Assert.True(full.Layers[0].SigmaP > zero.Layers[0].SigmaP);
    }

    [Fact]
    public void DesignVariant_ResistanceNeedsOverburdenUpToPlanningLevel()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Replace, FoundationId: 1,
            Top: 0, Bottom: -.45, MaterialId: 1)]));
        Assert.Equal("GeoOverburden", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22RP, new Sp22Options { VariantId = id })).Message);
    }

    [Theory]
    [InlineData(GroundCalcKind.Sp22Settlement)]
    [InlineData(GroundCalcKind.Sp22RP)]
    [InlineData(GroundCalcKind.SubgradeField)]
    public void DesignVariant_RejectsGapAtEdgeMidpoint(GroundCalcKind kind)
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Bottom: -.2,
            Outline: [new(.9,-.1), new(1.1,-.1), new(1.1,.1), new(.9,.1)])]));
        Assert.Equal("GeoContactGap", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b, 1, kind, new Sp22Options { VariantId = id })).Message);
    }

    [Theory]
    [InlineData(GroundCalcKind.Sp22Settlement)]
    [InlineData(GroundCalcKind.Sp22RP)]
    [InlineData(GroundCalcKind.SubgradeField)]
    public void DesignVariant_ChecksNarrowCutBetweenGridLines(GroundCalcKind kind)
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        var id = Guid.NewGuid();
        var cut = new GroundWork(GroundWorkKind.Excavation, Bottom: -.2,
            Outline: [new(.11,.06), new(.13,.06), new(.13,.18), new(.11,.18)]);
        var opts = new Sp22Options { VariantId = id };
        b.Variants.Add(new(id, "A", [cut]));
        var error = Assert.Throws<GroundInputException>(() => GroundCalculationService.Calculate(b, 1, kind, opts));
        Assert.Equal("GeoContactGap", error.Message);
        Assert.Equal(.12, error.ContactError!.Point.X, 7);
        Assert.Equal(.12, error.ContactError.Point.Y, 7);
        Assert.Equal(.2, error.ContactError.Gap!.Value, 7);
        b.Variants[0] = new(id, "A", [cut, new(GroundWorkKind.Fill, Outline: cut.Outline, Top: 0, MaterialId: 1)]);
        GroundCalculationService.Calculate(b, 1, kind, opts);
    }

    [Fact]
    public void DesignVariant_PitBelowBaseRequiresExplicitExcavationAndFill()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        foreach (var (x,y) in new[] { (-2,-2),(2,-2),(2,2),(-2,2) })
            b.PlanningByStructure[1].Add(new() { StructureId = 1, X = x, Y = y, Z = 3 });
        b.Pits.Add(new(7,1,"A",false,-.5,0,0,1));
        var id = Guid.NewGuid();
        var cut = new GroundWork(GroundWorkKind.Excavation, PitId:7);
        var fill = new GroundWork(GroundWorkKind.Fill, PitId:7, Top:0, MaterialId:1);
        var options = new Sp22Options { VariantId = id, PitIds = [7] };
        b.Variants.Add(new(id,"A",[cut]));
        Assert.Equal("GeoContactGap", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,options)).Message);
        b.Variants[0] = new(id,"A",[cut,fill]);
        var (_,r) = GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,options);
        Assert.Equal(54,r.AtBase!.SigmaY,7);
        Assert.Equal("GroundPitLevel", Assert.Throws<GroundInputException>(() =>
            GroundCalculationService.Calculate(b,1,GroundCalcKind.Sp22Settlement,options with { VariantId=null })).Message);
    }

    [Fact]
    public void WeakLayer_BackfillChangesTotalStressButNotConditionalArea()
    {
        var f = Square();
        f.D1 = 2;
        var b = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        b.Iges.Add(new() { Id = 2, SiteId = 1, Num = 2, E = 35, Nu = .3,
            RoII = 20, FiII = 30, CII = 30, GroundTypeIdx = 2 });
        var id = Guid.NewGuid();
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Outline: ring, Bottom: -.8),
            new(GroundWorkKind.Replace, Outline: ring, Top: 0, Bottom: -.8, MaterialId: 2),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 2, MaterialId: 1)]));
        var opts = new Sp22Options(PitMargin: 1) { VariantId = id, SideGamma = 17 };
        WeakLayerRow Roof(Sp22Options o) => Assert.Single(GroundCalculationService.Calculate(
            b, 1, GroundCalcKind.Sp22Settlement, o).Report.WeakLayers!.Rows);
        var zero = Roof(opts with { BackfillKpa = 0 });
        var auto = Roof(opts with { BackfillStep = .5 });
        var manual = Roof(opts with { BackfillKpa = 36 });
        Assert.Equal(180, auto.OwnP, 7);
        Assert.Equal(Math.Sqrt(5), auto.Bz!.Value, 7);
        Assert.Equal(zero.Bz, auto.Bz);
        Assert.NotNull(auto.Rz);
        Assert.Equal(zero.Rz, auto.Rz);
        Assert.True(auto.SigmaZ > zero.SigmaZ);
        Assert.Equal(manual.SigmaZ, auto.SigmaZ, 7);
    }

    [Fact]
    public void DesignVariant_WeakLayerUnderReplacementSurvivesReportAndCsv()
    {
        var b = MakeBundle([Square()], new() { [1] = [new() { N = 900, InFoot = true }] });
        b.Iges.Add(new() { Id = 2, SiteId = 1, Num = 2, E = 35, Nu = .3,
            RoII = 20, FiII = 30, CII = 30, GroundTypeIdx = 2 });
        var id = Guid.NewGuid();
        b.Variants.Add(new(id, "A", [new(GroundWorkKind.Replace, FoundationId: 1,
            Top: 0, Bottom: -.55, MaterialId: 2)]));
        var opts = new Sp22Options { VariantId = id, SideGamma = 17 };
        var (saved, report) = GroundCalculationService.Calculate(b, 1, GroundCalcKind.Sp22Settlement, opts);
        var restored = System.Text.Json.JsonSerializer.Deserialize<GroundReport>(saved.ResultJson)!;
        var row = Assert.Single(restored.WeakLayers!.Rows);
        Assert.Equal(1, row.IgeId);
        Assert.Equal(.55, row.Z, 7);
        Assert.True(row.Rz > 0);
        Assert.Equal(report.WeakLayers!.Rows, restored.WeakLayers.Rows);
        Assert.NotEqual(saved.InputSnapshotJson, GroundCalculationService.Snapshot(b, opts with { SideGamma = 16 }));
        var path = Path.GetTempFileName();
        try
        {
            GroundCalculationService.Export(restored, path, true);
            var csv = File.ReadAllLines(path);
            Assert.Contains("Check5625", csv[0]);
            Assert.Single(csv, line => line.Contains(row.Status.ToString()));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Selection_RebuildsPadAndAreaAndPreservesSource()
    {
        var f=Square();
        f.D1=2;
        f.H=1;
        var load=new GroundFoundationLoad { FoundationId=1,Id=7,N=732,Qx=80,Qy=40 };
        var b=MakeBundle([f],new(){[1]=[load,new(){FoundationId=1,Id=8,N=9999,IsGoverning=true}]});
        var id=Guid.NewGuid();
        b.Variants.Add(new(id,"A",[new(GroundWorkKind.Preparation,FoundationId:1,Thickness:.1,Grade:"X")]));
        var settings=new SelectionSettings(new(){VariantId=id,ContactAtPreparation=true,SideGamma=19},
            200,.1,0,new(){[1]=20},new(){[1]=PreparationMaterial.Concrete},[]);
        FootChoices[] group=[new(1,new(2000,2000),[new(2500,2000)])];
        var c=new SelectionCase("S",new(){[1]=7});
        GroundSelection Model()=>new(b,group,[c],settings);
        var r=Model().Run(10);
        var lines=r.Original.Check.Details;
        Assert.Equal(225,lines.Single(l=>l.Key=="SelMean").Value!.Value,6);
        Assert.Equal(291,lines.Single(l=>l.Key=="SelEdge").Value!.Value,6);
        Assert.Equal(324,lines.Single(l=>l.Key=="SelCorner").Value!.Value,6);
        Assert.True(r.Search.Best[0]!=null,string.Join(",",r.Search.Examples.SelectMany(x=>x.Check.Details).Select(x=>x.Key)));
        Assert.Equal(732/5d+42,r.Search.Best[0]!.Check.Details.Single(l=>l.Key=="SelMean").Value!.Value,6);
        Assert.Equal(732,load.N);
        Assert.Equal(2,f.B);
        Assert.Equal("[]",f.ContourJson);
        load.InFoot=true;
        Assert.Equal("SelLoad",Assert.Throws<GroundInputException>(Model).Message);
        load.InFoot=false;
        load.Q=183;
        Assert.Equal("SelLoad",Assert.Throws<GroundInputException>(Model).Message);
        load.Q=.0001;
        load.N=0;
        c=c with { DerivedPressure=[1] };
        Assert.Equal("SelLoad",Assert.Throws<GroundInputException>(Model).Message);
        load.InFoot=true;
        load.N=900;
        load.Q=225;
        load.Mx=44;
        load.My=88;
        c=c with { AdjustBaseWeight=[1], DerivedPressure=[1] };
        var adjusted=Model().Run(10);
        var adjustedRows=adjusted.Search.Best[0]!.Check.Details;
        Assert.Equal(942d/5,adjustedRows.Single(l=>l.Key=="SelMean").Value!.Value,6);
        Assert.Equal(.5,adjustedRows.Single(l=>l.Work==GroundWorkKind.Preparation).Value!.Value,6);
        Assert.Equal(225,load.Q);
        c.Loads[1]=22;
        Assert.Equal("SelCase",Assert.Throws<GroundInputException>(Model).Message);
    }

    static (GroundSiteBundle, DeformationInput) DeformationExample()
    {
        var a = Square(); var b = Square();
        a.D1 = b.D1 = 2; b.Id = 2; b.X = 6;
        var site = MakeBundle([a,b], new()
        {
            [1] = [new() { FoundationId=1, Id=1, N=600 }, new() { FoundationId=1, Id=2, N=500, My=35 }],
            [2] = [new() { FoundationId=2, Id=3, N=600 }, new() { FoundationId=2, Id=4, N=250 }]
        });
        return (site, new(new(new(), 200, .1, 0, [], [], []),
            [new(1,1,"A",false), new(1,2,"B",false), new(2,3,"A",false), new(2,4,"B",false)],
            [new(1,2,.01,"D")], "S", "I", "AB"));
    }

    [Fact]
    public void Deformation_IndependentCasesUseActualDiagonalAndLoads()
    {
        var (site, input) = DeformationExample();
        site.AllFoundations.Single(f => f.Id == 2).Y = 8;
        site.LoadsByFoundation[2][1].N = 175;
        site.LoadsByFoundation[1][1].Mx = 22;
        var report = GroundDeformation.Run(site, input);
        var differences = new List<double>();
        foreach (var name in new[] { "A", "B" })
        {
            var selected = input.Loads.Where(l => l.Situation == name).ToDictionary(l => l.Id,
                l => new List<GroundFoundationLoad> { site.LoadsByFoundation[l.Id].Single(x => x.Id == l.LoadId) });
            var reference = MakeBundle(site.AllFoundations.ToList(), selected);
            var mm = new Dictionary<int, double>();
            foreach (int id in selected.Keys)
            {
                double Reading(string key) => report.Lines.Single(l => l.Id == id && l.Situation == name && l.Key == key).Value!.Value;
                var r = GroundCalculationService.Calculate(reference, id, GroundCalcKind.Sp22RP, new()).Report.Resistance!;
                var s = GroundCalculationService.Calculate(reference, id, GroundCalcKind.Sp22Settlement, new()).Report;
                Assert.Equal(r.P, Reading("SelMean"), 9);
                Assert.Equal(s.Smm, Reading("SelS"), 9);
                Assert.Equal(Math.Sqrt(Math.Pow(s.TiltX!.Value, 2) + Math.Pow(s.TiltY!.Value, 2)), Reading("SelI"), 12);
                mm[id] = s.Smm;
            }
            differences.Add(Math.Abs(mm[1] - mm[2]) / 10000);
            Assert.Equal(differences.Last(), report.Lines.Single(l => l.Key == "SelDiff" && l.Situation == name).Value!.Value, 12);
        }
        Assert.Equal(differences.Max(), report.Governing.Single(l => l.Key == "SelDiff").Value!.Value, 12);
        Assert.Equal("B", report.Governing.Single(l => l.Key == "SelDiff").Situation);
        Assert.All(report.Governing.Where(l => l.Key == "SelS"), l => Assert.Equal("A", l.Situation));
    }

    [Fact]
    public void Deformation_LocalDepthErrorKeepsOtherFailuresAndIndependentPair()
    {
        var (site, input) = DeformationExample();
        var deep = Square();
        deep.Id = 3; deep.X = -6; deep.Fl = -55; deep.D1 = 2; deep.StructureId = 1;
        site.FoundationsByStructure[1].Insert(0, deep);
        site.PilesByFoundation[3] = [];
        site.LoadsByFoundation[3] = [new() { FoundationId = 3, Id = 5, N = 400 }];
        var report = GroundDeformation.Run(site, input with
        {
            Loads = [..input.Loads, new(3,5,"A",false)],
            Settings = input.Settings with { SettlementMm = .01 },
            Pairs = [..input.Pairs, new(1,3,.001,"D3")]
        });
        Assert.Contains(report.Lines, l => l.Id == 3 && l.Situation == "A" && l.Status == LayoutStatus.Unresolved);
        Assert.Contains(report.Lines, l => l.Id == 2 && l.Key == "SelS" && l.Status == LayoutStatus.Failed);
        Assert.Contains(report.Governing, l => l.Key == "SelDiff" && l.Other == 2);
        Assert.DoesNotContain(report.Governing, l => l.Other == 3);
        Assert.Contains(report.Lines, l => l.Key == "SelDiff" && l.Other == 3 &&
            l.Status == LayoutStatus.Unresolved && l.Value == null);
        Assert.Equal(LayoutStatus.Failed, report.Status);
    }

    [Fact]
    public void Deformation_DeletedVariantAndReplacedLoadRequireNewSelection()
    {
        var (site, input) = DeformationExample();
        var id = Guid.NewGuid();
        site.Variants.Add(new(Guid.NewGuid(), "A", []));
        site.Variants.Add(new(id, "B", []));
        Assert.Equal(0, Views.Ground.SelectionWindow.VariantIndex(site, null));
        Assert.Equal(2, Views.Ground.SelectionWindow.VariantIndex(site, id));
        site.Variants.RemoveAt(1);
        Assert.Equal(-1, Views.Ground.SelectionWindow.VariantIndex(site, id));

        var saved = GroundDeformation.Run(site, input);
        var loads = site.LoadsByFoundation[2];
        loads.RemoveAt(1);
        Assert.False(saved.Current(site));
        loads.Add(new() { FoundationId = 2, Id = 5, N = 300 });
        Assert.False(saved.Current(site));
        Assert.Throws<GroundInputException>(() => GroundDeformation.Run(site, input));
        var reassigned = input with { Loads = input.Loads.Select(l => l.LoadId == 4 ? l with { LoadId = 5 } : l).ToArray() };
        var updated = GroundDeformation.Run(site, reassigned);
        Assert.Equal(LayoutStatus.Passed, updated.Status);
        Assert.NotEqual(saved.Governing.Single(l => l.Key == "SelDiff").Value,
            updated.Governing.Single(l => l.Key == "SelDiff").Value);
    }

    [Fact]
    public void Deformation_GoverningCasesAndSnapshot()
    {
        var (site, input) = DeformationExample();
        var report = GroundDeformation.Run(site, input);
        Assert.Equal(LayoutStatus.Passed, report.Status);
        Assert.Equal(5, report.Governing.Length);
        Assert.All(report.Governing.Where(x => x.Key == "SelS"), x => Assert.Equal("A", x.Situation));
        Assert.Equal("B", report.Governing.Single(x => x.Key == "SelI" && x.Id == 1).Situation);
        var pair = report.Governing.Single(x => x.Key == "SelDiff");
        Assert.Equal("B", pair.Situation);
        Assert.Equal("D", report.Source(pair));
        var s = report.Lines.Where(x => x.Key == "SelS" && x.Situation == "B").ToArray();
        Assert.Equal(Math.Abs(s[0].Value!.Value - s[1].Value!.Value)/6000, pair.Value!.Value, 12);
        Assert.Equal(0, report.Lines.Single(x => x.Key == "SelDiff" && x.Situation == "A").Value!.Value, 10);
        var saved = JsonSerializer.Deserialize<DeformationReport>(JsonSerializer.Serialize(report))!;
        Assert.True(saved.Current(site));
        Assert.False((saved with { Revision = 0 }).Current(site));
        Assert.Equal(report.Governing, saved.Governing);
        site.LoadsByFoundation[2][1].N++;
        Assert.False(saved.Current(site));
    }

    [Fact]
    public void Deformation_ExternalPairUsesActualDistanceAndNeighbourLoad()
    {
        var (site, input) = DeformationExample();
        var report = GroundDeformation.Run(site, input with { Members = [1] });
        Assert.Equal(0, report.MissingPairs);
        Assert.Equal(3, report.Governing.Length);
        Assert.DoesNotContain(report.Governing, l => l.Id == 2);
        Assert.All(report.Lines.Where(l => l.Key == "DefDistance"), l => Assert.Equal(6d, l.Value));
        Assert.Contains(report.Lines, l => l.Key == "DefOutside" && l.Id == 2);
        Assert.Equal(GroundDeformation.Run(site, input).Governing.Single(l => l.Key == "SelDiff"),
            report.Governing.Single(l => l.Key == "SelDiff"));
        Assert.Throws<GroundInputException>(() => GroundDeformation.Run(site, input with { Members = [] }));
    }

    [Fact]
    public void Deformation_ExclusionNeverKeepsPairOrPass()
    {
        var (site, input) = DeformationExample();
        var failed = GroundDeformation.Run(site, input with { Pairs = [new(1,2,1e-9,"D")] });
        Assert.Equal(LayoutStatus.Failed, failed.Status);
        var excluded = GroundDeformation.Run(site, input with { Pairs = [new(1,2,null,"X")] });
        Assert.Equal(LayoutStatus.Unresolved, excluded.Status);
        Assert.Contains(excluded.Lines, l => l.Key == "DefExcluded");
        Assert.DoesNotContain(excluded.Lines, l => l.Key == "SelDiff");
        var missing = GroundDeformation.Run(site, input with { Pairs = [] });
        Assert.Equal(1, missing.MissingPairs);
        Assert.Contains(missing.Lines, l => l.Key == "DefNoPair");
        Assert.Throws<GroundInputException>(() => GroundDeformation.Run(site, input with { TiltSource = " " }));
        Assert.Throws<GroundInputException>(() => GroundDeformation.Run(site, input with { Pairs = [new(1,2,.1,"")] }));
        Assert.Throws<GroundInputException>(() => GroundDeformation.Run(site, input with { Pairs = [..input.Pairs,new(2,1,null,"X")] }));
    }

    [Fact]
    public void Deformation_IncompleteSituationNeverUsesFallback()
    {
        var (site, input) = DeformationExample();
        input.Loads[3] = new(2,4,"",false);
        var report = GroundDeformation.Run(site, input);
        Assert.Equal(1, report.SkippedLoads);
        Assert.Equal(LayoutStatus.Unresolved, report.Status);
        Assert.Contains(report.Lines, l => l.Key == "DefMissing" && l.Situation == "B" && l.Id == 2);
        Assert.All(report.Governing, l => Assert.Equal("A", l.Situation));
        input.Loads[3] = new(2,4," a ",false);
        var duplicate = GroundDeformation.Run(site, input);
        Assert.Contains(duplicate.Lines, l => l.Key == "DefDuplicate");
        Assert.Empty(duplicate.Governing);
        Assert.Throws<OperationCanceledException>(() => GroundDeformation.Run(site, input, new(true)));
    }

    [Fact]
    public void Selection_OutsidePairUsesSameCase()
    {
        var a=Square(); var b=Square();
        a.D1=b.D1=2; b.Id=2; b.X=6;
        var site=MakeBundle([a,b],new(){
            [1]=[new(){FoundationId=1,Id=1,N=650},new(){FoundationId=1,Id=2,N=350}],
            [2]=[new(){FoundationId=2,Id=3,N=350},new(){FoundationId=2,Id=4,N=650}]});
        var model=new GroundSelection(site,[new(1,new(2000,2000),[new(2000,2000)])],
            [new("A",new(){[1]=1,[2]=3}),new("B",new(){[1]=2,[2]=4})],
            new(new(),200,.1,0,[],[],[new(1,2,1e-8)]));
        var result=model.Run(10);
        Assert.Null(result.Search.Best[0]);
        Assert.True(result.Search.Limits[0].Complete);
        Assert.Equal(2, result.Issues.Count(x => x.Key.Key == "SelDiff" && x.Key.Other == 2 && x.Value == 1));
        var rows=result.Original.Check.Details;
        Assert.Equal(2,rows.Count(x=>x.Key=="SelDiff"));
        foreach(var diff in rows.Where(l=>l.Key=="SelDiff"))
        {
            var s=rows.Where(l=>l.Situation==diff.Situation && l.Key=="SelS").Select(l=>l.Value!.Value).ToArray();
            Assert.Equal(Math.Abs(s[0]-s[1])/6000,diff.Value!.Value,9);
            Assert.Equal(LayoutStatus.Failed,diff.Status);
        }
    }

    [Fact]
    public void Selection_RebuildsBackfillAndChecksBothSteps()
    {
        var f=Square();
        f.D1=2;
        var site=MakeBundle([f],new(){[1]=[new(){FoundationId=1,Id=4,N=520}]});
        var id=Guid.NewGuid();
        CSground.Geometry.Point2d[] ring=[new(-2,-2),new(2,-2),new(2,2),new(-2,2)];
        site.Variants.Add(new(id,"A",[new(GroundWorkKind.Excavation,Outline:ring,Bottom:0),
            new(GroundWorkKind.Backfill,Outline:ring,Top:2,MaterialId:1)]));
        var options=new Sp22Options(PitMargin:1){VariantId=id,BackfillStep=.7,SideGamma=18};
        var model=new GroundSelection(site,[new(1,new(2000,2000),[new(2500,2000)])],
            [new("A",new(){[1]=4})],new(options,200,.1,0,[],[],[]));
        var result=model.Run(10);
        Assert.True(result.Search.Best[0]!=null,string.Join(",",result.Search.Examples.SelectMany(x=>x.Check.Details).Select(x=>x.Key)));
        var rows=result.Search.Best[0]!.Check.Details;
        Assert.Equal(new double?[]{.7,.35},rows.Where(l=>l.Key=="SelS").Select(l=>l.Step));
        Assert.All(rows.Where(l=>l.Key=="SelBackfill"),l=>Assert.Equal(396,l.Value!.Value,6));
        Assert.All(result.Original.Check.Details.Where(l=>l.Key=="SelBackfill"),l=>Assert.Equal(432,l.Value!.Value,6));
    }

    [Fact]
    public void Selection_HeterogeneousSiteMatchesIndividualTrialsWithOutsidePairAndBothSteps()
    {
        var a = Square(); var b = Square(); var outside = Square();
        b.Id = 2; b.X = 6; outside.Id = 3; outside.X = 12;
        a.D1 = b.D1 = outside.D1 = 2;
        var site = MakeBundle([a,b,outside], new()
        {
            [1] = [new() { FoundationId=1, Id=1, N=470 }, new() { FoundationId=1, Id=2, N=310 }],
            [2] = [new() { FoundationId=2, Id=3, N=310 }, new() { FoundationId=2, Id=4, N=470 }],
            [3] = [new() { FoundationId=3, Id=5, N=520 }, new() { FoundationId=3, Id=6, N=350 }]
        });
        site.Iges.Add(new() { Id=2, SiteId=1, Num=2, E=12, Nu=.3, RoII=18, FiII=20, CII=15, GroundTypeIdx=2 });
        foreach (int i in new[] { 2, 3 })
            site.Bores.Add(new() { Id=i, SiteId=1, Num=i, X=(i-1)*6, ZTop=3,
                Layers=[new() { Id=i, BoreId=i, IgeId=i == 2 ? 2 : 1, DepthFrom=0, DepthTo=50 }] });
        var id = Guid.NewGuid();
        CSground.Geometry.Point2d[] ring = [new(-2,-2),new(14,-2),new(14,2),new(-2,2)];
        site.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Outline:ring, Bottom:0),
            new(GroundWorkKind.Backfill, Outline:ring, Top:2, MaterialId:1)]));
        foreach (var point in ring)
            site.PlanningByStructure[1].Add(new() { StructureId=1, X=point.X, Y=point.Y, Z=2 });
        site.Pits.Add(new(1,1,"A",false,0,0,0,1));
        var opt = new Sp22Options { PitIds=[1], VariantId=id, BackfillStep=1, SideGamma=18 };
        SelectionCase[] cases = [new("A", new() { [1]=1,[2]=3,[3]=5 }), new("B", new() { [1]=2,[2]=4,[3]=6 })];
        FootSize original = new(2000,2000);
        FootSize[] left = [new(1200,1200),new(1400,1400),new(1600,1800),new(1800,1600),original,new(2200,2200)];
        FootSize[] right = [new(1300,1300),new(1500,1500),new(1700,1700),new(1900,1900),original,new(2100,2100)];
        LayoutResults<SelectionLine[]> Run(FootSize[] x, FootSize[] y, int budget) =>
            new GroundSelection(site, [new(1,original,x),new(2,original,y)], cases,
                new(opt,200,.1,0,[],[],[new(2,3,.003)])).Run(budget).Search;

        var rows = (from x in left from y in right select (x,y)).AsParallel().AsOrdered()
            .WithDegreeOfParallelism(4).Select(pair => Run([pair.x],[pair.y],1)).ToArray();
        Assert.Contains(rows, r => r.Progress.Rejected == 1);
        var passed = rows.Select(r => r.Best[1]).OfType<CheckedLayout<SelectionLine[]>>()
            .OrderBy(v => v.Layout.Area).ThenBy(v => v.Layout.Types).ThenBy(v => v.Layout.Changes)
            .ThenBy(v => v.Layout.Sizes[0].B).ThenBy(v => v.Layout.Sizes[1].B).ToArray();
        Assert.NotEmpty(passed);
        var full = Run(left, right, 36);
        var partial = Run(left, right, 7);
        var first = Run(left, right, 1);
        Assert.All(first.Best, item => Assert.Equal(0, item!.Layout.Changes));
        for (int k = 1; k <= 2; k++)
        {
            var expected = passed.First(v => v.Layout.Types <= k);
            Assert.Equal(expected.Layout.Sizes, full.Best[k-1]!.Layout.Sizes);
            Assert.True(full.Limits[k-1].Complete);
            Assert.True(partial.Limits[k-1].LowerArea <= expected.Layout.Area);
            if (partial.Limits[k-1].Complete) Assert.Equal(expected.Layout.Sizes, partial.Best[k-1]!.Layout.Sizes);
        }
        var lines = full.Best[1]!.Check.Details;
        var pairs = lines.Where(l => l.Key == "SelDiff").ToArray();
        Assert.Equal(4, pairs.Length);
        foreach (var pair in pairs)
        {
            var values = lines.Where(l => l.Key == "SelS" && l.Situation == pair.Situation && l.Step == pair.Step)
                .ToDictionary(l => l.Id, l => l.Value!.Value);
            Assert.Equal(Math.Abs(values[2]-values[3])/6000, pair.Value!.Value, 12);
        }
    }

    [Fact]
    public void Selection_CoarseFailureWithoutRefinementDoesNotProveInfeasibility()
    {
        var f = Square();
        f.D1 = 2;
        var site = MakeBundle([f], new() { [1] = [new() { FoundationId = 1, Id = 4, N = 520 }] });
        var id = Guid.NewGuid();
        CSground.Geometry.Point2d[] ring = [new(-2,-2), new(2,-2), new(2,2), new(-2,2)];
        site.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, Outline: ring, Bottom: 0),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 2, MaterialId: 1)]));
        var options = new Sp22Options(PitMargin: 1) { VariantId = id, BackfillStep = .025, SideGamma = 18 };
        var result = new GroundSelection(site, [new(1, new(2000,2000), [new(2000,2000)])],
            [new("A", new() { [1] = 4 })], new(options, .01, .1, 0, [], [], [])).Run(1);
        Assert.Contains(result.Original.Check.Details, l => l.Key == "SelS" && l.Status == LayoutStatus.Failed);
        Assert.Contains(result.Original.Check.Details, l => l.Key == "GeoGrid" && l.Step == .0125);
        Assert.Equal(LayoutStatus.Unresolved, result.Original.Check.Status);
        Assert.False(result.Search.Complete);
        Assert.False(result.Search.BudgetReached);
        var input = new DeformationInput(new(options, 200, .1, 0, [], [], []),
            [new(1,4,"A",false)], [], "S", "I", "A");
        var report = GroundDeformation.Run(site, input);
        Assert.Equal(LayoutStatus.Unresolved, report.Status);
        Assert.Contains(report.Lines, l => l.Key == "GeoGrid" && l.Step == .0125);
        Assert.Contains(report.Lines, l => l.Key == "SelGridMissing");
        Assert.All(report.Governing, l => Assert.Equal(.025, l.Step));
    }

    [Fact]
    public void Selection_ChangingVerdictKeepsBothGridReadings()
    {
        var f = Square();
        f.D1 = 2;
        var source = MakeBundle([f], new() { [1] = [new() { Id = 4, FoundationId = 1, N = 520 }] });
        CSground.Geometry.Point2d[] ring = [new(-4,-4), new(4,-4), new(4,4), new(-4,4)];
        var site = new GroundSiteBundle
        {
            Site = source.Site, Bores = source.Bores, Iges = source.Iges, Structures = source.Structures,
            FoundationsByStructure = source.FoundationsByStructure, LoadsByFoundation = source.LoadsByFoundation,
            PlanningByStructure = source.PlanningByStructure, Pits = [new(1,1,"A",false,0,0,1,1)],
            NaturalSurvey = CSground.Geometry.FanTriangulator.Triangulate(ring, [3,3,3,3])
        };
        foreach (var (x,y) in new[] { (-1,-1),(1,-1),(1,1),(-1,1) })
            site.PlanningByStructure[1].Add(new() { StructureId = 1, X = x, Y = y, Z = 3 });
        var id = Guid.NewGuid();
        site.Variants.Add(new(id, "A", [new(GroundWorkKind.Excavation, PitId: 1),
            new(GroundWorkKind.Backfill, Outline: ring, Top: 3, MaterialId: 1)]));
        var opt = new Sp22Options(PitMargin: 3) { VariantId = id, BackfillStep = .5, SideGamma = 18 };
        var pair = GroundCalculationService.CompareBackfill(site, 1, opt);
        var limit = (pair.CoarseMm!.Value + pair.FineMm!.Value) / 2;
        var result = new GroundSelection(site, [new(1, new(2000,2000), [new(2000,2000)])],
            [new("A", new() { [1] = 4 })], new(opt, limit, .1, 0, [], [], [])).Run(1);
        var rows = result.Original.Check.Details;
        Assert.Contains(rows, l => l.Key == "SelGridProblem" && l.Id == 1);
        Assert.Contains(rows, l => l.Key == "SelS" && l.Status == LayoutStatus.Failed);
        Assert.Contains(rows, l => l.Key == "SelS" && l.Status == LayoutStatus.Passed);
        Assert.Equal(LayoutStatus.Unresolved, result.Original.Check.Status);
        Assert.False(result.Search.Complete);
    }

    [Fact]
    public void Selection_RotatedMixedSiteMatchesIndependentBaseLoads()
    {
        var a = Square();
        var b = Square();
        a.AlfaDeg = 90;
        a.H = 1;
        a.D1 = b.D1 = 2;
        b.Id = 2;
        b.X = 6;
        var id = Guid.NewGuid();
        var pad = new GeologyVariant(id, "A", [new(GroundWorkKind.Preparation, FoundationId: 1, Thickness: .1, Grade: "X")]);
        var site = MakeBundle([a, b], new()
        {
            [1] = [new() { Id = 1, FoundationId = 1, N = 600, Q = 150, Qx = 40, Qy = 20 }],
            [2] = [new() { Id = 2, FoundationId = 2, N = 500, InFoot = true }]
        });
        site.Variants.Add(pad);
        var opt = new Sp22Options { VariantId = id, ContactAtPreparation = true, SideGamma = 19 };
        var result = new GroundSelection(site, [new(1, new(2000,2000), [new(3000,2000)])],
            [new("A", new() { [1] = 1, [2] = 2 }, DerivedPressure: [1])],
            new(opt, 200, .1, 0, new() { [1] = 20 }, new() { [1] = PreparationMaterial.Concrete },
                [new(1, 2, .1)])).Run(1);
        var rows = Assert.Single(result.Search.Best)!.Check.Details;
        double Value(int fid, string key) => rows.Single(r => r.Id == fid && r.Key == key).Value!.Value;
        // В глобальных осях 2 × 3 м. N = 600 + 6·42, Mx = 22, My = 44.
        Assert.Equal(142, Value(1, "SelMean"), 7);
        Assert.Equal(164, Value(1, "SelEdge"), 7);
        Assert.Equal(164 + 22d / 3, Value(1, "SelCorner"), 7);
        Assert.Equal(125, Value(2, "SelMean"), 7);
        var resized = Square();
        resized.D1 = 2;
        resized.B = 3;
        resized.AlfaDeg = 90;
        var reference = MakeBundle([resized, b], new()
        {
            [1] = [new() { N = 852, Mx = 22, My = 44, InFoot = true }],
            [2] = [new() { N = 500, InFoot = true }]
        });
        reference.Variants.Add(pad);
        foreach (int fid in new[] { 1, 2 })
        {
            var options = opt with { Preparation = fid == 1 ? PreparationMaterial.Concrete : PreparationMaterial.Unspecified };
            var r = GroundCalculationService.Calculate(reference, fid, GroundCalcKind.Sp22RP, options).Report;
            var t = GroundCalculationService.Calculate(reference, fid, GroundCalcKind.Sp22Settlement, options).Report;
            Assert.Equal(r.Resistance!.R, rows.Single(x => x.Id == fid && x.Key == "SelMean").Limit!.Value, 7);
            Assert.Equal(t.Smm, Value(fid, "SelS"), 7);
            Assert.Equal(t.Hc, Value(fid, "SelHc"), 7);
            Assert.Equal(Math.Sqrt(Math.Pow(t.TiltX!.Value, 2) + Math.Pow(t.TiltY!.Value, 2)), Value(fid, "SelI"), 9);
        }
    }

    [Fact]
    public void Selection_OriginalRotatedFootprintRetainsMillimetresAwayFromOrigin()
    {
        var f = Square();
        f.X = 1200;
        f.Y = 900;
        f.AlfaDeg = 37;
        f.B = 2.123;
        var ring = SiteLoadFieldBuilder.ResolveShallowFootprint(f, null, out _);
        Assert.Equal(2.123, Math.Sqrt(Math.Pow(ring[1].X - ring[0].X, 2) + Math.Pow(ring[1].Y - ring[0].Y, 2)), 9);
    }

    [Fact]
    public void Selection_SharedReplacementReportsUncoveredFootingById()
    {
        var a = Square();
        var b = Square();
        a.D1 = b.D1 = 2;
        b.Id = 2;
        b.X = 6;
        var site = MakeBundle([a,b], new()
        {
            [1] = [new() { FoundationId = 1, Id = 1, N = 400 }],
            [2] = [new() { FoundationId = 2, Id = 2, N = 400 }]
        });
        var id = Guid.NewGuid();
        var work = new GroundWork(GroundWorkKind.Replace, Top: 0, Bottom: -1, MaterialId: 1,
            Outline: [new(-1,-1),new(7,-1),new(7,1),new(-1,1)]) { RequiredIds = [1,2] };
        site.Variants.Add(new(id, "A", [work]));
        var result = new GroundSelection(site, [new(2, new(2000,2000), [new(2100,2000)])],
            [new("A", new() { [1] = 1, [2] = 2 })], new(new() { VariantId = id, SideGamma = 18 }, 200, .1, 0, [], [], [])).Run(1);
        Assert.True(result.Original.Check.Status == LayoutStatus.Passed, string.Join(",", result.Original.Check.Details.Select(x => x.Key)));
        Assert.False(result.Search.Complete);
        Assert.Contains(Assert.Single(result.Search.Examples).Check.Details, l => l.Key == "GeoUncovered" && l.Id == 2);
    }

    [Fact]
    public void Selection_RotatedClearanceAndInvalidContour()
    {
        var a=Square();
        var b=Square();
        b.AlfaDeg=45;
        var size=new FootSize(2000,2000);
        b.X=1+Math.Sqrt(2)+.1;
        var first=GroundSelection.Corners(a,size);
        var second=GroundSelection.Corners(b,size);
        Assert.True(GroundSelection.Separated(first,second,.1));
        Assert.False(GroundSelection.Separated(first,second,.101));
        b.ContourJson="[[0,0],[1,0],[1,1],[0,1]]";
        Assert.Throws<GroundInputException>(()=>GroundSelection.Original(b));
        a.ContourJson="[[-1,-1],[1,1],[-1,1],[1,-1]]";
        Assert.Throws<GroundInputException>(()=>GroundSelection.Original(a));
    }

    static GroundSiteBundle MakeBundle(List<GroundFoundation> foundations,
        Dictionary<int, List<GroundFoundationLoad>> loads, double eMpa = 20, double depth = 50)
    {
        var site = new GroundSite { Id = 1, Name = "Площадка" };
        var ige = new GroundIge { Id = 1, SiteId = 1, Num = 1, E = eMpa, Nu = 0.3, RoII = 18, FiII = 20, CII = 15, GroundTypeIdx = 2 };
        var bore = new GroundBore
        {
            Id = 1, SiteId = 1, Num = 1, Name = "Скв.1", X = 0, Y = 0, ZTop = 3,
            Layers = [new GroundBoreLayer { Id = 1, BoreId = 1, SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = depth }]
        };
        var st = new GroundStructure { Id = 1, SiteId = 1, Num = 1, Name = "Здание" };
        foreach (var f in foundations) f.StructureId = 1;
        return new GroundSiteBundle
        {
            Site = site,
            Iges = [ige],
            Bores = [bore],
            Structures = [st],
            PlanningByStructure = new Dictionary<int, List<GroundPlanningVertex>> { [1] = [] },
            FoundationsByStructure = new Dictionary<int, List<GroundFoundation>> { [1] = foundations },
            LoadsByFoundation = loads,
            PilesByFoundation = foundations.ToDictionary(f => f.Id, _ => new List<GroundPile>()),
            Sections = [],
            CalcResults = []
        };
    }

    [Fact]
    public void Probe_UsesSavedReactionsAndRejectsChangedInputs()
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0, H = .4 };
        var bundle = MakeBundle([f], new() { [1] = [new() { N = 900, InFoot = true }] });
        var (source, coupled) = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Pasternak,
            new(2, Grid: 4, Pasternak: new(PlateEMPa: 30000, Thickness: .3)));
        source.Id = 1;
        bundle.CalcResults.Add(source);
        var original = GroundCalculationService.Probe(bundle, bundle, 1, new(0, 0));
        Assert.Equal(coupled.Layers, original.Rows);
        var (saved, report) = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Sp22Settlement,
            new(2, ReactionsFrom: 1));
        saved.Id = 2;
        bundle.CalcResults.Add(saved);
        GroundVertical Probe() => GroundCalculationService.Probe(bundle, bundle, 2, new(0, 0));
        var probe = Probe();
        Assert.Equal(report.Layers, probe.Rows);
        Assert.NotEqual(original.SpMm, probe.SpMm);
        Assert.Throws<OperationCanceledException>(() =>
            GroundCalculationService.Probe(bundle, bundle, 2, new(0, 0), new CancellationToken(true)));
        bundle.Bores[0].ZTop += .1;
        Assert.Equal("GroundCalcStale", Assert.Throws<GroundInputException>(() => Probe()).Message);
        bundle.Bores[0].ZTop -= .1;
        Assert.True(GroundCalculationService.IsCurrent(bundle, bundle, 2, report.Options));
        source.InputSnapshotJson = "{}";
        Assert.Equal("GroundCalcStale", Assert.Throws<GroundInputException>(() => Probe()).Message);
        bundle.CalcResults.Remove(source);
        Assert.Equal("GroundCalcStale", Assert.Throws<GroundInputException>(() => Probe()).Message);
    }

    [Fact]
    public void Iterative_Method2_Converges_WithUpdatedHcAndReactions()
    {
        var f = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 2, L = 2, X = 0, Y = 0, H = 0.4 };
        var bundle = MakeBundle([f], new() { [1] = [new() { N = 1000, My = 600, InFoot = true }] });
        var opts = new Sp22Options(2, Grid: 10, Pasternak: new(
            AllowLiftOff: true, IterateReactions: true, BedMode: 2, MaxIterations: 15, Tolerance: 1e-3, Relaxation: 0.6));

        var (_, report) = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Pasternak, opts);
        var c = report.Coupled!;

        Assert.True(c.Converged);
        Assert.True(c.OuterIterations >= 2);
        Assert.True(c.OuterResidual < 1e-3);
        Assert.True(c.Balance < 1e-4);
        Assert.True(c.MomentBalance < 1e-4);
        Assert.Equal(2, c.BedMode);
        Assert.All(c.Nodes.Where(n => n.Area > 0), n => Assert.True(n.ContactKpa >= -1e-5));
    }

    [Fact]
    public void Iterative_Method3_Cross_MatchesSp22Settlement()
    {
        var f = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 4, L = 4, X = 0, Y = 0, H = 0.5 };
        var bundle = MakeBundle([f], new() { [1] = [new() { N = 2400, InFoot = true }] });
        var opts = new Sp22Options(2, Grid: 8, Pasternak: new(
            PlateEMPa: 30000, Thickness: 0.5, AllowLiftOff: true, IterateReactions: true,
            BedMode: 3, MaxIterations: 25, Tolerance: 2e-3, Relaxation: 0.5));

        var (_, report) = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Pasternak, opts);
        var c = report.Coupled!;

        Assert.True(c.Converged, $"Method 3 did not converge: iters={c.OuterIterations}, res={c.OuterResidual}");
        Assert.Equal(3, c.BedMode);
        double avgSp22 = report.Points.Average(p => p.Smm);
        Assert.InRange(c.MeanWmm / avgSp22, 0.94, 1.06);
    }

    [Fact]
    public void CoupledSite_SymmetricPair_SameAndDifferentLevels_IsDeterministicAndConverges()
    {
        // (a) Симметричная пара на одной отметке: строгая симметрия Якоби.
        var f1 = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 2, L = 2, X = -1.5, Y = 0, H = 0.4 };
        var f2 = new GroundFoundation { Id = 2, Name = "Ф2", Fl = 0, B = 2, L = 2, X = 1.5, Y = 0, H = 0.4 };
        var sameLevel = MakeBundle([f1, f2], new()
        {
            [1] = [new() { N = 800, InFoot = true }],
            [2] = [new() { N = 800, InFoot = true }]
        });
        var opts = new Sp22Options(2, Grid: 8, Pasternak: new(
            AllowLiftOff: true, IterateReactions: true, CoupledNeighbors: true,
            BedMode: 2, MaxIterations: 20, Tolerance: 1e-3, Relaxation: 0.6));

        var resSame = GroundCalculationService.CalculateSitePasternak(sameLevel, opts);
        Assert.Equal(2, resSame.Count);
        var r1 = resSame.Single(t => t.Result.TargetId == 1).Report.Coupled!;
        var r2 = resSame.Single(t => t.Result.TargetId == 2).Report.Coupled!;
        Assert.True(r1.Converged && r2.Converged);
        Assert.True(r1.CoupledSite && r2.CoupledSite);
        // С точностью до ориентации диагоналей триангуляции Делоне: симметрия осадок < 0.1%, крена < 5%.
        Assert.InRange(Math.Abs(r1.MeanWmm - r2.MeanWmm) / Math.Max(1e-6, r1.MeanWmm), 0, 1e-3);
        Assert.InRange(Math.Abs(r1.TiltX + r2.TiltX) / Math.Max(1e-6, Math.Abs(r1.TiltX)), 0, 0.05);
        Assert.True(r1.TiltX > 0); // Ф1 слева наклоняется к Ф2 справа

        // Строгая детерминированность (независимость от порядка фундаментов в списке).
        var reversed = MakeBundle([f2, f1], new()
        {
            [1] = [new() { N = 800, InFoot = true }],
            [2] = [new() { N = 800, InFoot = true }]
        });
        var resRev = GroundCalculationService.CalculateSitePasternak(reversed, opts);
        Assert.Equal(r1.MeanWmm, resRev.Single(t => t.Result.TargetId == 1).Report.Coupled!.MeanWmm, 9);
        Assert.Equal(r2.MeanWmm, resRev.Single(t => t.Result.TargetId == 2).Report.Coupled!.MeanWmm, 9);

        // (b) Разные отметки: Ф1 на 0 м, Ф2 на -4 м.
        var topF = new GroundFoundation { Id = 1, Name = "Верх", Fl = 0, B = 2, L = 2, X = -1.8, Y = 0, H = 0.4 };
        var lowF = new GroundFoundation { Id = 2, Name = "Низ", Fl = -4, B = 3, L = 3, X = 1.8, Y = 0, H = 0.5 };
        var diffLevel = MakeBundle([topF, lowF], new()
        {
            [1] = [new() { N = 600, InFoot = true }],
            [2] = [new() { N = 2500, InFoot = true }]
        });
        var resDiff = GroundCalculationService.CalculateSitePasternak(diffLevel, opts);
        Assert.Equal(2, resDiff.Count);
        var rt = resDiff.Single(t => t.Result.TargetId == 1).Report.Coupled!;
        var rl = resDiff.Single(t => t.Result.TargetId == 2).Report.Coupled!;
        Assert.True(rt.Converged && rl.Converged);
        Assert.True(rt.Nodes.Max(n => n.BackgroundMm) > 0.2);
        Assert.True(rl.Nodes.Max(n => n.BackgroundMm) > 0.05);
        Assert.True(rt.TiltX > 0);  // Верхний наклоняется к глубокому правому соседу
        Assert.True(rl.TiltX < 0);  // Нижний наклоняется к верхнему левому соседу
    }

    [Fact]
    public void ShashkinFormula_And_DepthUnfolding_InPasternakAnalysis()
    {
        var f = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 4, L = 4, X = 0, Y = 0, H = 0.5 };
        var bundle = MakeBundle([f], new() { [1] = [new() { N = 2400, InFoot = true }] });

        var optP = new Sp22Options(2, Grid: 8, Pasternak: new(PlateEMPa: 30000, Thickness: 0.5), BedFormula: CSground.Calculations.Subgrade.SubgradeFormula.Pasternak);
        var optS = optP with { BedFormula = CSground.Calculations.Subgrade.SubgradeFormula.Shashkin };

        var repP = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Pasternak, optP).Report.Coupled!;
        var repS = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Pasternak, optS).Report.Coupled!;

        // Одометрический модуль Шашкина выше формулы Пастернака при ν=0.3 => осадка меньше.
        Assert.True(repS.MeanWmm < repP.MeanWmm);
        Assert.NotNull(repS.DepthProfile);
        Assert.True(repS.DepthProfile!.Length > 5);
        Assert.Equal(0.0, repS.DepthProfile[0].Z, 6);
        Assert.True(repS.DepthProfile[0].WMm > 0);
        Assert.Equal(0.0, repS.DepthProfile[^1].WMm, 6);
        Assert.True(repS.DepthProfile[0].SigmaZpKpa > 0);
    }

    [Fact]
    public void SchwarzCross_Method4_WinklerC2Zero_ConvergesWithBowlC1AndFedorovskyBezvolev()
    {
        var f = new GroundFoundation { Id = 1, Name = "Плита", Kind = GroundFoundationKind.Raft, Fl = 0, B = 4, L = 4, X = 0, Y = 0, H = 0.5 };
        var bundle = MakeBundle([f], new() { [1] = [new() { N = 2400, InFoot = true }] });
        bundle.Iges[0].GroundTypeIdx = 7; // Глинистый => авто Δpc = 50 кПа по Федоровскому–Безволеву

        var opts = new Sp22Options(1, EeRatio: 8.33, Grid: 8,
            Pasternak: new(PlateEMPa: 30000, Thickness: 0.5, AllowLiftOff: true, IterateReactions: true,
                BedMode: 4, MaxIterations: 25, Tolerance: 2e-3, Relaxation: 0.5),
            SettlementModel: SettlementModel.FedorovskyBezvolev);

        var (_, report) = GroundCalculationService.Calculate(bundle, 1, GroundCalcKind.Pasternak, opts);
        var c = report.Coupled!;

        Assert.True(c.Converged, $"Method 4 (Schwarz/CROSS) did not converge: iters={c.OuterIterations}, res={c.OuterResidual}");
        Assert.Equal(4, c.BedMode);
        Assert.All(c.Cells, cell => { Assert.True(cell.Plate); Assert.Equal(0.0, cell.C2, 9); });
        Assert.Equal(0.0, c.OutsideKn, 6);
        Assert.Equal(2400.0, c.ContactKn, 1);

        // Классический эффект КРОСС: краевые значения C1 выше центрального.
        double centerC1 = c.Cells.OrderBy(cell =>
        {
            double cx = (c.Nodes[cell.A].X + c.Nodes[cell.B].X + c.Nodes[cell.C].X) / 3;
            double cy = (c.Nodes[cell.A].Y + c.Nodes[cell.B].Y + c.Nodes[cell.C].Y) / 3;
            return cx * cx + cy * cy;
        }).First().C1;
        double maxEdgeC1 = c.Cells.Max(cell => cell.C1);
        Assert.True(maxEdgeC1 > centerC1 * 1.15, $"Expected edge C1 ({maxEdgeC1}) > 1.15 * center C1 ({centerC1})");

        // Средняя осадка плиты согласуется со средней послойной осадкой Федоровского–Безволева.
        double avgSp = report.Points.Average(p => p.Smm);
        Assert.InRange(c.MeanWmm / avgSp, 0.94, 1.06);
    }
}
