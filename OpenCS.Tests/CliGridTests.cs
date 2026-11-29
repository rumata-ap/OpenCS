using System.IO;
using System.Text.Json.Nodes;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using OpenCS.Cli;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Консоль: сетки осей.</summary>
[Collection("Loc language")]
public sealed class CliGridTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_cli_grid_{Guid.NewGuid():N}");
    public CliGridTests() => Directory.CreateDirectory(_dir);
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

    static async Task Ok(params string[] args)
    {
        var r = await Run(args);
        Assert.True(r.Code == CliExitCode.Ok, r.Err);
    }

    static async Task<JsonArray> Grids(string project) =>
        JsonNode.Parse((await Run("list", "grids", project, "--json")).Out)!.AsArray();

    [Fact]
    public async Task AddCopyImportDxfDelete()
    {
        string project = Path.Combine(_dir, "p.db");
        await Ok("new", project);
        await Ok("add", "grid", project, "--name", "К1", "--x-steps", "2*6", "--y-steps", "5", "--levels", "0;3,3;6,6");
        var grid = (await Grids(project)).Single()!;
        Assert.Equal(5, grid["axes"]!.AsArray().Count);
        Assert.Equal(3, grid["levels"]!.AsArray().Count);
        Assert.Equal(CliExitCode.Usage, (await Run("add", "grid", project, "--name", "К1")).Code);

        using (var db = new DatabaseService(project))
            db.SaveFemSchema(new CScore.Fem.FemSchema { Tag = "С1" });
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await Ok("copy", "grid", project, "--name", "К1", "--to-schema", "С1");
        var copied = JsonNode.Parse((await Run("list", "grids", project, "--schema", "С1", "--json")).Out)!.AsArray();
        Assert.Equal(5, copied.Single()!["axes"]!.AsArray().Count);
        Assert.Equal(CliExitCode.Usage, (await Run("copy", "grid", project, "--name", "К1", "--to-schema", "С1")).Code);
        await Ok("copy", "grid", project, "--name", "К1", "--to-schema", "С1", "--replace");
        await Ok("delete", "grid", project, "--schema", "С1", "--name", "К1");

        var dxf = new DxfDocument();
        var axes = new Layer("A");
        dxf.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(0, 6000, 0)) { Layer = axes });
        dxf.Entities.Add(new Line(new Vector3(0, 0, 0), new Vector3(6000, 0, 0)) { Layer = axes });
        string file = Path.Combine(_dir, "axes.dxf");
        Assert.True(dxf.Save(file));
        await Ok("import", "grid-dxf", project, file, "--name", "Из чертежа", "--axis-layers", "A", "--units", "mm");
        Assert.Equal(2, (await Grids(project))[1]!["axes"]!.AsArray().Count);
        Assert.Equal(CliExitCode.Usage,
            (await Run("import", "grid-dxf", project, file, "--name", "Х", "--axis-layers", "Нет", "--units", "mm")).Code);

        await Ok("delete", "grid", project, "--name", "Из чертежа");
        Assert.Single(await Grids(project));
    }
}
