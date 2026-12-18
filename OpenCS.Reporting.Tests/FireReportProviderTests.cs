using CScore;
using System.Text.Json;
using Xunit;

namespace OpenCS.Reporting.Tests;

public sealed class FireReportProviderTests
{
    static ReportDocument Read(string kind, object data)
    {
        var task = new CalcTask { Kind = kind };
        var result = new CalcResult { Status = "ok", DataJson = JsonSerializer.Serialize(data) };
        return ReportProviderRegistry.CreateDefault().Resolve(task).Build(new ReportContext(task, result));
    }

    [Theory]
    [InlineData("fire_r_check")]
    [InlineData("fire_r_check_batch")]
    [InlineData("fire_r_time")]
    [InlineData("fire_thermal_curvature")]
    public void MissingData_DoesNotPrintVerdict(string kind)
    {
        var d = Read(kind, new { rows = Array.Empty<object>() });
        Assert.IsType<ReportWarning>(Assert.Single(d.Blocks));
    }

    [Fact]
    public void LegacyPackage_NoInventedDetails()
    {
        var d = Read("fire_r_check_batch", new
        {
            passed = false,
            worst_margin = -0.000001,
            rows = new[] { new { num = 9, label = "A", factor = 0.999999, margin = -0.000001, passed = false, governing = "concrete" } }
        });
        Assert.Single(d.Blocks.OfType<ReportWarning>());
        Assert.Contains("0.999999", Assert.Single(d.Blocks.OfType<ReportTable>()).Rows.Single());
        Assert.Empty(d.Blocks.OfType<ReportCalculationStep>());
    }

    static ReportDocument History(double?[] factors, double? time, double? bound = null, bool initial = false, bool rise = false)
        => Read("fire_r_time", new
        {
            r_min = time,
            r_min_lower_bound = bound,
            limit_not_reached = bound.HasValue,
            failed_at_start = initial,
            non_monotone = rise,
            N_target = -10,
            Mx_target = 5,
            My_target = 0,
            refinement = time > 0 ? "linear_between_snapshots" : "none",
            refinement_bracket_min = 0,
            refinement_bracket_max = 20,
            rows = factors.Select((k, i) => new { snapshot_index = i, time_min = i * 10, factor = k, converged = k.HasValue })
        });

    [Fact]
    public void InterpolationUsesReliablePairAndWarnsAboutGapAndRecovery()
    {
        var doc = History([1.2, null, 0.8, 1.1], 10, rise: true);
        Assert.Equal(2, doc.Blocks.OfType<ReportWarning>().Count());
        Assert.Contains(doc.Blocks.OfType<ReportCalculationStep>(), s => s.StepId == "fire-time");
        Assert.Contains("×", Assert.Single(doc.Blocks.OfType<ReportImage>()).Svg);
    }

    [Fact]
    public void BoundAndInitialFailureAreDistinct()
    {
        var bound = History([1.5, 1, null], null, 10);
        Assert.Contains("R ≥ 10", bound.Blocks.OfType<ReportHeading>().First().Text);
        var failed = History([0.9, 0.7], 0, initial: true);
        Assert.Contains("R = 0", failed.Blocks.OfType<ReportHeading>().First().Text);
        Assert.Equal(ReportCalculationStatus.Failed, Assert.Single(failed.Blocks.OfType<ReportCalculationStep>()).Status);
        Assert.Empty(History([null, null], null).Blocks.OfType<ReportCalculationStep>());
    }
}
