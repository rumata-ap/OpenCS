using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Loads;
using Xunit;

namespace CSground.Tests;

public class LoadFieldTests
{
    [Fact]
    public void PolygonMoments_RectangleAndWithHole_ExactAreaCentroidAndInertiasOnLargeCoords()
    {
        const double ox = 500_000.0;
        const double oy = 4_200_000.0;
        Point2d[] outer = [new(ox, oy), new(ox + 4, oy), new(ox + 4, oy + 6), new(ox, oy + 6)];
        Point2d[] hole = [new(ox + 1, oy + 2), new(ox + 3, oy + 2), new(ox + 3, oy + 4), new(ox + 1, oy + 4)];

        var full = PolygonMoments.Compute(outer);
        Assert.Equal(24.0, full.Area, 8);
        Assert.Equal(ox + 2.0, full.CentroidX, 8);
        Assert.Equal(oy + 3.0, full.CentroidY, 8);
        Assert.Equal(4.0 * 216.0 / 12.0, full.Ixx, 8); // B * L^3 / 12 = 72
        Assert.Equal(6.0 * 64.0 / 12.0, full.Iyy, 8);  // L * B^3 / 12 = 32
        Assert.Equal(0.0, full.Ixy, 8);

        var withHole = PolygonMoments.Compute(outer, [hole]);
        Assert.Equal(20.0, withHole.Area, 8);
        Assert.Equal(ox + 2.0, withHole.CentroidX, 8);
        Assert.Equal(oy + 3.0, withHole.CentroidY, 8);
        Assert.Equal(72.0 - 2.0 * 8.0 / 12.0, withHole.Ixx, 8);
        Assert.Equal(32.0 - 2.0 * 8.0 / 12.0, withHole.Iyy, 8);
    }

    [Fact]
    public void SolveContactPlane_BiaxialNoLiftOff_MatchesSp22Formula515()
    {
        // Фундамент B=2 м (вдоль X), L=4 м (вдоль Y): A=8, Wx=2*16/6=5.3333, Wy=4*4/6=2.6667
        Point2d[] rect = [new(-1, -2), new(1, -2), new(1, 2), new(-1, 2)];
        double n = 1600.0; // p_avg = 200 кПа
        double mx = 160.0; // Δp_x = 160 / (16/3) = 30 кПа
        double my = 80.0;  // Δp_y = 80 / (8/3) = 30 кПа

        var sol = PolygonMoments.SolveContactPlane(rect, [], n, mx, my);
        Assert.False(sol.HasPartialLiftOff);
        Assert.False(sol.IsOverturning);
        Assert.Equal(8.0, sol.ActiveArea, 6);
        Assert.Equal(200.0, sol.PressureAvg, 6);
        Assert.Equal(140.0, sol.PressureMin, 6);
        Assert.Equal(260.0, sol.PressureMax, 6);
    }

    [Fact]
    public void SolveContactPlane_UniaxialLiftOff_MatchesSp22Formula512()
    {
        // Фундамент B=2 м (вдоль X), L=4 м (вдоль Y), e_y = 1.0 м = L/4 > L/6
        // По ф. (5.12)-(5.13) СП 22: C0 = 2 - 1 = 1 м, сжатая длина = 3*C0 = 3 м, A_сж = 6 м², p_max = 2*N/(3*b*C0)
        Point2d[] rect = [new(-1, -2), new(1, -2), new(1, 2), new(-1, 2)];
        double n = 1200.0;
        double mx = 1200.0; // e_y = 1.0 м

        var sol = PolygonMoments.SolveContactPlane(rect, [], n, mx, 0.0);
        Assert.True(sol.HasPartialLiftOff);
        Assert.False(sol.IsOverturning);
        Assert.Equal(6.0, sol.ActiveArea, 4);
        Assert.Equal(0.0, sol.PressureMin, 4);
        Assert.Equal(2.0 * n / (3.0 * 2.0 * 1.0), sol.PressureMax, 3); // 400 кПа
        Assert.Equal(n, sol.PressureAvg * sol.ActiveArea, 2);
    }

    [Fact]
    public void SolveContactPlane_BiaxialLiftOffAndOverturning_BehaveConsistently()
    {
        Point2d[] rect = [new(-1, -2), new(1, -2), new(1, 2), new(-1, 2)];
        // Двухосный эксцентриситет внутри контура (e_x = 0.4, e_y = 0.8) → угловой отрыв
        var sol = PolygonMoments.SolveContactPlane(rect, [], 1000.0, 800.0, 400.0);
        Assert.True(sol.HasPartialLiftOff);
        Assert.False(sol.IsOverturning);
        Assert.True(sol.ActiveArea > 0 && sol.ActiveArea < 8.0);
        Assert.Equal(1000.0, sol.PressureAvg * sol.ActiveArea, 1);
        Assert.True(sol.PressureMin >= -1e-4);

        // Равнодействующая вне контура (e_y = 2.5 > L/2 = 2.0) → опрокидывание
        var over = PolygonMoments.SolveContactPlane(rect, [], 1000.0, 2500.0, 0.0);
        Assert.True(over.IsOverturning);
    }

