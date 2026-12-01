using System.Text.Json;
using CScore;
using OpenCS.Reporting;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Пересчёт требуемого qsw продавливания в Asw/sw, см²/м: источник Rsw, запись в результат, тексты.</summary>
[Collection("Loc language")]
public sealed class PunchingSwConversionTests
{
    static PunchingTaskParams Task(PunchingReinforcementParams sw, double f = 600) => new()
    {
        Area = new PunchingAreaParams { Shape = "rectangle", Bx = 0.4, By = 0.4 },
        Slab = new PunchingSlabParams { H = 0.2, Ax = 0.04, Ay = 0.03, RbtOverride = 1050 },
        Reinforcement = sw,
        Forces = new PunchingForceParams { F = f }
    };

    [Fact]
    public void Resolve_ManualMaterialEvenDisabled_ElseDefaultClass()
    {
        var rebar = MaterialCatalog.CreateRebar("А400")!;
        rebar.Id = 7;
        var manual = PunchingSwConversion.Resolve(new() { RswOverride = 250_000 }, [rebar], CalcType.C, "A500");
        Assert.Equal(("manual", 250_000.0), (manual.Source, manual.Rsw));
        // Материал выбран, а арматура выключена — Rsw всё равно по материалу.
        var material = PunchingSwConversion.Resolve(new() { Enabled = false, MaterialId = 7 }, [rebar], CalcType.C, "A240");
        Assert.Equal(("material", 280_000.0, rebar.Tag), (material.Source, material.Rsw, material.Label));
        var byDefault = PunchingSwConversion.Resolve(new(), [rebar], CalcType.C, "A500");
        Assert.Equal(("default", 300_000.0, "A500"), (byDefault.Source, byDefault.Rsw, byDefault.Label));
        // Нераспознанный класс — A240.
        Assert.Equal(("A240", 170_000.0), (PunchingSwConversion.Default("B7").Label, PunchingSwConversion.Default("B7").Rsw));
        Assert.Equal(125 / 170_000.0 * 1e4, PunchingSwConversion.AswPerSw(125, 170_000)!.Value, 12);
        Assert.Null(PunchingSwConversion.AswPerSw(null, 170_000));
    }

    [Fact]
    public void Run_WritesRswConvIntoDesign_DefaultClassFromSettings()
    {
        var settings = new CalcSettings { PunchingSwClass = "A400" };
        var calc = new CalcTask { Id = 1, Tag = "Узел", Kind = PunchingRunner.Kind, CalcType = CalcType.C, ParamsJson = Task(new()).ToJson() };
        var result = PunchingRunner.Run(calc, settings, null);
        using var doc = JsonDocument.Parse(result.DataJson);
        var design = doc.RootElement.GetProperty("design");
        Assert.Equal(280_000, design.GetProperty("rsw_conv").GetDouble(), 6);
        Assert.Equal("default", design.GetProperty("rsw_conv_src").GetString());
        Assert.Equal("A400", design.GetProperty("rsw_conv_label").GetString());

        var d = PunchingReportData.Parse(result.DataJson).Design!;
        Assert.True(d.HasAswPerSw);
        Assert.Equal(d.QswReq!.Value / 280_000 * 1e4, d.AswPerSw(d.QswReq)!.Value, 9);
    }

    [Fact]
    public void Batch_RowsAswPerSw_WindowColumnAndReport_OldResultRecomputed()
    {
        Loc.SetLanguage(Loc.Russian);
        var p = new PunchingTaskParams
        {
            Area = new PunchingAreaParams { Shape = "rectangle", Bx = 0.25, By = 0.8 },
            Slab = new PunchingSlabParams { H = 0.2, Ax = 0.04, Ay = 0.03, RbtOverride = 1050 },
            Reinforcement = new PunchingReinforcementParams { Enabled = true, Diameter = 0.006, Count = 2, Step = 0.05, RswOverride = 170_000 }
        };
        var set = new ForceSet
        {
            Id = 4, Kind = "bar", Tag = "РСУ",
            Items =
            [
                new LoadItem { Id = 41, Num = 1, Label = "малое", N = -100, Mx = 0, My = 0 },
                new LoadItem { Id = 42, Num = 2, Label = "эталон", N = -600, Mx = 30, My = 20 },
            ]
        };
        var task = new CalcTask { Id = 8, Tag = "Узел", Kind = PunchingBatchRunner.Kind, CalcType = CalcType.C, ForceSetId = 4, ParamsJson = p.ToJson() };
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"opencs-punch-asw-{Guid.NewGuid():N}.db");
        CalcResult result;
        try
        {
            using var db = new DatabaseService(path);
            db.ForceSets.Add(set);
            result = PunchingBatchRunner.Run(task, CalcSettings.Default, new TaskRunContext { Database = db });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { System.IO.File.Delete(path); } catch (System.IO.IOException) { }
        }

