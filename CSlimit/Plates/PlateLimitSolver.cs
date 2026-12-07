using System.Diagnostics;
using CSlimit.Lp;

namespace CSlimit.Plates;

/// <summary>Кинематический МПР для плиты: λ — оценка сверху множителя эталонной нагрузки.
/// Основной режим — MeshPattern.Auto: несколько узоров разбивки считаются параллельно, берётся наименьшее λ
/// (наиболее неблагоприятный найденный механизм). Схема излома пользователя, если задана, проверяется дополнительно.</summary>
public static class PlateLimitSolver
{
    /// <summary>Узоры автоматического режима: «конверт» в осях плиты, «конверт» под 22,5° (другие направления линий),
    /// неструктурированная разбивка.</summary>
    public static readonly IReadOnlyList<PlateLimitVariant> AutoVariants =
    [
        new(MeshPattern.CrissCross, 0, "«конверт»"),
        new(MeshPattern.CrissCross, 22.5, "«конверт» под 22,5°"),
        new(MeshPattern.Unstructured, 0, "неструктурированная"),
    ];

    public static PlateLimitResult Solve(PlateLimitModel model, PlateLimitOptions options, ILinearProgramSolver solver,
        CancellationToken cancel = default)
    {
        var errors = PlateLimitModelValidator.Validate(model, options.H);
        if (errors.Count > 0) return PlateLimitResult.Fail(PlateLimitStatus.InvalidModel, errors);

        if (options.Pattern != MeshPattern.Auto)
            return SolveVariant(model, options.H, new(options.Pattern, options.LatticeAngleDeg, options.Pattern.ToString()),
                options.Jitter, includeUserLines: true, solver, cancel);

        var sw = Stopwatch.StartNew();
        var variants = AutoVariants.ToList();
        bool userCheck = model.UserYieldLines.Count > 0;
        var results = new PlateLimitResult[variants.Count + (userCheck ? 1 : 0)];
        Parallel.For(0, results.Length, new ParallelOptions { CancellationToken = cancel }, i =>
        {
            results[i] = i < variants.Count
                ? SolveVariant(model, options.H, variants[i], 0, includeUserLines: false, solver, cancel)
                : SolveVariant(model, options.H, new(MeshPattern.UserLines, 0, "схема пользователя"), 0, includeUserLines: true, solver, cancel);
        });
        sw.Stop();

        var auto = results.Take(variants.Count).ToList();
        var best = auto.Where(r => r.Status == PlateLimitStatus.Ok).MinBy(r => r.Lambda)
            ?? auto.FirstOrDefault(r => r.Status == PlateLimitStatus.ZeroCapacity)
            ?? auto[0];
        return best.With(auto, userCheck ? results[^1] : null, sw.Elapsed);
    }

    static PlateLimitResult SolveVariant(PlateLimitModel model, double h, PlateLimitVariant variant, double jitter,
        bool includeUserLines, ILinearProgramSolver solver, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        var mesh = PlateLimitDiscretizer.Build(model, h, variant.Pattern, jitter, variant.LatticeAngleDeg, includeUserLines);
        var tDisc = sw.Elapsed;
        var (lp, layout) = PlateLimitLp.Assemble(model, mesh);
        if (lp is null) return PlateLimitResult.Fail(PlateLimitStatus.NoMechanism, [layout.Error!], mesh, variant);

        var res = solver.Solve(lp, cancel);
        if (res.Status == LpStatus.Infeasible && variant.Pattern == MeshPattern.UserLines)
            return PlateLimitResult.Fail(PlateLimitStatus.NoMechanism,
                ["Заданная схема излома не образует механизма: линии не делят плиту на диски, способные сместиться при закреплениях. Добавьте линии до опор или краёв."], mesh, variant);
        if (res.Status != LpStatus.Optimal)
            return PlateLimitResult.Fail(PlateLimitStatus.SolverFailure, [$"Решатель ЛП не нашёл механизм: {res.Message}."], mesh, variant);

        int nv = mesh.Vertices.Length, ne = mesh.Edges.Length;
        var w = new double[nv];
        for (int v = 0; v < nv; v++) if (layout.WCol[v] >= 0) w[v] = res.X[layout.WCol[v]];
        var rot = new double[ne]; var work = new double[ne]; var dual = new double[ne];
        for (int e = 0; e < ne; e++)
        {
            if (layout.Row[e] < 0) continue;
            double p = res.X[layout.PosCol[e]], n = res.X[layout.NegCol[e]];
            rot[e] = p - n;
            work[e] = layout.Length[e] * (layout.MPos[e] * p + layout.MNeg[e] * n);
            dual[e] = res.RowDual.Length > layout.Row[e] ? res.RowDual[layout.Row[e]] : double.NaN;
        }

        var messages = new List<string>();
        var status = PlateLimitStatus.Ok;
        double mMax = new[] { model.Moments }.Concat(model.Zones.Select(z => z.Moments))
            .Max(m => Math.Max(Math.Max(m.MxPos, m.MyPos), Math.Max(m.MxNeg, m.MyNeg)));
        double rotMax = rot.Select(Math.Abs).DefaultIfEmpty(0).Max();
        if (res.Objective <= 1e-9 * mMax * mesh.Scale * rotMax)
        {
            status = PlateLimitStatus.ZeroCapacity;
            messages.Add("λ ≈ 0: часть плиты может сместиться без излома — она не закреплена или отделена линиями с нулевой прочностью.");
        }
        if (mesh.UnmatchedBoundaryEdges > 0)
            messages.Add($"{mesh.UnmatchedBoundaryEdges} сторон на краю разбивки не совпали с контуром — считаются свободными.");

        return new PlateLimitResult
        {
            Status = status, Messages = messages, Lambda = res.Objective, Mesh = mesh, Variant = variant,
            Deflection = w, EdgeRotation = rot, EdgeWork = work, EdgeDual = dual,
            YieldLines = YieldLineExtractor.Extract(mesh, rot, work),
            Variables = lp.Columns, Constraints = lp.Rows, Iterations = res.Iterations,
            DiscretizationTime = tDisc, SolverTime = res.Time, TotalTime = sw.Elapsed,
        };
    }
}
