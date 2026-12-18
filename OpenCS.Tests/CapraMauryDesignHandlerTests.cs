using System.Text.Json;
using CScore;
using CScore.ShellSimpl;
using OpenCS.Tasks;
using OpenCS.Reporting;
using OpenCS.Reporting.Pandoc;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Задачи подбора сеток Капри-Мори: <see cref="CapraMauryDesignUlsHandler"/> и пакет.</summary>
public sealed class CapraMauryDesignHandlerTests
{
    static string TempPath() => Path.Combine(Path.GetTempPath(), $"capri_design_{Guid.NewGuid():N}.db");
    static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    static (Material concrete, Material rebar) MakeMaterials()
    {
        MaterialChars Concrete(CalcType calc) => new(calc)
        {
            Type = MatType.Concrete, E = 30_000_000.0, Fc = -14_500.0, Ft = 1_050.0,
            Ec0 = -0.002, Ec1 = -0.6 * 14_500.0 / 30_000_000.0, Ec2 = -0.0035,
            Ec1Red = -0.0015, Et0 = 0.0001, Et1 = 0.6 * 1_050.0 / 30_000_000.0, Et2 = 0.00015, Et1Red = 0.00008,
        };
        MaterialChars Rebar(CalcType calc) => new(calc)
        {
            Type = MatType.ReSteelF, E = 200_000_000.0, Fc = -435_000.0, Ft = 435_000.0, Ec2 = -0.025, Et2 = 0.025,
        };
        var concrete = new Material { Id = 1, Num = 1, Type = MatType.Concrete, E = 30_000_000.0 };
        concrete.MaterialChars = [Concrete(CalcType.C), Concrete(CalcType.CL), Concrete(CalcType.N), Concrete(CalcType.NL)];
        var rebar = new Material { Id = 2, Num = 2, Type = MatType.ReSteelF, E = 200_000_000.0 };
        rebar.MaterialChars = [Rebar(CalcType.C), Rebar(CalcType.CL), Rebar(CalcType.N), Rebar(CalcType.NL)];
        return (concrete, rebar);
    }

    static DatabaseService Seed(string path)
    {
        var database = new DatabaseService(path);
        var (concrete, rebar) = MakeMaterials();
        database.Materials.Add(concrete);
        database.Materials.Add(rebar);
        var section = new PlateSection { Id = 7, H = 0.2, ConcreteMaterialId = 1, RebarMaterialId = 2, ConcreteDiagramType = DiagrammType.L3 };
        // Площади сечения в подборе не используются — только привязки рядов.
        section.RebarLayers.Add(new PlateRebarLayer { Name = "низ", Asx = 0.0, Asy = 0.0, Zsx = -0.07, Zsy = -0.07, InputMode = "direct" });
        section.RebarLayers.Add(new PlateRebarLayer { Name = "верх", Asx = 0.0, Asy = 0.0, Zsx = 0.07, Zsy = 0.07, InputMode = "direct" });
        database.PlateSections.Add(section);
        database.ForceSets.Add(new ForceSet
        {
            Id = 9, Kind = "shell", Tag = "РСУ",
            ShellItems =
            [
                new ShellLoadItem { Num = 1, Label = "т.1", Mx = 30.0, My = 10.0, Mxy = 8.0 },
                new ShellLoadItem { Num = 2, Label = "т.2", Mx = -25.0, My = 15.0, Mxy = -12.0 },
                new ShellLoadItem { Num = 3, Label = "т.3", Mx = 5.0, My = 35.0 },
            ],
        });
        return database;
    }

