using System.Text.Json;
using CScore;
using CScore.Design;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Задача подбора продольной арматуры <c>rebar_design</c>: ручные усилия дают рекомендацию
/// с непустыми зонами, непараметрическое сечение — статус «неприменимо».
/// </summary>
public sealed class RebarDesignHandlerTests
{
    [Fact]
    public void TaskRunner_RegistersRebarDesign()
        => Assert.Contains("rebar_design", TaskRunner.KindList);

    /// <summary>
    /// Подбору не нужна одна строка набора: одиночная задача берёт ручные усилия или весь набор,
    /// пакет — весь набор. Общий исполнитель не должен требовать ForceItemId.
    /// </summary>
    [Fact]
    public void ForceContract_DoesNotRequireSingleRow()
    {
        Assert.True(CalcTaskForceHelper.UsesDummyForceItem(new CalcTask { Kind = "rebar_design" }));
        Assert.True(CalcTaskForceHelper.UsesDummyForceItem(new CalcTask { Kind = "rebar_design_batch" }));
    }

    /// <summary>Ручные усилия проходят через общий исполнитель задач, а не только через прямой вызов обработчика.</summary>
    [Fact]
    public async Task Executor_RunsManualForces_ReturnsOk()
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var task = new CalcTask
            {
                Num = 1, Kind = "rebar_design", CalcType = CalcType.C, SectionId = section.Id,
                ParamsJson = new RebarDesignParams
                {
                    DiametersMm = [12, 16, 20], UseManualForces = true, N = -500, Mx = -100, My = 0,
                }.ToJson()
            };
            db.SaveCalcTask(task);
            db.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            using var ctx = HeadlessProjectContext.Open(path, new TestLog(), new RecordingNotifier(),
                new RecordingBusyHost());
            var result = await CalcTaskExecutor.RunAsync(ctx, ctx.CalcTasks.Single());

