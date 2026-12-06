using System.Text.Json;
using CScore.Fem;
using CScore.Fem.Fields;
using CSfea.CScoreBridge.Structural;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Поля заданных смещений: вход CSfea (заданные перемещения закреплённых узлов), копия схемы.</summary>
public sealed class FemFieldDisplacementServiceTests : IDisposable
{
    readonly List<string> _paths = [];

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in _paths)
            try { File.Delete(path); } catch (IOException) { }
    }

    static FemMeshNode N(string tag, double x, double y) =>
        new() { NodeTag = tag, X = x, Y = y, Z = 0, Origin = FemMember.MeshSourceImported };

    static FemElement Shell(string tag, params int[] nodes) => new()
    {
        ElemTag = tag, ElemType = "shell", LocalAxisAngleDeg = 0, Origin = FemMember.MeshSourceImported,
        NodeIdsJson = JsonSerializer.Serialize(new[] { nodes[0], nodes[1], nodes[3], nodes[2] }),
    };

    sealed record Fixture(DatabaseService Db, FemSchema Schema, FemLoadCase Dead, FemLoadCase Settle);

    /// <summary>Плита из двух КЭ 2×2 м; узлы 1, 4 — шарнир (Z), 5, 6 — защемление; узлы 2, 3 свободны.</summary>
    Fixture Create()
    {
        string path = Path.Combine(Path.GetTempPath(), "opencs_field_disp_" + Guid.NewGuid().ToString("N") + ".db");
        _paths.Add(path);
        var db = new DatabaseService(path);
        var schema = new FemSchema { Tag = "Схема", SourceType = "lira" };
        db.SaveFemSchema(schema);
        db.SaveFemMeshSnapshot(schema.Id,
            [N("1", 0, 0), N("2", 2, 0), N("3", 2, 2), N("4", 0, 2), N("5", 4, 0), N("6", 4, 2)],
            [Shell("1", 1, 2, 3, 4), Shell("2", 2, 5, 6, 3)]);
        db.SaveFemBoundary(schema.Id, FemLoadOrigin.Import("lira"),
            [new FemMeshNodeSupport { NodeTag = "1", Mask = 0b000111 }, new FemMeshNodeSupport { NodeTag = "4", Mask = 0b000100 },
             new FemMeshNodeSupport { NodeTag = "5", Mask = 0b111111 }, new FemMeshNodeSupport { NodeTag = "6", Mask = 0b111111 }],
            [], []);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenCS.sln"))) dir = dir.Parent;
        string catalog = Path.Combine(dir!.FullName, "OpenCS.App", "DataSource");
        var concrete = MaterialCatalog.CreateHeavyConcrete("B25", catalog)!;
        var rebar = MaterialCatalog.CreateRebar("А500С", catalog)!;
        db.AddMaterial(concrete);
        db.AddMaterial(rebar);
        var plate = new CScore.PlateSection { Tag = "Пл200", H = 0.2, ConcreteMaterialId = concrete.Id, RebarMaterialId = rebar.Id };
        db.SavePlateSection(plate);
        db.SaveFemMemberGroup(new FemMemberGroup
        {
            SchemaId = schema.Id, Tag = "Плита", Kind = FemMemberGroup.KindMesh, MemberTagsJson = "[1, 2]", PlateSectionId = plate.Id,
        });
        var dead = new FemLoadCase { SchemaId = schema.Id, Tag = "Пост.", SelfWeightFactor = 1 };
        var settle = new FemLoadCase { SchemaId = schema.Id, Tag = "Осадка" };
        db.SaveFemLoadCase(dead);
        db.SaveFemLoadCase(settle);
        db.LoadAll();
        return new Fixture(db, schema, dead, settle);
    }

    static FemCsfeaSetup Setup(params FemLoadCase[] cases) => new()
    {
        Calc = CScore.CalcType.N,
        Stages = [.. cases.Select(lc => new FemAnalysisStage
        {
            Tag = lc.Tag, LoadFactorStep = 1, MaxLoadFactor = 1,
            LoadExpressionJson = new FemLoadExpression { Mode = FemLoadExpressionMode.Single, LoadCaseIds = [lc.Id] }.ToJson(),
        })],
    };

    static FemField Settlement(int schemaId, int loadCaseId, params (double X, double Y, double Uz, double Ux)[] points) => new()
    {
        SchemaId = schemaId, Name = "Осадка", Quantity = FemFieldQuantities.Displacement, HasZ = false,
        Definition = new FemFieldDefinition
        {
            LoadCaseId = loadCaseId,
            Columns = [new FemFieldColumn("Uz", "uz", "мм", 1e-3), new FemFieldColumn("Ux", "ux", "мм", 1e-3)],
            Settings = new FieldSettings(FieldMethod.Match, MatchTolerance: 0.3),
        },
        Points = [.. points.Select(p => new FieldPoint(new(p.X, p.Y, 0), [p.Uz, p.Ux]))],
    };

    [Fact]
    public void CsfeaInput_FieldGivesPrescribedOnFixedDofs_OfItsLoadCase()
    {
        var f = Create();
        using var db = f.Db;
        // узел 1: uz −10, ux 2 (оба закреплены); узел 4: uz −5, ux 3 (ux свободен); узел 2 (свободен) — мимо
        db.SaveFemField(Settlement(f.Schema.Id, f.Settle.Id, (0, 0, -10, 2), (0, 2, -5, 3), (2, 0, -7, 0)));
        var input = FemCsfeaInputBuilder.Build(db, f.Schema.Id, Setup(f.Dead, f.Settle));
        var k = input.MeshNodeKinematicLoads;
        Assert.Equal(3, k.Count);
        Assert.Contains(new FemMeshNodeKinematicLoad(f.Settle.Id, "1", 3, -0.010), k);
        Assert.Contains(new FemMeshNodeKinematicLoad(f.Settle.Id, "1", 1, 0.002), k);
        Assert.Contains(new FemMeshNodeKinematicLoad(f.Settle.Id, "4", 3, -0.005), k);
        Assert.Contains(input.Diagnostics, d => d.Code == "field_displacement_free_dof" && d.Message.Contains("4"));

        var adapted = FemRcModelAdapter.Adapt(input);
        var model = adapted.Model;
        Assert.True(model.LoadCases.Single(c => c.Id == f.Settle.Id).Prescribed.Count == 3,
            string.Join(" | ", adapted.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Empty(model.LoadCases.Single(c => c.Id == f.Dead.Id).Prescribed);
    }

    [Fact]
    public void CsfeaInput_FieldWithoutLoadCase_Warns_NoLoads_EffectiveIgnoresIt()
    {
        var f = Create();
        using var db = f.Db;
        var field = Settlement(f.Schema.Id, 999, (0, 0, -10, 0));
        db.SaveFemField(field);
        var input = FemCsfeaInputBuilder.Build(db, f.Schema.Id, Setup(f.Dead), sections: false);
        Assert.Empty(input.MeshNodeKinematicLoads);
        Assert.Contains(input.Diagnostics, d => d.Code == "field_load_case_missing" && !d.IsError);
        Assert.DoesNotContain(FemFieldService.Effective(db, f.Schema.Id).Diagnostics, d => d.Code == "field_recomputed");
    }

    [Fact]
    public void LoadContext_KnowsConstrainedNodes()
    {
        var f = Create();
        using var db = f.Db;
        var ctx = FemFieldService.LoadContext(db, f.Schema.Id);
        Assert.Equal(["1", "4", "5", "6"], ctx.Constrained!.Keys.OrderBy(x => x));
        var targets = FemFieldEvaluator.ResolveTargets(Settlement(f.Schema.Id, f.Settle.Id), ctx).Nodes.Select(n => n.Tag);
        Assert.Equal(["1", "4", "5", "6"], targets);
    }

    [Fact]
    public void DuplicateSchema_FieldFollowsItsLoadCase()
    {
        var f = Create();
        using var db = f.Db;
        db.SaveFemField(Settlement(f.Schema.Id, f.Settle.Id, (0, 0, -10, 0)));
        var copy = db.DuplicateFemSchema(f.Schema.Id, "Копия");
        var copiedCase = db.GetFemLoadCases(copy.Id).Single(c => c.Tag == "Осадка");
        Assert.NotEqual(f.Settle.Id, copiedCase.Id);
        Assert.Equal(copiedCase.Id, Assert.Single(db.GetFemFields(copy.Id)).Definition.LoadCaseId);
        Assert.Equal(f.Settle.Id, Assert.Single(db.GetFemFields(f.Schema.Id)).Definition.LoadCaseId);
    }
}
