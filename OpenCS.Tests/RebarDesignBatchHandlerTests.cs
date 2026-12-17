using System.Text.Json;
using CScore;
using CScore.Design;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Пакетная задача подбора продольной арматуры <c>rebar_design_batch</c>:
/// строки проверки по всем сочетаниям набора усилий и одна рекомендация по армированию.
/// </summary>
public sealed class RebarDesignBatchHandlerTests
{
    [Fact]
    public void TaskRunner_RegistersRebarDesignBatch()
        => Assert.Contains("rebar_design_batch", TaskRunner.KindList);

    [Fact]
    public void Run_BatchForceSet_ReturnsRowsAndOneRecommendation()
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var set = new ForceSet
            {
                Tag = "РСУ",
                Items =
                [
                    new LoadItem { N = -500, Mx = -100 },
                    new LoadItem { N = -800, Mx = -60, My = 40 },
                ]
            };
            ForceSetAuthoring.Save(db, set);
            var task = new CalcTask
            {
                Id = 2, Kind = "rebar_design_batch", CalcType = CalcType.C,
                SectionId = section.Id, ForceSetId = set.Id,
                ParamsJson = new RebarDesignParams { DiametersMm = [12, 16, 20, 25] }.ToJson()
            };

            var result = new RebarDesignBatchHandler().Run(task, section, new LoadItem(),
                CalcSettings.Default, new TaskRunContext { Database = db });

            Assert.Equal("ok", result.Status);
            Assert.Equal(2, result.TaskId);
            Assert.Equal("rebar_design_batch", result.TaskKind);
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
            Assert.True(root.GetProperty("percent").GetDouble() > 0);
            Assert.True(root.GetProperty("coverM").GetDouble() > 0);
            Assert.True(root.GetProperty("isBiaxial").GetBoolean());
            Assert.True(root.GetProperty("variantsChecked").GetInt32() > 0);

            var zones = root.GetProperty("zones");
            Assert.True(zones.GetArrayLength() > 0);
            foreach (var zone in zones.EnumerateArray())
            {
                Assert.False(string.IsNullOrWhiteSpace(zone.GetProperty("kind").GetString()));
                Assert.True(zone.GetProperty("count").GetInt32() > 0);
                Assert.True(zone.GetProperty("areaM2").GetDouble() > 0);
            }

            var rows = root.GetProperty("rows");
            Assert.Equal(2, rows.GetArrayLength());
            Assert.Equal(-500, rows[0].GetProperty("n").GetDouble(), 6);
            Assert.Equal(-100, rows[0].GetProperty("mx").GetDouble(), 6);
            Assert.Equal(40, rows[1].GetProperty("my").GetDouble(), 6);
            foreach (var row in rows.EnumerateArray())
            {
                Assert.True(row.GetProperty("passed").GetBoolean());
                Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("governing").GetString()));
                Assert.True(row.GetProperty("utilization").GetDouble() > 0);
            }

            Assert.InRange(root.GetProperty("worstCombinationIndex").GetInt32(), 0, 1);
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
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
                Id = 3, Kind = "rebar_design_batch", CalcType = CalcType.C,
                SectionId = plain.Id, ForceSetId = 1, ParamsJson = "{}"
            };

            var result = new RebarDesignBatchHandler().Run(task, plain, new LoadItem(),
                CalcSettings.Default, new TaskRunContext { Database = db });

            Assert.Equal("not_applicable", result.Status);
            using var document = JsonDocument.Parse(result.DataJson);
            var root = document.RootElement;
            Assert.Equal("not_applicable", root.GetProperty("status").GetString());
            Assert.Contains("параметрическим", root.GetProperty("reason").GetString());
            Assert.Equal(0, root.GetProperty("rows").GetArrayLength());
            Assert.Equal(0, root.GetProperty("zones").GetArrayLength());
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Run_EmptyOrMissingForceSet_ReturnsNotApplicable(bool emptySet)
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            int forceSetId;
            string reasonFragment;
            if (emptySet)
            {
                var empty = new ForceSet { Tag = "Пустой набор" };
                db.SaveForceSet(empty);
                db.ForceSets.Add(empty);
                forceSetId = empty.Id;
                reasonFragment = "пуст";
            }
            else
            {
                forceSetId = 9999;
                reasonFragment = "не найден";
            }

            var task = new CalcTask
            {
                Id = 4, Kind = "rebar_design_batch", CalcType = CalcType.C,
                SectionId = section.Id, ForceSetId = forceSetId,
                ParamsJson = new RebarDesignParams { DiametersMm = [16] }.ToJson()
            };

            var result = new RebarDesignBatchHandler().Run(task, section, new LoadItem(),
                CalcSettings.Default, new TaskRunContext { Database = db });

            Assert.Equal("not_applicable", result.Status);
            using var document = JsonDocument.Parse(result.DataJson);
            var root = document.RootElement;
            Assert.Equal("not_applicable", root.GetProperty("status").GetString());
            Assert.Contains(reasonFragment, root.GetProperty("reason").GetString());
            Assert.Equal(0, root.GetProperty("rows").GetArrayLength());
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }
}
