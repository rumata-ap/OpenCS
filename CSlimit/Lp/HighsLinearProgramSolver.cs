using System.Diagnostics;
using Highs;

namespace CSlimit.Lp;

/// <summary>ЛП через HiGHS (пакет Highs.Native, MIT). На каждый вызов — свой экземпляр HighsLpSolver.</summary>
public sealed class HighsLinearProgramSolver : ILinearProgramSolver
{
    /// <summary>Опция HiGHS "solver": "choose" (по умолчанию), "simplex", "ipm".</summary>
    public string Algorithm { get; init; } = "choose";
    public double TimeLimitSeconds { get; init; } = double.PositiveInfinity;
    /// <summary>Прочие опции HiGHS по имени (например, "run_crossover" = "off", "parallel" = "on").</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    public LpResult Solve(LinearProgram lp, CancellationToken cancel = default)
    {
        var sw = Stopwatch.StartNew();
        var run = Run(lp, presolve: true, cancel);
        // С presolve HiGHS может ответить «несовместна или неограничена»; без presolve симплекс различает.
        if (run.Status == HighsModelStatus.kUnboundedOrInfeasible)
            run = Run(lp, presolve: false, cancel);
        sw.Stop();
        return run.Status switch
        {
            HighsModelStatus.kOptimal => new(LpStatus.Optimal, run.Objective, run.X, run.RowDual, sw.Elapsed, run.Iterations, ""),
            HighsModelStatus.kInfeasible => new(LpStatus.Infeasible, double.NaN, run.X, run.RowDual, sw.Elapsed, run.Iterations, "задача несовместна"),
            HighsModelStatus.kUnbounded => new(LpStatus.Unbounded, double.NegativeInfinity, run.X, run.RowDual, sw.Elapsed, run.Iterations, "целевая функция не ограничена"),
            _ => new(LpStatus.Failed, double.NaN, run.X, run.RowDual, sw.Elapsed, run.Iterations, run.Note != "" ? run.Note : $"HiGHS: {run.Status}"),
        };
    }

    sealed record RunResult(HighsModelStatus Status, double Objective, double[] X, double[] RowDual, int Iterations, string Note = "");

    RunResult Run(LinearProgram lp, bool presolve, CancellationToken cancel)
    {
        var solver = new HighsLpSolver();
        try
        {
            solver.setBoolOptionValue("output_flag", 0);
            solver.setStringOptionValue("presolve", presolve ? "on" : "off");
            solver.setStringOptionValue("solver", Algorithm);
            if (double.IsFinite(TimeLimitSeconds)) solver.setDoubleOptionValue("time_limit", TimeLimitSeconds);
            foreach (var (name, value) in Options)
                if (solver.setOptionValue(name, value) == HighsStatus.kError)
                    return new(HighsModelStatus.kModelError, double.NaN, [], [], 0, $"опция HiGHS {name} = {value} не принята");
            double inf = solver.getInfinity();
            double Bound(double v) => double.IsPositiveInfinity(v) ? inf : double.IsNegativeInfinity(v) ? -inf : v;

            var model = new HighsModel
            {
                sense = HighsObjectiveSense.kMinimize,
                offset = 0,
                colcost = lp.Cost,
                collower = lp.ColLower.Select(Bound).ToArray(),
                colupper = lp.ColUpper.Select(Bound).ToArray(),
                rowlower = lp.RowLower.Select(Bound).ToArray(),
                rowupper = lp.RowUpper.Select(Bound).ToArray(),
                a_format = HighsMatrixFormat.kRowwise,
                astart = lp.RowStart[..lp.Rows], // C API HiGHS ждёт начала строк без замыкающего элемента
                aindex = lp.ColIndex,
                avalue = lp.Values,
            };
            if (solver.passLp(model) == HighsStatus.kError)
                return new(HighsModelStatus.kLoadError, double.NaN, [], [], 0);
            solver.run(cancel);
            var status = solver.GetModelStatus();
            var sol = solver.getSolution();
            var info = solver.getInfo();
            return new(status, solver.getObjectiveValue(), sol.colvalue, sol.rowdual,
                info.SimplexIterationCount + info.IpmIterationCount + info.PdlpIterationCount);
        }
        finally
        {
            solver.Dispose();
        }
    }
}
