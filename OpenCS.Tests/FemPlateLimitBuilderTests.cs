using System.Diagnostics;
using System.IO;
using CScore;
using CScore.Fem;
using CSlimit.Geometry;
using CSlimit.Plates;
using OpenCS.Cli;
using OpenCS.Services.Limit;
using OpenCS.Utilites;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>
/// МПР, срез 1: модель CSlimit из схемы мастера плиты (плиты, опоры, колонны, стены, моменты, нагрузки). Каждая проверка
/// сравнивает λ построителя с моделью CSlimit, заданной вручную с теми же моментами, — расхождение означает ошибку перевода.
/// </summary>
[Collection("Loc language")]
public sealed class FemPlateLimitBuilderTests(ITestOutputHelper output) : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_limit_{Guid.NewGuid():N}");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    internal const double H = 0.5;
    const double D = 0.012, Step = 0.2, Cover = 0.03;

    /// <summary>Схема мастера плиты в новом проекте; в сечение плиты — ⌀12/200 в обеих гранях (x крайние, y вторые).</summary>
    internal static async Task<(DatabaseService Db, FemSchema Schema, FemAnalysis Analysis)> Wizard(string dir, string json, bool rebar = true)
    {
        Directory.CreateDirectory(dir);
        string project = Path.Combine(dir, "p.db");
        var w = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(CliExitCode.Ok, await CliApp.RunAsync(["new", project], w, e));
        string p = Path.Combine(dir, "plate.json");
        await File.WriteAllTextAsync(p, json);
        int code = await CliApp.RunAsync(["wizard", "plate", project, "--params", p, "--tag", "Плита"], w, e);
        Assert.True(code == CliExitCode.Ok, e.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var db = new DatabaseService(project);
        db.LoadAll();
        var schema = db.FemSchemas.Single();
        if (rebar)
        {
            double area = Math.PI * D * D / 4 / Step, zx = 0.1 - Cover - D / 2, zy = zx - D;
            foreach (var s in db.PlateSections)
            {
                s.RebarLayers =
                [
                    new PlateRebarLayer { Name = "низ", Asx = area, Asy = area, Zsx = -zx, Zsy = -zy },
                    new PlateRebarLayer { Name = "верх", Asx = area, Asy = area, Zsx = zx, Zsy = zy },
                ];
                db.SavePlateSection(s);
            }
        }
        var lc = db.GetFemLoadCases(schema.Id).OrderBy(c => c.Id).First();
        var analysis = new FemAnalysis
        {
            SchemaId = schema.Id, Tag = "МПР", Kind = FemPlateLimitRunner.AnalysisKind,
            LoadExpressionJson = new FemLoadExpression { Mode = FemLoadExpressionMode.Single, LoadCaseIds = [lc.Id] }.ToJson(),
        };
        return (db, schema, analysis);
    }

    internal static string Square(string sides, string extra = "", double a = 6, string loads = """[ { "kind": "uniform", "q": 10 } ]""") => $$"""
        { "plate": { "kind": "new", "h": 0.2, "concrete": "B20", "rebar": "A500" },
          "contour": { "hull": [[0, 0], [{{a}}, 0], [{{a}}, {{a}}], [0, {{a}}]] },
          "sides": [ { "x1": 0, "y1": 0, "x2": {{a}}, "y2": 0, "support": "{{sides}}" }, { "x1": {{a}}, "y1": 0, "x2": {{a}}, "y2": {{a}}, "support": "{{sides}}" },
                     { "x1": {{a}}, "y1": {{a}}, "x2": 0, "y2": {{a}}, "support": "{{sides}}" }, { "x1": 0, "y1": {{a}}, "x2": 0, "y2": 0, "support": "{{sides}}" } ],
          "meshStepM": 0.5 {{extra}},
          "loadCases": [ { "tag": "q", "kind": "shortTerm", "loads": {{loads}} } ] }
        """;

    internal static FemLimitModelInput Build(DatabaseService db, FemSchema schema, FemAnalysis analysis, FemPlateLimitParams? p = null) =>
        FemPlateLimitModelBuilder.Build(FemLimitSchemaData.Load(db, schema.Id, analysis), p ?? new FemPlateLimitParams());

    static double Solve(PlateLimitModel m)
    {
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(H));
        Assert.True(r.Status == PlateLimitStatus.Ok, $"{r.Status}: {string.Join("; ", r.Messages)}");
        return r.Lambda;
    }

    /// <summary>Моменты плиты в её середине (фон).</summary>
    static PlateMoments MomentsAt(FemLimitPlate plate, Pt p) => plate.Model.MomentField!.At(p);

    static string Diag(FemLimitModelInput input) =>
        string.Join("; ", input.Diagnostics.Concat(input.Plates.SelectMany(p => p.Diagnostics)).Select(d => d.Message));

    /// <summary>Плита мастера без арматуры: одна ошибка с подсказкой задать армирование, без «все предельные моменты
    /// равны нулю» от CSlimit и без пары предупреждений о гранях.</summary>
    [Fact]
    public async Task NoRebar_ErrorSuggestsReinforcement()
    {
        var (db, schema, analysis) = await Wizard(_dir, Square("pinned"), rebar: false);
        using var _ = db;
        var plate = Assert.Single(Build(db, schema, analysis).Plates);
        var d = Assert.Single(plate.Diagnostics);
        Assert.True(d.IsError);
        Assert.Equal("limit_plate_without_rebar", d.Code);
        Assert.Contains("Задайте армирование", d.Message);

        var s = FemPlateLimitRunner.Solve(FemLimitSchemaData.Load(db, schema.Id, analysis), analysis, new FemPlateLimitParams());
        var line = Assert.Single(s.Describe(), l => l.StartsWith("Ошибка:"));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(line, "[Пп]лита «").Count);
    }

    [Fact]
    public async Task SimpleSquare_EdgesSimple_SameAsManualModel()
    {
        var (db, schema, analysis) = await Wizard(_dir, Square("pinned"));
        using var _ = db;
        var sw = Stopwatch.StartNew();
        var input = Build(db, schema, analysis);
        output.WriteLine($"построитель {sw.ElapsedMilliseconds} мс; {Diag(input)}");
        Assert.False(input.HasErrors, Diag(input));
        var plate = Assert.Single(input.Plates);
        Assert.All(plate.Model.Outer.Edges, e => Assert.Equal(EdgeSupport.Simple, e));
        Assert.Equal(10, plate.ReferenceQ!.Value, 1e-9);
        var m = MomentsAt(plate, new Pt(3, 3));
        output.WriteLine($"m = {m}");
        Assert.InRange(m.MxPos, 37.0, 38.5);

        var manual = new PlateLimitModel { Outer = PlateLoop.Rectangle(0, 0, 6, 6, EdgeSupport.Simple), Moments = m, AreaLoads = [new(10)] };
        double a = Solve(plate.Model), b = Solve(manual);
        output.WriteLine($"λ·q: схема {a * 10:F3}, вручную {b * 10:F3} кПа");
        Assert.Equal(b, a, 1e-6 * b);
    }

    [Fact]
    public async Task ClampedSquare_EdgesClamped()
    {
        var (db, schema, analysis) = await Wizard(_dir, Square("fixed"));
        using var _ = db;
        var plate = Assert.Single(Build(db, schema, analysis).Plates);
        Assert.All(plate.Model.Outer.Edges, e => Assert.Equal(EdgeSupport.Clamped, e));
        var manual = new PlateLimitModel { Outer = PlateLoop.Rectangle(0, 0, 6, 6, EdgeSupport.Clamped), Moments = MomentsAt(plate, new(3, 3)), AreaLoads = [new(10)] };
        Assert.Equal(Solve(manual), Solve(plate.Model), 1e-6 * Solve(manual));
    }

    [Fact]
    public async Task BarColumns_TracesAndFreeEdges()
    {
        string cols = """, "columnGroups": [ { "source": "steps", "steps": { "x0": 0, "y0": 0, "stepsX": "6", "stepsY": "6" }, "kind": "bar", "section": { "kind": "rcRectangle", "b": 0.5, "h": 0.5, "concrete": "B25", "rebar": "A500" } } ]""";
        var (db, schema, analysis) = await Wizard(_dir, Square("free", cols));
        using var _ = db;
        var input = Build(db, schema, analysis);
        Assert.False(input.HasErrors, Diag(input));
        var plate = Assert.Single(input.Plates);
        Assert.All(plate.Model.Outer.Edges, e => Assert.Equal(EdgeSupport.Free, e));
        Assert.Equal(4, plate.Model.Columns.Count);
        Assert.All(plate.Model.Columns, c => Assert.Equal(0.0625, Math.Abs(Geom2D.SignedArea(c.Polygon)), 1e-6)); // угловые: четверть 0,5 × 0,5

        var manual = new PlateLimitModel
        {
            Outer = PlateLoop.Rectangle(0, 0, 6, 6, EdgeSupport.Free), Moments = MomentsAt(plate, new(3, 3)), AreaLoads = [new(10)],
            Columns = [ColumnTrace.Rectangle(0, 0, 0.5, 0.5), ColumnTrace.Rectangle(6, 0, 0.5, 0.5), ColumnTrace.Rectangle(0, 6, 0.5, 0.5), ColumnTrace.Rectangle(6, 6, 0.5, 0.5)],
        };
        double a = Solve(plate.Model), b = Solve(manual);
        output.WriteLine($"λ·q: схема {a * 10:F3}, вручную {b * 10:F3} кПа");
        Assert.Equal(b, a, 1e-6 * b);
    }

    [Fact]
    public async Task PointColumns_PointSupports()
    {
        string cols = """, "columnGroups": [ { "source": "steps", "steps": { "x0": 0, "y0": 0, "stepsX": "6", "stepsY": "6" }, "kind": "point", "support": "pinned" } ]""";
        var (db, schema, analysis) = await Wizard(_dir, Square("free", cols));
        using var _ = db;
        var plate = Assert.Single(Build(db, schema, analysis).Plates);
        Assert.Equal(4, plate.Model.PointSupports.Count);
        Assert.Empty(plate.Model.Columns);
    }

    [Fact]
    public async Task InnerWallLine_WallTrace()
    {
        string walls = """, "walls": [ { "kind": "line", "support": "pinned", "lines": [ { "points": [[3, 0], [3, 6]] } ] } ]""";
        var (db, schema, analysis) = await Wizard(_dir, Square("pinned", walls));
        using var _ = db;
        var plate = Assert.Single(Build(db, schema, analysis).Plates);
        var wall = Assert.Single(plate.Model.Walls);
        Assert.Equal(3, wall.A.X, 1e-6);
        Assert.Equal(3, wall.B.X, 1e-6);
        var m = MomentsAt(plate, new(1.5, 3));
        var manual = new PlateLimitModel
        {
            Outer = PlateLoop.Rectangle(0, 0, 6, 6, EdgeSupport.Simple), Moments = m, AreaLoads = [new(10)],
            Walls = [new WallTrace(new(3, 0), new(3, 6))],
        };
        Assert.Equal(Solve(manual), Solve(plate.Model), 1e-6 * Solve(manual));
    }

    [Fact]
    public async Task NoRebar_ZeroMoments_IsError()
    {
        var (db, schema, analysis) = await Wizard(_dir, Square("pinned"), rebar: false);
        using var _ = db;
        var plate = Assert.Single(Build(db, schema, analysis).Plates);
        Assert.Contains(PlateLimitModelValidator.Validate(plate.Model, H), e => e.Contains("равны нулю"));
    }

    [Fact]
    public void Masks_TranslationAndRotation()
    {
        var z = new CScore.Planar.PlanarVector3(0, 0, 1);
        var x = new CScore.Planar.PlanarVector3(1, 0, 0);
        Assert.True(FemPlateLimitModelBuilder.TranslationFixed(0b100, z));
        Assert.False(FemPlateLimitModelBuilder.TranslationFixed(0b011, z));
        Assert.True(FemPlateLimitModelBuilder.RotationFixed(0b001000, x));   // UX — вокруг кромки вдоль X
        Assert.False(FemPlateLimitModelBuilder.RotationFixed(0b010000, x));
    }
}
