using System.IO;
using System.Text.Json.Nodes;
using OpenCS.Cli;
using OpenCS.Services;
using OpenCS.Services.Limit;
using Xunit;
using Xunit.Abstractions;

namespace OpenCS.Tests;

/// <summary>Стержневой МПР от мастера балки до сохранённого результата и CLI-обмена.</summary>
[Collection("Loc language")]
public sealed class CliLimitFrameTests(ITestOutputHelper output) : IDisposable
{
    readonly string _directory = Path.Combine(Path.GetTempPath(), $"opencs_frame_limit_{Guid.NewGuid():N}");

    [Fact]
    public async Task ReinforcedConcreteBeam_PermanentLoadAndReference_SurviveModelRoundTrip()
    {
        Directory.CreateDirectory(_directory);
        string project = Path.Combine(_directory, "beam.db");
        await Run("new", project);
        await Run("apply", project, Write("section.json", """
            { "format": "opencs-model", "version": 1,
              "materials": [ { "tag": "B25", "catalog": { "concrete": "B25" } },
                             { "tag": "A500", "catalog": { "rebar": "A500" } } ],
              "sections": [{ "tag": "RC",
                "areas": [
                  { "tag": "Concrete", "category": "region", "material": "B25", "diagram": "l2",
                    "polygon": { "outer": [[-150,-250],[150,-250],[150,250],[-150,250]] }, "mesh": { "nx": 12, "ny": 20 } },
                  { "tag": "Rebar", "category": "rebarGroup", "material": "A500", "diagram": "l2", "host": "Concrete",
                    "bars": [[-110,-200,20],[110,-200,20],[-110,200,20],[110,200,20]] } ] }] }
            """));
        await Run("wizard", "beam", project, "--tag", "Beam", "--params", Write("beam.json", """
            { "spans": [4], "supports": [63,63], "meshStepM": 2,
              "section": { "kind": "existing", "tag": "RC" },
              "loadCases": [
                { "tag": "G", "kind": "permanent", "selfWeight": true },
                { "tag": "Q", "kind": "shortTerm", "loads": [{ "span": "all", "q1": 10 }] } ] }
            """));
        await Run("apply", project, Write("limit.json", """
            { "format": "opencs-model", "version": 1, "femAnalyses": [
              { "schema": "Beam", "tag": "limit", "kind": "limitFrame",
                "load": { "loadCase": "Q" }, "permanentLoad": { "loadCase": "G" },
                "frameLimit": { "etaY": 1, "etaZ": 1.1, "plane": "xz" } } ] }
            """));
        string text = await Run("--json", "run", "analysis", project, "limit", "--in-place", "--with-data");
        var data = JsonNode.Parse(text)![0]!["data"]!;
        Assert.True(data["lower"]!.GetValue<double>() > 0);
        Assert.True(data["upper"]!.GetValue<double>() >= data["lower"]!.GetValue<double>());
        Assert.Contains(data["hinges"]!.AsArray(), h => Math.Abs(h!["position"]!["x"]!.GetValue<double>() - 2) < 1e-6);
        // Деформированная ломаная в сохранённом результате: середина пролёта уходит вниз (механизм на работу Q).
        var deformed = data["deformed"]!.AsArray();
        Assert.NotEmpty(deformed);
        var midspan = deformed.SelectMany(el => el!["points"]!.AsArray())
            .Select(p => p!)
            .Where(p => Math.Abs(p["position"]!["x"]!.GetValue<double>() - 2) < 1e-6)
            .ToArray();
        Assert.NotEmpty(midspan);
        Assert.Contains(midspan, p => p["displacement"]!["z"]!.GetValue<double>() < 0);
        Assert.Contains(data["hinges"]!.AsArray(), h => Math.Abs(h!["displacement"]!["z"]!.GetValue<double>()) > 0);

        string file = Path.Combine(_directory, "export.json");
        await Run("export", "model", project, "--to", file, "--only", "femAnalyses");
        var item = JsonNode.Parse(File.ReadAllText(file))!["femAnalyses"]!.AsArray().Single(a => (string?)a!["tag"] == "limit")!;
        Assert.Equal("G", (string?)item["permanentLoad"]!["loadCase"]);
        Assert.Equal(1.1, (double?)item["frameLimit"]!["etaZ"]);
        Assert.Equal("xz", (string?)item["frameLimit"]!["plane"]);
        await Run("apply", project, file);

        using var ctx = HeadlessProjectContext.Open(project, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
        var schema = Assert.Single(ctx.Db.FemSchemas);
        var analysis = schema.Analyses.Single(a => a.Tag == "limit");
        var saved = ctx.Db.GetCalcResultById(analysis.ResultId!.Value)!;
        Assert.NotNull(FemFrameLimitRunner.Current(ctx.Db, analysis, ctx.CalcSettings, saved));
        var node = ctx.Db.GetFemNodes(schema.Id).OrderBy(n => n.X).First();
        int q = schema.LoadCases.Single(c => c.Tag == "Q").Id;
        ctx.Db.SaveFemNodeLoad(new() { SchemaId = schema.Id, LoadCaseId = q, NodeId = node.Id, Fz = -250 });
        Assert.Null(FemFrameLimitRunner.Current(ctx.Db, analysis, ctx.CalcSettings, saved));
    }

    string Write(string name, string json)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllText(path, json);
        return path;
    }

    async Task<string> Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = await CliApp.RunAsync(args, stdout, stderr);
        output.WriteLine(stdout.ToString() + stderr);
        Assert.True(code == CliExitCode.Ok, stdout.ToString() + stderr);
        return stdout.ToString();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
