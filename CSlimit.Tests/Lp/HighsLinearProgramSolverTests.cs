using System.Diagnostics;
using CSlimit.Lp;
using Xunit;

namespace CSlimit.Tests.Lp;

/// <summary>Замер памяти процесса — без параллельных тестов, иначе рост памяти соседей попадает в замер.</summary>
[CollectionDefinition(nameof(MemoryMeasurement), DisableParallelization = true)]
public class MemoryMeasurement;

[Collection(nameof(MemoryMeasurement))]
public class HighsLinearProgramSolverTests
{
    static readonly HighsLinearProgramSolver Solver = new();

    /// <summary>min −x − y при x + 2y ≤ 4, 3x + y ≤ 6, x, y ≥ 0 → x = 1,6; y = 1,2; −2,8.</summary>
    static LinearProgram SmallLp()
    {
        var b = new LinearProgramBuilder();
        int x = b.AddColumn(-1, 0, double.PositiveInfinity);
        int y = b.AddColumn(-1, 0, double.PositiveInfinity);
        b.AddRow(double.NegativeInfinity, 4, [(x, 1), (y, 2)]);
        b.AddRow(double.NegativeInfinity, 6, [(x, 3), (y, 1)]);
        return b.Build();
    }

    [Fact]
    public void SmallLp_Optimum()
    {
        var r = Solver.Solve(SmallLp());
        Assert.Equal(LpStatus.Optimal, r.Status);
        Assert.Equal(-2.8, r.Objective, 9);
        Assert.Equal(1.6, r.X[0], 9);
        Assert.Equal(1.2, r.X[1], 9);
        Assert.Equal(2, r.RowDual.Length);
    }

    [Fact]
    public void Builder_MergesRepeatedColumnsAndDropsZeros()
    {
        var b = new LinearProgramBuilder();
        int x = b.AddColumn(1, 0, 10);
        int y = b.AddColumn(1, 0, 10);
        b.AddRow(2, 2, [(x, 1), (x, 1), (y, 0)]);
        var lp = b.Build();
        Assert.Equal([0, 1], lp.RowStart);
        Assert.Equal([0], lp.ColIndex);
        Assert.Equal([2.0], lp.Values);
        var r = Solver.Solve(lp);
        Assert.Equal(LpStatus.Optimal, r.Status);
        Assert.Equal(1.0, r.Objective, 9); // 2x = 2 → x = 1, y = 0
    }

    [Fact]
    public void Unbounded_IsReported()
    {
        var b = new LinearProgramBuilder();
        int x = b.AddColumn(-1, 0, double.PositiveInfinity);
        int y = b.AddColumn(0, 0, double.PositiveInfinity);
        b.AddRow(double.NegativeInfinity, 1, [(x, 1), (y, -1)]);
        Assert.Equal(LpStatus.Unbounded, Solver.Solve(b.Build()).Status);
    }

    [Fact]
    public void Infeasible_IsReported()
    {
        var b = new LinearProgramBuilder();
        int x = b.AddColumn(1, 0, double.PositiveInfinity);
        b.AddRow(double.NegativeInfinity, -1, [(x, 1)]);
        Assert.Equal(LpStatus.Infeasible, Solver.Solve(b.Build()).Status);
    }

    [Fact]
    public void ThousandCalls_DoNotLeakNativeMemory()
    {
        var lp = SmallLp();
        for (int i = 0; i < 50; i++) Solver.Solve(lp); // прогрев
        GC.Collect(); GC.WaitForPendingFinalizers();
        long before = Process.GetCurrentProcess().PrivateMemorySize64;
        for (int i = 0; i < 1000; i++) Assert.Equal(LpStatus.Optimal, Solver.Solve(lp).Status);
        GC.Collect(); GC.WaitForPendingFinalizers();
        long grown = Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Assert.True(grown < 50L * 1024 * 1024, $"рост памяти {grown / 1024 / 1024} МБ");
    }
}
