using System.Text.Json;
using CScore;
using CScore.Design;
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
