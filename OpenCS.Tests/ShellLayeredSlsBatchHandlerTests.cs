using OpenCS.Reporting;
using OpenCS.Reporting.Pandoc;
using System.Xml.Linq;
using System.Text.Json;
using CScore;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public sealed class ShellLayeredSlsBatchHandlerTests
{
    static string TempPath() => Path.Combine(Path.GetTempPath(), $"shell_layered_sls_batch_{Guid.NewGuid():N}.db");
    static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    static (Material concrete, Material rebar) MakeMaterials()
    {
        MaterialChars Concrete(CalcType calc) => new(calc)
        {
            Type = MatType.Concrete, E = 32_500_000.0, Fc = -22_000.0, Ft = 1_750.0,
            Ec0 = -0.002, Ec1 = -0.6 * 22_000.0 / 32_500_000.0, Ec2 = -0.0035,
            Ec1Red = -0.0015, Et0 = 1_750.0 / 32_500_000.0,
            Et1 = 0.6 * 1_750.0 / 32_500_000.0, Et2 = 0.00015, Et1Red = 0.00008,
        };
        MaterialChars Rebar(CalcType calc) => new(calc)
        {
            Type = MatType.ReSteelF, E = 200_000_000.0, Fc = -500_000.0,
            Ft = 500_000.0, Ry = 500_000.0, Ru = 500_000.0,
            Ec2 = -0.025, Et2 = 0.025, Ec1Red = -0.0025, Et1Red = 0.0025,
        };
        var concrete = new Material { Id = 1, Num = 1, Type = MatType.Concrete };
        concrete.MaterialChars = [Concrete(CalcType.C), Concrete(CalcType.CL), Concrete(CalcType.N), Concrete(CalcType.NL)];
        var rebar = new Material { Id = 2, Num = 2, Type = MatType.ReSteelF };
        rebar.MaterialChars = [Rebar(CalcType.C), Rebar(CalcType.CL), Rebar(CalcType.N), Rebar(CalcType.NL)];
        return (concrete, rebar);
    }

    [Fact]
    public void Run_ProducesRowPerShellItem()
    {
        string path = TempPath();
        try
        {
            using var database = new DatabaseService(path);
            var (concrete, rebar) = MakeMaterials();
            database.Materials.Add(concrete);
            database.Materials.Add(rebar);

            var section = new PlateSection { Id = 7, H = 0.200, ConcreteMaterialId = 1, RebarMaterialId = 2 };
            section.RebarLayers.Add(new PlateRebarLayer
            {
                Name = "верх", Asx = 0.001, Zsx = 0.0875, Asy = 0.001, Zsy = 0.0875, InputMode = "direct",
            });
            database.PlateSections.Add(section);

            var forceSet = new ForceSet
            {
                Id = 9, Kind = "shell", Tag = "РСН-1",
                ShellItems =
                [
                    new ShellLoadItem { Num = 1, Label = "т.1", Mx = 50.0, My = 10.0 },
                    new ShellLoadItem { Num = 2, Label = "т.2", Mx = 5.0, My = 2.0 },
                ],
            };
            database.ForceSets.Add(forceSet);

            var task = new CalcTask
            {
                Id = 1, Kind = "shell_layered_sls_batch", CalcType = CalcType.C,
                SectionId = section.Id, ForceSetId = forceSet.Id,
                ParamsJson = new ShellLayeredSlsParams { Phi1 = 1.0, Phi2 = 0.5, AcrcLimMm = 0.3 }.ToJson(),
            };

            var result = new ShellLayeredSlsBatchHandler().Run(
                task, null!, new LoadItem(), CalcSettings.Default,
                new TaskRunContext { Database = database });

            Assert.True(result.Status is "ok" or "partial", $"status={result.Status}, data={result.DataJson}");
            using var doc = JsonDocument.Parse(result.DataJson);
            var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
            Assert.Equal(2, rows.Count);
            Assert.Equal("т.1", rows[0].GetProperty("label").GetString());
            Assert.Equal(1, rows[0].GetProperty("num").GetInt32());
        }
        finally { TryDelete(path); }
    }

    [Fact]
    public void Run_WithoutDatabase_ReturnsError()
    {
        var handler = new ShellLayeredSlsBatchHandler();
        var task = new CalcTask { Id = 1, Kind = "shell_layered_sls_batch", CalcType = CalcType.C };

        var result = handler.Run(task, null!, new LoadItem(), CalcSettings.Default);

        Assert.Equal("error", result.Status);
    }

    [Theory]
    [InlineData("shell_layered_uls")]
    [InlineData("shell_layered_uls_batch")]
    [InlineData("shell_layered_sls")]
    [InlineData("shell_layered_sls_batch")]
    [InlineData("shell_strain_state")]
    [InlineData("shell_strain_state_batch")]
    public async Task SavedSectionReport(string kind)
    {
        string file = TempPath();
        try
        {
            using var db = new DatabaseService(file);
            var (concrete, rebar) = MakeMaterials();
            db.Materials.Add(concrete);
            db.Materials.Add(rebar);
            var plate = new PlateSection { Id = 7, H = 0.2, ConcreteMaterialId = 1, RebarMaterialId = 2,
                Tag = "P-7", NLayers = 24 };
            foreach (int side in new[]{1,-1})
                plate.RebarLayers.Add(new PlateRebarLayer { Name = side>0 ? "A" : "B", Asx = 0.0012, Asy = 0.001,
                    Zsx = side*0.075, Zsy = side*0.06, DiameterX = 0.012, DiameterY = 0.010, InputMode = "direct" });
            db.PlateSections.Add(plate);
            db.ForceSets.Add(new ForceSet { Id = 9, Kind = "shell", ShellItems =
                [new() { Num=14, Mx=30, My=10 }, new() { Num=17, Mx=30.00001, My=10 }] });
            ITaskHandler handler = kind switch
            {
                "shell_layered_uls" => new ShellLayeredUlsHandler(),
                "shell_layered_uls_batch" => new ShellLayeredUlsBatchHandler(),
                "shell_layered_sls" => new ShellLayeredSlsHandler(),
                "shell_layered_sls_batch" => new ShellLayeredSlsBatchHandler(),
                "shell_strain_state" => new ShellStrainHandler(),
                _ => new ShellStrainBatchHandler()
            };
            var task = new CalcTask { Id=1, Kind=kind, SectionId=7, ForceSetId=9,
                CalcType=kind.Contains("sls") ? CalcType.N : CalcType.C,
                ParamsJson=new ShellLayeredSlsParams { Mx=30, My=10, Combine827=kind.EndsWith("_sls"), LtFraction=0.7 }.ToJson() };
            var result = handler.Run(task, null!, new LoadItem(), CalcSettings.Default, new TaskRunContext { Database=db });
            Assert.True(result.Status is "ok" or "not_passed",result.DataJson);
            if (kind=="shell_layered_uls_batch")
            {
                using var json=JsonDocument.Parse(result.DataJson);
                Assert.Equal(17,json.RootElement.GetProperty("governing_num").GetInt32());
            }
            plate.H = 1;
            task.ParamsJson = "{}";
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
            foreach (var lang in new[]{"ru-RU","en-US"})
            {
                var strings = XDocument.Load(Path.Combine(root, $"OpenCS.App/Resources/Strings.{lang}.xaml"))
                    .Root!.Elements().Where(e => e.Name.LocalName == "String")
                    .ToDictionary(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value, e => e.Value);
                var doc = ReportProviderRegistry.CreateDefault(k=>strings[k]).Resolve(task).Build(new ReportContext(task,result));
                Assert.Empty(doc.Blocks.OfType<ReportWarning>());
                if (kind == "shell_layered_uls")
                {
                    var legacy = System.Text.Json.Nodes.JsonNode.Parse(result.DataJson)!;
                    var limits = legacy["Trace"]!["Limits"]!;
                    Assert.InRange(limits["Concrete"]!.GetValue<double>(), 0.069, 0.071);
                    limits["CompressionOmitted"] = true;
                    limits["Concrete"] = 0;
                    legacy["check"]!["utilization"] = limits["Steel"]!.GetValue<double>();
                    var old = new CalcResult { Status = "ok", DataJson = legacy.ToJsonString() };
                    var saved = ReportProviderRegistry.CreateDefault(k=>strings[k]).Resolve(task).Build(new ReportContext(task,old));
                    Assert.Contains(saved.Blocks.OfType<ReportWarning>(),w=>w.Text.Contains(strings["LayerReportOmitted"]));
                }
                Assert.Contains(doc.Blocks.OfType<ReportParagraph>(), x=>x.Text.Contains("h = 200"));
                var images = doc.Blocks.OfType<ReportImage>().ToList();
                Assert.Equal(2,images.Count);
                foreach(var image in images) XDocument.Parse(image.Svg);
                var steps=doc.Blocks.OfType<ReportCalculationStep>().ToList();
                Assert.Contains(steps,x=>x.StepId=="layer-balance");
                if(kind.Contains("uls")) Assert.Contains(steps,x=>x.StepId=="layer-steel");
                if(kind.Contains("sls")) Assert.Contains(steps,x=>x.StepId=="layer-width");
                if(kind.EndsWith("_sls")) Assert.Contains(steps,x=>x.StepId=="layer-sum");
                if (Environment.GetEnvironmentVariable("OPENCS_LAYER_SAMPLES") is { Length: >0 } dir)
                {
                    Directory.CreateDirectory(dir);
                    string path=Path.Combine(dir,kind+"-"+lang);
                    await File.WriteAllTextAsync(path+".json",result.DataJson);
                    var service=new ReportExportService(pandocExporter:new PandocReportExporter(
                        runtimeBaseDirectory:Path.Combine(root,"OpenCS/bin/Debug/net10.0-windows")));
                    foreach(string ext in new[]{".pdf",".docx",".html"}) await service.ExportAsync(doc,path+ext);
                }
            }
        }
        finally { TryDelete(file); }
    }
}
