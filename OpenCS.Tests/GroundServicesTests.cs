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
}
