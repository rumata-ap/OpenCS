using System.Diagnostics;
using System.IO;
using CScore;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using OpenCS.Utilites;
using CSlimit.Geometry;
using CSlimit.Plates;
using OpenCS.Services.Limit;
using OpenCS.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>МПР, срез 1: постановка — расчёт плит, сводка, итог словами, отпечаток, линии пользователя; замер «Плита_упругое».</summary>
[Collection("Loc language")]
public sealed class FemPlateLimitRunnerTests(ITestOutputHelper output) : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_limit_run_{Guid.NewGuid():N}");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static FemAnalysis With(FemAnalysis a, FemPlateLimitParams p)
    {
        a.ParamsJson = new FemAnalysisParams { Limit = p }.ToJson();
        return a;
    }

    [Fact]
    public void AutoH_Series()
    {
        Assert.Equal(0.25, FemPlateLimitRunner.AutoH(324));
        Assert.Equal(0.1, FemPlateLimitRunner.AutoH(36));
        Assert.Equal(1.0, FemPlateLimitRunner.AutoH(20_000));
        Assert.Equal(0.05, FemPlateLimitRunner.AutoH(1));
    }

    /// <summary>
    /// «Плита_упругое» из мастера: 18 × 18 м, края свободны, колонны 500 × 500 по осям 0, 6, 12, 18 м (крайние и угловые
    /// обрезаются контуром), 200 мм, ⌀12/200 в обеих гранях, B20, A500, q = 10 кПа. λ — как у ручной модели среза 0 с теми
    /// же моментами (до 0,1 %); построение модели и сводки — не дольше 1 с сверх CSlimit.
    /// </summary>
    [Fact]
    public async Task PlitaUprugoe_FromWizard_SameAsSlice0Model()
    {
        string cols = """, "columnGroups": [ { "source": "steps", "steps": { "x0": 0, "y0": 0, "stepsX": "3×6", "stepsY": "3×6" }, "kind": "bar", "section": { "kind": "rcRectangle", "b": 0.5, "h": 0.5, "concrete": "B25", "rebar": "A500" } } ]""";
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("free", cols, a: 18).Replace("\"meshStepM\": 0.5", "\"meshStepM\": 1"));
        using var _ = db;
        var data = FemLimitSchemaData.Load(db, schema.Id, analysis);
        var p = new FemPlateLimitParams();
        var sw = Stopwatch.StartNew();
        var s = FemPlateLimitRunner.Solve(data, analysis, p);
        sw.Stop();
        var plate = Assert.Single(s.Plates);
        Assert.True(plate.Ok, string.Join("; ", plate.Messages.Concat(s.Errors)));
        double overhead = sw.Elapsed.TotalSeconds - plate.Seconds;
        output.WriteLine($"λ·q = {plate.Lambda * 10:F3} кПа (λ = {plate.Lambda:F4}), h = {plate.H}, {plate.Variant}, переменных {plate.Variables}; " +
            $"CSlimit {plate.Seconds:F2} с, сверх него {overhead:F2} с; линий {plate.Lines.Count}");
        output.WriteLine(s.Headline());
        foreach (var l in plate.Lines.Where(l => l.WorkShare > 0.02))
            output.WriteLine($"  {(l.Sign > 0 ? "снизу" : "сверху")}: {l.Length:F2} м, {l.WorkShare * 100:F1} %, {string.Join(" → ", l.Points.Select(q => $"({q[0]:0.##}; {q[1]:0.##})"))}");
        Assert.Equal(0.25, plate.H);
        Assert.Equal(16, FemPlateLimitModelBuilder.Build(data, p).Plates[0].Model.Columns.Count);
        Assert.True(overhead <= 1.0, $"построение и сводка {overhead:F2} с > 1 с");

        var m = FemPlateLimitModelBuilder.Build(data, p).Plates[0].Model.MomentField!.At(new Pt(9, 3));
        var manual = new PlateLimitModel
        {
            Outer = PlateLoop.Rectangle(0, 0, 18, 18, EdgeSupport.Free), Moments = m, AreaLoads = [new(10)],
            Columns = [.. from x in new[] { 0.0, 6, 12, 18 } from y in new[] { 0.0, 6, 12, 18 } select ColumnTrace.Rectangle(x, y, 0.5, 0.5)],
        };
        var r = PlateLimitSolver.Solve(manual, new PlateLimitOptions(0.25));
        output.WriteLine($"ручная модель среза 0 с теми же m: λ·q = {r.Lambda * 10:F3} кПа; m = {m}");
        Assert.Equal(r.Lambda, plate.Lambda, 1e-3 * r.Lambda);
        Assert.Equal(10 * (324 - 16 * 0.25 + 0), plate.ReferenceTotal, 0.01 * plate.ReferenceTotal); // без площади следов колонн
        Assert.Contains("кПа (λ = ", s.Headline());
        Assert.NotNull(plate.Mechanism);
        Assert.Equal(1, plate.Mechanism!.W.Max(Math.Abs), 1e-9);
    }

    [Fact]
    public async Task Summary_Json_Headline_AndCurrent()
    {
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        using var _ = db;
        With(analysis, new FemPlateLimitParams { H = 0.5 });
        var data = FemLimitSchemaData.Load(db, schema.Id, analysis);
        var s = FemPlateLimitRunner.Solve(data, analysis, FemPlateLimitRunner.Params(analysis));
        var back = FemPlateLimitSummary.Parse(s.ToJson())!;
        Assert.Equal(s.Plates[0].Lambda, back.Plates[0].Lambda);
        Assert.Equal(s.Plates[0].Lines.Count, back.Plates[0].Lines.Count);
        Assert.Equal(s.Headline(), back.Headline());
        output.WriteLine(s.Headline());
        Assert.Matches(@"^Предельная нагрузка \d+,\d кПа \(λ = \d+,\d\d к эталону\), оценка сверху$", s.Headline());

        // неравномерная нагрузка — «× эталонная (ΣP …)»
        back.Plates[0].ReferenceQ = null;
        Assert.Contains("× эталонная (ΣP = 360 кН", back.Headline());

        var result = new CalcResult { TaskKind = FemPlateLimitRunner.TaskKind, TaskTag = analysis.Tag, Status = "ok", DataJson = s.ToJson() };
        db.SaveCalcResult(result);
        analysis.ResultId = result.Id;
        Assert.NotNull(FemPlateLimitRunner.Current(db, analysis, out var first));
        Assert.NotNull(first);
        var lc = db.GetFemLoadCases(schema.Id).Single();
        analysis.LoadExpressionJson = new FemLoadExpression { Mode = FemLoadExpressionMode.Sum, Terms = [new FemLoadTerm { LoadCaseId = lc.Id, Coefficient = 2 }] }.ToJson();
        Assert.Null(FemPlateLimitRunner.Current(db, analysis, out var saved));
        Assert.NotNull(saved);
    }

    [Fact]
    public async Task UserLines_Diagonals_AndNoMechanism()
    {
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        using var _ = db;
        var r = db.GetPlanarRegions(schema.Id).Single();
        SetLines(db, schema, [Uv(r, 0, 0), Uv(r, 6, 6)], [Uv(r, 6, 0), Uv(r, 0, 6)]);
        var p = new FemPlateLimitParams { H = 0.5 };
        var s = FemPlateLimitRunner.Solve(FemLimitSchemaData.Load(db, schema.Id, analysis), analysis, p);
        var plate = s.Plates[0];
        output.WriteLine($"λ {plate.Lambda:F4}, по диагоналям {plate.UserLambda:F4}");
        Assert.NotNull(plate.UserLambda);
        Assert.InRange(plate.UserLambda!.Value, plate.Lambda * (1 - 1e-6), plate.Lambda * 1.05);
        Assert.NotEmpty(plate.UserLines);
        Assert.Contains(s.Describe(), l => l.Contains("по схеме пользователя"));

        // флаг снят — схема пластины не считается
        var off = FemPlateLimitRunner.Solve(FemLimitSchemaData.Load(db, schema.Id, analysis), analysis,
            new FemPlateLimitParams { H = 0.5, UseUserYieldLines = false });
        Assert.Null(off.Plates[0].UserLambda);
        Assert.Null(off.Plates[0].UserMessage);

        SetLines(db, schema, [Uv(r, 2, 3), Uv(r, 4, 3)]);
        var s2 = FemPlateLimitRunner.Solve(FemLimitSchemaData.Load(db, schema.Id, analysis), analysis, p);
        output.WriteLine(s2.Plates[0].UserMessage);
        Assert.Null(s2.Plates[0].UserLambda);
        Assert.StartsWith("По заданным линиям излома плита не может стать механизмом", s2.Plates[0].UserMessage);
    }

    /// <summary>Правка схемы излома пластины меняет отпечаток — сохранённый результат устаревает.</summary>
    [Fact]
    public async Task UserLines_EditInvalidatesResult()
    {
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        using var _db = db;
        With(analysis, new FemPlateLimitParams { H = 0.5 });
        var s = FemPlateLimitRunner.Solve(FemLimitSchemaData.Load(db, schema.Id, analysis), analysis, FemPlateLimitRunner.Params(analysis));
        var result = new CalcResult { TaskKind = FemPlateLimitRunner.TaskKind, TaskTag = analysis.Tag, Status = "ok", DataJson = s.ToJson() };
        db.SaveCalcResult(result);
        analysis.ResultId = result.Id;
        Assert.NotNull(FemPlateLimitRunner.Current(db, analysis, out _));
        var r = db.GetPlanarRegions(schema.Id).Single();
        SetLines(db, schema, [Uv(r, 0, 0), Uv(r, 6, 6)]);
        Assert.Null(FemPlateLimitRunner.Current(db, analysis, out _));
    }

    static void SetLines(DatabaseService db, FemSchema schema, params (double U, double V)[][] lines)
    {
        var region = db.GetPlanarRegions(schema.Id).Single();
        region.YieldLines = [.. lines.Select(l => new YieldLinePolyline
            { Points = [.. l.Select(p => new RebarZonePoint { U = p.U, V = p.V })] })];
        db.UpdatePlanarRegion(region, schema.Id);
    }

    /// <summary>Общая точка плиты (x, y) → оси области (u, v).</summary>
    static (double U, double V) Uv(PlanarRegion r, double x, double y)
    {
        var g = new PlanarVector3(x, y, r.Frame.Origin.Z) - r.Frame.Origin;
        return (g.Dot(r.Frame.LocalX), g.Dot(r.Frame.LocalY));
    }

    [Fact]
    public async Task UnknownPlate_Error()
    {
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        using var _ = db;
        var s = FemPlateLimitRunner.Solve(FemLimitSchemaData.Load(db, schema.Id, analysis), analysis, new FemPlateLimitParams { Plates = ["Нет"] });
        Assert.Contains(s.Errors, e => e.Contains("«Нет» не найдена"));
        Assert.Null(s.Headline());
    }
}
