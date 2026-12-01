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
