using System.Diagnostics;
using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;
using OpenCS.Services.Ground;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>
/// Эталонный и сравнительный прогон подсистемы «Грунт» (используется для сравнения
/// реализаций до и после удаления зависимости NetTopologySuite).
/// </summary>
public sealed class GroundNtsParityBenchmark(ITestOutputHelper output)
{
    static VirtualBorehole Column(double x, double y) => new()
    {
        ZTop = 3,
        Layers =
        [
            new VirtualLayer
            {
                Name = "", Color = "", IgeId = 1, DepthFrom = 0, DepthTo = 50, AbsTop = 3, AbsBot = -47,
                Props = new() { ["E"] = 20, ["Nu"] = .3, ["RoII"] = 18 }
            }
        ]
    };

    static GroundFoundation Square() => new() { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };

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

    static PasternakReport SolvePasternak(GroundFoundation f, double? neighborZ = null, double? e = null,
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

    static (T Result, double Ms, long AllocBytes) Measure<T>(Func<T> action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        var result = action();
        sw.Stop();
        long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
        return (result, sw.Elapsed.TotalMilliseconds, alloc);
    }

    static Dictionary<string, object?> PackPasternak(PasternakReport r, double spMm, double hc, double ms, long alloc)
    {
        var plateNodes = r.Nodes.Where(n => n.Area > 0).ToArray();
        var plateCells = r.Cells.Where(c => c.Plate).ToArray();
        return new Dictionary<string, object?>
        {
            ["nodes"] = r.Nodes.Length,
            ["cells"] = r.Cells.Length,
            ["plateNodes"] = plateNodes.Length,
            ["plateCells"] = plateCells.Length,
            ["plateArea"] = plateNodes.Sum(n => n.Area),
            ["meanWmm"] = r.MeanWmm,
            ["maxPlateWmm"] = plateNodes.Max(n => n.PlateWmm ?? n.Wmm),
            ["minPlateWmm"] = plateNodes.Min(n => n.PlateWmm ?? n.Wmm),
            ["maxSoilWmm"] = r.Nodes.Max(n => n.Wmm),
            ["maxBgMm"] = r.Nodes.Max(n => n.BackgroundMm),
            ["spMm"] = spMm,
            ["hc"] = hc,
            ["appliedKn"] = r.AppliedKn,
            ["insideKn"] = r.InsideKn,
            ["outsideKn"] = r.OutsideKn,
            ["contactKn"] = r.ContactKn,
            ["balance"] = r.Balance,
            ["residual"] = r.Residual,
            ["momentBalance"] = r.MomentBalance,
            ["domainChange"] = r.DomainChange,
            ["tiltX"] = r.TiltX,
            ["tiltY"] = r.TiltY,
            ["liftOffRatio"] = r.LiftOffRatio,
            ["contactIters"] = r.ContactIterations,
            ["outerIters"] = r.OuterIterations,
            ["outerResidual"] = r.OuterResidual,
            ["converged"] = r.Converged,
            ["minContactKpa"] = plateNodes.Min(n => n.ContactKpa ?? 0),
            ["maxContactKpa"] = plateNodes.Max(n => n.ContactKpa ?? 0),
            ["avgC1"] = plateCells.Average(c => c.C1),
            ["avgC2"] = plateCells.Average(c => c.C2),
            ["minC1"] = plateCells.Min(c => c.C1),
            ["maxC1"] = plateCells.Max(c => c.C1),
            ["ms"] = Math.Round(ms, 2),
            ["allocBytes"] = alloc
        };
    }

    [Fact]
    public void CaptureParitySnapshot()
    {
        var snap = new Dictionary<string, object?>();

        // 1. PolygonMoments
        Point2d[] largeOuter = [new(500_000, 4_200_000), new(500_004, 4_200_000), new(500_004, 4_200_006), new(500_000, 4_200_006)];
        Point2d[] largeHole = [new(500_001, 4_200_002), new(500_003, 4_200_002), new(500_003, 4_200_004), new(500_001, 4_200_004)];
        var mLarge = PolygonMoments.Compute(largeOuter, [largeHole]);
        snap["moments_large_hole"] = mLarge;

        Point2d[] rect = [new(-1, -2), new(1, -2), new(1, 2), new(-1, 2)];
        snap["contact_biaxial_liftoff"] = PolygonMoments.SolveContactPlane(rect, [], 1000, 800, 400);
        snap["contact_uniaxial_liftoff"] = PolygonMoments.SolveContactPlane(rect, [], 1200, 1200, 0);

        Point2d[] holeRectOuter = [new(-3, -3), new(3, -3), new(3, 3), new(-3, 3)];
        Point2d[] holeRectInner = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)];
        snap["contact_hole_liftoff"] = PolygonMoments.SolveContactPlane(holeRectOuter, [holeRectInner], 2000, 3200, 1200);