    [Theory]
    [InlineData("shell_simpl_capri_design_uls")]
    [InlineData("shell_simpl_capri_design_uls_batch")]
    [InlineData("shell_simpl_capri_uls")]
    [InlineData("shell_simpl_capri_uls_batch")]
    public async Task ExcludingShearRetainsForcesAndRemovesShearFailure(string kind)
    {
        using var db = Seed(":memory:");
        var ctx = new TaskRunContext { Database = db };
        foreach (var layer in db.PlateSections.Single().RebarLayers)
            layer.Asx = layer.Asy = 0.0015;
        db.ForceSets.Single().ShellItems[0].Qx = 900;
        ITaskHandler handler = kind switch
        {
            "shell_simpl_capri_design_uls" => new CapraMauryDesignUlsHandler(),
            "shell_simpl_capri_design_uls_batch" => new CapraMauryDesignUlsBatchHandler(),
            "shell_simpl_capri_uls" => new ShellSimplCapriUlsHandler(),
            _ => new ShellSimplCapriUlsBatchHandler()
        };
        bool batch = kind.EndsWith("_batch"), design = kind.Contains("design");
        foreach (bool skip in new[] { false, true })
        {
            var task = new CalcTask { Id = 7, Kind = kind, CalcType = CalcType.C, SectionId = 7, ForceSetId = batch ? 9 : 0,
                ParamsJson = JsonSerializer.Serialize(new ShellSimplParams { IgnoreShear = skip, Mx = 30, My = 10, Mxy = 8, Qx = 900 }) };
            var result = handler.Run(task, null!, new LoadItem(), CalcSettings.Default, ctx);
            Assert.True(result.Status != "error", result.DataJson);
            using var json = JsonDocument.Parse(result.DataJson);
            var root = json.RootElement;
            if (design && batch)
            {
                var data = root.Deserialize<CapraMauryDesignBatchData>()!;
                Assert.Equal(skip, data.IgnoreShear);
                Assert.Equal(900, data.Rows[0].Qx);
                Assert.Equal(skip, data.Rows[0].Feasible);
                if (skip) Assert.Null(data.EnvelopeAsw);
            }
            else if (design)
            {
                Assert.Equal(900, root.GetProperty("forces").GetProperty("qx").GetDouble());
                Assert.Equal(skip, root.GetProperty("shear").ValueKind == JsonValueKind.Null);
                Assert.Equal(skip ? "ok" : "partial", result.Status);
            }
            else
            {
                var detail = (batch ? root.GetProperty("governing_detail") : root).Deserialize<ShellSimplSolver.SolveResult>()!;
                Assert.Equal(skip, detail.Forces.IgnoreShear);
                Assert.Equal(skip, detail.Shear == null);
                Assert.Equal(skip, detail.EtaMax <= 1);
                if (!batch) Assert.Equal(900, detail.Forces.Qx);
                else Assert.Equal(skip, root.GetProperty("rows")[0].GetProperty("eta_q").ValueKind == JsonValueKind.Null);
            }
            var doc = ReportProviderRegistry.CreateDefault().Resolve(task).Build(new(task, result));
            Assert.NotEmpty(doc.Blocks.OfType<ReportTable>());
            Assert.Equal(skip, doc.Blocks.OfType<ReportWarning>().Any(w => w.Text.Contains("Qx")));
            if (skip) Assert.DoesNotContain(doc.Blocks.OfType<ReportCalculationStep>(), s => s.StepId.StartsWith("cm-q"));
            if (Environment.GetEnvironmentVariable("OPENCS_CM_SHEAR_SAMPLES") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, kind+(skip ? "_no_q" : "_with_q"));
                var service = new ReportExportService(pandocExporter: new PandocReportExporter(
                    runtimeBaseDirectory: Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../OpenCS/bin/Debug/net10.0-windows"))));
                foreach (string ext in new[] { ".html", ".pdf", ".docx" }) await service.ExportAsync(doc, path+ext);
            }
        }
    }

    [Fact]
    public void Single_DesignsBothMeshes()
    {
        string path = TempPath();
        try
        {
            using var database = Seed(path);
            var task = new CalcTask
            {
                Id = 1, Kind = "shell_simpl_capri_design_uls", CalcType = CalcType.C, SectionId = 7,
                ParamsJson = JsonSerializer.Serialize(new ShellSimplParams { Mx = 30.0, My = 10.0, Mxy = 8.0, StripModel = "ndm" }),
            };
            var result = new CapraMauryDesignUlsHandler().Run(task, null!, new LoadItem(), CalcSettings.Default,
                new TaskRunContext { Database = database });

            Assert.True(result.Status == "ok", $"status={result.Status}, data={result.DataJson}");
            using var doc = JsonDocument.Parse(result.DataJson);
            var design = doc.RootElement.GetProperty("design");
            Assert.True(design.GetProperty("Top").GetProperty("Asx").GetDouble() > 0.0);
            Assert.True(design.GetProperty("Top").GetProperty("Asy").GetDouble() > 0.0);
            Assert.Equal(18, design.GetProperty("Facets").GetArrayLength());
            Assert.Equal(0.07, doc.RootElement.GetProperty("z_top").GetDouble(), 9);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Batch_RowsAndEnvelope()
    {
        string path = TempPath();
        try
        {
            using var database = Seed(path);
            var task = new CalcTask
            {
                Id = 2, Kind = "shell_simpl_capri_design_uls_batch", CalcType = CalcType.C, SectionId = 7, ForceSetId = 9,
                ParamsJson = JsonSerializer.Serialize(new ShellSimplParams { StripModel = "ndm" }),
            };
            var result = new CapraMauryDesignUlsBatchHandler().Run(task, null!, new LoadItem(), CalcSettings.Default,
                new TaskRunContext { Database = database });

            Assert.True(result.Status == "ok", $"status={result.Status}, data={result.DataJson}");
            var data = JsonSerializer.Deserialize<CapraMauryDesignBatchData>(result.DataJson)!;
            Assert.Equal(3, data.Total);
            Assert.Equal(3, data.Feasible);
            Assert.Equal(4, data.Envelope.Count);

            // Огибающая — максимум каждой компоненты по строкам, с управляющей строкой.
            var topY = data.Envelope.Single(e => e.Component == "top_y");
            Assert.Equal(data.Rows.Max(r => r.TopAsy), topY.As);
            Assert.Equal(data.Rows.MaxBy(r => r.TopAsy)!.Num, topY.Num);
            Assert.Equal(3, topY.Num);
            var botX = data.Envelope.Single(e => e.Component == "bot_x");
            Assert.Equal(2, botX.Num);

            // Строка пакета совпадает с одиночным подбором тех же усилий.
            var ctx = CapraMauryDesignSolver.CreateUls(database.PlateSections.Single(), database.Materials.First(m => m.Id == 1), database.Materials.First(m => m.Id == 2), CalcType.C);
            var single = CapraMauryDesignSolver.DesignUls(ctx, 0, 0, 0, -25.0, 15.0, -12.0);
            Assert.Equal(single.Bottom.Asx, data.Rows[1].BotAsx, 12);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void SingleSls_DesignsForCrackWidth()
    {
        string path = TempPath();
        try
        {
            using var database = Seed(path);
            var task = new CalcTask
            {
                Id = 3, Kind = "shell_simpl_capri_design_sls", CalcType = CalcType.N, SectionId = 7,
                ParamsJson = JsonSerializer.Serialize(new ShellSimplParams { Mx = 30.0, My = 10.0, Mxy = 8.0, AcrcLimMm = 0.2 }),
            };
            var result = new CapraMauryDesignSlsHandler().Run(task, null!, new LoadItem(), CalcSettings.Default,
                new TaskRunContext { Database = database });

            Assert.True(result.Status == "ok", $"status={result.Status}, data={result.DataJson}");
            using var doc = JsonDocument.Parse(result.DataJson);
            var design = doc.RootElement.GetProperty("design");
            Assert.Equal("sls", design.GetProperty("Limit").GetString());
            Assert.Equal(0.2, design.GetProperty("AcrcLimMm").GetDouble());
            Assert.True(design.GetProperty("Top").GetProperty("Asx").GetDouble() > 0.0);
            foreach (var f in design.GetProperty("Facets").EnumerateArray())
                Assert.True(f.GetProperty("AcrcMm").GetDouble() <= 0.2 + 1e-9);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void BatchSls_RowsAndEnvelope()
    {
        string path = TempPath();
        try
        {
            using var database = Seed(path);
            var task = new CalcTask
            {
                Id = 4, Kind = "shell_simpl_capri_design_sls_batch", CalcType = CalcType.N, SectionId = 7, ForceSetId = 9,
                ParamsJson = JsonSerializer.Serialize(new ShellSimplParams { AcrcLimMm = 0.3 }),
            };
            var result = new CapraMauryDesignSlsBatchHandler().Run(task, null!, new LoadItem(), CalcSettings.Default,
                new TaskRunContext { Database = database });

            Assert.True(result.Status == "ok", $"status={result.Status}, data={result.DataJson}");
            var data = JsonSerializer.Deserialize<CapraMauryDesignBatchData>(result.DataJson)!;
            Assert.Equal("sls", data.Limit);
            Assert.Equal(0.3, data.AcrcLimMm);
            Assert.Equal(3, data.Feasible);

            var plate = database.PlateSections.Single();
            var ctx = CapraMauryDesignSolver.CreateSls(plate, database.Materials.First(m => m.Id == 1), database.Materials.First(m => m.Id == 2), 0.3);
            var single = CapraMauryDesignSolver.DesignSls(ctx, 0, 0, 0, -25.0, 15.0, -12.0);
            Assert.Equal(single.Bottom.Asx, data.Rows[1].BotAsx, 12);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Single_WithShear_AddsShearBlock_OnlyForUls()
    {
        string path = TempPath();
        try
        {
            using var database = Seed(path);
            var p = new ShellSimplParams { Mx = 30.0, My = 10.0, Mxy = 8.0, Qx = 150.0, Qy = 0.0, StripModel = "ndm" };
            var uls = new CapraMauryDesignUlsHandler().Run(
                new CalcTask { Id = 5, Kind = "shell_simpl_capri_design_uls", CalcType = CalcType.C, SectionId = 7, ParamsJson = JsonSerializer.Serialize(p) },
                null!, new LoadItem(), CalcSettings.Default, new TaskRunContext { Database = database });

            Assert.True(uls.Status == "ok", $"status={uls.Status}, data={uls.DataJson}");
            using var doc = JsonDocument.Parse(uls.DataJson);
            var shear = doc.RootElement.GetProperty("shear");
            // h0 = 0,17 м, Qb1 = 0,5·1050·0,17 = 89,25 кН/м < 150 — нужны хомуты по (8.62).
            Assert.Equal(150.0, shear.GetProperty("Q0").GetDouble(), 9);
            Assert.Equal((150.0 - 89.25) / 0.17, shear.GetProperty("QswRequired").GetDouble(), 6);
            Assert.True(shear.GetProperty("AswPerSw").GetDouble() > 0.0);
            Assert.Equal(150.0, doc.RootElement.GetProperty("forces").GetProperty("qx").GetDouble());

            var sls = new CapraMauryDesignSlsHandler().Run(
                new CalcTask { Id = 6, Kind = "shell_simpl_capri_design_sls", CalcType = CalcType.N, SectionId = 7, ParamsJson = JsonSerializer.Serialize(p) },
                null!, new LoadItem(), CalcSettings.Default, new TaskRunContext { Database = database });
            using var slsDoc = JsonDocument.Parse(sls.DataJson);
            Assert.Equal(JsonValueKind.Null, slsDoc.RootElement.GetProperty("shear").ValueKind);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Batch_WithShear_RowsAndAswEnvelope()
    {
        string path = TempPath();
        try
        {
            using var database = Seed(path);
            var rows = database.ForceSets.Single().ShellItems;
            rows[0].Qx = 60.0;                     // < Qb1 — хомуты не нужны
            rows[1].Qy = 150.0;                    // нужны
            rows[2].Qx = 900.0;                    // > φb1·Rb·b·h0 = 739,5 — (8.55) не выполняется
            var task = new CalcTask
            {
                Id = 7, Kind = "shell_simpl_capri_design_uls_batch", CalcType = CalcType.C, SectionId = 7, ForceSetId = 9,
                ParamsJson = JsonSerializer.Serialize(new ShellSimplParams { StripModel = "ndm" }),
            };
            var result = new CapraMauryDesignUlsBatchHandler().Run(task, null!, new LoadItem(), CalcSettings.Default,
                new TaskRunContext { Database = database });

            Assert.Equal("not_passed", result.Status);   // строка 3 не подобрана — «не проходит»
            var data = JsonSerializer.Deserialize<CapraMauryDesignBatchData>(result.DataJson)!;
            Assert.Equal(0.0, data.Rows[0].AswPerSw);
            Assert.True(data.Rows[1].AswPerSw > 0.0);
            Assert.Equal(150.0, data.Rows[1].Qy);
            Assert.False(data.Rows[2].Feasible);
            Assert.Contains("(8.55)", data.Rows[2].Diagnostics);
            Assert.Equal(2, data.Feasible);
            Assert.NotNull(data.EnvelopeAsw);
            Assert.Equal(2, data.EnvelopeAsw!.Num);
            Assert.Equal(data.Rows[1].AswPerSw, data.EnvelopeAsw.As);
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Run_WithoutDatabase_ReturnsError()
    {
        var task = new CalcTask { Id = 1, Kind = "shell_simpl_capri_design_uls", CalcType = CalcType.C };
        Assert.Equal("error", new CapraMauryDesignUlsHandler().Run(task, null!, new LoadItem(), CalcSettings.Default).Status);
        Assert.Equal("error", new CapraMauryDesignUlsBatchHandler().Run(task, null!, new LoadItem(), CalcSettings.Default).Status);
    }

    [Fact]
    public void KindsAreRegistered()
    {
        Assert.Contains("shell_simpl_capri_design_uls", TaskRunner.KindList);
        Assert.Contains("shell_simpl_capri_design_uls_batch", TaskRunner.KindList);
        Assert.Equal(OpenCS.ViewModels.CalcTaskGroups.Uls, OpenCS.ViewModels.CalcTaskGroups.Classify("shell_simpl_capri_design_uls_batch"));
        Assert.True(CalcTaskForceHelper.UsesDummyForceItem(new CalcTask { Kind = "shell_simpl_capri_design_uls" }));
        Assert.Contains("shell_simpl_capri_design_sls", TaskRunner.KindList);
        Assert.Contains("shell_simpl_capri_design_sls_batch", TaskRunner.KindList);
        Assert.Equal(OpenCS.ViewModels.CalcTaskGroups.Sls, OpenCS.ViewModels.CalcTaskGroups.Classify("shell_simpl_capri_design_sls"));
        Assert.Equal(OpenCS.ViewModels.CalcTaskGroups.Sls, OpenCS.ViewModels.CalcTaskGroups.Classify("shell_simpl_capri_design_sls_batch"));
        Assert.True(CalcTaskForceHelper.UsesDummyForceItem(new CalcTask { Kind = "shell_simpl_capri_design_sls_batch" }));
    }
}