        // JSON строк: Asw/sw = qsw / Rsw (Rsw задачи 170 МПа); строка без подбора — без значения.
        using (var doc = JsonDocument.Parse(result.DataJson))
        {
            var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
            Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("asw_sw_req").ValueKind);
            double q = rows[1].GetProperty("qsw_req").GetDouble();
            Assert.Equal(q / 170_000 * 1e4, rows[1].GetProperty("asw_sw_req").GetDouble(), 9);
        }

        var data = PunchingBatchReportData.Parse(result.DataJson);
        var r2 = data.Rows[1];
        Assert.Equal("—", data.Rows[0].DesignCellText(System.Globalization.CultureInfo.GetCultureInfo("ru-RU")));
        Assert.Equal(r2.AswReq!.Value.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")),
            r2.DesignCellText(System.Globalization.CultureInfo.GetCultureInfo("ru-RU")));

        // Окно: столбец есть, текст как в ведомости МКЭ, сортировка по Asw/sw, подсказка с Rsw.
        var vm = new PunchingBatchResultVM(result, task);
        Assert.True(vm.HasDesignColumn);
        Assert.Equal("—", vm.Rows[0].AswText);
        Assert.Equal(PunchingResultVM.AswText(r2.AswReq), vm.Rows[1].AswText);
        Assert.True(vm.Rows[1].AswValue > vm.Rows[0].AswValue);
        Assert.Contains("Rsw = 170 МПа задано вручную", vm.AswColumnTip);

        // Отчёт: столбец «Asw/sw, см²/м» и пояснение с Rsw.
        var report = new PunchingBatchReportProvider().Build(new ReportContext(task, result));
        var table = report.Blocks.OfType<ReportTable>().First(t => t.Headers.Contains("Asw/sw, см²/м"));
        int col = table.Headers.ToList().IndexOf("Asw/sw, см²/м");
        Assert.Equal(["—", r2.DesignCellText(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))], table.Rows.Select(x => x[col]).ToArray());
        Assert.Contains(report.Blocks.OfType<ReportParagraph>(), x => x.Text.Contains("Asw/sw = qsw / Rsw (8.92), Rsw = 170 МПа задано вручную", StringComparison.Ordinal));

        // Результат до столбца строк: Asw/sw досчитывается по Rsw подбора; без Rsw — qsw в кН/м.
        var node = System.Text.Json.Nodes.JsonNode.Parse(result.DataJson)!;
        foreach (var row in node["rows"]!.AsArray())
            foreach (var key in new[] { "asw_sw_req", "asw_sw_x_req", "asw_sw_y_req" }) row!.AsObject().Remove(key);
        var old = PunchingBatchReportData.Parse(node.ToJsonString());
        Assert.Equal(r2.AswReq!.Value, old.Rows[1].AswReq!.Value, 9);
        node["design"]!.AsObject().Remove("rsw_conv");
        var older = new PunchingBatchResultVM(new CalcResult { TaskKind = result.TaskKind, DataJson = node.ToJsonString() }, task);
        Assert.EndsWith(" кН/м", older.Rows[1].AswText);
    }

    [Fact]
    public void Texts_AswFirst_QswAndRswBeside_OldResultsInKn()
    {
        Loc.SetLanguage(Loc.Russian);
        try
        {
            var d = new PunchingReportDesign("by_calculation", 1.2, "closed", false, 125, null, null, null, null, null,
                null, null, null, null, null, false, false, RswConv: 170_000, RswConvLabel: "A240", RswConvSrc: "default");
            string line = PunchingResultVM.DesignLine(d);
            Assert.Contains("Asw/sw ≥ 7,35 см²/м", line);
            Assert.Contains("qsw ≥ 125 кН/м", line);
            Assert.Contains("Rsw = 170 МПа, A240 — класс по умолчанию из настроек", line);
            string sentence = PunchingReportText.DesignSentence(d);
            Assert.Contains("Asw/sw ≥ 7,35 см²/м", sentence);
            Assert.Contains("Rsw = 170 МПа, A240 — класс по умолчанию из настроек", sentence);

            var old = d with { RswConv = null, RswConvLabel = "", RswConvSrc = "" };
            Assert.Contains("qsw ≥ 125 кН/м", PunchingResultVM.DesignLine(old));
            Assert.DoesNotContain("Asw/sw", PunchingResultVM.DesignLine(old));
        }
        finally { Loc.SetLanguage(Loc.Russian); }
    }
}
