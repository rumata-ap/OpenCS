using System.Text.Json.Nodes;
using OpenCS.Cli;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Консоль: узлы продавливания.</summary>
[Collection("Loc language")]
public sealed class PunchingJointCliTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_cli_pj_{Guid.NewGuid():N}");
    public PunchingJointCliTests() => Directory.CreateDirectory(_dir);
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

    static DatabaseService Open(string project)
    {
        var db = new DatabaseService(project);
        db.LoadAll();
        return db;
    }

    static async Task<JsonArray> Joints(string project) =>
        JsonNode.Parse(await Ok("list", "punching-joints", project, "--json"))!.AsArray();

    [Fact]
    public async Task AddListTaskDelete_AndExtract()
    {
        string project = Path.Combine(_dir, "p.db");
        string geom = Path.Combine(_dir, "g.json");
        File.WriteAllText(geom, """{"area":{"shape":"circle","d":0.5},"slab":{"h":0.25,"rbtOverride":1050},"mu":0.007}""");
        await Ok("new", project);
        await Ok("add", "grid", project, "--name", "С1", "--x-steps", "6;6", "--y-steps", "6", "--levels", "7,2");

        // Ошибки ввода — код использования.
        Assert.Equal(CliExitCode.Usage, (await Run("add", "punching-joint", project, "--geometry", geom, "--axes", "Б,3")).Code);
        Assert.Equal(CliExitCode.Usage, (await Run("add", "punching-joint", project, "--geometry", geom, "--grid", "С1", "--axes", "1,2")).Code);
        Assert.Equal(CliExitCode.Usage, (await Run("add", "punching-joint", project, "--geometry", geom, "--grid", "С1", "--axes", "Б,9")).Code);

        await Ok("add", "punching-joint", project, "--geometry", geom, "--grid", "С1", "--axes", "Б,3", "--level", "+7,200");
        var j = (await Joints(project)).Single()!;
        Assert.Equal("Б/3, +7,200", j["position"]!.GetValue<string>());
        Assert.Equal("Б", j["axis1"]!.GetValue<string>());
        int id = j["id"]!.GetValue<int>();

        Assert.Equal(CliExitCode.Usage, (await Run("add", "tasks", project, "--kind", "steel_check", "--joint", id.ToString())).Code);
        await Ok("add", "tasks", project, "--kind", "punching", "--tag", "П1", "--params", """{"forces":{"f":300}}""", "--joint", id.ToString());
        Assert.Equal(1, (await Joints(project)).Single()!["tasks"]!.GetValue<int>());
        using (var db = Open(project))
            Assert.Equal(id, PunchingTaskParams.Parse(db.CalcTasks.Single().ParamsJson).JointId);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        Assert.Contains("1", await Ok("delete", "punching-joint", project, id.ToString()));
        Assert.Empty(await Joints(project));
        using (var db = Open(project))
        {
            var p = PunchingTaskParams.Parse(db.CalcTasks.Single().ParamsJson);
            Assert.Null(p.JointId);
            Assert.Equal(("circle", 0.5, 0.007), (p.Area.Shape, p.Area.D, p.Options.Mu!.Value));
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // «Вынести в узел» обратно: задача снова ссылается на узел.
        await Ok("extract", "punching-joint", project, "--task", "П1");
        var back = (await Joints(project)).Single()!;
        Assert.Equal("П1", back["name"]!.GetValue<string>());
        Assert.Equal(1, back["tasks"]!.GetValue<int>());
        Assert.Equal(CliExitCode.Usage, (await Run("extract", "punching-joint", project, "--task", "П1")).Code);
    }

    /// <summary>У узлов без имени (импорт DXF) — ссылка подписью положения: полной или одной парой осей.</summary>
    [Fact]
    public async Task TaskJoint_ByPositionLabel()
    {
        string project = Path.Combine(_dir, "p.db");
        string geom = Path.Combine(_dir, "g.json");
        File.WriteAllText(geom, """{"area":{"shape":"circle","d":0.5},"slab":{"h":0.25,"rbtOverride":1050},"mu":0.007}""");
        await Ok("new", project);
        await Ok("add", "grid", project, "--name", "С1", "--x-steps", "6;6", "--y-steps", "6", "--levels", "3,6;7,2");
        await Ok("add", "punching-joint", project, "--geometry", geom, "--grid", "С1", "--axes", "Б,3", "--level", "+3,600");
        await Ok("add", "punching-joint", project, "--geometry", geom, "--grid", "С1", "--axes", "Б,3", "--level", "+7,200");
        await Ok("add", "punching-joint", project, "--geometry", geom, "--grid", "С1", "--axes", "А,1", "--level", "+7,200");
        var joints = await Joints(project);
        int Id(string position) => joints.Single(j => j!["position"]!.GetValue<string>() == position)!["id"]!.GetValue<int>();

        const string forces = """{"forces":{"f":300}}""";
        await Ok("add", "tasks", project, "--kind", "punching", "--tag", "П1", "--params", forces, "--joint", "Б/3, +7,200");
        await Ok("add", "tasks", project, "--kind", "punching", "--tag", "П2", "--params", forces, "--joint", "б/3,+3.600");
        await Ok("add", "tasks", project, "--kind", "punching", "--tag", "П3", "--params", forces, "--joint", "А/1");
        var amb = await Run("add", "tasks", project, "--kind", "punching", "--tag", "П4", "--params", forces, "--joint", "Б/3");
        Assert.Equal(CliExitCode.Usage, amb.Code);
        Assert.Contains("Б/3, +3,600", amb.Err + amb.Out);
        Assert.Equal(CliExitCode.Usage, (await Run("add", "tasks", project, "--kind", "punching", "--params", forces, "--joint", "Г/9")).Code);

        using var db = Open(project);
        int JointOf(string tag) => PunchingTaskParams.Parse(db.CalcTasks.Single(t => t.Tag == tag).ParamsJson).JointId!.Value;
        Assert.Equal(Id("Б/3, +7,200"), JointOf("П1"));
        Assert.Equal(Id("Б/3, +3,600"), JointOf("П2"));
        Assert.Equal(Id("А/1, +7,200"), JointOf("П3"));
        Assert.Equal(3, db.CalcTasks.Count);
    }
}