    [Fact]
    public void SiteLoadField_GoverningSelection_NeverSumsMultipleLoadCases()
    {
        var f = new GroundFoundation { Id = 1, StructureId = 1, Num = 1, Name = "Ф-1", Kind = GroundFoundationKind.Column, X = 0, Y = 0, B = 2, L = 2, Fl = 100 };
        var loads = new List<GroundFoundationLoad>
        {
            new() { Id = 10, FoundationId = 1, Num = 1, Name = "РСН-1", N = 500, InFoot = true, IsGoverning = false },
            new() { Id = 11, FoundationId = 1, Num = 2, Name = "РСН-2", N = 900, InFoot = true, IsGoverning = false },
            new() { Id = 12, FoundationId = 1, Num = 3, Name = "РСН-3", N = 700, InFoot = true, IsGoverning = false }
        };

        // 1. Без явной отметки — автовыбор максимума (900 кН, НЕ 500+900+700=2100!) + предупреждение.
        var autoField = SiteLoadFieldBuilder.BuildFoundation(f, "С-1", loads, []);
        Assert.Equal(LoadSelectionMode.AutoSelected, autoField.SelectionMode);
        Assert.Equal(11, autoField.SelectedLoadId);
        Assert.Equal(900.0, autoField.Summary.TotalForceN, 3);
        Assert.Contains(autoField.Diagnostics, d => d.Code == "LOAD_GOVERNING_AUTO");

        // 2. Явная отметка IsGoverning на РСН-3 (700 кН) — строго 700 кН без предупреждения.
        loads[2].IsGoverning = true;
        var expField = SiteLoadFieldBuilder.BuildFoundation(f, "С-1", loads, []);
        Assert.Equal(LoadSelectionMode.ExplicitGoverning, expField.SelectionMode);
        Assert.Equal(12, expField.SelectedLoadId);
        Assert.Equal(700.0, expField.Summary.TotalForceN, 3);
        Assert.DoesNotContain(expField.Diagnostics, d => d.Code == "LOAD_GOVERNING_AUTO");

        // 3. Переопределение расчётом на РСН-1 (500 кН).
        var ovField = SiteLoadFieldBuilder.BuildFoundation(f, "С-1", loads, [], new SiteLoadFieldOptions
        {
            LoadIdOverrides = new Dictionary<int, int> { [1] = 10 }
        });
        Assert.Equal(LoadSelectionMode.ExplicitOverride, ovField.SelectionMode);
        Assert.Equal(10, ovField.SelectedLoadId);
        Assert.Equal(500.0, ovField.Summary.TotalForceN, 3);
    }

    [Fact]
    public void SiteLoadField_SldRaftWithManualLoad_NeverDoubleCountsMeshAndRsn()
    {
        var doc = new SoilDocument
        {
            Loads =
            [
                new SoilLoad { Id = 1, BaseX = 0, BaseY = 0, ZBase = 100, Pressure = 10, U1 = 1, U3 = 0, U4 = 0, Flt3Bits = 1, Points = [new(0.5f, 0.5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)] },
                new SoilLoad { Id = 1, BaseX = 1, BaseY = 0, ZBase = 100, Pressure = 20, U1 = 1, U3 = 0, U4 = 0, Flt3Bits = 1, Points = [new(0.5f, 0.5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)] },
                new SoilLoad { Id = 1, BaseX = 0, BaseY = 0, ZBase = 100, Pressure = 15, U1 = 1, U3 = 1, U4 = 0, Flt3Bits = 0, Points = [new(1f, 0.5f), new(0, 0), new(2, 0), new(2, 1), new(0, 1), new(0, 0)] }
            ]
        };
        var mapped = SldSiteMapper.FromSoilDocument(doc, "SldField");
        var raft = mapped.Foundations[0];
        var loads = new List<GroundFoundationLoad>(mapped.Loads)
        {
            new() { Id = 2, FoundationId = raft.Id, Num = 2, Name = "РСН-ручной", N = 500, InFoot = true, IsGoverning = true }
        };
        loads[0].Id = 1;
        loads[0].IsGoverning = false;

        // По умолчанию Auto: только расчётные КЭ SldMesh (2 патча, 30 тс = 294.2 кН), РСН НЕ суммируется!
        var meshField = SiteLoadFieldBuilder.BuildFoundation(raft, "С-1", loads, []);
        Assert.Equal(LoadFieldSourceKind.SldMeshElements, meshField.SourceKind);
        Assert.Equal(2, meshField.Patches.Count);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(30.0), meshField.Summary.TotalForceN, 2);