            Assert.NotNull(result);
            Assert.Equal("ok", result!.Status);
            Assert.Empty(((RecordingNotifier)ctx.Notifier).Errors);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            RebarDesignTestProject.Delete(path);
        }
    }

    [Fact]
    public void Run_ManualForces_ReturnsRecommendation()
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var task = new CalcTask
            {
                Id = 1, Kind = "rebar_design", CalcType = CalcType.C, SectionId = section.Id,
                ParamsJson = new RebarDesignParams
                {
                    DiametersMm = [12, 16, 20], UseManualForces = true, N = -500, Mx = -100, My = 0,
                }.ToJson()
            };

            var result = new RebarDesignHandler().Run(task, section, new LoadItem(),
                CalcSettings.Default, new TaskRunContext { Database = db });

            Assert.Equal("ok", result.Status);
            Assert.Equal(1, result.TaskId);
            Assert.Equal("rebar_design", result.TaskKind);
            var report = new OpenCS.Reporting.RebarDesignReportProvider().Build(new(task, result));
            Assert.Equal(2, report.Blocks.OfType<OpenCS.Reporting.ReportImage>().Count());
            Assert.Contains(report.Blocks.OfType<OpenCS.Reporting.ReportCalculationStep>(), s => s.StepId == "ndm-max");
            var steps = report.Blocks.OfType<OpenCS.Reporting.ReportCalculationStep>().ToArray();
            Assert.Contains(steps, s => s.StepId.StartsWith("ndm-minimum-"));
            Assert.Contains(steps, s => s.StepId == "ndm-plane-b");
            Assert.Contains(steps, s => s.StepId == "ndm-plane-s");
            Assert.Contains(steps, s => s.Reference.Contains("8.37"));
            Assert.Contains(steps, s => s.Reference.Contains("8.38"));
            Assert.DoesNotContain(report.Blocks, b => b is OpenCS.Reporting.ReportWarning);

            using var document = JsonDocument.Parse(result.DataJson);
            var root = document.RootElement;
            Assert.Equal("ok", root.GetProperty("status").GetString());
            Assert.True(root.GetProperty("totalAreaM2").GetDouble() > 0);
            Assert.True(root.GetProperty("coverM").GetDouble() > 0);

            var zones = root.GetProperty("zones");
            Assert.True(zones.GetArrayLength() > 0);
            foreach (var zone in zones.EnumerateArray())
            {
                Assert.False(string.IsNullOrWhiteSpace(zone.GetProperty("kind").GetString()));
                Assert.True(zone.GetProperty("count").GetInt32() > 0);
                Assert.True(zone.GetProperty("diameterMm").GetInt32() > 0);
                Assert.True(zone.GetProperty("areaM2").GetDouble() > 0);
                Assert.True(zone.GetProperty("positions").GetArrayLength() > 0);
            }

            var combinations = root.GetProperty("combinations");
            Assert.Equal(1, combinations.GetArrayLength());
            Assert.Equal(-500, combinations[0].GetProperty("n").GetDouble(), 6);
            Assert.True(combinations[0].GetProperty("passed").GetBoolean());
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }

    [Fact]
    public void Multirow_JsonSelectionCopyAndStaleLoads()
    {
        var (db,section,path) = RebarDesignTestProject.Create();
        try
        {
            var p = new RebarDesignParams { Exact = true, MaxRows = 2, MinCount = 2, MaxCount = 2,
                DiametersMm = [16,18], UseManualForces = true, N = -100, SurfaceCoverMm = 25,
                StirrupMm = 8, MinPercentOverride = .8 };
            var vm = new OpenCS.ViewModels.RebarDesignParamsVM { AllowManualForces = true };
            vm.Load(p);
            Assert.Equal(2,vm.ToParams().MaxRows);
            Assert.Equal(25,vm.ToParams().SurfaceCoverMm);
            var task = new CalcTask { Id = 13, Kind = "rebar_design", SectionId = section.Id,
                CalcType = CalcType.C, ParamsJson = p.ToJson() };
            var saved = new RebarDesignHandler().Run(task,section,new LoadItem(),
                CalcSettings.Default,new TaskRunContext { Database = db });
            var result = new OpenCS.Views.RebarDesignResultVM(saved,true,null);
            Assert.True(result.Choices.Count > 1, saved.DataJson);
            var selected = result.Choices[1].Result;
            Assert.Contains(selected.Zones,z => z.Row == 2);
            Assert.True(RebarDesignApplyService.Current(db,section,task,result.Source));
            var service = new ParametricRcSectionProjectService(db);
            Assert.True(RebarDesignApplyService.TryApply(section,selected,service,out var error,"copy"),error);
            Assert.True(service.TryGetDefinition(db.CrossSections.Last(),out var copy));
            Assert.Equal(selected.Zones.SelectMany(z => z.Positions),copy.ExtraBars.Select(b => (b.X,b.Y)));
            Assert.True(service.TryGetDefinition(section,out var original));
            Assert.NotNull(original.PerimeterRebar);
            p.Mx = 20;
            task.ParamsJson = p.ToJson();
            Assert.False(RebarDesignApplyService.Current(db,section,task,result.Source));
        }
        finally { db.Dispose(); RebarDesignTestProject.Delete(path); }
    }

    [Fact]
    public void Run_NonParametricSection_ReturnsNotApplicable()
    {
        var (db, _, path) = RebarDesignTestProject.Create();
        try
        {
            var plain = new CrossSection { Tag = "Непараметрическое сечение" };
            var task = new CalcTask
            {
                Id = 2, Kind = "rebar_design", CalcType = CalcType.C, SectionId = plain.Id,
                ParamsJson = new RebarDesignParams
                {
                    DiametersMm = [12, 16, 20], UseManualForces = true, N = -500, Mx = -100, My = 0,
                }.ToJson()
            };

            var result = new RebarDesignHandler().Run(task, plain, new LoadItem(),
                CalcSettings.Default, new TaskRunContext { Database = db });

            Assert.Equal("not_applicable", result.Status);
            using var document = JsonDocument.Parse(result.DataJson);
            var root = document.RootElement;
            Assert.Equal("not_applicable", root.GetProperty("status").GetString());
            Assert.Contains("параметрическим", root.GetProperty("reason").GetString());
            Assert.Equal(0, root.GetProperty("zones").GetArrayLength());
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }
}
