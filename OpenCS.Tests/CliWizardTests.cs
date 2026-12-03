using System.IO;
using System.Text.Json.Nodes;
using CScore.Fem.Wizards;
using OpenCS.Cli;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Консоль мастеров схем: <c>wizard beam</c> (та же служба, что окно) и <c>describe wizard</c>.</summary>
[Collection("Loc language")]
public sealed class CliWizardTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_cli_wizard_{Guid.NewGuid():N}");
    public CliWizardTests()
    {
        Directory.CreateDirectory(_dir);
        Loc.SetLanguage("ru-RU");
    }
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

    string PathOf(string name) => Path.Combine(_dir, name);

    string Doc(string name, string json)
    {
        string path = PathOf(name);
        File.WriteAllText(path, json);
        return path;
    }

    async Task<string> NewProject()
    {
        string project = PathOf("p.db");
        Assert.Equal(CliExitCode.Ok, (await Run("new", project)).Code);
        return project;
    }

    const string Beam = """
        { "spans": [6, 6], "consoleRight": 1.5,
          "section": { "kind": "rcRectangle", "b": 0.3, "h": 0.5, "concrete": "B25", "rebar": "A500" },
          "loadCases": [
            { "tag": "G", "kind": "permanent", "selfWeight": true },
            { "tag": "Q", "kind": "shortTerm", "loads": [ { "span": "all", "q1": 12 }, { "kind": "point", "span": 2, "x": 2, "fz": 30 } ] } ] }
        """;

    [Fact]
    public async Task WizardBeam_CreatesSchemaWithMesh_AndRuns()
    {
        string project = await NewProject();
        var r = await Run("--json", "wizard", "beam", project, "--params", Doc("beam.json", Beam), "--tag", "Балка", "--run");
        Assert.True(r.Code == CliExitCode.Ok, r.Err);
        var o = JsonNode.Parse(r.Out)!;
        Assert.Equal("Балка", o["schema"]!.GetValue<string>());
        Assert.Equal(5, o["nodes"]!.GetValue<int>());      // 0, 6, 8, 12, 13.5
        Assert.Equal(4, o["members"]!.GetValue<int>());
        Assert.True(o["meshElements"]!.GetValue<int>() > 20);
        Assert.Equal("ok", o["status"]!.GetValue<string>());
        Assert.Contains("Линейный", (await Run("list", "analyses", project)).Out);
    }

    [Fact]
    public async Task WizardBeam_SameAsService()
    {
        string project = await NewProject();
        var cli = await Run("wizard", "beam", project, "--params", Doc("b.json", Beam), "--tag", "CLI");
        Assert.True(cli.Code == CliExitCode.Ok, cli.Err);
        using (var ctx = HeadlessProjectContext.Open(project, new TestLog(), new RecordingNotifier(), new RecordingBusyHost()))
        {
            var r = await FemWizardAuthoring.CreateBeamAsync(ctx, FemWizardJson.Read<BeamWizardParams>(Beam), "Служба", false,
                null, CancellationToken.None);
            Assert.True(r.Ok);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var ex = await Run("export", "model", project, "--to", PathOf("e.json"), "--only", "femSchemas");
        Assert.True(ex.Code == CliExitCode.Ok, ex.Err);
        var schemas = JsonNode.Parse(File.ReadAllText(PathOf("e.json")))!["femSchemas"]!.AsArray();
        string Body(string tag)
        {
            var s = schemas.Single(x => x!["tag"]!.GetValue<string>() == tag)!.DeepClone().AsObject();
            s.Remove("tag");
            return s.ToJsonString();
        }
        Assert.Equal(Body("CLI"), Body("Служба"));
    }

    [Fact]
    public async Task WizardBeam_FieldErrors_UsageAndNothingWritten()
    {
        string project = await NewProject();
        var r = await Run("wizard", "beam", project, "--params", Doc("bad.json", """{ "spans": [0], "loadCases": [] }"""));
        Assert.Equal(CliExitCode.Usage, r.Code);
        Assert.Contains("spans[0]", r.Err);
        Assert.Contains("loadCases", r.Err);
        Assert.Empty(JsonNode.Parse((await Run("--json", "list", "schemas", project)).Out)!.AsArray());

        var broken = await Run("wizard", "beam", project, "--params", Doc("broken.json", """{ "spanz": [6] }"""));
        Assert.Equal(CliExitCode.Usage, broken.Code);
        Assert.Contains("spanz", broken.Err);
    }

    [Fact]
    public async Task DescribeWizard_ListAndBeamWithExample()
    {
        var list = await Run("describe", "wizard");
        Assert.Equal(CliExitCode.Ok, list.Code);
        Assert.Contains("beam", list.Out);

        var beam = await Run("--json", "describe", "wizard", "beam");
        Assert.Equal(CliExitCode.Ok, beam.Code);
        var o = JsonNode.Parse(beam.Out)!;
        var names = o["params"]![0]!["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToList();
        Assert.Contains("spans", names);
        Assert.Contains("loadCases", names);
        // Образец читается обратно как параметры и проходит проверку ядра.
        var sample = FemWizardJson.Read<BeamWizardParams>(o["example"]!.ToJsonString());
        Assert.Empty(BeamWizardValidator.Validate(sample));

        var text = await Run("describe", "wizard", "beam");
        Assert.Contains("loadCases[].loads[].q1", text.Out);
        Assert.Equal(CliExitCode.Usage, (await Run("describe", "wizard", "dome")).Code);
    }

    const string Truss = """
        { "outline": "gable", "lattice": "triangularPosts", "span": 18, "panels": 6, "height": 1.2, "ridgeHeight": 2.4,
          "chords": { "kind": "rcRectangle", "b": 0.3, "h": 0.3, "concrete": "B30", "rebar": "A500" },
          "web": { "kind": "rcRectangle", "b": 0.2, "h": 0.2, "concrete": "B30", "rebar": "A500" },
          "loadCases": [ { "tag": "S", "kind": "snow", "loads": [ { "kind": "distributed", "q": 6 } ] } ] }
        """;

    [Fact]
    public async Task WizardTruss_CreatesSchema_AndRuns()
    {
        string project = await NewProject();
        var r = await Run("--json", "wizard", "truss", project, "--params", Doc("truss.json", Truss), "--tag", "Ферма", "--run");
        Assert.True(r.Code == CliExitCode.Ok, r.Err);
        var o = JsonNode.Parse(r.Out)!;
        Assert.Equal(14, o["nodes"]!.GetValue<int>());
        Assert.Equal(25, o["members"]!.GetValue<int>());
        Assert.Equal("ok", o["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task DescribeWizard_ShowsTruss()
    {
        Assert.Contains("truss", (await Run("describe", "wizard")).Out);
        var json = await Run("--json", "describe", "wizard", "truss");
        var sample = FemWizardJson.Read<TrussWizardParams>(JsonNode.Parse(json.Out)!["example"]!.ToJsonString());
        Assert.Empty(TrussWizardValidator.Validate(sample));
        Assert.Contains("loadCases[].loads[].toNodes", (await Run("describe", "wizard", "truss")).Out);
    }

    const string Plate = """
        { "contour": { "hull": [[0, 0], [6, 0], [6, 4], [0, 4]] }, "meshStepM": 1,
          "sides": [ { "x1": 0, "y1": 0, "x2": 6, "y2": 0 }, { "x1": 6, "y1": 0, "x2": 6, "y2": 4 }, { "x1": 0, "y1": 4, "x2": 0, "y2": 0 } ],
          "plate": { "kind": "new", "h": 0.18, "concrete": "B25", "rebar": "A500" },
          "loadCases": [ { "tag": "q", "loads": [ { "q": 5 }, { "kind": "point", "x": 3, "y": 2, "f": 10 } ] } ] }
        """;

    [Fact]
    public async Task WizardPlate_CreatesSchema_AndRuns()
    {
        string project = await NewProject();
        var r = await Run("--json", "wizard", "plate", project, "--params", Doc("plate.json", Plate), "--tag", "Плита", "--run");
        Assert.True(r.Code == CliExitCode.Ok, r.Err);
        var o = JsonNode.Parse(r.Out)!;
        Assert.Equal(3, o["nodes"]!.GetValue<int>());   // опорные вершины A, B + точка силы
        Assert.Equal(1, o["members"]!.GetValue<int>());
        Assert.True(o["meshElements"]!.GetValue<int>() >= 24);
        Assert.Equal("ok", o["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task WizardPlate_FieldErrors_AndDescribe()
    {
        string project = await NewProject();
        var bad = await Run("wizard", "plate", project, "--params", Doc("bad.json",
            """{ "contour": { "hull": [] }, "loadCases": [ { "tag": "q" } ] }"""));
        Assert.Equal(CliExitCode.Usage, bad.Code);
        Assert.Contains("contour.hull:", bad.Err);
        Assert.Empty(JsonNode.Parse((await Run("--json", "list", "schemas", project)).Out)!.AsArray());

        Assert.Contains("plate", (await Run("describe", "wizard")).Out);
        var json = await Run("--json", "describe", "wizard", "plate");
        var sample = FemWizardJson.Read<PlateWizardParams>(JsonNode.Parse(json.Out)!["example"]!.ToJsonString());
        Assert.Empty(PlateWizardValidator.Validate(sample));
        Assert.Contains("contour.hull", (await Run("describe", "wizard", "plate")).Out);
    }

    const string Frame = """
        { "spans": [6, 4], "storeys": [4, 3], "consoleRight": 1.5, "joints": "pinned",
          "columns": { "kind": "rcRectangle", "b": 0.4, "h": 0.4, "concrete": "B25", "rebar": "A500" },
          "beams": { "kind": "rcRectangle", "b": 0.3, "h": 0.6, "concrete": "B25", "rebar": "A500" },
          "loadCases": [
            { "tag": "Q", "kind": "shortTerm", "loads": [ { "q": 10 } ] },
            { "tag": "W", "kind": "wind", "loads": [ { "kind": "node", "storey": "all", "axis": 1, "fx": 5 } ] } ] }
        """;

    [Fact]
    public async Task WizardFrame_CreatesSchema_AndRuns()
    {
        string project = await NewProject();
        var r = await Run("--json", "wizard", "frame", project, "--params", Doc("frame.json", Frame), "--tag", "Рама", "--run");
        Assert.True(r.Code == CliExitCode.Ok, r.Err);
        var o = JsonNode.Parse(r.Out)!;
        Assert.Equal("Рама", o["schema"]!.GetValue<string>());
        Assert.Equal(11, o["nodes"]!.GetValue<int>());
        Assert.Equal(12, o["members"]!.GetValue<int>());
        Assert.Equal(2, o["loadCases"]!.GetValue<int>());
        Assert.Equal(2, o["sectionsCreated"]!.AsArray().Count);
        Assert.Equal("ok", o["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task DescribeWizard_ListsFrame_AndShowsItsFields()
    {
        Assert.Contains("frame", (await Run("describe", "wizard")).Out);
        var json = await Run("--json", "describe", "wizard", "frame");
        Assert.Equal(CliExitCode.Ok, json.Code);
        var sample = FemWizardJson.Read<FrameWizardParams>(JsonNode.Parse(json.Out)!["example"]!.ToJsonString());
        Assert.Empty(FrameWizardValidator.Validate(sample));
        var text = await Run("describe", "wizard", "frame");
        Assert.Contains("storeys", text.Out);
        Assert.Contains("joints", text.Out);
        Assert.Contains("loadCases[].loads[].axis", text.Out);
    }
}
