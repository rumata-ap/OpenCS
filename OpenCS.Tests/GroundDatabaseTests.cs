using System.IO;
using System.Text.Json;
using OpenCS.Services.Ground;
using OpenCS.ViewModels.Ground;
using CSground.Domain;
using Microsoft.Data.Sqlite;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Проверка миграции v109 → v110, CRUD всех 13 таблиц ground_* и явного каскадного удаления.</summary>
public sealed class GroundDatabaseTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_ground_db_{Guid.NewGuid():N}");

    static readonly string[] GroundTables =
    [
        "ground_sites",
        "ground_iges",
        "ground_bores",
        "ground_bore_layers",
        "ground_sections",
        "ground_structures",
        "ground_pits",
        "ground_planning_vertices",
        "ground_foundations",
        "ground_foundation_loads",
        "ground_piles",
        "ground_calc_results",
        "ground_bearing"
    ];

    public GroundDatabaseTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string PathOf(string name) => Path.Combine(_dir, name);

    static long TableCount(string dbPath, string table)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    static bool TableExists(string dbPath, string table)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$t";
        cmd.Parameters.AddWithValue("$t", table);
        return Convert.ToInt64(cmd.ExecuteScalar()) == 1;
    }

    [Fact]
    public void NewDatabase_HasSchemaVersion119AndAll13GroundTables()
    {
        var dbPath = PathOf("fresh.ocs");
        using (var db = new DatabaseService(dbPath))
        {
            Assert.Equal(119, DatabaseService.SchemaVersion);
            db.LoadAll();
            Assert.Empty(db.GroundSites);
        }

        foreach (var t in GroundTables)
            Assert.True(TableExists(dbPath, t), $"Отсутствует таблица {t}");
    }

    [Fact]
    public void Bearing_HistoryIndependentOfDraftAndSecondGroup()
    {
        string path=PathOf("bearing.ocs");
        int id;
        var variant=Guid.NewGuid();
        var study=new BearingStudy { Structure=4, Members=[7], Stages=[new() { Stage="A",Variant=variant }] };
        using (var db=new DatabaseService(path))
        {
            id=db.InsertGroundSite(new GroundSite { Num=1 });
            db.SaveGeologyVariants(id,[new(variant,"V",[])]);
            db.SaveDeformationCheck(id,"II");
            var site=GroundSiteBundle.Load(db,id)!;
            var run=GroundBearing.Capture(site,study,true);
            db.SaveBearing(id,4,study.Id,true,JsonSerializer.Serialize(run));
            study.Category=3;
            Assert.False(run.Current(site,study));
            db.SaveBearing(id,4,study.Id,false,JsonSerializer.Serialize(GroundBearing.Capture(site,study,false)));
        }
        using (var db=new DatabaseService(path))
        {
            var history=db.BearingHistory(id,4).Select(x=>JsonSerializer.Deserialize<BearingRevision>(x)!).ToArray();
            Assert.Equal(2,history.Length);
            Assert.Null(history[0].Lines);
            Assert.Equal(3,history[0].Restore().Category);
            var prior=history[1];
            Assert.Null(prior.Restore().Category);
            var site=GroundSiteBundle.Load(db,id)!;
            Assert.True(prior.Current(site,prior.Restore()));
            Assert.Equal("II",db.GetDeformationCheck(id));
            Assert.Empty(db.BearingHistory(id,5));
            site.Variants.Clear();
            Assert.False(prior.Current(site,prior.Restore()));
            Assert.Contains("Variant",Assert.Single(GroundBearing.Capture(site,study,true).Lines!).Gaps);
            db.DeleteGroundSite(id);
            Assert.Empty(db.BearingHistory(id,4));
        }
    }

    [Fact]
    public void Bearing_ContactUsesStageAndLayerImmediatelyBelowBase()
    {
        var site=new GroundSiteBundle { Site=new(), FoundationsByStructure={ [4]=[new()
            { Id=7,StructureId=4,X=0,Y=0,B=2,L=2,Fl=10 }] },
            Iges=[new(){Id=1,GroundTypeIdx=2},new(){Id=2,GroundTypeIdx=3}],
            Bores=[new(){Id=1,X=0,Y=0,ZTop=11,Layers=[
                new(){IgeId=1,DepthFrom=0,DepthTo=1},new(){IgeId=2,DepthFrom=1,DepthTo=8}]}] };
        var stage=new BearingStage {Stage="A",Material=BearingMaterial.Sand,Natural=Answer.Yes};
        var study=new BearingStudy { Structure=4,Members=[7],Stages=[stage] };
        string[] Gaps()=>Assert.Single(GroundBearing.Capture(site,study,true).Lines!).Gaps;
        Assert.Contains("SectionConflict",Gaps());
        stage.Natural=Answer.No;
        stage.Variant=Guid.NewGuid();
        site.Variants.Add(new(stage.Variant.Value,"V",[new(GroundWorkKind.Replace,FoundationId:7,
            Top:10,Bottom:9,MaterialId:1)]));
        Assert.DoesNotContain("SectionConflict",Gaps());
        stage.Material=BearingMaterial.SiltySand;
        Assert.Contains("SectionConflict",Gaps());

        // Узкая замена внутри повёрнутого пятна между линиями сетки.
        var f=site.AllFoundations.Single();
        f.L=4;
        f.AlfaDeg=90;
        site.Variants[0]=new(stage.Variant.Value,"V",[new(GroundWorkKind.Replace,
            Outline:[new(1.1,.1),new(1.2,.1),new(1.2,.2),new(1.1,.2)],
            Top:10,Bottom:9,MaterialId:1)]);
        Assert.Contains("SectionMixed",Gaps());
        f.AlfaDeg=0;
        Assert.DoesNotContain("SectionMixed",Gaps());
        site.Variants[0]=new(stage.Variant.Value,"V",[new(GroundWorkKind.Replace,
            Outline:[new(1,-1),new(2,-1),new(2,1),new(1,1)],
            Top:10,Bottom:9,MaterialId:1)]);
        Assert.DoesNotContain("SectionMixed",Gaps()); // Только общая грань.

        stage.Variant=null;
        stage.Natural=Answer.Yes;
        site.Bores.Add(new(){Id=2,X=.75,Y=0,ZTop=11,Layers=[
            new(){IgeId=1,DepthFrom=0,DepthTo=8}]});
        Assert.Contains("SectionMixed",Gaps());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bearing_RequiredCoverageAndExcavationAreLocalToStageAndSupport(bool profile)
    {
        var site=new GroundSiteBundle { Site=new(), FoundationsByStructure={ [4]=[
            new(){ Id=7,StructureId=4,X=0,Y=0,B=2,L=2,Fl=10 },
            new(){ Id=8,StructureId=4,X=5,Y=0,B=2,L=2,Fl=10 }] },
            Iges=[new(){Id=1,GroundTypeIdx=2}] };
        if (profile) site.Bores.Add(new(){Id=1,X=0,Y=0,ZTop=11,Layers=[
            new(){IgeId=1,DepthFrom=0,DepthTo=6}]});
        var key=Guid.NewGuid();
        var study=new BearingStudy { Structure=4,Members=[7,8],Stages=[
            new(){Stage="A",Natural=Answer.Yes},new(){Stage="B",Variant=key,Natural=Answer.No}] };
        var work=new GroundWork(GroundWorkKind.Replace,Top:10,Bottom:9,MaterialId:1,
            Outline:[new(-1,-1),new(.99,-1),new(.99,1),new(-1,1)]) { RequiredIds=[7] };
        site.Variants.Add(new(key,"V",[work]));
        void Check(string? reason)
        {
            var lines=GroundBearing.Capture(site,study,true).Lines!;
            Assert.Equal(4,lines.Length);
            var blocked=Assert.Single(lines,l=>l.Gaps.Contains("SectionError"));
            Assert.Equal(("B",7),(blocked.Stage,blocked.Member));
            Assert.Equal(reason,blocked.Foot!.Issue?.Key);
            if (reason=="GeoContactGap") Assert.Equal(.02,blocked.Foot.Issue!.Gap!.Value,9);
        }
        Check("GeoUncovered");
        site.Variants[0]=new(key,"V",[new(GroundWorkKind.Excavation,Bottom:9.98,
            Outline:[new(.11,.1),new(.12,.1),new(.12,.2),new(.11,.2)])]);
        Check(profile ? "GeoContactGap" : "GroundCalcDepth");
    }

    [Fact]
    public void Bearing_ShallowCenterKeepsObservedSoilSeparateAndFindsLaterGap()
    {
        var site=new GroundSiteBundle { Site=new(), FoundationsByStructure={ [4]=[
            new(){ Id=7,StructureId=4,X=0,Y=0,B=2,L=2,Fl=10 }] },
            Iges=[new(){Id=1,GroundTypeIdx=3},new(){Id=2,GroundTypeIdx=3}],
            Bores=[new(){Id=1,X=0,Y=0,ZTop=11,Layers=[new(){IgeId=1,DepthFrom=0,DepthTo=.5}]},
                new(){Id=2,X=.75,Y=0,ZTop=11,Layers=[new(){IgeId=1,DepthFrom=0,DepthTo=6}]}] };
        var stage=new BearingStage {Stage="A",Material=BearingMaterial.Sand,Natural=Answer.Yes};
        var study=new BearingStudy { Structure=4,Members=[7],Stages=[stage] };
        var line=Assert.Single(GroundBearing.Capture(site,study,true).Lines!);
        Assert.Null(line.Foot!.ContactIge);
        Assert.Equal(1,line.Foot.Fallback!.Ige);
        Assert.Contains("SectionUnknown",line.Gaps);
        Assert.Contains("SectionConflict",line.Gaps);

        site.Bores[0].Layers[0].DepthTo=6;
        stage.Variant=Guid.NewGuid();
        stage.Natural=Answer.No;
        site.Variants.Add(new(stage.Variant.Value,"V",[
            new(GroundWorkKind.Replace,Top:10,Bottom:9,MaterialId:2,
                Outline:[new(-.8,.1),new(-.7,.1),new(-.7,.2),new(-.8,.2)]),
            new(GroundWorkKind.Excavation,Bottom:9.98,
                Outline:[new(.11,.1),new(.12,.1),new(.12,.2),new(.11,.2)])]));
        line=Assert.Single(GroundBearing.Capture(site,study,true).Lines!);
        Assert.Contains("SectionMixed",line.Gaps);
        Assert.Contains("SectionError",line.Gaps);
        Assert.Equal(.115,line.Foot!.Issue!.Point.X,8);
    }

    [Fact]
    public void Bearing_BulkPasteIsAtomicAndReusesPlaceholders()
    {
        var s=new BearingStudy { Members=[1,2],Loads=[new(){Member=1,Phi=31,Complete=Answer.Yes}] };
        var first=new BearingLoad { Member=1,N=12 };
        Assert.Throws<InvalidOperationException>(()=>GroundBearing.Merge(s,[first,first]));
        Assert.Throws<InvalidOperationException>(()=>GroundBearing.Merge(s,[first,new(){Member=3}]));
        Assert.Null(s.Loads[0].N);
        GroundBearing.Merge(s,[first,new(){Member=2,N=17}]);
        Assert.Equal(2,s.Loads.Count);
        Assert.Equal(31,s.Loads[0].Phi);
        Assert.Equal(Answer.Unknown,s.Loads[0].Complete);
        Assert.Throws<InvalidOperationException>(()=>GroundBearing.Merge(s,[first]));
    }

    [Fact]
    public void Bearing_TabularInputRequiresKnownUnitsAndPreservesBlanks()
    {
        const string header="N\tID\tQy\tQx\tMx\tMy\tMz\n";
        var row=Assert.Single(GroundBearing.Parse(header+"200\t7\t0\t99,98\t\t0\t0","A","B"));
        var extended=header.TrimEnd() + "\tA\thA\tP\thP\tu\tDirection\tPhi\tSideSource\n" +
            "300\t7\t0\t110\t0\t0\t0\t10\t0.4\t30\t0,4\t10\t+X\t30\tAP";
        var side=Assert.Single(GroundBearing.Parse(extended,"A","B"));
        Assert.Equal(Motion.PlusX,side.Direction);
        Assert.Equal(30,side.PassiveForce);
        Assert.Equal(.4,side.ActiveHeight);
        Assert.Equal("AP",side.SideSource);
        var justified=GroundBearing.Parse(extended.Replace("SideSource\n","SideSource\tPhiSource\tPhiReason\n")+
            "\tG1\tRGE","A","B");
        var study=new BearingStudy { Members=[7],Loads=[new(){Stage="A",Member=7,Case="B",Complete=Answer.Yes}] };
        GroundBearing.Merge(study,justified);
        var merged=Assert.Single(study.Loads);
        Assert.Equal("G1",merged.PhiSource);
        Assert.Equal("RGE",merged.PhiReason);
        Assert.Equal(Answer.Unknown,merged.Complete);
        Assert.Throws<FormatException>(()=>GroundBearing.Parse(extended.Replace("+X","XYZ"),"A","B"));
        Assert.Null(row.Mx);
        Assert.Equal(99.98,row.Qx);
        Assert.Equal(Answer.Unknown,row.Complete);
        Assert.Throws<FormatException>(()=>GroundBearing.Parse(header.Replace("Qx","Qx kg")+"1","A","B"));
        Assert.Throws<FormatException>(()=>GroundBearing.Parse(header+"NaN\t7\t0\t0\t0\t0\t0","A","B"));
    }

    [Fact]
    public void DeformationCheck_PersistsPerSite()
    {
        string path = PathOf("deformation.ocs");
        int id;
        using (var db = new DatabaseService(path))
        {
            id = db.InsertGroundSite(new GroundSite { Num=1 });
            int other = db.InsertGroundSite(new GroundSite { Num=2 });
            db.SaveDeformationCheck(id, "[]");
            db.SaveDeformationCheck(id, "{}");
            Assert.Null(db.GetDeformationCheck(other));
        }
        using var reopened = new DatabaseService(path);
        Assert.Equal("{}", reopened.GetDeformationCheck(id));
    }

    [Fact]
    public void GeologyVariants_GroupReferencesAreProtected()
    {
        using var db = new DatabaseService(PathOf("group.ocs"));
        int site = db.InsertGroundSite(new GroundSite { Num=1 });
        var group = new WorkGroup(Guid.NewGuid(),"A",new(GroundWorkKind.Fill,MaterialId:3));
        db.SaveGeologyVariants(site,[new(Guid.NewGuid(),"A",[
            group.For(1) with { MaterialId=4 },
            new GroundWork(GroundWorkKind.Fill,MaterialId:4,Outline:[new(0,0),new(1,0),new(1,1)]) { RequiredIds=[2,5] }
        ]) { Draft=true }]);
        Assert.True(db.GetGeologyVariants(site).Single().Draft);
        Assert.True(db.UsedByGeology(ige:3));
        Assert.True(db.UsedByGeology(foundation:5));
        Assert.False(db.UsedByGeology(foundation:3));
    }

    [Fact]
    public void GeologyVariants_ReopenAndSurviveSiteUpdates()
    {
        var path = PathOf("variants.ocs");
        var id = Guid.NewGuid();
        int site;
        using (var db = new DatabaseService(path))
        {
            site = db.InsertGroundSite(new GroundSite { Num = 1 });
            Assert.Empty(db.GetGeologyVariants(site));
            db.SaveGeologyVariants(site,[new(id,"ФОК",[new(GroundWorkKind.Replace,
                Outline:[new(0,0),new(2,0),new(0,2)], Top:162, Bottom:161.55, MaterialId:2, Compaction:.95)])]);
            db.UpdateGroundSite(db.GetGroundSite(site)!);
        }
        using var reopened = new DatabaseService(path);
        var variant = Assert.Single(reopened.GetGeologyVariants(site));
        Assert.Equal(id,variant.Id);
        var work = Assert.Single(variant.Works);
        Assert.True(reopened.UsedByGeology(ige: 2));
        Assert.False(reopened.UsedByGeology(ige: 1));
        Assert.Throws<InvalidOperationException>(() => reopened.DeleteGroundIge(2));
        Assert.Equal(161.55,work.Bottom);
        Assert.Equal(.95,work.Compaction);
        Assert.Equal(2,work.Outline![1].X);
        reopened.SaveGeologyVariants(site,[]);
        Assert.Empty(reopened.GetGeologyVariants(site));
    }

    [Fact]
    public void Pits_ReopenUpdateAndCascade()
    {
        var path = PathOf("pits.ocs");
        GroundPit pit;
        int site;
        using (var db = new DatabaseService(path))
        {
            site = db.InsertGroundSite(new GroundSite { Num = 1 });
            int structure = db.InsertGroundStructure(new GroundStructure { SiteId = site, Num = 1 });
            pit = new(0, structure, "ФОК", true, 160.5, 1.2, 0.75, 5);
            pit = pit with { Id = db.SaveGroundPit(pit) };
        }
        using var reopened = new DatabaseService(path);
        Assert.Equal(pit, Assert.Single(reopened.GetGroundPits(site)));
        reopened.SaveGroundPit(pit with { Design = false });
        Assert.False(Assert.Single(reopened.GetGroundPits(site)).Design);
        reopened.DeleteGroundPit(pit.Id);
        Assert.Empty(reopened.GetGroundPits(site));
        reopened.SaveGroundPit(pit with { Id = 0 });
        reopened.DeleteGroundStructure(pit.StructureId);
        Assert.Equal(0, TableCount(path, "ground_pits"));
    }

    [Fact]
    public void SurveySurfacesAndView_AreIndependentAfterReopen()
    {
        var path = PathOf("survey.ocs");
        int id;
        using (var db = new DatabaseService(path))
        {
            id = new OpenCS.Services.Ground.GroundProjectService(db).CreateSite().Id;
            db.SetSurvey(id, new("natural.pdf", 1, []));
        }
        var view = new TerrainViewSettings(false, true, false, false, true, true, true, false, true);
        using (var db = new DatabaseService(path))
        {
            var site = Assert.Single(GroundTreeBuilder.BuildRoots(db));
            var terrain = Assert.Single(site.Children.OfType<GroundTerrainNode>());
            Assert.Collection(terrain.Children.OfType<GroundTerrainNode>(),
                node => Assert.False(node.Design), node => Assert.True(node.Design));
            var structures = Assert.Single(site.Children.OfType<GroundStructuresFolderNode>());
            var structure = Assert.Single(structures.Children.OfType<GroundStructureTreeNode>());
            Assert.Single(structure.Children.OfType<GroundParametersNode>());
            Assert.Single(structure.Children.OfType<GroundFoundationsFolderNode>());
            Assert.Null(db.GetSurvey(id, design: true));
            db.SetSurvey(id, new("design.pdf", 1, []), design: true);
            db.SetTerrainView(id, view);
        }
        using var reopened = new DatabaseService(path);
        Assert.Equal("natural.pdf", reopened.GetSurvey(id)!.FileName);
        Assert.Equal("design.pdf", reopened.GetSurvey(id, design: true)!.FileName);
        Assert.Equal(view, reopened.GetTerrainView(id));
        reopened.SetSurvey(id, null);
        Assert.Equal("design.pdf", reopened.GetSurvey(id, design: true)!.FileName);
    }

    [Fact]
    public void MigrateFromV109_CreatesAll13GroundTablesPreservingExistingData()
    {
        var dbPath = PathOf("v109.ocs");
        using (var db = new DatabaseService(dbPath))
        {
            db.AddMaterial(new CScore.Material { Tag = "B25", Description = "Тест", E = 30000 });
        }

        // Имитируем БД версии 109 без таблиц ground_*.
        SqliteConnection.ClearAllPools();
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            foreach (var t in GroundTables.Reverse())
            {
                using var drop = conn.CreateCommand();
                drop.CommandText = $"DROP TABLE IF EXISTS {t}";
                drop.ExecuteNonQuery();
            }
            using var ver = conn.CreateCommand();
            ver.CommandText = "INSERT OR REPLACE INTO settings (key, value_json) VALUES ('schema_version', '109')";
            ver.ExecuteNonQuery();
        }

        using (var db = new DatabaseService(dbPath))
        {
            db.LoadAll();
            Assert.Single(db.Materials);
            Assert.Equal("B25", db.Materials[0].Tag);
        }

        foreach (var t in GroundTables)
            Assert.True(TableExists(dbPath, t), $"После миграции v109→v110 отсутствует {t}");
    }

    [Fact]
    public void GroundBoundary_MigratesLegacyRowsAndPersistsOpening()
    {
        var path = PathOf("opening.ocs");
        int sid, id;
        using (var db = new DatabaseService(path))
        {
            sid = db.InsertGroundSite(new GroundSite { Num = 1 });
            id = db.InsertGroundStructure(new GroundStructure { SiteId = sid, Num = 1 });
            db.ReplaceGroundPlanningVertices(id, [new GroundPlanningVertex { Z = 110 }]);
        }
        SqliteConnection.ClearAllPools();
        using (var conn = new SqliteConnection($"Data Source={path}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER TABLE ground_planning_vertices DROP COLUMN ring_index; UPDATE settings SET value_json='110' WHERE key='schema_version'";
            cmd.ExecuteNonQuery();
        }
        using (var db = new DatabaseService(path))
        {
            var old = Assert.Single(StructureVertex.Combine(db.GetGroundPlanningVertices(id)));
            Assert.Equal(110, old.Red);
            Assert.Null(old.Black);
            Assert.Equal(0, old.RingIndex);
            var vertices = new List<StructureVertex>();
            foreach (var (ring, x, y) in new[] { (0,0,0),(0,5,0),(0,5,4),(0,0,4),(1,1,1),(1,2,1),(1,2,2),(1,1,2) })
                vertices.Add(new() { RingIndex = ring, X = x, Y = y, Red = 100 + x, Black = 110 + y });
            db.ReplaceGroundPlanningVertices(id, vertices.SelectMany(v => v.Split()).ToList());
        }
        using var reopened = new DatabaseService(path);
        var rows = StructureVertex.Combine(reopened.GetGroundPlanningVerticesBySite(sid));
        Assert.Equal(8, rows.Count);
        Assert.Equal(8, reopened.GetGroundPlanningCountsBySite(sid)[id]);
        Assert.Equal(19, StructureVertex.Boundary(rows)!.Area);
        Assert.Equal(102, rows[5].Red);
        Assert.Equal(111, rows[5].Black);
        rows[5].X = 7;
        Assert.Null(StructureVertex.Boundary(rows));
    }

    [Theory]
    [InlineData(GroundInterpStrategy.S2)]
    [InlineData(GroundInterpStrategy.S3)]
    [InlineData(GroundInterpStrategy.S2Boundary)]
    [InlineData(GroundInterpStrategy.S3Boundary)]
    public void GroundInterpolationStrategy_RoundTrips(GroundInterpStrategy strategy)
    {
        var path = PathOf("strategy.ocs");
        int id;
        using (var db = new DatabaseService(path))
            id = db.InsertGroundSite(new GroundSite { Num = 1, InterpStrategy = strategy });
        using var reopened = new DatabaseService(path);
        Assert.Equal(strategy, reopened.GetGroundSite(id)!.InterpStrategy);
        Assert.Equal(strategy, Assert.Single(reopened.GetGroundSites()).InterpStrategy);
    }

    [Fact]
    public void FullGroundCrudAndCascadeDelete_WorksWithForeignKeysOff()
    {
        var dbPath = PathOf("crud.ocs");
        int siteId;
        using (var db = new DatabaseService(dbPath))
        {
            var site = new GroundSite { Num = 1, Name = "Площадка 1", InterpStrategy = GroundInterpStrategy.S3, S3Dz = 0.2 };
            siteId = db.InsertGroundSite(site);
            Assert.Single(db.GroundSites);

            var ige = new GroundIge { SiteId = siteId, Num = 1, Code = "ИГЭ-1", RoII = 19.0, E = 12.0, Nu = 0.35, CII = 25.0, FiII = 18.0, R0 = 250.0, Color = "#8B7355" };
            var igeId = db.InsertGroundIge(ige);

            var bore = new GroundBore { SiteId = siteId, Num = 1, Name = "Скв.1", X = 1, Y = 2, ZTop = 120, Wl = 117 };
            var boreId = db.InsertGroundBore(bore);
            db.ReplaceGroundBoreLayers(boreId, [new GroundBoreLayer { IgeId = igeId, DepthFrom = 0, DepthTo = 8 }]);

            db.InsertGroundSection(new GroundSection { SiteId = siteId, Num = 1, Name = "1-1", PointsJson = "[[0,0],[10,0]]", StepM = 2 });

            var st = new GroundStructure { SiteId = siteId, Num = 1, Name = "Сооружение 1", FlexType = 1, Length = 30, Height = 15, NullLevel = 120.5 };
            var stId = db.InsertGroundStructure(st);
            db.ReplaceGroundPlanningVertices(stId, [new GroundPlanningVertex { Kind = GroundPlanningKind.Red, X = 0, Y = 0, Z = 120 }]);

            var f = new GroundFoundation { StructureId = stId, Num = 1, Name = "СФ-1", Kind = GroundFoundationKind.Pile, B = 2, L = 3, Ycf = 22.0 };
            var fId = db.InsertGroundFoundation(f);
            db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = fId, Num = 1, Name = "РСН-1", N = 1200, Mx = 50, Q = 200 });
            db.ReplaceGroundPiles(fId, PileGridGenerator.Generate(0, 0, 2, 2, 1.0, 1.0, 0, new GroundPile { SizeA = 0.3, SizeB = 0.3, LengthM = 12 }));

            db.InsertGroundCalcResult(new GroundCalcResult { SiteId = siteId, TargetType = GroundCalcTargetType.Foundation, TargetId = fId, CalcKind = GroundCalcKind.Sp24Group, Name = "Куст", ResultJson = "{\"ok\":true}" });

            Assert.Single(db.GetGroundIges(siteId));
            Assert.Single(db.GetGroundBores(siteId)[0].Layers);
            Assert.Single(db.GetGroundSections(siteId));
            Assert.Single(db.GetGroundStructures(siteId));
            Assert.Single(db.GetGroundPlanningVertices(stId));
            Assert.Single(db.GetGroundFoundations(stId));
            Assert.Single(db.GetGroundFoundationLoads(fId));
            Assert.Equal(4, db.GetGroundPiles(fId).Count);
            Assert.Single(db.GetGroundCalcResults(siteId));

            db.DeleteGroundSite(siteId);
            Assert.Empty(db.GroundSites);
        }

        SqliteConnection.ClearAllPools();
        foreach (var t in GroundTables)
            Assert.Equal(0, TableCount(dbPath, t));
    }

    [Fact]
    public void CountBoreLayersUsingIge_ReturnsAccurateReferenceCount()
    {
        var dbPath = PathOf("refs.ocs");
        using var db = new DatabaseService(dbPath);
        var siteId = db.InsertGroundSite(new GroundSite { Num = 1, Name = "П-1" });
        var ige1 = db.InsertGroundIge(new GroundIge { SiteId = siteId, Num = 1, Code = "ИГЭ-1" });
        var ige2 = db.InsertGroundIge(new GroundIge { SiteId = siteId, Num = 2, Code = "ИГЭ-2" });
        var boreId = db.InsertGroundBore(new GroundBore { SiteId = siteId, Num = 1, Name = "Скв.1", X = 0, Y = 0, ZTop = 100 });
        db.ReplaceGroundBoreLayers(boreId,
        [
            new GroundBoreLayer { IgeId = ige1, DepthFrom = 0, DepthTo = 3 },
            new GroundBoreLayer { IgeId = ige1, DepthFrom = 3, DepthTo = 5 }
        ]);

        Assert.Equal(2, db.CountBoreLayersUsingIge(ige1));
        Assert.Equal(0, db.CountBoreLayersUsingIge(ige2));
    }
}
