using CScore;
using Xunit;

namespace OpenCS.Reporting.Tests;

public sealed class RebarDesignReportProviderTests
{
    const string Legacy = """
        {"status":"ok","totalAreaM2":0.00022619,"percent":0.15,"worstCombinationIndex":0,"utilization":0.8,
         "zones":[{"kind":"edgeBottom","count":2,"diameterMm":12,"areaM2":0.00022619467,
             "positions":[{"x":-0.1,"y":0},{"x":0.1,"y":0}]}],
         "combinations":[{"index":0,"label":"A","n":-10,"mx":-5,"my":0,"passed":true,
             "governing":"concrete","utilization":0.8}]}
        """;

    static ReportDocument Build(string json, string status = "ok", string kind = "rebar_design")
    {
        var task = new CalcTask { Kind = kind };
        return ReportProviderRegistry.CreateDefault().Resolve(task)
            .Build(new ReportContext(task, new CalcResult { Status = status, DataJson = json }));
    }

    [Theory]
    [InlineData("rebar_design", "combinations")]
    [InlineData("rebar_design_batch", "rows")]
    public void LegacyLayoutUsesPositionsWithoutInventingStrains(string kind, string rows)
    {
        var doc = Build(Legacy.Replace("combinations", rows), kind: kind);
        Assert.Equal("Армирование подобрано", doc.Blocks.OfType<ReportHeading>().First().Text);
        var images = doc.Blocks.OfType<ReportImage>().ToArray();
        Assert.Equal(2, images.Length);
        Assert.DoesNotContain("polygon", images[0].Svg);
        Assert.Contains("circle", images[0].Svg);
        Assert.Contains(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("деформациях"));
        Assert.DoesNotContain(doc.Blocks.OfType<ReportCalculationStep>(), s => s.StepId == "ndm-max");
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"zones":[null]}""")]
    [InlineData("""{"rows":[null]}""")]
    [InlineData("""{"status":"ok","percent":0.8}""")]
    public void IncompleteDataNeverConfirmsDesign(string json)
    {
        var doc = Build(json);
        Assert.NotEmpty(doc.Blocks.OfType<ReportWarning>());
        Assert.DoesNotContain(doc.Blocks.OfType<ReportHeading>(), h => h.Text == "Армирование подобрано");
    }

    [Fact]
    public void RingUsesRadiusAndShowsOpening()
    {
        string json = """
            {"status":"not_passed","zones":[{"kind":"corner","count":7,"diameterMm":12,
             "areaM2":0.00079168,"centerCoordinateM":0.2,"positions":[{"x":0.2,"y":0},{"x":0.12,"y":0.16},
             {"x":-0.045,"y":0.195},{"x":-0.18,"y":0.087},{"x":-0.18,"y":-0.087},
             {"x":-0.045,"y":-0.195},{"x":0.12,"y":-0.16}]}],
             "report":{"contours":[[{"x":0.3,"y":0},{"x":0,"y":0.3},{"x":-0.3,"y":0},{"x":0,"y":-0.3}]],
             "holes":[[{"x":0.1,"y":0},{"x":0,"y":0.1},{"x":-0.1,"y":0},{"x":0,"y":-0.1}]]}}
            """;
        var doc = Build(json, "not_passed");
        var svg = System.Xml.Linq.XDocument.Parse(Assert.Single(doc.Blocks.OfType<ReportImage>()).Svg);
        Assert.Equal(2, svg.Descendants().Count(e => e.Name.LocalName == "polygon"));
        Assert.Contains("Кольцевой ряд", svg.Root!.Value);
        Assert.Contains("Радиус, мм", doc.Blocks.OfType<ReportTable>().First().Headers);
    }

    [Fact]
    public void FailedCandidateIsForReviewAndSentinelIsNotAUtilization()
    {
        var doc = Build(Legacy.Replace("0.8", "1.7976931348623157E+308")
            .Replace("concrete", "stability").Replace("true", "false"), "not_passed");
        Assert.Contains(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("для анализа"));
        var html = new HtmlReportRenderer().Render(doc);
        Assert.Contains("Устойчивость", html);
        Assert.DoesNotContain("179769", html);
        Assert.Single(doc.Blocks.OfType<ReportImage>());
    }

    [Fact]
    public void NoLayoutKeepsReasonAndBudgetWarning()
    {
        var doc = Build("""{"status":"not_passed","budgetExhausted":true,"reason":"Лимит 42"}""", "not_passed");
        var html = new HtmlReportRenderer().Render(doc);
        Assert.Contains("Лимит 42", html);
        Assert.Contains("Лимит поиска исчерпан", html);
        Assert.Empty(doc.Blocks.OfType<ReportCalculationStep>());
    }
}