        // При явном переключении на GoverningLoad: только определяющее РСН (500 кН), КЭ НЕ суммируются!
        raft.SetLoadFieldParams(new GroundFoundationFieldParams { SourcePreference = LoadFieldSourcePreference.GoverningLoad });
        var rsnField = SiteLoadFieldBuilder.BuildFoundation(raft, "С-1", loads, []);
        Assert.Equal(LoadFieldSourceKind.GoverningLoad, rsnField.SourceKind);
        Assert.Single(rsnField.Patches);
        Assert.Equal(500.0, rsnField.Summary.TotalForceN, 3);
    }

    [Fact]
    public void SiteLoadField_ColumnStripRaftAndConventionalPileAcrossTwoStructures_BuildsUnifiedSiteField()
    {
        var site = new GroundSite { Id = 1, Name = "Площадка" };
        var st1 = new GroundStructure { Id = 10, SiteId = 1, Num = 1, Name = "Корпус 1" };
        var st2 = new GroundStructure { Id = 20, SiteId = 1, Num = 2, Name = "Корпус 2" };

        // Столбчатый: 2x2, d1=1.5 м, InFoot=false → вес грунта и фундамента = 20 * 1.5 * 4 = 120 кН
        var col = new GroundFoundation { Id = 101, StructureId = 10, Num = 1, Name = "Ф-1", Kind = GroundFoundationKind.Column, X = 0, Y = 0, B = 2, L = 2, D1 = 1.5, H = 0.5, Fl = 118.5 };
        // Ленточный: 1.5x10, InFoot=true
        var strip = new GroundFoundation { Id = 102, StructureId = 10, Num = 2, Name = "ЛФ-1", Kind = GroundFoundationKind.Strip, X = 10, Y = 0, B = 1.5, L = 10, AlfaDeg = 90, Fl = 118.0 };
        // Свайный: сетка 3x3 свай 0.3x0.3, шаг 1.2 м, длина 10 м, Fl=118 → Z_АБ = 108 м, Δ = min(0.6, 0.45)=0.45 м, усл. 3.3x3.3 = 10.89 м²
        var pileF = new GroundFoundation { Id = 103, StructureId = 10, Num = 3, Name = "СФ-1", Kind = GroundFoundationKind.Pile, X = 25, Y = 0, B = 3.0, L = 3.0, Fl = 118.0 };
        var gp = new GroundPileGridParams { OriginX = 25, OriginY = 0, Nx = 3, Ny = 3, StepX = 1.2, StepY = 1.2, LengthM = 10.0, SizeA = 0.3, SizeB = 0.3 };
        pileF.SetPileGridParams(gp);
        var piles = PileGridGenerator.Generate(25, 0, 3, 3, 1.2, 1.2, 0, new GroundPile { FoundationId = 103, LengthM = 10.0, SizeA = 0.3, SizeB = 0.3 });

        // Корпус 2: плита + исключённый фундамент
        var raft = new GroundFoundation { Id = 201, StructureId = 20, Num = 1, Name = "ПФ-1", Kind = GroundFoundationKind.Raft, X = 40, Y = 0, B = 10, L = 10, Fl = 117.5 };
        var excluded = new GroundFoundation { Id = 202, StructureId = 20, Num = 2, Name = "Ф-выкл", Kind = GroundFoundationKind.Column, X = 60, Y = 0, B = 2, L = 2, Fl = 118.0 };
        excluded.SetLoadFieldParams(new GroundFoundationFieldParams { ExcludeFromInteraction = true });

        var foundsByStruct = new Dictionary<int, List<GroundFoundation>>
        {
            [10] = [col, strip, pileF],
            [20] = [raft, excluded]
        };
        var loadsByFound = new Dictionary<int, List<GroundFoundationLoad>>
        {
            [101] = [new() { Id = 1, FoundationId = 101, Num = 1, Name = "РСН-1", N = 800, InFoot = false, IsGoverning = true }],
            [102] = [new() { Id = 2, FoundationId = 102, Num = 1, Name = "РСН-1", Q = 150, InFoot = true, IsGoverning = true }],
            [103] = [new() { Id = 3, FoundationId = 103, Num = 1, Name = "РСН-1", N = 2178, InFoot = false, IsGoverning = true }],
            [201] = [new() { Id = 4, FoundationId = 201, Num = 1, Name = "РСН-1", Q = 120, InFoot = true, IsGoverning = true }],
            [202] = [new() { Id = 5, FoundationId = 202, Num = 1, Name = "РСН-1", N = 9999, InFoot = true, IsGoverning = true }]
        };
        var pilesByFound = new Dictionary<int, List<GroundPile>> { [103] = piles };

        var siteField = SiteLoadFieldBuilder.BuildSite(site, [st1, st2], foundsByStruct, loadsByFound, pilesByFound);

        Assert.Equal(5, siteField.Foundations.Count);
        Assert.Equal(4, siteField.AllPatches.Count); // исключённый не попадает

        // Столбчатый: 800 + 20*1.5*4 = 920 кН
        var colField = siteField.Foundations.Single(x => x.FoundationId == 101);
        Assert.Equal(920.0, colField.Summary.TotalForceN, 3);
        Assert.Equal(118.5, colField.Summary.BaseElevationZ!.Value, 3);

        // Ленточный: 150 * 15 = 2250 кН
        var stripField = siteField.Foundations.Single(x => x.FoundationId == 102);
        Assert.Equal(2250.0, stripField.Summary.TotalForceN, 3);

        // Свайный условный фундамент (СП 24 п. 7.4.9): вес грунта НЕ добавляется → ровно 2178 кН на A=10.89 м² → p=200 кПа, Z=108.0 м!
        var pileField = siteField.Foundations.Single(x => x.FoundationId == 103);
        Assert.Equal(LoadFieldSourceKind.ConventionalPileFootprint, pileField.SourceKind);
        Assert.NotNull(pileField.ConventionalPile);
        Assert.Equal(0.45, pileField.ConventionalPile!.MarginM, 4);
        Assert.Equal(10.89, pileField.ConventionalPile.FootprintAreaM2, 4);
        Assert.Equal(108.0, pileField.Summary.BaseElevationZ!.Value, 4);
        Assert.Equal(2178.0, pileField.Summary.TotalForceN, 3);
        Assert.Equal(200.0, pileField.Summary.AvgPressureQ, 3);

        // Плита корпуса 2: 120 * 100 = 12000 кН
        var raftField = siteField.Foundations.Single(x => x.FoundationId == 201);
        Assert.Equal(12000.0, raftField.Summary.TotalForceN, 3);

        // Исключённый фундамент не входит в сумму площадки
        Assert.Equal(920.0 + 2250.0 + 2178.0 + 12000.0, siteField.Summary.TotalForceN, 2);

        // Фильтрация по Корпусу 1
        var onlySt1 = SiteLoadFieldBuilder.BuildSite(site, [st1, st2], foundsByStruct, loadsByFound, pilesByFound,
            new SiteLoadFieldOptions { IncludedStructureIds = new HashSet<int> { 10 } });
        Assert.Equal(3, onlySt1.AllPatches.Count);
        Assert.Equal(920.0 + 2250.0 + 2178.0, onlySt1.Summary.TotalForceN, 2);
    }

    [Fact]
    public void ConventionalPile_SmallSpacingAndIrregularMixedTips_RespectsSp24Clause749()
    {
        // Шаг 0.7 м, d = 0.3 м → 0.5*a = 0.35 < 1.5*d = 0.45 → Δ = 0.35 м
        var fSmall = new GroundFoundation { Id = 1, Name = "СФ-шаг", Kind = GroundFoundationKind.Pile, Fl = 100 };
        var pilesSmall = new List<GroundPile>
        {
            new() { X = 0, Y = 0, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new() { X = 0.7, Y = 0, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new() { X = 0, Y = 0.7, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new() { X = 0.7, Y = 0.7, SizeA = 0.3, SizeB = 0.3, LengthM = 8 }
        };
        var diags1 = new List<ValidationIssue>();
        var conv1 = ConventionalPileFootprintBuilder.Build(fSmall, pilesSmall, diags1)!;
        Assert.Equal(0.35, conv1.MarginM, 4);
        Assert.Equal(1.4 * 1.4, conv1.FootprintAreaM2, 2);
        Assert.Equal(92.0, conv1.TipElevationZ, 4);
        Assert.Empty(diags1);

        // Разные длины свай (8 м и 12 м) → предупреждение LOAD_PILE_MIXED_TIPS
        var pilesMixed = new List<GroundPile>
        {
            new() { X = 0, Y = 0, SizeA = 0.3, SizeB = 0.3, LengthM = 8 },
            new() { X = 1.5, Y = 0, SizeA = 0.3, SizeB = 0.3, LengthM = 12 },
            new() { X = 0.75, Y = 1.3, SizeA = 0.3, SizeB = 0.3, LengthM = 10 }
        };
        var diags2 = new List<ValidationIssue>();
        var conv2 = ConventionalPileFootprintBuilder.Build(fSmall, pilesMixed, diags2)!;
        Assert.Equal(90.0, conv2.TipElevationZ, 4);
        Assert.True(conv2.FootprintAreaM2 > 0);
        Assert.Contains(diags2, d => d.Code == "LOAD_PILE_MIXED_TIPS");
    }
}
