using CScore;
using OpenCS.Reporting;
using Xunit;

namespace OpenCS.Reporting.Tests;

/// <summary>Проверки отчёта по раскрытию нормальных трещин.</summary>
public sealed class CrackWidthReportProviderTests
{
    const string CrackWidthJson = """
        {"N":0,"Mx_long":-50,"Mx_total":-60,"My_long":0,"My_total":0,
         "Mx_long_input":-50,"Mx_total_input":-60,"My_long_input":0,"My_total_input":0,
         "cracked":true,"acrc_long":0.2305,"acrc_short":0.2738,
         "acrc_ult_long":0.3,"acrc_ult_short":0.4,"passed_long":true,"passed_short":true,
         "Mcrc":27.5,"Mx_crc":-27.5,"My_crc":0,"crc_converged":true,
         "eps_max_tension":0.00014963,"eps_tension_limit":0.00015,
         "h0":258,"sigma_s":237.31,"sigma_s_crc":130.99,"sigma_s_crc2":130.99,
         "psi_s":0.6937,"psi_s2":0.7309,"acrc1":0.2305,"acrc2":0.208,"acrc3":0.1646,
         "ls":400,"ds_eq":14,"As_tens":9.2363,"Abt":1483.5,
         "e0":0.00043942,"ky":-0.00691811,"kz":-0,"plane_converged":true,
         "acrc_by_rebar":[
         {"x":-533,"y":-108,"psi_s":0.6937,"acrc_long_mm":0.2305,"psi_s2":0.7309,"acrc_short_mm":0.2738},
         {"x":-319.8,"y":-108,"psi_s":0.6937,"acrc_long_mm":0.2305,"psi_s2":0.7309,"acrc_short_mm":0.2738},
         {"x":-106.6,"y":-108,"psi_s":0.6937,"acrc_long_mm":0.2305,"psi_s2":0.7309,"acrc_short_mm":0.2738},
         {"x":106.6,"y":-108,"psi_s":0.6937,"acrc_long_mm":0.2305,"psi_s2":0.7309,"acrc_short_mm":0.2738},
         {"x":319.8,"y":-108,"psi_s":0.6937,"acrc_long_mm":0.2305,"psi_s2":0.7309,"acrc_short_mm":0.2738},
         {"x":533,"y":-108,"psi_s":0.6937,"acrc_long_mm":0.2305,"psi_s2":0.7309,"acrc_short_mm":0.2738}],
         "eta":null}
        """;

    [Fact]
    public void Parse_ReadsMixedUnitsAndAllSixRebars()
    {
        var data = CrackWidthReportData.Parse(CrackWidthJson);
        Assert.Equal(-50, data.MxLong);
        Assert.Equal(-60, data.MxTotalInput);
        Assert.True(data.Cracked);
        Assert.Equal(0.2305, data.AcrcLong);
        Assert.Equal(0.2738, data.AcrcShort);
        Assert.Equal(258, data.H0);
        Assert.Equal(9.2363, data.AsTens);
        Assert.Equal(400, data.Ls);
        Assert.Equal(6, data.AcrcByRebar.Count);
        Assert.Equal(-533, data.AcrcByRebar[0].X);
        Assert.Null(data.Eta);
        Assert.Null(data.Prestress);
    }

