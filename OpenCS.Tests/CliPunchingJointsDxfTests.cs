using System.Text.Json.Nodes;
using CScore;
using OpenCS.Cli;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Консоль: <c>import punching-joints-dxf</c> на тестовом плане.</summary>
[Collection("Loc language")]
public sealed class CliPunchingJointsDxfTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_cli_pjd_{Guid.NewGuid():N}");
    public CliPunchingJointsDxfTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        Loc.SetLanguage(null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(args, stdout, stderr);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return (code, stdout.ToString(), stderr.ToString());
    }

    static async Task<string> Ok(params string[] args)
    {
        var r = await Run(args);
        Assert.True(r.Code == CliExitCode.Ok, r.Err + r.Out);
        return r.Out;
    }

    static string CatalogDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenCS.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "OpenCS.App", "DataSource");
    }

    static readonly string[] Layers =
    [
        "--column-layers", "КР_Колонны", "--wall-layers", "КР_Стены", "--slab-layers", "КР_Плита",
        "--hole-layers", "КР_Отверстия", "--capital-layers", "КР_Капители",
        "--axis-layers", "КР_Оси", "--label-layers", "КР_Оси_Марки", "--level-layers", "КР_Отметки",
    ];

    string[] Import(string project, params string[] extra) =>
        ["import", "punching-joints-dxf", project, PunchingJointDxfImportTests.PlanFile, .. Layers, .. extra];

    [Fact]
    public async Task Пробный_разбор_запись_и_повтор()
    {
        string project = Path.Combine(_dir, "p.db");
        await Ok("new", project);
        Assert.Equal(CliExitCode.Usage, (await Run(Import(project, "--dry-run"))).Code);   // нет бетона

        using (var db = new DatabaseService(project))
            db.AddMaterial(MaterialCatalog.CreateHeavyConcrete("B25", CatalogDirectory())!);

        var dry = JsonNode.Parse(await Ok(Import(project, "--dry-run", "--json")))!.AsArray();
        Assert.Equal(15, dry.Count);
        Assert.Equal(12, dry.Count(n => n!["include"]!.GetValue<bool>()));
        Assert.Contains(dry, n => n!["title"]!.GetValue<string>() == "В/4, +7,200" && Math.Abs(n["rotationDeg"]!.GetValue<double>() - 30) < 1e-6);
        Assert.Empty(JsonNode.Parse(await Ok("list", "punching-joints", project, "--json"))!.AsArray());

        var res = JsonNode.Parse(await Ok(Import(project, "--json")))!;
        Assert.Equal(12, res["created"]!.GetValue<int>());
        Assert.Equal(12, JsonNode.Parse(await Ok("list", "punching-joints", project, "--json"))!.AsArray().Count);
        Assert.Single(JsonNode.Parse(await Ok("list", "grids", project, "--json"))!.AsArray());

        var again = JsonNode.Parse(await Ok(Import(project, "--json", "--on-conflict", "skip")))!;
        Assert.Equal(0, again["created"]!.GetValue<int>());
        Assert.Equal(15, again["skipped"]!.GetValue<int>());

        var text = await Ok(Import(project, "--dry-run", "--h", "0.4"));
        Assert.Contains("колонна 400×600", text);
        Assert.Contains("+y 2,000", text);                       // край 1/В при h = 0,4
    }

    [Fact]
    public async Task Без_слоёв_опор_ошибка()
    {
        string project = Path.Combine(_dir, "p.db");
        await Ok("new", project);
        var r = await Run("import", "punching-joints-dxf", project, PunchingJointDxfImportTests.PlanFile, "--slab-layers", "КР_Плита");
        Assert.Equal(CliExitCode.Usage, r.Code);
        var bad = await Run("import", "punching-joints-dxf", project, PunchingJointDxfImportTests.PlanFile, "--column-layers", "Нет");
        Assert.Equal(CliExitCode.Usage, bad.Code);
    }
}
