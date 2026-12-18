using CScore;
using CScore.Batch;
using OpenCS.Reporting.Pandoc;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;
using static OpenCS.Reporting.Tests.WoodArmerReportProviderTests;

namespace OpenCS.Reporting.Tests;

public sealed class CapraMauryReportProviderTests
{
    const string Uls = "shell_simpl_capri_uls", Sls = "shell_simpl_capri_sls";
    static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));

    [Theory]
    [InlineData(Uls, false, false)]
    [InlineData(Sls, false, false)]
    [InlineData(Uls, false, true)]
    [InlineData(Sls, false, true)]
    [InlineData(Uls, true, false)]
    [InlineData(Sls, true, false)]
    public async Task SavedDirections(string kind, bool constraints, bool ndm)
    {
        var d = Example(kind, shear: kind == Uls && !constraints ? 105 : 0, ndm: ndm,
            mode: constraints ? CapriCheckMode.Constraints : CapriCheckMode.Direct);
        double k = d.EtaMax ?? d.CapriDirs!.Max(x => x.Strip.Acrc_mm)/d.Forces.AcrcLimMm;
        var verdict = new BatchRowVerdict(k > 1 ? BatchRowStatus.NotPassed : BatchRowStatus.Ok, k,
            d.EtaMax == null ? "acrc" : d.Shear?.Eta == k ? "eta_q" : "eta_m", "", "").ToJson();
        string batch = JsonSerializer.Serialize(new { rows = new[] { new { num = 3, label = "B", verdict } },
            governing_num = 3, governing_detail = d });
        var strings = XDocument.Load(Path.Combine(Root, "OpenCS.App/Resources/Strings.en-US.xaml"))
            .Root!.Elements().Where(e => e.Name.LocalName == "String")
            .ToDictionary(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value, e => e.Value);
        foreach (var (type, json) in new[] { (kind, JsonSerializer.Serialize(d)), (kind+"_batch", batch) })
        {
            var doc = Build(type, json);
            Assert.Contains(doc.Blocks.OfType<ReportHeading>(), h => h.Text == (k > 1 ? "Условие не выполнено" : "Условие выполнено"));
            Assert.Equal(2, doc.Blocks.OfType<ReportImage>().Count());
            foreach (var image in doc.Blocks.OfType<ReportImage>()) XElement.Parse(image.Svg);
            var steps = doc.Blocks.OfType<ReportCalculationStep>().ToArray();
            Assert.Contains(steps, x => x.StepId.EndsWith("-area0"));
            Assert.Contains(steps, x => x.StepId.EndsWith(constraints ? "ratio1" : kind == Sls ? "width" : ndm ? "factor" : "q-sw"));
            Assert.Equal(constraints, steps.Any(x => x.StepId.EndsWith("ratio0")));
            Assert.Equal(constraints, steps.Any(x => x.StepId.EndsWith("-ndm")));
            var en = Build(type, json, key => strings[key]);
            Assert.Contains(en.Blocks.OfType<ReportParagraph>(), x => x.Text.Contains(constraints ? "Constraint check" : "Direct check"));
            if (Environment.GetEnvironmentVariable("OPENCS_CM_SAMPLES") is { Length: > 0 } dir && !ndm)
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, type+(constraints ? "_constraints" : ""));
                await File.WriteAllTextAsync(path + ".json", json);
                var service = new ReportExportService(pandocExporter: new PandocReportExporter(
                    runtimeBaseDirectory: Path.Combine(Root, "OpenCS/bin/Debug/net10.0-windows")));
                foreach (string ext in new[] { ".html", ".pdf", ".docx" }) await service.ExportAsync(doc, path+ext);
            }
        }
    }

    [Theory]
    [InlineData(CapriCheckMode.Direct)]
    [InlineData(CapriCheckMode.Constraints)]
    public void ShearExclusionIsExplicit(CapriCheckMode mode)
    {
        var d = Example(Uls, shear: 900, mode: mode, ignoreShear: true);
        Assert.Null(d.Shear);
        Assert.Equal(900, d.Forces.Qx);
        Assert.Equal(Example(Uls, mode: mode).EtaMax, d.EtaMax);
        var doc = Build(Uls, JsonSerializer.Serialize(d));
        Assert.Contains(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("Qx"));
        Assert.DoesNotContain(doc.Blocks.OfType<ReportCalculationStep>(), s => s.StepId.StartsWith("cm-q"));
        var incomplete = d with { Forces = d.Forces with { IgnoreShear = false } };
        Assert.IsType<ReportWarning>(Assert.Single(Build(Uls, JsonSerializer.Serialize(incomplete)).Blocks));
    }

    [Fact]
    public void MissingDataAndLegacy()
    {
        var node = JsonSerializer.SerializeToNode(Example(Sls))!;
        node.AsObject().Remove("Report");
        var old = Build(Sls, node.ToJsonString());
        Assert.Single(old.Blocks.OfType<ReportImage>());
        Assert.NotEmpty(old.Blocks.OfType<ReportWarning>());
        node["CapriDirs"]![0]!["Strip"]!.AsObject().Remove("Acrc_mm");
        Assert.IsType<ReportWarning>(Assert.Single(Build(Sls, node.ToJsonString()).Blocks));
        var verdict = new BatchRowVerdict(BatchRowStatus.Ok, 0.4, "acrc", "", "").ToJson();
        var summary = Build(Sls+"_batch", JsonSerializer.Serialize(new { rows = new[] { new { num = 1, verdict } } }));
        Assert.Single(summary.Blocks.OfType<ReportTable>());
        Assert.Empty(summary.Blocks.OfType<ReportCalculationStep>());
    }
}
