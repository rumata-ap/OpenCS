using CSlimit.Plates;
using Xunit;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

/// <summary>Основной режим: равномерная разбивка с отбором узоров на грубом шаге; сгущение — только
/// когда равномерная задача больше RefineAboveVariables.</summary>
public class PlateLimitRefineChoiceTests
{
    static PlateLimitModel Plate12()
    {
        var m = Rect(12, 12, All(EdgeSupport.Free), PlateMoments.Isotropic(39.2, 39.2));
        foreach (double x in new[] { 0.0, 6, 12 })
            foreach (double y in new[] { 0.0, 6, 12 })
                m.Columns.Add(ColumnTrace.Rectangle(x, y, 0.5, 0.5));
        return m;
    }

    [Fact]
    public void SmallProblem_Uniform_SameLambdaAsPlainCrissCross()
    {
        var m = Plate12();
        var auto = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.5));
        var plain = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.5, MeshPattern.CrissCross) { Adaptive = false });
        Assert.Equal(PlateLimitStatus.Ok, auto.Status);
        Assert.Equal("«конверт»", auto.Variant!.Name);
        Assert.True(Math.Abs(auto.Lambda / plain.Lambda - 1) <= 1e-6, $"Auto {auto.Lambda} против равномерного «конверта» {plain.Lambda}");
        Assert.Equal(plain.Variables, auto.Variables);
        // отбор узоров: грубый равномерный шаг, затем сразу шаг h
        Assert.Equal(2, auto.RefinementSteps.Count);
        Assert.All(auto.RefinementSteps, s => Assert.Contains("равномерно", s));
        Assert.All(auto.Variants, v => Assert.True(v.Lambda >= auto.Lambda));
    }

    [Fact]
    public void LargeProblem_Refines()
    {
        var m = Plate12();
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.25) { RefineAboveVariables = 10_000 });
        Assert.Equal(PlateLimitStatus.Ok, r.Status);
        Assert.True(r.RefinementSteps.Count >= 3, string.Join("; ", r.RefinementSteps));
        Assert.DoesNotContain(r.RefinementSteps, s => s.Contains("равномерно"));
        Assert.True(r.Variables < PlateLimitSolver.EstimateUniformVariables(m, 0.25), "сгущение меньше равномерной задачи");
    }

    [Fact]
    public void NotAdaptive_NeverRefines()
    {
        var r = PlateLimitSolver.Solve(Plate12(), new PlateLimitOptions(0.5) { Adaptive = false, RefineAboveVariables = 0 });
        Assert.Equal(PlateLimitStatus.Ok, r.Status);
        Assert.Empty(r.RefinementSteps);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void Estimate_WithinTenPercentOfUniformMesh(double hole)
    {
        var m = Rect(8, 6, All(EdgeSupport.Simple), PlateMoments.Isotropic(1, 1));
        if (hole > 0) m.Holes.Add(PlateLoop.Rectangle(3, 2, 3 + hole, 2 + hole, EdgeSupport.Free));
        double h = 0.25;
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(h, MeshPattern.CrissCross) { Adaptive = false });
        Assert.True(r.Status == PlateLimitStatus.Ok, string.Join("; ", r.Messages));
        double est = PlateLimitSolver.EstimateUniformVariables(m, h);
        Assert.InRange(est / r.Variables, 0.9, 1.1);
    }
}
