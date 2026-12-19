using CScore;
using OpenCS.Reporting;
using OpenCS.Reporting.Pandoc;
using OpenCS.Tasks;
using OpenCS.Utilites;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace OpenCS.Tests;

public sealed class BiaxialCurveReportTests
{
    [Theory]
    [InlineData(true, "constant", 26)]
    [InlineData(false, "proportional", 0)]
    public async Task SavedCurve(bool psi, string mode, double my)
    {
        var section = ReportFixtures.BuildSurfaceBeam();
        section.Areas[0].Hull = section.Areas[0].Contours[0];
        var handler = new MomentCurvatureBiaxialHandler();
        var task = new CalcTask { Id = 1, Kind = handler.Kind, CalcType = CalcType.N,
            ParamsJson = JsonSerializer.Serialize(new { UsePsi = psi, NMode = mode, AuxPointsPerSegment = 6 }) };
        var result = handler.Run(task, section, new LoadItem { N = -60, Mx = -120, My = my }, CalcSettings.Default);
        Assert.True(result.Status == "ok", result.DataJson);
        task.ParamsJson = "{}";
        task.CalcType = CalcType.C;
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        foreach (var lang in new[] { "ru-RU", "en-US" })
        {
            var strings = XDocument.Load(Path.Combine(root, $"OpenCS.App/Resources/Strings.{lang}.xaml"))
                .Root!.Elements().Where(e => e.Name.LocalName == "String")
                .ToDictionary(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value, e => e.Value);
            var provider = ReportProviderRegistry.CreateDefault(k => strings[k]).Resolve(task);
            var doc = provider.Build(new ReportContext(task, result, section));
            var images = doc.Blocks.OfType<ReportImage>().ToArray();
            Assert.Equal(3, images.Length);
            foreach (var img in images) XDocument.Parse(img.Svg);
            var steps = doc.Blocks.OfType<ReportCalculationStep>().ToArray();
            Assert.All(steps, s => Assert.True(s.DisplayMath));
            Assert.Contains(steps, s => s.StepId == "biax-secant-x");
            Assert.Equal(my != 0, steps.Any(s => s.StepId == "biax-secant-y"));
            Assert.Contains(steps, s => s.StepId == "biax-crack");
            if (mode == "proportional")
                Assert.Equal("N=λ_4 N_2", steps.Single(s => s.StepId == "biax-load").Formula.Source);
            Assert.Equal(2, doc.Blocks.OfType<ReportTable>().Count());
            if (lang == "en-US") Assert.Contains("diameters in mm", images[1].Svg);
            Assert.Equal(psi, steps.Any(s => s.StepId == "biax-psi"));
            Assert.Contains(doc.Blocks.OfType<ReportParagraph>(), p => p.Text.Contains("-120"));
            var saved = provider.Build(new ReportContext(task, result));
            Assert.Equal(steps, saved.Blocks.OfType<ReportCalculationStep>().ToArray());
            if (Environment.GetEnvironmentVariable("OPENCS_BIAX_SAMPLES") is { Length: >0 } dir)
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, mode + "-" + lang);
                await File.WriteAllTextAsync(path + ".json", result.DataJson);
                var service = new ReportExportService(pandocExporter: new PandocReportExporter(
                    runtimeBaseDirectory: Path.Combine(root, "OpenCS/bin/Debug/net10.0-windows")));
                foreach (string ext in new[] { ".pdf", ".docx", ".html" }) await service.ExportAsync(doc, path + ext);
            }
        }
    }

    static ReportDocument Build(string json) => new BiaxialCurveReportProvider().Build(
        new ReportContext(new CalcTask { Kind = "moment_curvature_biaxial" }, new CalcResult { DataJson = json }));

    [Fact]
    public void Legacy_PsiExcludesLoop_UsesInitialCurvature()
    {
        object P(int segment, double mx, double ky) => new { segment, mx, ky, n = 0, my = 0, kz = 0, e0 = 0, converged = true };
        var doc = Build(JsonSerializer.Serialize(new { status = "ok", has_mx = true, use_psi = true,
            b0x = 10000, points = new[] { P(1,2,0.001), P(2,999,1), P(4,-18,-0.003) }, ultimate = P(4,-18,-0.003) }));
        var steps = doc.Blocks.OfType<ReportCalculationStep>();
        Assert.Equal("0.5", steps.Single(s => s.StepId == "biax-secant-x").Result.Source);
        Assert.DoesNotContain(steps, s => s.StepId == "biax-ray");
        Assert.DoesNotContain("999", doc.Blocks.OfType<ReportImage>().First().Svg);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"status":"error","error":"test"}""")]
    [InlineData("""{"status":"partial","points":[null,{"converged":false}]}""")]
    public void Incomplete_NoInventedLimit(string json)
    {
        var doc = Build(json);
        Assert.NotEmpty(doc.Blocks.OfType<ReportWarning>());
        Assert.Empty(doc.Blocks.OfType<ReportCalculationStep>());
    }
}
