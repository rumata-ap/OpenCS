using System.Xml.Linq;
using CScore;
using Xunit;

namespace OpenCS.Reporting.Tests;

public sealed class SteelReportProviderTests
{
    const string Json = """
        {"sectionTag":"Б-1","steelTag":"С245","effectiveKind":"steel_bending",
         "context":{"lefX":3,"lefY":2,"lefB":2,"gammaC":1},
         "forces":{"name":"РСУ 3","n":0,"mx":-300,"my":0,"qx":0,"qy":10,"t":0},
         "utilization":1.25,"passed":false,"notes":["Примечание к нагрузке"],
         "details":[
           {"normRef":"СП 16, 8.2.1","formula":"(41)","description":"Изгиб","status":"Fail","ratio":1.25,
            "variables":{"M":-300,"Wn,min":0.001,"Ry":240000,"γc":1}},
           {"clause":"8.2.3","formula":"(54)","description":"Сдвиг","status":"Ok","ratio":0.1,
            "variables":{"Q":10,"Aw":0.001,"Rs":100000,"γc":1}},
           {"description":"Устойчивость","status":"NotApplicable","ratio":0,"notes":["Нет сжатия"]}]}
        """;

    static ReportDocument Build(string json = Json, string status = "not_passed")
    {
        var task = new CalcTask { Kind = "steel_check", Tag = "Б-1" };
        return ReportProviderRegistry.CreateDefault().Resolve(task)
            .Build(new ReportContext(task, new CalcResult { DataJson = json, Status = status }));
    }

    [Fact]
    public void DefaultRegistry_ResolvesEightKindsAndKeepsBatch()
    {
        var registry = ReportProviderRegistry.CreateDefault();
        var provider = Assert.IsType<SteelReportProvider>(registry.Resolve(new CalcTask { Kind = "steel_check" }));
        Assert.Equal(8, provider.SupportedKinds.Count);
        foreach (var kind in provider.SupportedKinds)
            Assert.Same(provider, registry.Resolve(new CalcTask { Kind = kind }));
        Assert.IsType<BatchReportProvider>(registry.Resolve(new CalcTask { Kind = "steel_check_batch" }));
    }

    [Fact]
    public void Detail_ContainsVerifiedFractionsChartAndVerdict()
    {
        var doc = Build();
        var steps = doc.Blocks.OfType<ReportCalculationStep>().ToArray();
        Assert.Equal(3, steps.Length);
        Assert.Contains(@"\frac", steps[0].Formula.Source);
        Assert.Contains("240000", steps[0].Substitution.Source);
        Assert.Contains("1.25 > 1", steps[0].Result.Source);
        Assert.Contains("100000", steps[1].Substitution.Source);
        Assert.Equal("", steps[2].Result.Source);
        Assert.Contains("Нет сжатия", steps[2].Note);
        Assert.Contains("№ 1", Assert.IsType<ReportWarning>(doc.Blocks.Last()).Text);
        var chart = XDocument.Parse(Assert.Single(doc.Blocks.OfType<ReportImage>()).Svg);
        Assert.Contains("1.25", chart.Root!.Value);
        Assert.Contains("0.1", chart.Root.Value);
        Assert.Contains("Изгиб", new MarkdownReportRenderer().Render(doc));
        Assert.Contains("240000", new HtmlReportRenderer().Render(doc));
    }

    [Fact]
    public void MismatchedInputs_DoNotProduceInventedSubstitution()
    {
        var doc = Build(Json.Replace("240000", "120000"));
        Assert.Empty(doc.Blocks.OfType<ReportCalculationStep>().First().Substitution.Source);
        Assert.Contains(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("подстановка"));
    }

    [Theory]
    [InlineData("{}", "ok")]
    [InlineData("{", "ok")]
    [InlineData("{\"error\":\"ошибка\"}", "error")]
    [InlineData("{\"details\":[{\"status\":\"NotApplicable\"}]}", "not_applicable")]
    public void MissingOrInapplicableChecks_NoPositiveVerdict(string json, string status)
    {
        Assert.IsType<ReportWarning>(Build(json, status).Blocks.Last());
    }
}
