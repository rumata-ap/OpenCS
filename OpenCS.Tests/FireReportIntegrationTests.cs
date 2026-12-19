using CScore;
using CScore.Fire.Entities;
using OpenCS.Reporting;
using OpenCS.Reporting.Pandoc;
using OpenCS.Tasks;
using OpenCS.Utilites;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace OpenCS.Tests;

[Collection("Loc language")]
public sealed class FireReportIntegrationTests
{
    [Fact]
    public async Task Beam_StoredThermalField_AllReports()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        try
        {
            using var db = new DatabaseService(file);
            db.LoadAll();
            var section = ReportFixtures.BuildSurfaceBeam();
            section.Id = 17;
            section.Areas[0].Hull = section.Areas[0].Contours[0];
            db.CrossSections.Add(section);
            var def = new FireSectionDef
            {
                Id = 5,
                SectionId = 17,
                Tag = "B-17",
                FireDurationMin = 120,
                FireCurve = "iso834",
                MeshStepM = 0.03,
                TimeStepS = 30,
                SnapshotStepMin = 15,
                Algorithm = "ruppert",
                SmoothIterTri = 2,
                BcPreset = "3-sided",
                AggregateType = "silicate"
            };
            FireThermalRunner.Run(db, def, section);
            var set = new ForceSet { Id = 9, Items = [new() { Num = 7, Mx = -100 }, new() { Num = 14, Mx = -220 }, new() { Num = 21, Mx = -150 }] };
            db.ForceSets.Add(set);
            var ctx = new TaskRunContext { Database = db, FireSections = [def] };
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
            ITaskHandler[] handlers = [new FireRCheckHandler(), new FireRCheckBatchHandler(), new FireRTimeHandler(), new FireThermalCurvatureHandler()];
            foreach (var handler in handlers)
            {
                string kind = handler.Kind;
                var task = new CalcTask
                {
                    Id = 1,
                    Kind = kind,
                    SectionId = 17,
                    ForceSetId = 9,
                    CalcType = CalcType.C,
                    ParamsJson = JsonSerializer.Serialize(new { fire_section_id = 5, snapshot_time_min = 90, normalized_limit_min = 150 })
                };
                var result = handler.Run(task, section, set.Items[1], CalcSettings.Default, ctx);
                Assert.True(result.Status != "error", result.DataJson);
                if (kind == "fire_thermal_curvature")
                {
                    using var saved = JsonDocument.Parse(result.DataJson);
                    var e = saved.RootElement;
                    Assert.False(e.GetProperty("axis_from_inertia").GetBoolean());
                    Assert.True(e.GetProperty("axis_y").GetDouble() > 0.99);
                    Assert.Equal(0.001232, e.GetProperty("A_s").GetDouble(), 8);
                }
                task.ParamsJson = "{}";
                foreach (var lang in new[] { "ru-RU", "en-US" })
                {
                    var strings = XDocument.Load(Path.Combine(root, $"OpenCS.App/Resources/Strings.{lang}.xaml"))
                        .Root!.Elements().Where(e => e.Name.LocalName == "String")
                        .ToDictionary(e => e.Attributes().First(a => a.Name.LocalName == "Key").Value, e => e.Value);
                    var doc = ReportProviderRegistry.CreateDefault(k => strings[k]).Resolve(task).Build(new ReportContext(task, result));
                    string? dir = Environment.GetEnvironmentVariable("OPENCS_FIRE_SAMPLES");
                    string path = Path.Combine(dir ?? "", kind + "-" + lang);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                        await File.WriteAllTextAsync(path + ".json", result.DataJson);
                    }
                    var images = doc.Blocks.OfType<ReportImage>().ToArray();
                    Assert.True(images.Length == (kind.EndsWith("batch") ? 2 : 1), string.Join(", ", doc.Blocks.OfType<ReportWarning>().Select(w => w.Text)));
                    foreach (var img in images) XDocument.Parse(img.Svg);
                    var steps = doc.Blocks.OfType<ReportCalculationStep>().ToArray();
                    Assert.Contains(steps, x => x.StepId == "fire-" + (kind.EndsWith("time") ? "threshold" : kind.EndsWith("curvature") ? "D" : "eta"));
                    if (kind == "fire_thermal_curvature")
                    {
                        Assert.Contains(steps, x => x.StepId == "fire-depth");
                        var partial = System.Text.Json.Nodes.JsonNode.Parse(result.DataJson)!;
                        partial["D"] = null;
                        partial["d_unsupported"] = "FireCurvature_WidthUndefined";
                        var saved = new CalcResult { Status = "ok", DataJson = partial.ToJsonString() };
                        var report = ReportProviderRegistry.CreateDefault(k => strings[k]).Resolve(task).Build(new ReportContext(task, saved));
                        Assert.Contains(report.Blocks.OfType<ReportWarning>(), w => w.Text == strings["FireCurvature_WidthUndefined"]);
                        Assert.Contains(report.Blocks.OfType<ReportCalculationStep>(), s => s.StepId == "fire-chi");
                        Assert.DoesNotContain(report.Blocks.OfType<ReportCalculationStep>(), s => s.StepId == "fire-D");
                    }
                    if (kind == "fire_r_time")
                    {
                        StaThread.RunWithApp(app =>
                        {
                            var old = app.Resources["BoolToVisibility"];
                            app.Resources["BoolToVisibility"] = new BooleanToVisibilityConverter();
                            try
                            {
                                var view = new Views.FireRTimeResultView(result, null!, task);
                                view.Resources["FireRTime_MapNote"] = strings["FireRTime_MapNote"];
                                view.Measure(new Size(780, 620));
                                view.Arrange(new Rect(0, 0, 780, 620));
                                view.UpdateLayout();
                                var vm = Assert.IsType<ViewModels.FireRTimeResultVM>(view.DataContext);
                                Assert.True(vm.HasFactorChart);
                                Assert.Equal(9, vm.Rows.Count);
                                Assert.NotEmpty(vm.RefinementText);
                                var grid = Assert.IsType<Grid>(view.Content);
                                var note = grid.Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().Last();
                                Assert.Equal(strings["FireRTime_MapNote"], note.Text);
                                Assert.True(note.ActualHeight > 0);
                                Assert.Equal(9, grid.Children.OfType<DataGrid>().Single().Items.Count);
                            }
                            finally
                            {
                                if (old == null) app.Resources.Remove("BoolToVisibility");
                                else app.Resources["BoolToVisibility"] = old;
                            }
                        });
                        Assert.Contains(steps, x => x.StepId == "fire-time");
                        Assert.Contains(doc.Blocks.OfType<ReportParagraph>(), x => x.Text == strings["FireRTime_MapNote"]);
                    }
                    if (!string.IsNullOrEmpty(dir))
                    {
                        var service = new ReportExportService(pandocExporter: new PandocReportExporter(
                            runtimeBaseDirectory: Path.Combine(root, "OpenCS/bin/Debug/net10.0-windows")));
                        foreach (string ext in new[] { ".pdf", ".docx", ".html" }) await service.ExportAsync(doc, path + ext);
                    }
                }
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(file)) File.Delete(file);
        }
    }
}
