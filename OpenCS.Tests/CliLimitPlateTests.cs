using System.IO;
using System.Text.Json.Nodes;
using OpenCS.Cli;
using OpenCS.Utilites;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>Консоль: постановка limitPlate (МПР плит) — apply, run, итог, выгрузка туда-обратно, ошибки полей, describe.</summary>
[Collection("Loc language")]
public sealed class CliLimitPlateTests(ITestOutputHelper output) : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_cli_limit_{Guid.NewGuid():N}");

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

    string Doc(string name, string json)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, json);
        return path;
    }

    async Task<string> Project()
    {
        Loc.SetLanguage("ru-RU");
        var (db, _, _) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        db.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return Path.Combine(_dir, "p.db");
    }

    const string Analysis = """
        { "format": "opencs-model", "version": 1, "femAnalyses": [ { "schema": "Плита", "tag": "МПР", "kind": "limitPlate", "load": { "loadCase": "q" }, "limit": { "h": 0.5 } } ] }
        """;

    [Fact]
    public async Task Apply_Run_Headline_AndRoundTrip()
    {
        string project = await Project();
        var apply = await Run("apply", project, Doc("a.json", Analysis));
        Assert.True(apply.Code == CliExitCode.Ok, apply.Err + apply.Out);

        var run = await Run("run", "analysis", project, "--all", "--in-place");
        output.WriteLine(run.Out + run.Err);
        Assert.True(run.Code == CliExitCode.Ok, run.Err);
        Assert.Contains("Предельная нагрузка 24,2 кПа (λ = 2,42 к эталону), оценка сверху", run.Out);
        Assert.Contains("Плита «P1»: λ = 2,4", run.Out);

        var json = await Run("--json", "run", "analysis", project, "--all", "--in-place", "--with-data");
        var data = JsonNode.Parse(json.Out)!.AsArray()[0]!["data"]!;
        double lambda = data["Plates"]![0]!["Lambda"]!.GetValue<double>();
        Assert.Equal(2.4157, lambda, 3);
        Assert.NotEmpty(data["Plates"]![0]!["Lines"]!.AsArray());

        string e1 = Path.Combine(_dir, "e1.json");
        Assert.Equal(CliExitCode.Ok, (await Run("export", "model", project, "--to", e1, "--only", "femAnalyses")).Code);
        var exported = JsonNode.Parse(File.ReadAllText(e1))!["femAnalyses"]!.AsArray().Single(a => a!["tag"]!.GetValue<string>() == "МПР")!;
        output.WriteLine(exported.ToJsonString());
        Assert.Equal("limitPlate", exported["kind"]!.GetValue<string>());
        Assert.Equal(0.5, exported["limit"]!["h"]!.GetValue<double>());
        Assert.Equal("formulas", exported["limit"]!["moments"]!.GetValue<string>());
        var again = await Run("apply", project, e1);
        Assert.True(again.Code == CliExitCode.Ok, again.Err);
        Assert.DoesNotContain("обновлен", again.Out, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AutoH_YieldLines_AndFieldErrors()
    {
        string project = await Project();
        var ok = await Run("apply", project, Doc("b.json", """
            { "format": "opencs-model", "version": 1, "femAnalyses": [ { "schema": "Плита", "tag": "МПР", "kind": "limitPlate", "load": { "loadCase": "q" },
              "limit": { "h": "auto", "yieldLines": [ [[0, 0], [6, 6]], [[6, 0], [0, 6]] ] } } ] }
            """));
        Assert.True(ok.Code == CliExitCode.Ok, ok.Err);
        var run = await Run("run", "analysis", project, "--all", "--in-place");
        output.WriteLine(run.Out);
        Assert.Contains("по схеме пользователя λ = ", run.Out);

        var bad = await Run("apply", project, Doc("c.json", """
            { "format": "opencs-model", "version": 1, "femAnalyses": [ { "schema": "Плита", "tag": "МПР2", "kind": "limitPlate", "load": { "loadCase": "q" },
              "limit": { "h": 0, "moments": "xxx", "yieldLines": [ [[0, 0]] ], "extra": 1 } } ] }
            """));
        output.WriteLine(bad.Err);
        Assert.NotEqual(CliExitCode.Ok, bad.Code);
        Assert.Contains("limit.h", bad.Err);
        Assert.Contains("limit.moments", bad.Err);
        Assert.Contains("limit.yieldLines[0]", bad.Err);
        Assert.Contains("limit.extra", bad.Err);
    }

    [Fact]
    public async Task Describe_HasLimitPlate()
    {
        Loc.SetLanguage("ru-RU");
        var d = await Run("schema", "femAnalyses");
        Assert.True(d.Code == CliExitCode.Ok, d.Err);
        Assert.Contains("limitPlate", d.Out);
        Assert.Contains("yieldLines", d.Out);
    }
}
