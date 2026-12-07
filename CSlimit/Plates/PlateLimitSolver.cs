using System.Diagnostics;
using CSlimit.Lp;

namespace CSlimit.Plates;

/// <summary>Кинематический МПР для плиты: λ — оценка сверху множителя эталонной нагрузки на данной разбивке.</summary>
public static class PlateLimitSolver
{
    public static PlateLimitResult Solve(PlateLimitModel model, PlateLimitOptions options, ILinearProgramSolver solver,
        CancellationToken cancel = default)
    {
        var errors = PlateLimitModelValidator.Validate(model, options.H);
        if (errors.Count > 0) return PlateLimitResult.Fail(PlateLimitStatus.InvalidModel, errors);

        var sw = Stopwatch.StartNew();
        var mesh = PlateLimitDiscretizer.Build(model, options.H, options.Pattern, options.Jitter);
        var tDisc = sw.Elapsed;
        var (lp, layout) = PlateLimitLp.Assemble(model, mesh);
        if (lp is null) return PlateLimitResult.Fail(PlateLimitStatus.NoMechanism, [layout.Error!], mesh);

        var res = solver.Solve(lp, cancel);
        if (res.Status == LpStatus.Infeasible && options.Pattern == MeshPattern.UserLines)
            return PlateLimitResult.Fail(PlateLimitStatus.NoMechanism,
                ["Заданная схема излома не образует механизма: линии не делят плиту на диски, способные сместиться при закреплениях. Добавьте линии до опор или краёв."], mesh);
        if (res.Status != LpStatus.Optimal)
            return PlateLimitResult.Fail(PlateLimitStatus.SolverFailure, [$"Решатель ЛП не нашёл механизм: {res.Message}."], mesh);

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
            dual[e] = res.RowDual[layout.Row[e]];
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
            Status = status, Messages = messages, Lambda = res.Objective, Mesh = mesh,
            Deflection = w, EdgeRotation = rot, EdgeWork = work, EdgeDual = dual,
            YieldLines = YieldLineExtractor.Extract(mesh, rot, work),
            Variables = lp.Columns, Constraints = lp.Rows, Iterations = res.Iterations,
            DiscretizationTime = tDisc, SolverTime = res.Time,
        };
    }
}
