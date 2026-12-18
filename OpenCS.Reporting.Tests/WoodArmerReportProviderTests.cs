using CScore;
using CScore.Batch;
using OpenCS.Reporting.Pandoc;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;
using static CScore.ShellSimplSolver;

namespace OpenCS.Reporting.Tests;

public sealed class WoodArmerReportProviderTests
{
    const string Uls = "shell_simpl_wa_uls", Sls = "shell_simpl_wa_sls";
    static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    internal static SolveResult Example(string kind, bool bare = false, double shear = 0, bool ndm = false,
        CapriCheckMode mode = CapriCheckMode.Direct, bool ignoreShear = false)
    {
        bool sls = kind.EndsWith("_sls", StringComparison.Ordinal);
        var ct = sls ? CalcType.N : CalcType.C;
        var concrete = new Material { Tag = "B25", Type = MatType.Concrete, E = 30e6 };
        var steel = new Material { Tag = "A500", Type = MatType.ReSteelF, E = 200e6 };
        List<MaterialChars> cc = [], sc = [];
        foreach (var t in Enum.GetValues<CalcType>().Where(t => t is CalcType.C or CalcType.CL or CalcType.N or CalcType.NL))
        {
            double rb = t is CalcType.N or CalcType.NL ? 18500 : 14500;
            double ft = rb == 18500 ? 1550 : 1050, rs = rb == 18500 ? 500000 : 435000;
            cc.Add(new(t) { TypeCalc = t, Type = concrete.Type, E = concrete.E, Fc = -rb, Ft = ft,
                Ec0 = -0.002, Ec1 = -0.6*rb/concrete.E, Ec2 = -0.0035, Ec1Red = -0.0015,
                Et0 = 0.0001, Et1 = 0.6*ft/concrete.E, Et2 = 0.00015, Et1Red = 0.00008 });
            sc.Add(new(t) { TypeCalc = t, Type = steel.Type, E = steel.E, Fc = -rs, Ft = rs, Ec2 = -0.025, Et2 = 0.025 });
        }
        concrete.MaterialChars = cc;
        steel.MaterialChars = sc;
        var plate = new PlateSection { H = 0.2, Tag = "ПЛ-01", ConcreteDiagramType = DiagrammType.L3,
            RebarLayers = bare ? [] : new[] { -0.07, 0.07 }.Select(z => new PlateRebarLayer
            {
                InputMode = "direct", Zsx = z, Zsy = z, DiameterX = 0.012, DiameterY = 0.012,
                Asx = 0.000754, Asy = 0.000565
            }).ToList() };
        return Solve(new(-55, 10, -8, 41, -21, 6, kind, Qx: shear, Qy: shear/2,
            IgnoreShear: ignoreShear, CapriMode: mode, Model: ndm ? StripModel.Ndm : StripModel.Formulas), plate, concrete, steel, ct);
    }

    internal static ReportDocument Build(string kind, string json, Func<string,string>? loc = null)
    {
        var task = new CalcTask { Num = 7, Kind = kind };
        return ReportProviderRegistry.CreateDefault(loc).Resolve(task).Build(new(task,
            new CalcResult { Status = "ok", DataJson = json }));
    }

