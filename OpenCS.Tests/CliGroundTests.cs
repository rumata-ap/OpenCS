using System.IO;
using System.Text.Json;
using CSground.Domain;
using CSground.Formats.Sld;
using Microsoft.Data.Sqlite;
using netDxf;
using netDxf.Entities;
using OpenCS.Cli;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Консоль opencs ground: import-sld, list, interpolate, export-sld, import/export-csv, import-dxf.</summary>
[Collection("Loc language")]
public sealed class CliGroundTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_cli_ground_{Guid.NewGuid():N}");

    public CliGroundTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Loc.SetLanguage(null);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(args, stdout, stderr);
        SqliteConnection.ClearAllPools();
        return (code, stdout.ToString(), stderr.ToString());
    }

    string PathOf(string name) => Path.Combine(_dir, name);

    [Fact]
    public async Task GroundCli_EndToEnd_SldListInterpolateExportCsvDxf()
    {
        var project = PathOf("proj.ocs");
        var sldIn = PathOf("in.sld");
        var sldOut = PathOf("out.sld");
        var csvOut = PathOf("iges.csv");
        var dxfIn = PathOf("bores.dxf");

        // Создаём тестовый .sld с 2 скважинами
        var doc = new SoilDocument
        {
            SoilTypes = [new SoilType { Id = 1, Code = "1", Name = "Суглинок", Color = IgePalette.ToColorRef("#8B7355"), E = 1200f, Nu = 0.35f, Gamma = 1.9f, C = 2f, Phi = 18f, LimitPressure = 22f }],
            Drills =
            [
                new Drill { Id = 1, Dw0 = 1, X = 0, Y = 0, ZMouth = 100f, Depth = 10f, Strata = [new DrillStratum { IgeId = 1, AbsoluteZ = 90f, CumulativeDepth = 10f, Thickness = 10f }] },
                new Drill { Id = 2, Dw0 = 2, X = 10, Y = 0, ZMouth = 102f, Depth = 10f, Strata = [new DrillStratum { IgeId = 1, AbsoluteZ = 92f, CumulativeDepth = 10f, Thickness = 10f }] }
            ],
            Loads = [new SoilLoad { Id = 1, Pressure = 15f, ZBase = 98f, BaseX = 5f, BaseY = 0f, Width = 2f, Length = 2f, Points = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)] }]
        };
        SldWriter.Write(doc, sldIn);

        Assert.Equal(CliExitCode.Ok, (await Run("new", project)).Code);

        var imp = await Run("ground", "import-sld", project, sldIn, "--site-name", "Тест", "--json");
        Assert.True(imp.Code == CliExitCode.Ok, imp.Err);

        var list = await Run("ground", "list", project, "--json");
        Assert.True(list.Code == CliExitCode.Ok, list.Err);
        using (var j = JsonDocument.Parse(list.Out))
        {
            Assert.Equal(1, j.RootElement.GetArrayLength());
            Assert.Equal("Тест", j.RootElement[0].GetProperty("name").GetString());
            Assert.Equal(2, j.RootElement[0].GetProperty("boreCount").GetInt32());
        }

        var interp = await Run("ground", "interpolate", project, "--site", "Тест", "--x", "5", "--y", "0", "--json");
        Assert.True(interp.Code == CliExitCode.Ok, interp.Err);
        using (var j = JsonDocument.Parse(interp.Out))
        {
            Assert.Equal(101.0, j.RootElement.GetProperty("zTop").GetDouble(), 3);
        }

        var calc = await Run("ground", "calc", project, "--target", "1", "--kind", "subgrade_field", "--method", "2", "--json");
        Assert.True(calc.Code == CliExitCode.Ok, calc.Err);
        using (var db = new DatabaseService(project))
        {
            var b = GroundSiteBundle.Load(db, 1)!;
            var saved = Assert.Single(b.CalcResults);
            var report = JsonSerializer.Deserialize<CSground.Calculations.Sp22.GroundReport>(saved.ResultJson)!;
            Assert.Equal(2, report.Options.Method);
            Assert.NotEmpty(report.Points);
            Assert.Equal(saved.InputSnapshotJson, GroundCalculationService.Snapshot(b, report.Options));
            b.Bores[0].Wl = 96;
            Assert.NotEqual(saved.InputSnapshotJson, GroundCalculationService.Snapshot(b, report.Options));
            var csv = PathOf("layers.csv");
            GroundCalculationService.Export(report, csv, true);
            Assert.Equal(report.Layers.Length + 1, File.ReadAllLines(csv).Length);
            var fieldDxf = PathOf("field.dxf");
            GroundCalculationService.Export(report, fieldDxf, false);
            Assert.Equal(5 * report.Points.Length, DxfDocument.Load(fieldDxf).Entities.Points.Count());
        }
        SqliteConnection.ClearAllPools();

        // УГВ не сохраняется в SLD, предупреждение должно содержать рекомендацию.
        using (var conn = new SqliteConnection($"Data Source={project}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE ground_bores SET wl = 97";
            cmd.ExecuteNonQuery();
        }
        var expSld = await Run("ground", "export-sld", project, "--site", "1", "--out", sldOut, "--json");
        Assert.True(expSld.Code == CliExitCode.Ok, expSld.Err);
        using (var j = JsonDocument.Parse(expSld.Out))
        {
            var warning = Assert.Single(j.RootElement.GetProperty("warnings").EnumerateArray()).GetString();
            Assert.Contains("*.ocs", warning);
            Assert.Contains(".sld", warning);
        }
        Assert.Equal(2, SldReader.Read(sldOut).Drills.Count);

        var expCsv = await Run("ground", "export-csv", project, "--site", "1", "--kind", "iges", "--out", csvOut, "--json");
        Assert.True(expCsv.Code == CliExitCode.Ok, expCsv.Err);
        Assert.True(File.Exists(csvOut));

        var impCsv = await Run("ground", "import-csv", project, "--site", "1", "--kind", "iges", csvOut, "--json");
        Assert.True(impCsv.Code == CliExitCode.Ok, impCsv.Err);

        var dxf = new DxfDocument();
        dxf.Entities.Add(new Circle(new Vector2(20, 5), 0.3));
        dxf.Entities.Add(new Text("Скв.3", new Vector2(20.4, 5.1), 0.3));
        dxf.Save(dxfIn);

        var impDxf = await Run("ground", "import-dxf", project, "--site", "1", dxfIn, "--json");
        Assert.True(impDxf.Code == CliExitCode.Ok, impDxf.Err);
    }

    [Fact]
    public async Task GroundCli_Pasternak_LiftOff_Iterative_AllFoundations()
    {
        var project = PathOf("site_pasternak.ocs");
        Assert.Equal(CliExitCode.Ok, (await Run("new", project)).Code);

        using (var db = new DatabaseService(project))
        {
            var site = new GroundSite { Num = 1, Name = "Площадка" };
            db.InsertGroundSite(site);
            var ige = new GroundIge { SiteId = site.Id, Num = 1, E = 20, Nu = 0.3, RoII = 18, FiII = 20, CII = 15, GroundTypeIdx = 2 };
            db.InsertGroundIge(ige);
            var bore = new GroundBore { SiteId = site.Id, Num = 1, Name = "Скв.1", X = 0, Y = 0, ZTop = 3 };
            db.InsertGroundBore(bore);
            db.ReplaceGroundBoreLayers(bore.Id, [new GroundBoreLayer { BoreId = bore.Id, SortOrder = 0, IgeId = ige.Id, DepthFrom = 0, DepthTo = 45 }]);
            var st = new GroundStructure { SiteId = site.Id, Num = 1, Name = "Здание" };
            db.InsertGroundStructure(st);
            var f1 = new GroundFoundation { StructureId = st.Id, Num = 1, Name = "Ф1", Fl = 0, B = 2, L = 2, X = -2, Y = 0, H = 0.4 };
            var f2 = new GroundFoundation { StructureId = st.Id, Num = 2, Name = "Ф2", Fl = -3, B = 2, L = 2, X = 2, Y = 0, H = 0.4 };
            db.InsertGroundFoundation(f1);
            db.InsertGroundFoundation(f2);
            db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = f1.Id, Num = 1, Name = "L1", N = 900, My = 450, InFoot = true, IsGoverning = true });
            db.InsertGroundFoundationLoad(new GroundFoundationLoad { FoundationId = f2.Id, Num = 1, Name = "L1", N = 1200, InFoot = true, IsGoverning = true });
        }
        SqliteConnection.ClearAllPools();

        // 1) Совместный расчёт всей площадки (--all-foundations) в режиме Метод 2 с отрывом
        var siteRun = await Run("ground", "calc", project, "--kind", "pasternak", "--all-foundations", "--grid", "8", "--bed-mode", "2", "--json");
        Assert.True(siteRun.Code == CliExitCode.Ok, siteRun.Err);
        int firstCalcId;
        using (var j = JsonDocument.Parse(siteRun.Out))
        {
            Assert.Equal(2, j.RootElement.GetArrayLength());
            firstCalcId = j.RootElement[0].GetProperty("id").GetInt32();
            var coupled0 = j.RootElement[0].GetProperty("report").GetProperty("coupled");
            Assert.True(coupled0.GetProperty("converged").GetBoolean());
            Assert.True(coupled0.GetProperty("coupledSite").GetBoolean());
            Assert.True(coupled0.GetProperty("liftOffEnabled").GetBoolean());
        }

        // 2) Перенос реакций результата с отрывом в СП 22 (subgrade_field --reactions-from)
        var fromReactions = await Run("ground", "calc", project, "--kind", "subgrade_field", "--target", "1", "--reactions-from", firstCalcId.ToString(), "--json");
        Assert.True(fromReactions.Code == CliExitCode.Ok, fromReactions.Err);

        // 3) Одиночный расчёт Методом 3 (КРОСС)
        var m3 = await Run("ground", "calc", project, "--kind", "pasternak", "--target", "2", "--grid", "8", "--bed-mode", "3", "--max-iter", "25", "--tol", "0.002", "--json");
        Assert.True(m3.Code == CliExitCode.Ok, m3.Err);
        using (var j = JsonDocument.Parse(m3.Out))
        {
            var coupled = j.RootElement.GetProperty("report").GetProperty("coupled");
            Assert.Equal(3, coupled.GetProperty("bedMode").GetInt32());
            Assert.True(coupled.GetProperty("converged").GetBoolean());
        }

        // 4) Метод 4 (Шварц / КРОСС, C2 = 0) + Федоровский–Безволев + формула Шашкина
        var m4 = await Run("ground", "calc", project, "--kind", "pasternak", "--target", "2", "--grid", "8",
            "--bed-mode", "4", "--settlement-model", "fb", "--max-iter", "25", "--tol", "0.002", "--json");
        Assert.True(m4.Code == CliExitCode.Ok, m4.Err);
        using (var j = JsonDocument.Parse(m4.Out))
        {
            var coupled = j.RootElement.GetProperty("report").GetProperty("coupled");
            Assert.Equal(4, coupled.GetProperty("bedMode").GetInt32());
            Assert.True(coupled.GetProperty("converged").GetBoolean());
        }

        var sh = await Run("ground", "calc", project, "--kind", "pasternak", "--target", "2", "--grid", "8",
            "--bed-formula", "shashkin", "--json");
        Assert.True(sh.Code == CliExitCode.Ok, sh.Err);
        using (var j = JsonDocument.Parse(sh.Out))
        {
            var dp = j.RootElement.GetProperty("report").GetProperty("coupled").GetProperty("depthProfile");
            Assert.True(dp.GetArrayLength() > 5);
        }
    }
}
