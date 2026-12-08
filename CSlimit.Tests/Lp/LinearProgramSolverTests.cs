using System.Diagnostics;
using CSlimit.Lp;
using CSlimit.Plates;
using Xunit;

namespace CSlimit.Tests.Lp;

/// <summary>Замер памяти процесса — без параллельных тестов, иначе рост памяти соседей попадает в замер.</summary>
[CollectionDefinition(nameof(MemoryMeasurement), DisableParallelization = true)]
public class MemoryMeasurement;

/// <summary>Общие проверки решателя ЛП — для HiGHS и Clarabel одинаковые.</summary>
[Collection(nameof(MemoryMeasurement))]
public abstract class LinearProgramSolverTests(ILinearProgramSolver solver, int digits)
{
    protected ILinearProgramSolver Solver { get; } = solver;

    /// <summary>min −x − y при x + 2y ≤ 4, 3x + y ≤ 6, x, y ≥ 0 → x = 1,6; y = 1,2; −2,8.</summary>
    internal static LinearProgram SmallLp()
    {
        var b = new LinearProgramBuilder();
        int x = b.AddColumn(-1, 0, double.PositiveInfinity);
        int y = b.AddColumn(-1, 0, double.PositiveInfinity);
        b.AddRow(double.NegativeInfinity, 4, [(x, 1), (y, 2)]);
        b.AddRow(double.NegativeInfinity, 6, [(x, 3), (y, 1)]);
        return b.Build();
    }

    /// <summary>Все виды границ: равенство, двусторонняя строка, нижняя строка, закреплённый столбец,
    /// столбец с отрицательной нижней и конечной верхней границей, свободный столбец.
    /// min x − y + 2z + w: x + y + z = 3; 1 ≤ x − y ≤ 2; y + w ≥ 0,5; z = 0,25; −1 ≤ x ≤ 5; y ≥ 0; w свободен.
    /// Оптимум: z = 0,25; x − y = 1 (нижняя граница), y + w = 0,5; x + y = 2,75 → x = 1,875; y = 0,875; w = −0,375;
    /// цель 1,875 − 0,875 + 0,5 − 0,375 = 1,125.</summary>
    internal static LinearProgram MixedLp()
    {
        var b = new LinearProgramBuilder();
        int x = b.AddColumn(1, -1, 5);
        int y = b.AddColumn(-1, 0, double.PositiveInfinity);
        int z = b.AddColumn(2, 0.25, 0.25);
        int w = b.AddColumn(1, double.NegativeInfinity, double.PositiveInfinity);
        b.AddRow(3, 3, [(x, 1), (y, 1), (z, 1)]);
        b.AddRow(1, 2, [(x, 1), (y, -1)]);
        b.AddRow(0.5, double.PositiveInfinity, [(y, 1), (w, 1)]);
        return b.Build();
    }

    [Fact]
    public void SmallLp_Optimum()
    {
        var r = Solver.Solve(SmallLp());
        Assert.Equal(LpStatus.Optimal, r.Status);
        Assert.Equal(-2.8, r.Objective, digits);
        Assert.Equal(1.6, r.X[0], digits);
        Assert.Equal(1.2, r.X[1], digits);
        Assert.Equal(2, r.RowDual.Length);
    }

    [Fact]
    public void MixedBounds_Optimum()
    {
        var r = Solver.Solve(MixedLp());
        Assert.Equal(LpStatus.Optimal, r.Status);
        Assert.Equal(1.125, r.Objective, digits);
        double[] expected = [1.875, 0.875, 0.25, -0.375];
        for (int j = 0; j < 4; j++) Assert.Equal(expected[j], r.X[j], digits);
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
        Assert.Equal(1.0, r.Objective, digits); // 2x = 2 → x = 1, y = 0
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

public class HighsLinearProgramSolverTests() : LinearProgramSolverTests(new HighsLinearProgramSolver(), 9);

/// <summary>Clarabel — внутренняя точка без восстановления вершины: точность ~1e-8, сравнение до 7 знаков.</summary>
public class ClarabelLinearProgramSolverTests() : LinearProgramSolverTests(new ClarabelLinearProgramSolver(), 7)
{
    /// <summary>Двойственные цены строк — в соглашении HiGHS (по ним в срезе 3 строится статическое поле).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RowDual_MatchesHighsConvention(bool mixed)
    {
        var lp = mixed ? MixedLp() : SmallLp();
        var c = Solver.Solve(lp);
        var h = new HighsLinearProgramSolver { Algorithm = "simplex" }.Solve(lp);
        Assert.Equal(LpStatus.Optimal, c.Status);
        Assert.Equal(LpStatus.Optimal, h.Status);
        for (int i = 0; i < lp.Rows; i++) Assert.Equal(h.RowDual[i], c.RowDual[i], 6);
    }

    [Fact]
    public void FaerDirectSolver_GivesSameOptimum()
    {
        var r = new ClarabelLinearProgramSolver { DirectSolver = ClarabelDirectSolver.Faer, MaxThreads = 0 }.Solve(MixedLp());
        Assert.Equal(LpStatus.Optimal, r.Status);
        Assert.Equal(1.125, r.Objective, 7);
    }

    [Fact]
    public void Fallback_UsesBackupOnlyOnFailure()
    {
        var failing = new FailingSolver();
        var f = new FallbackLinearProgramSolver(failing, new HighsLinearProgramSolver(), "HiGHS");
        var r = f.Solve(SmallLp());
        Assert.Equal(LpStatus.Optimal, r.Status);
        Assert.Equal(-2.8, r.Objective, 9);
        Assert.Contains("запасным решателем HiGHS", r.Message);

        var ok = new FallbackLinearProgramSolver(Solver, failing, "сбойный");
        Assert.Equal("", ok.Solve(SmallLp()).Message);
        var inf = new LinearProgramBuilder();
        int x = inf.AddColumn(1, 0, double.PositiveInfinity);
        inf.AddRow(double.NegativeInfinity, -1, [(x, 1)]);
        Assert.Equal(LpStatus.Infeasible, ok.Solve(inf.Build()).Status); // не сбой — запасной не нужен
    }

    sealed class FailingSolver : ILinearProgramSolver
    {
        public LpResult Solve(LinearProgram lp, CancellationToken cancel = default) =>
            new(LpStatus.Failed, double.NaN, new double[lp.Columns], [], TimeSpan.Zero, 0, "проба сбоя");
    }

    [Fact]
    public void DefaultPlateSolver_IsClarabel()
    {
        var f = Assert.IsType<FallbackLinearProgramSolver>(PlateLimitSolver.DefaultLp);
        Assert.IsType<ClarabelLinearProgramSolver>(f.Primary);
        Assert.IsType<HighsLinearProgramSolver>(f.Backup);
    }
}