    [Theory]
    [InlineData(Uls, 105)]
    [InlineData(Sls, 0)]
    public async Task ActualStripsAndSavedBatch(string kind, double shear)
    {
        var d = Example(kind, shear: shear);
        double k = d.EtaMax ?? d.WaStrips!.Max(s => s.Acrc_mm)/d.Forces.AcrcLimMm;
        var verdict = new BatchRowVerdict(k > 1 ? BatchRowStatus.NotPassed : BatchRowStatus.Ok, k, kind == Sls ? "acrc" : "eta_q", "", "").ToJson();
        var earlier = new BatchRowVerdict(BatchRowStatus.Ok, 0.41, kind == Sls ? "acrc" : "eta_m", "", "").ToJson();
        string batch = JsonSerializer.Serialize(new { rows = new[] { new { num = 9, label = "A", verdict = earlier }, new { num = 12, label = "B", verdict } },
            governing_num = 12, governing_detail = d });
        foreach (var (type, json) in new[] { (kind, JsonSerializer.Serialize(d)), (kind+"_batch", batch) })
        {
            var doc = Build(type, json);
            Assert.Equal(2, doc.Blocks.OfType<ReportImage>().Count());
            foreach (var image in doc.Blocks.OfType<ReportImage>()) XElement.Parse(image.Svg);
            var steps = doc.Blocks.OfType<ReportCalculationStep>().ToList();
            Assert.Equal(4, steps.Count(s => s.StepId.StartsWith("wa-s") && s.StatusText != null));
            Assert.Contains(steps, s => s.StepId.EndsWith(kind == Sls ? "width" : "q-sw"));
            Assert.Contains(doc.Blocks.OfType<ReportHeading>(), h => h.Text == (k > 1 ? "Условие не выполнено" : "Условие выполнено"));
            if (Environment.GetEnvironmentVariable("OPENCS_WA_SAMPLES") is { Length: > 0 } dir)
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, type);
                await File.WriteAllTextAsync(path + ".json", json);
                var service = new ReportExportService(pandocExporter: new PandocReportExporter(
                    runtimeBaseDirectory: Path.Combine(Root, "OpenCS/bin/Debug/net10.0-windows")));
                foreach (string ext in new[] { ".html", ".pdf", ".docx" }) await service.ExportAsync(doc, path+ext);
            }
        }
    }

    [Theory]
    [InlineData(Uls)]
    [InlineData(Sls)]
    public void NdmAndEnglishResources(string kind)
    {
        var strings = XDocument.Load(Path.Combine(Root, "OpenCS.App/Resources/Strings.en-US.xaml"))
            .Root!.Elements().Where(e => e.Name.LocalName == "String")
            .ToDictionary(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value, e => e.Value);
        var doc = Build(kind, JsonSerializer.Serialize(Example(kind, ndm: true)), k => strings[k]);
        Assert.Contains(doc.Blocks.OfType<ReportParagraph>(), p => p.Text.Contains("Nonlinear strip"));
        Assert.Contains(doc.Blocks.OfType<ReportCalculationStep>(), s => s.StepId.EndsWith(kind == Uls ? "factor" : "width"));
    }

    [Fact]
    public void GoverningNumberSurvivesRoundedTie()
    {
        var d = Example(Uls);
        double k = d.EtaMax!.Value;
        var verdict = new BatchRowVerdict(k > 1 ? BatchRowStatus.NotPassed : BatchRowStatus.Ok, k, "eta_m", "", "").ToJson();
        string Batch(int number) => JsonSerializer.Serialize(new { rows = new[] { new { num = 9, verdict }, new { num = 12, verdict } },
            governing_num = number, governing_detail = d });
        var doc = Build(Uls+"_batch", Batch(12));
        Assert.Contains(doc.Blocks.OfType<ReportHeading>(), h => h.Text.EndsWith("№ 12"));
        Assert.NotEmpty(doc.Blocks.OfType<ReportCalculationStep>());
        Assert.Empty(Build(Uls+"_batch", Batch(5)).Blocks.OfType<ReportCalculationStep>());
    }

    [Fact]
    public void LegacyAndMissingValues()
    {
        var old = Example(Uls) with { Report = null };
        var root = JsonSerializer.SerializeToNode(old)!;
        var doc = Build(Uls, root.ToJsonString());
        Assert.Single(doc.Blocks.OfType<ReportImage>());
        Assert.NotEmpty(doc.Blocks.OfType<ReportWarning>());
        root["WaStrips"]![1]!.AsObject().Remove("Eta");
        foreach (var json in new[] { root.ToJsonString(), "{", "{}", "null", JsonSerializer.Serialize(Example(Sls)) })
            Assert.IsType<ReportWarning>(Assert.Single(Build(Uls, json).Blocks));
        var batch = Build(Uls+"_batch", """{"rows":[{"num":5,"eta_max":0.2,"status":"ok"}]}""");
        Assert.Empty(batch.Blocks.OfType<ReportCalculationStep>());
        Assert.Single(batch.Blocks.OfType<ReportWarning>());
    }

    [Theory]
    [InlineData(Uls)]
    [InlineData(Sls)]
    public void UnreinforcedCrackIsNotANumericWidth(string kind)
    {
        var doc = Build(kind, JsonSerializer.Serialize(Example(kind, true)));
        Assert.Contains(doc.Blocks.OfType<ReportWarning>(), w => w.Text.Contains("без арматуры"));
        Assert.DoesNotContain("1000000000", new HtmlReportRenderer().Render(doc));
    }
}
