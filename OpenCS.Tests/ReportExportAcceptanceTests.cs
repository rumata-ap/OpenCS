using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CScore;
using OpenCS.Reporting;
using OpenCS.Reporting.Pandoc;
using OpenCS.Tasks;
using OpenCS.Utilites;
using System.Xml.Linq;
using OpenCS.Services;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Сквозная проверка: реальный документ strain_state с настоящей SVG-картой НДС
/// проходит HTML- и Markdown-ветки экспорта.</summary>
public sealed class ReportExportAcceptanceTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("opencs-acceptance-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    // Тот же JSON-контракт, что в OpenCS.Reporting.Tests/StrainStateReportProviderTests.cs.
    const string DataJson = """
        {
          "converged": true, "iterations": 4, "residual": 0.01,
          "e0": -0.0002, "ky": 0.001, "kz": -0.002,
          "N_target": 100, "Mx_target": 20, "My_target": -30,
          "N_result": 100, "Mx_result": 20, "My_result": -30,
          "formula_version": "SP63.13330.2021/8.1",
          "stiffness": { "source": "contour", "d11": 11, "d12": 12, "d13": 13, "d21": 12, "d22": 22, "d23": 23, "d31": 13, "d32": 23, "d33": 33 },
          "extrema": { "eps_b_min": -0.001, "eps_b_max": 0.002, "eps_s_min": -0.003, "eps_s_max": 0.004 },
          "rebar": [
            { "num": 1, "x_mm": -120, "y_mm": -180, "eps": 0.0012, "sigma_mpa": 240 },
            { "num": 2, "x_mm": 120, "y_mm": -180, "eps": 0.0011, "sigma_mpa": 220 }
          ]
        }
        """;

    const string LimitMomentDataJson = """
        {"solver_method":"fast","converged":true,"iterations":9,"newton_iterations":9,
         "factor":1.545731,"utilization":0.646943,"governing":"concrete",
         "N_target":0,"Mx_target":-50,"My_target":0,
         "N_limit":0,"Mx_limit":-77.2865,"My_limit":0,
         "e0":0.00985834,"ky":-0.08905561,"kz":0,
         "eps_contour_min":-0.0035,"eps_cu":-0.0035,
         "eps_rebar_max":0.01947635,"eps_su":0.025,
         "N_result":0,"Mx_result":-77.2865,"My_result":0,"eta":null}
        """;

    static ReportDocument BuildDocument()
    {
        // "|" в теге проверяет экранирование ячеек GFM в Markdown-ветке.
        var task = new CalcTask { Id = 7, Kind = "strain_state", Tag = "Колонна | ось А", CalcType = CalcType.C };
        var result = new CalcResult
        {
            TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
            Status = "ok", DataJson = DataJson
        };
        // Реальное сечение с посчитанным НДС, а не пустое: на пустом карта состоит из
        // одних осей, и тест не отличил бы «карты отрисованы» от «карты пустые».
        var section = ReportFixtures.BuildBeam();
        var k = new Kurvature { e0 = 0.001, ky = -0.005, kz = 0 };
        section.SetEps(k, CalcType.C);

        var plot = new SectionPlotVM(section, k, CalcType.C, SectionPlotMode.Strain);
        var exporter = new SectionStateSvgExporter();

        return new StrainStateReportProvider().Build(new ReportContext(task, result, section,
            new Dictionary<string, string>
            {
                ["stress"] = exporter.Render(plot, "Карта напряжений σ"),
                ["strain"] = exporter.Render(plot, "Карта деформаций ε")
            }));
    }

    static ReportDocument BuildLimitMomentDocument()
    {
        var task = new CalcTask { Id = 438, Kind = "limit_moment", Tag = "Балка 18", CalcType = CalcType.C };
        var result = new CalcResult
        {
            TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag,
            Status = "ok", DataJson = LimitMomentDataJson
        };
        var section = ReportFixtures.BuildBeam();
        var provider = new LimitForceReportProvider();
        var registry = new ReportProviderRegistry([provider]);
        Assert.True(registry.TryResolve(task, out var resolved));

        var images = new Dictionary<string, string>();
        var svgExporter = new SectionStateSvgExporter();
        foreach (var request in resolved.DescribeImages(task, result))
        {
            section.SetEps(request.Plane, request.Calc, ten: false);
            var mode = request.Mode == ReportImageMode.Stress
                ? SectionPlotMode.Stress
                : SectionPlotMode.Strain;
            var plot = new SectionPlotVM(section, request.Plane, request.Calc, mode);
            images[request.Key] = svgExporter.Render(plot, request.Title);
        }
        return resolved.Build(new ReportContext(task, result, section, images));
    }

    [Fact]
    public async Task NormalSections_SavedResults_DisplaySummaryAndMaps()
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        var dir = Environment.GetEnvironmentVariable("OPENCS_NORMAL_SAMPLES");
        ITaskHandler[] handlers = [new StrainStateHandler(), new LimitForceHandler(), new CrackingHandler(),
            new CrackWidthHandler(), new TotalCurvatureHandler()];
        foreach (var handler in handlers)
        {
            var task = new CalcTask { Id = 1, Kind = handler.Kind, Tag = "B-17", ParamsJson = "{}",
                CalcType = handler is StrainStateHandler or LimitForceHandler ? CalcType.C : CalcType.N };
            var section = ReportFixtures.BuildSurfaceBeam();
            section.Areas[0].Hull = section.Areas[0].Contours[0];
            foreach (var bar in section.Areas[1].Fibers)
                bar.Diameter = bar.Y < 0 ? 0.028 : 0.016;
            var result = handler.Run(task, section, new LoadItem { Mx = -100 }, CalcSettings.Default);
            Assert.True(result.Status != "error", result.DataJson);
            foreach (var lang in new[] { "ru-RU", "en-US" })
            {
                var strings = XDocument.Load(Path.Combine(root, $"OpenCS.App/Resources/Strings.{lang}.xaml"))
                    .Root!.Elements().Where(e => e.Name.LocalName == "String")
                    .ToDictionary(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value, e => e.Value);
                var provider = ReportProviderRegistry.CreateDefault(k => strings[k]).Resolve(task);
                var maps = new Dictionary<string, string>();
                foreach (var request in provider.DescribeImages(task, result))
                {
                    section.SetEps(request.Plane, request.Calc, ten: false);
                    var mode = request.Mode == ReportImageMode.Stress ? SectionPlotMode.Stress : SectionPlotMode.Strain;
                    maps[request.Key] = new SectionStateSvgExporter { Localize = k => strings[k] }.Render(
                        new SectionPlotVM(section, request.Plane, request.Calc, mode), request.Title);
                }
                var doc = provider.Build(new ReportContext(task, result, section, maps));
                Assert.Equal(strings["NormalReport_Summary"], Assert.IsType<ReportHeading>(doc.Blocks[0]).Text);
                Assert.True(doc.Blocks.OfType<ReportCalculationStep>().Any(s => s.DisplayMath), task.Kind + result.DataJson);
                Assert.NotEmpty(doc.Blocks.OfType<ReportImage>());
                Assert.Empty(doc.Blocks.OfType<ReportFormula>());
                string html = new HtmlReportRenderer().Render(doc);
                Assert.Contains($"<html lang=\"{lang[..2]}\">", html);
                Assert.DoesNotMatch(@"\\[A-Za-z]+", html);
                if (string.IsNullOrEmpty(dir)) continue;
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, task.Kind + "-" + lang);
                await File.WriteAllTextAsync(path + ".json", result.DataJson);
                var service = new ReportExportService(pandocExporter: new PandocReportExporter(
                    runtimeBaseDirectory: Path.Combine(root, "OpenCS/bin/Debug/net10.0-windows")));
                foreach (string ext in new[] { ".pdf", ".docx", ".html" }) await service.ExportAsync(doc, path + ext);
            }
        }
    }

    [Fact]
    public async Task Export_HtmlAndMarkdown_WorkWithoutWebView2()
    {
        var document = BuildDocument();
        var service = new ReportExportService();

        string html = Path.Combine(_dir, "report.html");
        string md = Path.Combine(_dir, "report.md");
        await service.ExportAsync(document, html);
        await service.ExportAsync(document, md);

        string htmlText = await File.ReadAllTextAsync(html);
        Assert.Contains("class=\"math-script\"", htmlText);
        Assert.Contains("ε", htmlText);
        Assert.DoesNotContain(@"\varepsilon", htmlText);
        Assert.DoesNotContain(@"\Delta", htmlText);
        Assert.DoesNotContain(@"\kappa", htmlText);
        Assert.DoesNotContain(@"\nu", htmlText);
        Assert.Contains("data:image/svg+xml;base64,", htmlText);
        Assert.Contains("<thead><tr><th>Параметр</th><th>Значение</th></tr></thead>", htmlText);

        string mdText = await File.ReadAllTextAsync(md);
        Assert.Contains("Колонна \\| ось А", mdText);
        Assert.Contains("![", mdText);
        Assert.DoesNotContain("\r\n\r\n\r\n", mdText);
    }

    [Fact]
    public async Task Export_LimitMoment_HtmlAndMarkdown_WorkWithoutWebView2()
    {
        var document = BuildLimitMomentDocument();
        var service = new ReportExportService();
        string html = Path.Combine(_dir, "limit-moment.html");
        string md = Path.Combine(_dir, "limit-moment.md");
        await service.ExportAsync(document, html);
        await service.ExportAsync(document, md);

        string htmlText = await File.ReadAllTextAsync(html);
        Assert.Contains("77.2865", htmlText);
        Assert.Contains("data:image/svg+xml;base64,", htmlText);
        Assert.Contains("исчерпание по бетону сжатой зоны", htmlText);
        string mdText = await File.ReadAllTextAsync(md);
        Assert.Contains("77.2865", mdText);
        Assert.Contains("![", mdText);
    }
}
