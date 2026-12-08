using System.IO;
using CScore.Fem;
using CScore.Fem.Loads;
using CSlimit.Plates;
using OpenCS.Services.Limit;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>
/// МПР, срез 1, нагрузки: сумма эталонных сил по нормали плиты (по разбивке CSlimit) равна сумме узловых сил сетки того
/// же выражения нагрузки (<see cref="FemLoadCaseNodalForces"/>); нагрузка «на зону» — по своему многоугольнику.
/// </summary>
[Collection("Loc language")]
public sealed class FemPlateLimitLoadsTests(ITestOutputHelper output) : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_limit_loads_{Guid.NewGuid():N}");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    const string Loads = """
        [ { "kind": "uniform", "q": 10 }, { "kind": "point", "x": 2, "y": 3, "f": 20 }, { "kind": "line", "zone": "L", "q": 3 } ]
        """;
    const string Zones = """, "zones": [ { "name": "Z", "kind": "area", "points": [[1, 1], [3, 1], [3, 2], [1, 2]] }, { "name": "L", "kind": "line", "points": [[4, 1], [4, 5]] } ]""";

    static double MeshTotal(PlateLimitModel m) => FemPlateLimitRunner.ReferenceTotal(PlateLimitDiscretizer.Build(m, 0.5));

    /// <summary>Сумма узловых сил сетки и узлов схемы по нормали вниз (−Z), кН.</summary>
    static double NodalTotal(FemLimitSchemaData data)
    {
        var mesh = new FemLoadMeshContext(data.MeshNodes, data.Elements, data.Groups, data.SelfWeight);
        var cases = data.LoadCases.ToDictionary(c => c.Id);
        var r = FemLoadCaseNodalForces.Resolve(data.Terms.Select(t => (cases[t.LoadCaseId], t.Factor)).ToList(), data.ElementLoads, data.MeshNodeLoads, mesh);
        double nodes = data.Terms.Sum(t => t.Factor * data.NodeLoads.Where(l => l.LoadCaseId == t.LoadCaseId).Sum(l => l.Fz));
        return -(r.Forces.Sum(f => f.Fz) + nodes) / 1000;
    }

    [Fact]
    public async Task UniformPointLine_SelfWeight_SumEqualsNodalForces()
    {
        string json = FemPlateLimitBuilderTests.Square("pinned", Zones, loads: Loads).Replace("\"kind\": \"shortTerm\"", "\"kind\": \"shortTerm\", \"selfWeight\": true");
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, json);
        using var _ = db;
        var data = FemLimitSchemaData.Load(db, schema.Id, analysis);
        var input = FemPlateLimitModelBuilder.Build(data, new FemPlateLimitParams());
        var plate = Assert.Single(input.Plates);
        double mpr = MeshTotal(plate.Model), fem = NodalTotal(data);
        output.WriteLine($"МПР {mpr:F6} кН, сетка {fem:F6} кН; площадь {plate.Model.AreaLoads.Count}, линии {plate.Model.LineLoads.Count}, силы {plate.Model.PointLoads.Count}");
        // 10·36 + 20 + 3·4 + γ·t·36 (собственный вес 25 кН/м³ · 0,2 м = 5 кПа)
        Assert.Equal(360 + 20 + 12 + 5 * 36, mpr, 1e-6 * mpr);
        Assert.Equal(fem, mpr, 1e-6 * fem);
        Assert.Null(plate.ReferenceQ);                       // нагрузка не одна равномерная
        Assert.Equal(15, plate.Model.AreaLoads.Where(l => l.Polygon is null).Sum(l => l.Q), 1e-9); // 10 кПа + 5 кПа собственный вес
    }

    [Fact]
    public async Task ZoneLoad_ByItsPolygon_AndFactorApplied()
    {
        string json = FemPlateLimitBuilderTests.Square("pinned", Zones, loads: """[ { "kind": "zone", "zone": "Z", "q": 5 } ]""");
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, json);
        using var _ = db;
        var lc = db.GetFemLoadCases(schema.Id).Single();
        analysis.LoadExpressionJson = new FemLoadExpression
        {
            Mode = FemLoadExpressionMode.Sum, Terms = [new FemLoadTerm { LoadCaseId = lc.Id, Coefficient = 1.5 }],
        }.ToJson();
        var plate = Assert.Single(FemPlateLimitModelBuilder.Build(FemLimitSchemaData.Load(db, schema.Id, analysis), new()).Plates);
        var zone = Assert.Single(plate.Model.AreaLoads);
        Assert.NotNull(zone.Polygon);
        Assert.Equal(7.5, zone.Q, 1e-9);
        Assert.Equal(7.5 * 2, MeshTotal(plate.Model), 1e-6);
    }

    [Fact]
    public async Task UniformOnly_ReferenceQ_AndInPlaneIgnoredWithWarning()
    {
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        using var _ = db;
        var data = FemLimitSchemaData.Load(db, schema.Id, analysis);
        var plate = Assert.Single(FemPlateLimitModelBuilder.Build(data, new()).Plates);
        Assert.Equal(10, plate.ReferenceQ!.Value, 1e-9);
        Assert.Empty(plate.Diagnostics.Where(d => d.Code == "limit_inplane_load_ignored"));

        // Добавочная горизонтальная нагрузка по X на те же пластины: 4 кПа
        var lc = data.LoadCases.Single();
        var horizontal = new FemElementLoad { LoadCaseId = lc.Id, TargetKind = FemLoadTargetKinds.Members, LoadKind = FemElementLoadKinds.Uniform, CoordinateSystem = "global", Axis = "x" };
        horizontal.SetTargetTags(["P1"]);
        horizontal.SetValues([4000]);
        var withX = data with { ElementLoads = [.. data.ElementLoads, horizontal] };
        var plateX = Assert.Single(FemPlateLimitModelBuilder.Build(withX, new()).Plates);
        Assert.Equal(10, plateX.ReferenceQ!.Value, 1e-9);
        var w = Assert.Single(plateX.Diagnostics, d => d.Code == "limit_inplane_load_ignored");
        output.WriteLine(w.Message);
        Assert.Contains("28,6 %", w.Message); // 4 / (10 + 4)
    }
}