        // 2. ConventionalPileFootprintBuilder (irregular polygon -> convex hull + mitre buffer)
        var pileF = new GroundFoundation { Id = 1, Name = "СФ-1", Kind = GroundFoundationKind.Pile, Fl = 100 };
        var piles = new[]
        {
            new GroundPile { X = 0, Y = 0, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new GroundPile { X = 1.2, Y = 0.1, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new GroundPile { X = 2.4, Y = 0.0, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new GroundPile { X = 0.3, Y = 1.1, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new GroundPile { X = 1.9, Y = 1.2, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new GroundPile { X = 1.0, Y = 2.1, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
        };
        var conv = ConventionalPileFootprintBuilder.Build(pileF, piles)!;
        var convProps = PolygonMoments.Compute(conv.Outline);
        snap["pile_irregular_hull_buffer"] = new
        {
            conv.FootprintAreaM2,
            conv.MarginM,
            conv.CharacteristicSpacingM,
            Vertices = conv.Outline.Length,
            convProps.CentroidX,
            convProps.CentroidY,
            convProps.Ixx,
            convProps.Iyy
        };

        // 3. SldMesh (отверстие + касание + 2 уровня + дубль-агрегат)
        var sldDoc = new SoilDocument();
        for (int x = 0; x < 4; x++)
            for (int y = 0; y < 3; y++)
                if (x != 1 || y != 1)
                    sldDoc.Loads.Add(new SoilLoad
                    {
                        Id = 1, BaseX = x, BaseY = y, ZBase = 100, Pressure = x + 1, U3 = 0, U4 = 0, Flt3Bits = 1,
                        Points = [new(.5f, .5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)]
                    });
        sldDoc.Loads.Add(new SoilLoad
        {
            Id = 2, BaseX = 0, BaseY = 0, ZBase = 100, Pressure = 2.5f, U3 = 1, U4 = 0, Flt3Bits = 0,
            Points = [new(2, 1.5f), new(0, 0), new(4, 0), new(4, 3), new(0, 3), new(0, 0)]
        });
        sldDoc.Loads.Add(new SoilLoad
        {
            Id = 3, BaseX = 4, BaseY = 3, ZBase = 100, Pressure = 5, U3 = 0, U4 = 1, Flt3Bits = 1,
            Points = [new(.5f, .5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)]
        });
        sldDoc.Loads.Add(new SoilLoad
        {
            Id = 4, BaseX = 0, BaseY = 0, ZBase = 102, Pressure = 3, U3 = 0, U4 = 0, Flt3Bits = 1,
            Points = [new(.5f, .5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)]
        });
        var (sldSite, sldMs, sldAlloc) = Measure(() => SldSiteMapper.FromSoilDocument(sldDoc, "Bench"));
        snap["sld_complex"] = new
        {
            foundations = sldSite.Foundations.Count,
            holes = SldMesh.Read(sldSite.Foundations[0])!.Holes.Length,
            elems0 = SldMesh.Read(sldSite.Foundations[0])!.Elements.Length,
            aux0 = SldMesh.Read(sldSite.Foundations[0])!.AuxiliaryRecords?.Length ?? 0,
            n0 = sldSite.Loads[0].N,
            n1 = sldSite.Loads[1].N,
            n2 = sldSite.Loads[2].N,
            warnings = sldSite.ImportWarnings.Select(w => w.Code).ToArray(),
            ms = Math.Round(sldMs, 2),
            allocBytes = sldAlloc
        };

        // 4. SLD large grid (20x20 with hole, 396 elements)
        var sldGrid = new SoilDocument();
        for (int x = 0; x < 20; x++)
            for (int y = 0; y < 20; y++)
                if (x is < 9 or > 10 || y is < 9 or > 10)
                    sldGrid.Loads.Add(new SoilLoad
                    {
                        Id = x * 20 + y + 1, BaseX = x, BaseY = y, ZBase = 100, Pressure = 10, U3 = 0, U4 = 0, Flt3Bits = 1,
                        Points = [new(.5f, .5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)]
                    });
        var (gridSite, gridMs, gridAlloc) = Measure(() => SldSiteMapper.FromSoilDocument(sldGrid, "Grid20"));
        var gridMesh = SldMesh.Read(gridSite.Foundations[0])!;
        snap["sld_grid_20x20"] = new
        {
            foundations = gridSite.Foundations.Count,
            elems = gridMesh.Elements.Length,
            holes = gridMesh.Holes.Length,
            holeArea = Math.Abs(PolygonMoments.Compute(gridMesh.Holes[0]).Area),
            totalN = gridSite.Loads[0].N,
            ms = Math.Round(gridMs, 2),
            allocBytes = gridAlloc
        };

        // 5. Pasternak scenarios
        // 5a. Rigid disk (128-gon, grid=20, padding=8)
        var disk = Square();
        disk.ContourJson = JsonSerializer.Serialize(Enumerable.Range(0, 128)
            .Select(i => new[] { Math.Cos(i * Math.PI / 64), Math.Sin(i * Math.PI / 64) }));
        var (rDisk, diskMs, diskAlloc) = Measure(() => SolvePasternak(disk, grid: 20, padding: 8));
        snap["pasternak_rigid_disk"] = PackPasternak(rDisk, 0, 0, diskMs, diskAlloc);

        // 5b. Flexible plate (E=30000, grid=10, padding=6)
        var (rFlex, flexMs, flexAlloc) = Measure(() => SolvePasternak(Square(), e: 30000, grid: 10, padding: 6));
        snap["pasternak_flexible_plate"] = PackPasternak(rFlex, 0, 0, flexMs, flexAlloc);

        // 5c. Plate with hole
        var ringF = Square();
        ringF.ContourJson = "[[-1,-1],[1,-1],[1,1],[-1,1]]";
        ringF.ParamsJson = JsonSerializer.Serialize(new
        {
            sldMesh = new SldMesh([], [[new(-.4, -.4), new(.4, -.4), new(.4, .4), new(-.4, .4)]])
        });
        var (rRing, ringMs, ringAlloc) = Measure(() => SolvePasternak(ringF, grid: 10, padding: 6));
        snap["pasternak_ring_hole"] = PackPasternak(rRing, 0, 0, ringMs, ringAlloc);

        // 5d. Eccentric lift-off
        var siteLift = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [Square()] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 1000, My = 650, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var setLift = new Sp22Options(2, Grid: 12, Pasternak: new(10000, 10000, null, .2, .3, 6, AllowLiftOff: true));
        var (repLift, liftMs, liftAlloc) = Measure(() => PasternakAnalysis.Run(Square(), siteLift, setLift, null, Column).Coupled!);
        snap["pasternak_liftoff"] = PackPasternak(repLift, 0, 0, liftMs, liftAlloc);

        // 5e. Deep neighbor
        var fMain = Square();
        var deep = new GroundFoundation { Id = 2, Fl = -6, B = 4, L = 4, X = 3.0, Y = 0 };
        var siteDeep = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [fMain, deep] },
            new Dictionary<int, List<GroundFoundationLoad>>
            {
                [1] = [new() { N = 400, InFoot = true }],
                [2] = [new() { N = 4000, InFoot = true }]
            }, new Dictionary<int, List<GroundPile>>());
        var setDeep = new Sp22Options(2, Grid: 10, Pasternak: new(10000, 10000, null, .2, .3, 6));
        var profDeep = ShallowCalculation.Run(GroundCalcKind.SubgradeField, fMain, new(), siteDeep, [], Column, [], setDeep);
        var (repDeep, deepMs, deepAlloc) = Measure(() => PasternakAnalysis.Run(fMain, siteDeep, setDeep, profDeep, Column).Coupled!);
        snap["pasternak_deep_neighbor"] = PackPasternak(repDeep, profDeep.Smm, profDeep.Hc, deepMs, deepAlloc);

        // 5f. Iterative Method 2
        var fIter2 = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 2, L = 2, X = 0, Y = 0, H = 0.4 };
        var bIter2 = MakeBundle([fIter2], new() { [1] = [new() { N = 1000, My = 600, InFoot = true }] });
        var optIter2 = new Sp22Options(2, Grid: 10, Pasternak: new(
            AllowLiftOff: true, IterateReactions: true, BedMode: 2, MaxIterations: 15, Tolerance: 1e-3, Relaxation: 0.6));
        var (resIter2, it2Ms, it2Alloc) = Measure(() => GroundCalculationService.Calculate(bIter2, 1, GroundCalcKind.Pasternak, optIter2).Report);
        snap["pasternak_iter_method2"] = PackPasternak(resIter2.Coupled!, resIter2.Smm, resIter2.Hc, it2Ms, it2Alloc);

        // 5g. Iterative Method 3 (CROSS)
        var fIter3 = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 4, L = 4, X = 0, Y = 0, H = 0.5 };
        var bIter3 = MakeBundle([fIter3], new() { [1] = [new() { N = 2400, InFoot = true }] });
        var optIter3 = new Sp22Options(2, Grid: 8, Pasternak: new(
            PlateEMPa: 30000, Thickness: 0.5, AllowLiftOff: true, IterateReactions: true,
            BedMode: 3, MaxIterations: 25, Tolerance: 2e-3, Relaxation: 0.5));
        var (resIter3, it3Ms, it3Alloc) = Measure(() => GroundCalculationService.Calculate(bIter3, 1, GroundCalcKind.Pasternak, optIter3).Report);
        snap["pasternak_iter_method3_cross"] = PackPasternak(resIter3.Coupled!, resIter3.Smm, resIter3.Hc, it3Ms, it3Alloc);

        // 5h. Coupled site (same level pair)
        var f1 = new GroundFoundation { Id = 1, Name = "Ф1", Fl = 0, B = 2, L = 2, X = -1.5, Y = 0, H = 0.4 };
        var f2 = new GroundFoundation { Id = 2, Name = "Ф2", Fl = 0, B = 2, L = 2, X = 1.5, Y = 0, H = 0.4 };
        var bPair = MakeBundle([f1, f2], new() { [1] = [new() { N = 800, InFoot = true }], [2] = [new() { N = 800, InFoot = true }] });
        var optPair = new Sp22Options(2, Grid: 8, Pasternak: new(
            AllowLiftOff: true, IterateReactions: true, CoupledNeighbors: true,
            BedMode: 2, MaxIterations: 20, Tolerance: 1e-3, Relaxation: 0.6));
        var (resPair, pairMs, pairAlloc) = Measure(() => GroundCalculationService.CalculateSitePasternak(bPair, optPair));
        var p1 = resPair.Single(t => t.Result.TargetId == 1).Report;
        var p2 = resPair.Single(t => t.Result.TargetId == 2).Report;
        snap["pasternak_coupled_f1"] = PackPasternak(p1.Coupled!, p1.Smm, p1.Hc, pairMs, pairAlloc);
        snap["pasternak_coupled_f2"] = PackPasternak(p2.Coupled!, p2.Smm, p2.Hc, 0, 0);

        // 5i. Shashkin
        var optShashkin = new Sp22Options(2, Grid: 8, Pasternak: new(PlateEMPa: 30000, Thickness: 0.5), BedFormula: SubgradeFormula.Shashkin);
        var (resShash, shMs, shAlloc) = Measure(() => GroundCalculationService.Calculate(bIter3, 1, GroundCalcKind.Pasternak, optShashkin).Report);
        snap["pasternak_shashkin"] = PackPasternak(resShash.Coupled!, resShash.Smm, resShash.Hc, shMs, shAlloc);

        // 5j. Schwarz / CROSS (Method 4) + Fedorovsky-Bezvolev
        var f4 = new GroundFoundation { Id = 1, Name = "Плита", Kind = GroundFoundationKind.Raft, Fl = 0, B = 4, L = 4, X = 0, Y = 0, H = 0.5 };
        var b4 = MakeBundle([f4], new() { [1] = [new() { N = 2400, InFoot = true }] });
        b4.Iges[0].GroundTypeIdx = 7;
        var opt4 = new Sp22Options(1, EeRatio: 8.33, Grid: 8,
            Pasternak: new(PlateEMPa: 30000, Thickness: 0.5, AllowLiftOff: true, IterateReactions: true,
                BedMode: 4, MaxIterations: 25, Tolerance: 2e-3, Relaxation: 0.5),
            SettlementModel: SettlementModel.FedorovskyBezvolev);
        var (res4, m4Ms, m4Alloc) = Measure(() => GroundCalculationService.Calculate(b4, 1, GroundCalcKind.Pasternak, opt4).Report);
        snap["pasternak_method4_schwarz_fb"] = PackPasternak(res4.Coupled!, res4.Smm, res4.Hc, m4Ms, m4Alloc);

        var json = JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true });
        var outPath = Environment.GetEnvironmentVariable("OPENCS_GROUND_BENCH_OUT");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            File.WriteAllText(outPath, json);
            output.WriteLine($"Snapshot written to {outPath}");
        }
        Assert.True(rDisk.Converged && resIter2.Coupled!.Converged && resIter3.Coupled!.Converged && res4.Coupled!.Converged);
    }
}