    [Fact]
    public void Provider_BuildsWidthReportWithNeutralPsiBranch()
    {
        var provider = new CrackWidthReportProvider();
        var task = new CalcTask { Id = 33, Kind = "crack_width", Tag = "Сечение 16", CalcType = CalcType.N };
        var result = new CalcResult { TaskId = task.Id, TaskKind = task.Kind, DataJson = CrackWidthJson };
        var document = provider.Build(new ReportContext(task, result));
        var formulas = document.Blocks.OfType<ReportCalculationStep>().ToList();
        var references = formulas.Select(x => x.Reference.Replace("СП 63 ", "")).ToList();

        Assert.Contains("Расчёт по раскрытию нормальных трещин", document.Title);
        Assert.Contains("(8.128)", references);
        Assert.Contains("(8.136)", references);
        Assert.Contains("(8.137)", references);
        Assert.Contains("(8.161)", references);
        Assert.Contains(document.Blocks.OfType<ReportParagraph>(), x => x.Text.Contains("метод", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(document.Blocks.OfType<ReportTable>(), table =>
            table.Rows.SelectMany(row => row).Any(cell => cell.Contains("0.2305")));
        Assert.Equal(2, document.Blocks.OfType<ReportCalculationStep>().Count(x => x.Reference.Contains("8.118")));
        var rebarTable = Assert.Single(document.Blocks.OfType<ReportTable>(),
            table => table.Headers.Contains("a_crc,long, мм"));
        Assert.Equal(6, rebarTable.Rows.Count);
        var image = Assert.Single(provider.DescribeImages(task, result));
        Assert.Equal(ReportImageMode.Strain, image.Mode);
        Assert.Equal(CalcType.N, image.Calc);
        _ = new HtmlReportRenderer().Render(document);
    }

    [Fact]
    public void Provider_HandlesNoCracksAndFailedChecks()
    {
        var task = new CalcTask { Kind = "crack_width", CalcType = CalcType.N };
        var conflict = CrackWidthJson.Replace("\"cracked\":true", "\"cracked\":false");
        var inconsistent = new CalcResult { TaskKind = task.Kind, DataJson = conflict };
        var provider = new CrackWidthReportProvider();
        Assert.Empty(provider.DescribeImages(task, inconsistent));
        var report = provider.Build(new ReportContext(task, inconsistent));
        Assert.Contains(report.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("Mcrc"));
        Assert.DoesNotContain(documentBlock(report), p => p.Contains("не образуются"));
        var noCracks = conflict.Replace("\"Mcrc\":27.5", "\"Mcrc\":70");
        var noCracksDocument = new CrackWidthReportProvider().Build(new ReportContext(task,
            new CalcResult { TaskKind = task.Kind, DataJson = noCracks }));
        Assert.Contains(documentBlock(noCracksDocument), x =>
            x.Contains("трещины не образуются", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(noCracksDocument.Blocks.OfType<ReportCalculationStep>(), x => x.Reference.Contains("(8.128)"));

        var failed = CrackWidthJson
            .Replace("\"passed_long\":true", "\"passed_long\":false")
            .Replace("\"passed_short\":true", "\"passed_short\":false");
        var warnings = new CrackWidthReportProvider().Build(new ReportContext(task,
            new CalcResult { TaskKind = task.Kind, DataJson = failed }))
            .Blocks.OfType<ReportWarning>().Where(x => x.Text.Contains("раскрытия")).ToList();
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void WidthTrace_UsesFullLoadStressForSecondComponent()
    {
        var task = new CalcTask { Kind = "crack_width" };
        var json = CrackWidthJson.Replace("\"sigma_s\":237.31", "\"sigma_s\":237.31,\"sigma_s_total\":350");
        var doc = new CrackWidthReportProvider().Build(new ReportContext(task, new CalcResult { DataJson = json }));
        var steps = doc.Blocks.OfType<ReportCalculationStep>().ToDictionary(s => s.StepId);
        Assert.Contains("350", steps["normal-opening-2"].Substitution.Source);
        Assert.Contains("237.31", steps["normal-opening-1"].Substitution.Source);
        Assert.Equal("l_s=400", steps["normal-bounds"].Result.Source);
        Assert.Empty(doc.Blocks.OfType<ReportFormula>());
    }

    [Fact]
    public void FullLoadFailure_DoesNotClaimExcessWidth()
    {
        var task = new CalcTask { Kind = "crack_width" };
        var json = CrackWidthJson.Replace("\"cracked\":true", "\"cracked\":true,\"total_converged\":false")
            .Replace("\"passed_short\":true", "\"passed_short\":false");
        var doc = new CrackWidthReportProvider().Build(new ReportContext(task, new CalcResult { DataJson = json }));
        Assert.Contains(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("полной нагрузке"));
        Assert.DoesNotContain(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("превышает"));
        Assert.Single(doc.Blocks.OfType<ReportCalculationStep>());
    }

    [Fact]
    public void Provider_ShowsCoverAndEffectiveXt_WhenPresentInJson()
    {
        var task = new CalcTask { Kind = "crack_width", CalcType = CalcType.N };
        var json = CrackWidthJson.Replace("\"h0\":258,", "\"h0\":487.7,\"a\":119.4,\"h\":607.1,\"xt\":197.2,\"xt_eff\":238.9,");
        var data = CrackWidthReportData.Parse(json);
        Assert.Equal(119.4, data.A);
        Assert.Equal(238.9, data.XtEff);

        var doc = new CrackWidthReportProvider().Build(new ReportContext(task, new CalcResult { DataJson = json }));
        var kvRows = doc.Blocks.OfType<ReportKeyValueTable>().SelectMany(t => t.Rows).ToList();
        Assert.Contains(kvRows, r => r.Key.Contains("xt,eff") && r.Value.Contains("238.9"));
        Assert.Contains(kvRows, r => r.Key.Contains("2a / 0,5h") && r.Value.Contains("119.4"));
    }

    static IEnumerable<string> documentBlock(ReportDocument document)
        => document.Blocks.OfType<ReportParagraph>().Select(x => x.Text);
}
