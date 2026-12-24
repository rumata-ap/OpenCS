using System.IO;
using CSground.Domain;
using CSground.Formats.Sld;
using Microsoft.Data.Sqlite;
using netDxf;
using netDxf.Entities;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Проверка сервисов подсистемы «Грунт»: автосоздание сооружения, защита ИГЭ, .sld, CSV и DXF.</summary>
[Collection("Loc language")]
public sealed class GroundServicesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_ground_svc_{Guid.NewGuid():N}");

    public GroundServicesTests()
    {
        Directory.CreateDirectory(_dir);
        Loc.SetLanguage(Loc.Russian);
    }

    public void Dispose()
    {
        Loc.SetLanguage(null);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string PathOf(string name) => Path.Combine(_dir, name);

    [Theory]
    [InlineData(GroundInterpStrategy.S2)]
    [InlineData(GroundInterpStrategy.S3)]
    [InlineData(GroundInterpStrategy.S2Boundary)]
    [InlineData(GroundInterpStrategy.S3Boundary)]
    public void Terrain_UsesLocalSurfaceAndKeepsAbsoluteInterfaces(GroundInterpStrategy strategy)
    {
        using var db = new DatabaseService(PathOf("terrain.ocs"));
        var site = new GroundProjectService(db).CreateSite("A");
        site.InterpStrategy = strategy;
        db.UpdateGroundSite(site);
        int a = db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 1, Code = "A" });
        int b = db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 2, Code = "B" });
        int id = db.InsertGroundBore(new GroundBore { SiteId = site.Id, Num = 1, ZTop = 99, Dz = .1, Wl = 96 });
        db.ReplaceGroundBoreLayers(id, [
            new GroundBoreLayer { IgeId = a, DepthTo = 2 },
            new GroundBoreLayer { IgeId = b, DepthFrom = 2, DepthTo = 6, SortOrder = 1 }]);
        var svc = new GroundInterpolationService(db);
        string Snapshot() => GroundCalculationService.Snapshot(GroundSiteBundle.Load(db, site.Id)!, new());
        var before = Snapshot();
        var survey = new SurveyDrawing("test", 1, [
            new("CAD", "", 0, 0, 0, "100"), new("CAD", "", 10, 0, 0, "90"),
            new("CAD", "", 0, 10, 0, "110")]) { Registration = new(0, 0, 1, 0) };
        db.SetSurvey(site.Id, survey);
        Assert.Equal(before, Snapshot());
        survey = survey with { CoverageV1 = SurveyTerrainBuilder.Build(survey).Candidates.Select(SurveyFace.From).ToArray() };
        db.SetSurvey(site.Id, survey);
        Assert.NotEqual(before, Snapshot());
        var mouth = svc.InterpolatePoint(site.Id, 0, 0);
        Assert.Equal(100, mouth.ZTop);
        Assert.Equal(96, mouth.Wl);
        Assert.Equal(2, mouth.Layers[0].DepthTo);
        var high = svc.InterpolatePoint(site.Id, 0, 2);
        Assert.Equal(102, high.ZTop, 7);
        // S3 между скважинами голосует с шагом 0,1 м. Сравниваем с той же колонкой без обрезки.
        var reference = svc.InterpolatePoint(site.Id, 1, 1);
        Assert.Equal(reference.Layers[0].AbsBot, high.Layers[0].AbsBot);
        Assert.Equal(reference.Layers[0].DepthTo + 2, high.Layers[0].DepthTo, 7);
        var low = svc.InterpolatePoint(site.Id, 3, 0);
        Assert.Equal(b, Assert.Single(low.Layers).IgeId);
        Assert.Equal(97, low.Layers[0].AbsTop, 7);
        Assert.Empty(svc.InterpolatePoint(site.Id, 8, 0).Layers);
        Assert.Null(svc.InterpolatePoint(site.Id, 11, 0).Surface.Natural);
        var withoutDesign = Snapshot();
        db.SetSurvey(site.Id, survey with { Labels = survey.Labels.Select(l => l with { Text = "105" }).ToArray() }, true);
        Assert.NotEqual(withoutDesign, Snapshot());
        var planned = svc.InterpolatePoint(site.Id, 0, 2);
        Assert.Equal(105, planned.Surface.Design!.Value, 7);
        Assert.Equal(high.ZTop, planned.ZTop);
        Assert.Equal(high.Layers[0].AbsBot, planned.Layers[0].AbsBot);
        var section = svc.BuildSection(site.Id, [new(0,0), new(0,2)], 1);
        Assert.Equal(100, Assert.Single(section.ProjectedBores).ZTop);
        Assert.Equal(102, section.Stations[^1].Borehole.ZTop, 7);
        site.UseTerrain = false;
        db.UpdateGroundSite(site);
        Assert.False(db.GetGroundSites().Single().UseTerrain);
        Assert.Equal(99.1, svc.InterpolatePoint(site.Id, 0, 0).ZTop, 7);
        Assert.Equal(99, db.GetGroundBores(site.Id).Single().ZTop);
    }

    [Fact]
    public void Terrain_S2RetainsRepeatedLayersAtMouth()
    {
        using var db = new DatabaseService(PathOf("repeat.ocs"));
        var site = new GroundProjectService(db).CreateSite("A");
        int a = db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 1, Code = "A" });
        int b = db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 2, Code = "B" });
        int id = db.InsertGroundBore(new GroundBore { SiteId = site.Id, Num = 1, ZTop = 99 });
        db.ReplaceGroundBoreLayers(id, [
            new GroundBoreLayer { IgeId = a, DepthTo = 2 },
            new GroundBoreLayer { IgeId = b, DepthFrom = 2, DepthTo = 6, SortOrder = 1 },
            new GroundBoreLayer { IgeId = a, DepthFrom = 6, DepthTo = 7, SortOrder = 2 }]);
        var v = new GroundInterpolationService(db).InterpolatePoint(site.Id, 0, 0);
        Assert.Equal(new[] { a, b, a }, v.Layers.Select(l => l.IgeId));
    }

    [Fact]
    public void Terrain_CollarsUsePlaneInsideHullOnly()
    {
        GroundBore[] bores = [new() { ZTop = 100, Dz = 1 }, new() { X = 10, ZTop = 111 },
            new() { Y = 10, ZTop = 101 }];
        var mesh = SurveyTerrainBuilder.FromBores(bores)!;
        Assert.Equal(103, mesh.TrySampleElevation(2, 1)!.Value, 8);
        Assert.Null(mesh.TrySampleElevation(9, 9));
        Assert.Null(SurveyTerrainBuilder.FromBores(bores.Take(2)));
        Assert.Null(SurveyTerrainBuilder.FromBores([.. bores, new() { ZTop = 99 }]));
    }

    [Fact]
    public void CreateSite_AutoCreatesDefaultStructure1()
    {
        using var db = new DatabaseService(PathOf("site.ocs"));
        var svc = new GroundProjectService(db);
        var site = svc.CreateSite("П-1");
        var structures = db.GetGroundStructures(site.Id);
        Assert.Single(structures);
        Assert.Equal("Сооружение 1", structures[0].Name);
    }

    [Fact]
    public void TryDeleteIge_BlockedWhenReferencedByBoreLayer()
    {
        using var db = new DatabaseService(PathOf("ige_ref.ocs"));
        var svc = new GroundProjectService(db);
        var site = svc.CreateSite("П-1");
        var igeId = db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 1, Code = "ИГЭ-1" });
        var boreId = db.InsertGroundBore(new GroundBore { SiteId = site.Id, Num = 1, Name = "Скв.1", X = 0, Y = 0, ZTop = 100 });
        db.ReplaceGroundBoreLayers(boreId, [new GroundBoreLayer { IgeId = igeId, DepthFrom = 0, DepthTo = 4 }]);

        var deleted = svc.TryDeleteIge(igeId, out var errKey);
        Assert.False(deleted);
        Assert.Equal("GroundErrIgeInUse", errKey);

        db.ReplaceGroundBoreLayers(boreId, []);
        Assert.True(svc.TryDeleteIge(igeId, out errKey));
        Assert.Null(errKey);
    }

    [Fact]
    public void SldService_ImportThenExportThenReimport_PreservesDataInSiUnits()
    {
        var sld1 = PathOf("src.sld");
        var sld2 = PathOf("exp.sld");

        var doc = new SoilDocument
        {
            TrailingData = [10, 20, 30],
            SoilTypes = [new SoilType { Id = 1, Code = "1", Name = "Песок мелкий", Color = IgePalette.ToColorRef("#F0E08A"), E = 2000f, Nu = 0.3f, Gamma = 1.8f, C = 0.2f, Phi = 30f, LimitPressure = 30f }],
            Drills =
            [
                new Drill
                {
                    Id = 1, Dw0 = 1, X = 0, Y = 0, ZMouth = 100f, Depth = 10f,
                    Strata = [new DrillStratum { IgeId = 1, AbsoluteZ = 90f, CumulativeDepth = 10f, Thickness = 10f }]
                }
            ],
            Loads =
            [
                new SoilLoad
                {
                    Id = 1, Pressure = 15f, ZBase = 98f, BaseX = 2f, BaseY = 2f, Width = 2f, Length = 2f,
                    Points = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)]
                }
            ]
        };
        SldWriter.Write(doc, sld1);

        using var db = new DatabaseService(PathOf("sld.ocs"));
        var sldSvc = new GroundSldService(db);
        var site1 = sldSvc.ImportSld(sld1, "Импорт");
        var b1 = GroundSiteBundle.Load(db, site1.Id)!;
        Assert.Single(b1.Iges);
        Assert.Equal(GroundUnits.TfPerM2ToMpa(2000), b1.Iges[0].E!.Value, 3);
        Assert.Equal(GroundUnits.TfPerM3ToKnPerM3(1.8), b1.Iges[0].RoII!.Value, 3);
        Assert.Single(b1.Bores);
        Assert.Single(b1.AllFoundations);

        sldSvc.ExportSld(site1.Id, sld2);
        var parsed2 = SldReader.Read(sld2);
        Assert.Equal(doc.TrailingData, parsed2.TrailingData);

        var site2 = sldSvc.ImportSld(sld2, "Повтор");
        var b2 = GroundSiteBundle.Load(db, site2.Id)!;
        Assert.Equal(b1.Iges[0].E!.Value, b2.Iges[0].E!.Value, 2);
        Assert.Equal(b1.Bores[0].X, b2.Bores[0].X, 3);
        Assert.Single(b2.AllFoundations);
    }

    [Fact]
    public void CsvCodec_IgesAndBoresRoundtrip()
    {
        using var db = new DatabaseService(PathOf("csv.ocs"));
        var svc = new GroundProjectService(db);
        var s1 = svc.CreateSite("Источник");
        db.InsertGroundIge(new GroundIge { SiteId = s1.Id, Num = 1, Code = "ИГЭ-1", Description = "Суглинок", RoII = 19.2, E = 14.5, Color = "#8B7355" });
        db.InsertGroundBore(new GroundBore { SiteId = s1.Id, Num = 1, Name = "Скв.1", X = 12.5, Y = -4.2, ZTop = 105.3, Wl = 102.0 });

        var codec = new GroundCsvCodec(db);
        var igeCsv = PathOf("iges.csv");
        var boreCsv = PathOf("bores.csv");
        codec.Export(s1.Id, "iges", igeCsv);
        codec.Export(s1.Id, "bores", boreCsv);

        var s2 = svc.CreateSite("Приёмник");
        Assert.Equal(1, codec.Import(s2.Id, "iges", igeCsv));
        Assert.Equal(1, codec.Import(s2.Id, "bores", boreCsv));

        var iges = db.GetGroundIges(s2.Id);
        var bores = db.GetGroundBores(s2.Id, false);
        Assert.Single(iges);
        Assert.Equal(19.2, iges[0].RoII!.Value, 3);
        Assert.Single(bores);
        Assert.Equal("Скв.1", bores[0].Name);
        Assert.Equal(102.0, bores[0].Wl!.Value, 3);
    }

    [Fact]
    public void CadService_ImportBoresFromDxf_AndExportSectionDxf()
    {
        var dxfIn = PathOf("bores.dxf");
        var dxfOut = PathOf("section.dxf");

        var doc = new DxfDocument();
        doc.Entities.Add(new Circle(new Vector2(0, 0), 0.3));
        doc.Entities.Add(new Text("Скв.1", new Vector2(0.4, 0.2), 0.3));
        doc.Entities.Add(new Text("120.5", new Vector2(0.4, -0.3), 0.3));
        doc.Entities.Add(new Circle(new Vector2(10, 0), 0.3));
        doc.Entities.Add(new Text("Скв.2", new Vector2(10.4, 0.2), 0.3));
        doc.Entities.Add(new Text("122.0", new Vector2(10.4, -0.3), 0.3));
        doc.Save(dxfIn);

        using var db = new DatabaseService(PathOf("cad.ocs"));
        var svc = new GroundProjectService(db);
        var site = svc.CreateSite("DXF");
        var igeId = db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 1, Code = "ИГЭ-1", RoII = 19, E = 12 });

        var cad = new GroundCadService(db);
        var added = cad.ImportBores(site.Id, dxfIn);
        Assert.Equal(2, added);

        var bores = db.GetGroundBores(site.Id, false);
        Assert.Contains(bores, b => b.Name == "Скв.1" && Math.Abs(b.ZTop - 120.5) < 0.01);
        Assert.Contains(bores, b => b.Name == "Скв.2" && Math.Abs(b.ZTop - 122.0) < 0.01);

        foreach (var b in bores)
            db.ReplaceGroundBoreLayers(b.Id, [new GroundBoreLayer { IgeId = igeId, DepthFrom = 0, DepthTo = 8 }]);

        var secId = db.InsertGroundSection(new GroundSection { SiteId = site.Id, Num = 1, Name = "1-1", PointsJson = "[[0,0],[10,0]]", StepM = 2.5 });
        cad.ExportSectionDxf(site.Id, secId, dxfOut);
        Assert.True(File.Exists(dxfOut));
        var reloaded = DxfFile.Load(dxfOut);
        Assert.NotEmpty(reloaded.Entities.All);
    }

    [Fact]
    public void CadService_ImportBores_ExtractsNumericNum_AndSldService_DetectsLossyData()
    {
        var dxfIn = PathOf("bores_num.dxf");
        var doc = new DxfDocument();
        doc.Entities.Add(new Circle(new Vector2(15, 5), 0.3));
        doc.Entities.Add(new Text("Скв.10", new Vector2(15.4, 5.2), 0.3));
        doc.Entities.Add(new Text("121.4", new Vector2(15.4, 4.5), 0.3));
        doc.Entities.Add(new Circle(new Vector2(25, 8), 0.3));
        doc.Entities.Add(new Text("Скв.11", new Vector2(25.4, 8.2), 0.3));
        doc.Entities.Add(new Text("122.1", new Vector2(25.4, 7.5), 0.3));
        doc.Save(dxfIn);

        using var db = new DatabaseService(PathOf("lossy.ocs"));
        var svc = new GroundProjectService(db);
        var site = svc.CreateSite("SLD-Lossy");
        var sldSvc = new GroundSldService(db);

        Assert.Equal(2, new GroundCadService(db).ImportBores(site.Id, dxfIn));
        var bores = db.GetGroundBores(site.Id, false);
        Assert.Contains(bores, b => b.Num == 10 && b.Name == "Скв.10");
        Assert.Contains(bores, b => b.Num == 11 && b.Name == "Скв.11");
        Assert.False(sldSvc.HasSldLossyBoreData(site.Id));

        // Произвольное имя или заданный УГВ должны помечаться как теряемые при экспорте в .sld.
        db.InsertGroundBore(new GroundBore { SiteId = site.Id, Num = 20, Name = "Скв.CSV-1", X = 1, Y = 1, ZTop = 120, Wl = 116.5 });
        Assert.True(sldSvc.HasSldLossyBoreData(site.Id));
    }

    [Fact]
    public void SldService_GetSldExportLossKeys_ReportsAllLossCategories()
    {
        using var db = new DatabaseService(PathOf("lossy_all.ocs"));
        var svc = new GroundProjectService(db);
        var sldSvc = new GroundSldService(db);

        var clean = svc.CreateSite("Чистая");
        Assert.Empty(sldSvc.GetSldExportLossKeys(clean.Id));
        Assert.Null(sldSvc.BuildSldExportWarning(clean.Id));

        var site = svc.CreateSite("Полная");
        db.InsertGroundIge(new GroundIge { SiteId = site.Id, Num = 1, Code = "1", Sp24PropsJson = "{\"K\":25000}" });
        db.InsertGroundBore(new GroundBore { SiteId = site.Id, Num = 1, Name = "Скв.Ручная", X = 0, Y = 0, ZTop = 120, Wl = 116.5 });
        db.InsertGroundSection(new GroundSection { SiteId = site.Id, Num = 1, Name = "1-1", PointsJson = "[[0,0],[10,0]]", StepM = 2 });
        var st = db.GetGroundStructures(site.Id)[0];
        st.FlexType = 1;
        st.Length = 30;
        db.UpdateGroundStructure(st);
        db.ReplaceGroundPlanningVertices(st.Id, [new GroundPlanningVertex { Kind = GroundPlanningKind.Red, X = 0, Y = 0, Z = 1 }]);

        var fId = db.InsertGroundFoundation(new GroundFoundation
        {
            StructureId = st.Id,
            Num = 1,
            Name = "СФ-1",
            Kind = GroundFoundationKind.Pile,
            X = 0,
            Y = 0,
            B = 2,
            L = 2
        });
        db.ReplaceGroundPiles(fId, [new GroundPile { Num = 1, X = 0, Y = 0, LengthM = 8 }]);
        db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = fId, Num = 1, Name = "L1", N = 100, Mx = 10 });
        db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = fId, Num = 2, Name = "L2", N = 200 });

        var keys = sldSvc.GetSldExportLossKeys(site.Id);
        Assert.Contains("GroundSldLossBoreWl", keys);
        Assert.Contains("GroundSldLossBoreNames", keys);
        Assert.Contains("GroundSldLossIgeExtra", keys);
        Assert.Contains("GroundSldLossStructure", keys);
        Assert.Contains("GroundSldLossPlanning", keys);
        Assert.Contains("GroundSldLossSections", keys);
        Assert.Contains("GroundSldLossFoundations", keys);
        Assert.Contains("GroundSldLossLoads", keys);

        var warning = sldSvc.BuildSldExportWarning(site.Id);
        Assert.False(string.IsNullOrWhiteSpace(warning));
    }

    [Fact]
    public void SldService_BulkImportAndBundleLoad_2000Foundations_IsFastAndComplete()
    {
        var doc = new SoilDocument
        {
            SoilTypes = [new SoilType { Id = 1, Code = "1", Name = "Песок", E = 2000f, Nu = 0.3f, Gamma = 1.8f, C = 0.2f, Phi = 30f, LimitPressure = 30f }],
            Drills =
            [
                new Drill
                {
                    Id = 1, Dw0 = 1, X = 0, Y = 0, ZMouth = 100f, Depth = 10f,
                    Strata = [new DrillStratum { IgeId = 1, AbsoluteZ = 90f, CumulativeDepth = 10f, Thickness = 10f }]
                }
            ]
        };
        for (var i = 1; i <= 2000; i++)
        {
            doc.Loads.Add(new SoilLoad
            {
                Id = i,
                Pressure = 10f,
                ZBase = 98f,
                BaseX = (i % 50) * 3f,
                BaseY = (i / 50) * 3f,
                Width = 2f,
                Length = 2f,
                Points = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)]
            });
        }

        var sldPath = PathOf("bulk2000.sld");
        SldWriter.Write(doc, sldPath);

        using var db = new DatabaseService(PathOf("bulk2000.ocs"));
        var sldSvc = new GroundSldService(db);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var mapped = GroundSldService.ReadAndMapSld(sldPath, "Bulk2000");
        var site = sldSvc.SaveMappedSite(mapped);
        var bundle = GroundSiteBundle.Load(db, site.Id)!;
        sw.Stop();

        Assert.Equal(2000, bundle.AllFoundations.Count);
        Assert.Equal(2000, bundle.LoadsByFoundation.Count);
        Assert.True(sw.Elapsed.TotalSeconds < 3.0, $"Пакетный импорт/загрузка 2000 фундаментов заняли {sw.Elapsed.TotalSeconds:F2} с");
    }

    [Fact]
    public void SldService_RealGroundExportTest_BenchmarkWhenPresent()
    {
        const string realPath = @"C:\Users\palex\Documents\src\Ground\bin\Debug\net10.0\Ground_Export_Test.sld";
        if (!File.Exists(realPath))
            return;

        using var db = new DatabaseService(PathOf("real_sld_bench.ocs"));
        var sldSvc = new GroundSldService(db);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var mapped = GroundSldService.ReadAndMapSld(realPath);
        var readMs = sw.ElapsedMilliseconds;
        var site = sldSvc.SaveMappedSite(mapped);
        var saveMs = sw.ElapsedMilliseconds - readMs;
        var bundle = GroundSiteBundle.Load(db, site.Id)!;
        var loadMs = sw.ElapsedMilliseconds - readMs - saveMs;
        sw.Stop();

        Assert.Equal(10, bundle.Iges.Count);
        Assert.Equal(17, bundle.Bores.Count);
        Assert.Equal(3, bundle.AllFoundations.Count);
        Assert.All(bundle.AllFoundations, f => Assert.Equal(GroundFoundationKind.Raft, f.Kind));
        Assert.Empty(mapped.ImportWarnings);

        var meshes = bundle.AllFoundations.OrderBy(f => f.Num).Select(f => SldMesh.Read(f)!).ToArray();
        Assert.Equal([2794, 5748, 6136], meshes.Select(m => m.Elements.Length).ToArray());
        Assert.Equal([4, 4, 7], meshes.Select(m => m.AuxiliaryRecords?.Length ?? 0).ToArray());

        var elements = meshes.SelectMany(m => m.Elements).ToArray();
        var aux = meshes.SelectMany(m => m.AuxiliaryRecords ?? []).ToArray();
        Assert.Equal(14678, elements.Length);
        Assert.Equal(15, aux.Length);
        Assert.Equal(14693, elements.Concat(aux).Select(e => e.Number).Distinct().Count());
        Assert.All(elements, e => Assert.True(e.HasCenter));
        Assert.All(aux, e => Assert.True(e.HasCenter));

        var raftLoads = bundle.AllFoundations.OrderBy(f => f.Num)
            .Select(f => bundle.LoadsByFoundation[f.Id].Single().N)
            .ToArray();
        Assert.InRange(raftLoads[0], 50084.1, 50086.1);
        Assert.InRange(raftLoads[1], 102850.9, 102852.9);
        Assert.InRange(raftLoads[2], 108198.6, 108200.6);
        Assert.InRange(raftLoads.Sum(), 261135.6, 261137.6);

        var exported = PathOf("raft_export.sld");
        sldSvc.ExportSld(site.Id, exported);
        var original = SldReader.Read(realPath).Loads;
        var back = SldReader.Read(exported).Loads;
        Assert.Equal(original.Count, back.Count);
        foreach (var (a, b) in original.Zip(back))
        {
            Assert.Equal(a.Points, b.Points);
            Assert.Equal(a.BaseX, b.BaseX);
            Assert.Equal(a.BaseY, b.BaseY);
            Assert.Equal(a.Pressure, b.Pressure);
            Assert.Equal(a.U3, b.U3);
            Assert.Equal(a.U4, b.U4);
            Assert.Equal(a.Flt3Bits, b.Flt3Bits);
            Assert.Equal(a.U1, b.U1);
            Assert.Equal(a.U2, b.U2);
            Assert.Equal(a.U5, b.U5);
        }
        Assert.True(sw.Elapsed.TotalSeconds < 15.0,
            $"Реальный Ground_Export_Test.sld: read={readMs}ms, save={saveMs}ms, load={loadMs}ms, total={sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void LoadFieldService_GoverningLoadAndSiteInteraction_PersistsAndBuildsAcrossStructures()
    {
        using var db = new DatabaseService(PathOf("load_field.ocs"));
        var proj = new GroundProjectService(db);
        var site = proj.CreateSite("Взаимовлияние");
        var st1 = db.GetGroundStructures(site.Id)[0];
        var st2Id = db.InsertGroundStructure(new GroundStructure { SiteId = site.Id, Num = 2, Name = "Сооружение 2" });

        var f1Id = db.InsertGroundFoundation(new GroundFoundation
        {
            StructureId = st1.Id, Num = 1, Name = "Ф-1", Kind = GroundFoundationKind.Column,
            X = 0, Y = 0, B = 2, L = 2, Fl = 118
        });
        var l1Id = db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = f1Id, Num = 1, Name = "РСН-1", N = 400, InFoot = true });
        var l2Id = db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = f1Id, Num = 2, Name = "РСН-2", N = 800, InFoot = true });

        var f2 = new GroundFoundation
        {
            StructureId = st2Id, Num = 1, Name = "СФ-1", Kind = GroundFoundationKind.Pile,
            X = 10, Y = 0, B = 3, L = 3, Fl = 118
        };
        f2.SetPileGridParams(new GroundPileGridParams { OriginX = 10, OriginY = 0, Nx = 2, Ny = 2, StepX = 1.2, StepY = 1.2, LengthM = 10, SizeA = 0.3, SizeB = 0.3 });
        var f2Id = db.InsertGroundFoundation(f2);
        db.ReplaceGroundPiles(f2Id, PileGridGenerator.Generate(10, 0, 2, 2, 1.2, 1.2, 0, new GroundPile { FoundationId = f2Id, LengthM = 10, SizeA = 0.3, SizeB = 0.3 }));
        db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = f2Id, Num = 1, Name = "РСН-св", N = 1200, InFoot = true, IsGoverning = true });

        var svc = new GroundLoadFieldService(db);
        svc.SetGoverningLoad(f1Id, l1Id);
        var loadsAfter = db.GetGroundFoundationLoads(f1Id);
        Assert.True(loadsAfter.Single(x => x.Id == l1Id).IsGoverning);
        Assert.False(loadsAfter.Single(x => x.Id == l2Id).IsGoverning);

        var field = svc.BuildSiteField(site.Id);
        Assert.Equal(2, field.Foundations.Count);
        Assert.Equal(2, field.AllPatches.Count);
        Assert.Equal(400.0 + 1200.0, field.Summary.TotalForceN, 2);
        Assert.Equal(108.0, field.Foundations.Single(x => x.FoundationId == f2Id).Summary.BaseElevationZ!.Value, 3);
    }
}
