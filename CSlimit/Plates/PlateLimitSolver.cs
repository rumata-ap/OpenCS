using System.Diagnostics;
using CSlimit.Geometry;
using CSlimit.Lp;

namespace CSlimit.Plates;

/// <summary>Кинематический МПР для плиты: λ — оценка сверху множителя эталонной нагрузки.
/// Основной режим — MeshPattern.Auto: несколько узоров разбивки считаются параллельно, берётся наименьшее λ
/// (наиболее неблагоприятный найденный механизм). Схема излома пользователя, если задана, проверяется дополнительно.</summary>
public static class PlateLimitSolver
{
    /// <summary>Узоры автоматического режима: «конверт» в осях плиты и «конверт» под 22,5° (другие направления линий).
    /// Неструктурированная разбивка на пробах ни разу не дала меньшего λ и считается дольше — только вручную.</summary>
    public static readonly IReadOnlyList<PlateLimitVariant> AutoVariants =
    [
        new(MeshPattern.CrissCross, 0, "«конверт»"),
        new(MeshPattern.CrissCross, 22.5, "«конверт» под 22,5°"),
    ];

    /// <summary>HiGHS для плит: метод внутренней точки без crossover — на «Плита_упругое» в 3 раза быстрее
    /// симплекса при том же λ (точная вершина не нужна). Запасной решатель и перекрёстная проверка.</summary>
    public static HighsLinearProgramSolver HighsLp { get; } = new()
    {
        Algorithm = "ipm",
        Options = new Dictionary<string, string> { ["run_crossover"] = "off" },
    };

    /// <summary>Clarabel (QDLDL) — на «Плита_упругое» в 20–75 раз быстрее HiGHS ipm при том же λ.</summary>
    public static ClarabelLinearProgramSolver ClarabelLp { get; } = new();

    /// <summary>Решатель ЛП по умолчанию: Clarabel, при его сбое — HiGHS.</summary>
    public static ILinearProgramSolver DefaultLp { get; } = new FallbackLinearProgramSolver(ClarabelLp, HighsLp, "HiGHS");

    public static PlateLimitResult Solve(PlateLimitModel model, PlateLimitOptions options, CancellationToken cancel = default) =>
        Solve(model, options, DefaultLp, cancel);

    public static PlateLimitResult Solve(PlateLimitModel model, PlateLimitOptions options, ILinearProgramSolver solver,
        CancellationToken cancel = default)
    {
        var errors = PlateLimitModelValidator.Validate(model, options.H);
        if (errors.Count > 0) return PlateLimitResult.Fail(PlateLimitStatus.InvalidModel, errors);

        if (options.Pattern != MeshPattern.Auto)
            return SolveVariants(model, options,
                [new Run(new(options.Pattern, options.LatticeAngleDeg, options.Pattern.ToString()), options.Jitter, IncludeUserLines: true)],
                solver, cancel)[0];

        bool userCheck = model.UserYieldLines.Count > 0;
        var runs = AutoVariants.Select(v => new Run(v, 0, IncludeUserLines: false)).ToList();
        if (userCheck) runs.Add(new Run(new(MeshPattern.UserLines, 0, "схема пользователя"), 0, IncludeUserLines: true));
        var sw = Stopwatch.StartNew();
        var results = SolveVariants(model, options, runs, solver, cancel);
        sw.Stop();

        var auto = results.Take(AutoVariants.Count).ToList();
        var finished = auto.Where((r, i) => !runs[i].Pruned).ToList();
        var best = finished.Where(r => r.Status == PlateLimitStatus.Ok).MinBy(r => r.Lambda)
            ?? auto.Where(r => r.Status == PlateLimitStatus.Ok).MinBy(r => r.Lambda)
            ?? auto.FirstOrDefault(r => r.Status == PlateLimitStatus.ZeroCapacity)
            ?? auto[0];
        return best.With(auto, userCheck ? results[^1] : null, sw.Elapsed);
    }

    /// <summary>Расчёт одного узора: состояние сгущения по ступеням.</summary>
    sealed record Run(PlateLimitVariant Variant, double Jitter, bool IncludeUserLines)
    {
        public RefinementField? Field { get; set; }
        public PlateLimitResult? Result { get; set; }
        public List<string> Steps { get; } = [];
        public TimeSpan Disc { get; set; }
        public TimeSpan Lp { get; set; }
        public TimeSpan Elapsed { get; set; }
        public bool Active { get; set; } = true;
        /// <summary>Отбор узоров на грубом равномерном шаге перед расчётом на шаге h (без сгущения).</summary>
        public bool Screen { get; set; }
        /// <summary>Отстал от лучшего узора на грубой ступени и дальше не сгущался.</summary>
        public bool Pruned { get; set; }
    }

    /// <summary>Порог сгущения по умолчанию (оценка переменных равномерного «конверта»), подобран замером
    /// на «Плита_упругое» с Clarabel (08.12.2026): до 113 тыс. переменных равномерная разбивка не дольше сгущения
    /// (9,4 против 8,4 с) и точнее; при 162 тыс. — 11,2 против 2,6 с, при 288 тыс. — 25,6 против 6,4 с.</summary>
    public const int DefaultRefineAboveVariables = 150_000;

    /// <summary>Переменных ЛП на ячейку h × h равномерного «конверта» (вершины, θ⁺/θ⁻ сторон): «Плита_упругое»
    /// 71 961 при h = 0,25 и 288 081 при h = 0,125 на 324 м² — 13,9.</summary>
    const double VariablesPerCell = 13.9;

    /// <summary>Оценка числа переменных ЛП равномерного «конверта» на шаге h — по площади плиты без отверстий.</summary>
    public static double EstimateUniformVariables(PlateLimitModel model, double h)
    {
        double area = Math.Abs(Geom2D.SignedArea(model.Outer.Points)) - model.Holes.Sum(o => Math.Abs(Geom2D.SignedArea(o.Points)));
        return VariablesPerCell * Math.Max(area, 0) / (h * h);
    }

    /// <summary>Узоры считаются ступенями вместе (параллельно). Равномерная задача мала (≤ RefineAboveVariables):
    /// отбор узоров на грубом шаге h·2^L, затем оставшиеся — равномерно на шаге h. Велика: шаг h·2^L на всей
    /// плите, затем до h в полосах у линий излома. После грубой ступени узор, отстающий от лучшего больше чем
    /// на PruneMargin, дальше не считается. Узоры не «конверт» и Adaptive = false — один раз на шаге h.</summary>
    static List<PlateLimitResult> SolveVariants(PlateLimitModel model, PlateLimitOptions options, List<Run> runs,
        ILinearProgramSolver solver, CancellationToken cancel)
    {
        double h = options.H;
        double scale = new PlateDomain(model).Scale;
        int maxLevel = Math.Max(0, (int)Math.Floor(Math.Log2(scale / (16 * h))));
        bool refine = options.Adaptive && EstimateUniformVariables(model, h) > options.RefineAboveVariables;
        foreach (var run in runs)
            if (refine && run.Variant.Pattern == MeshPattern.CrissCross && run.Jitter == 0)
                run.Field = new RefinementField(h, maxLevel, scale);
            else if (!refine && options.Adaptive && !run.IncludeUserLines && maxLevel > 0)
                run.Screen = true;
        if (runs.Count(r => r.Screen) < 2)
            foreach (var run in runs) run.Screen = false; // отбирать не из чего
        int start = runs.Any(r => r.Field is not null || r.Screen) ? maxLevel : 0;
        var po = new ParallelOptions { CancellationToken = cancel };

        for (int level = start; level >= 0; level--)
        {
            int lv = level;
            // Отбор без сгущения: одна грубая ступень, промежуточные пропускаются.
            if (lv > 0 && lv < start && !runs.Any(r => r.Active && r.Field is not null)) continue;
            var now = runs.Where(r => r.Active && (r.Field is not null || r.Screen || lv == 0)).ToList();
            Parallel.ForEach(now, po, run => Step(model, options, run, lv, solver, cancel));
            if (level == 0) break;

            var ok = runs.Where(r => r.Active && (r.Field is not null || r.Screen) && r.Result?.Status == PlateLimitStatus.Ok).ToList();
            if (ok.Count > 1)
            {
                double min = ok.Min(r => r.Result!.Lambda);
                foreach (var r in ok.Where(r => r.Result!.Lambda > min * (1 + options.PruneMargin)))
                {
                    r.Active = false; r.Pruned = true;
                    r.Steps.Add(FormattableString.Invariant($"на {(r.Result!.Lambda / min - 1) * 100:F1} % выше лучшего узора — дальше не {(r.Screen ? "считается" : "сгущается")}"));
                }
            }
        }
        return runs.Select(r => r.Result!.WithTimes(r.Disc, r.Lp, r.Elapsed, r.Steps)).ToList();
    }

    static void Step(PlateLimitModel model, PlateLimitOptions options, Run run, int level, ILinearProgramSolver solver, CancellationToken cancel)
    {
        double h = options.H;
        var v = run.Variant;
        var sw = Stopwatch.StartNew();
        PlateLimitMesh mesh;
        if (run.Field is null)
            mesh = PlateLimitDiscretizer.Build(model, h * (1 << level), v.Pattern, run.Jitter, v.LatticeAngleDeg, run.IncludeUserLines);
        else
        {
            try { mesh = PlateLimitDiscretizer.Build(model, h, v.Pattern, 0, v.LatticeAngleDeg, run.IncludeUserLines, run.Field); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Сбой триангуляции на переходах уровней — откат на равномерную разбивку, а не исключение пользователю.
                run.Steps.Add($"сгущение прервано ({ex.Message}) — расчёт на равномерной разбивке");
                run.Field = null;
                level = 0;
                mesh = PlateLimitDiscretizer.Build(model, h, v.Pattern, 0, v.LatticeAngleDeg, run.IncludeUserLines);
            }
        }
        var r = SolveOnMesh(model, mesh, v, solver, sw, cancel);
        run.Result = r;
        run.Disc += r.DiscretizationTime; run.Lp += r.SolverTime; run.Elapsed += sw.Elapsed;
        if (run.Field is not null || run.Screen)
            run.Steps.Add(FormattableString.Invariant($"шаг {h * (1 << level):G3} м{(run.Screen ? " равномерно" : "")}: λ = {r.Lambda:G6}, переменных {r.Variables}, ЛП {r.SolverTime.TotalSeconds:F2} с"));
        if (r.Status != PlateLimitStatus.Ok || level == 0) { run.Active = false; return; }
        if (run.Field is null) return; // отбор узоров: дальше сразу шаг h

        double max = r.EdgeRotation.Select(Math.Abs).DefaultIfEmpty(0).Max();
        double radius = options.RefineBand * h * (1 << level);
        for (int e = 0; e < r.EdgeRotation.Length; e++)
            if (Math.Abs(r.EdgeRotation[e]) > options.RefineThreshold * max)
                run.Field.Mark(mesh.Vertices[mesh.Edges[e].A], mesh.Vertices[mesh.Edges[e].B], level - 1, radius);
    }

    static PlateLimitResult SolveOnMesh(PlateLimitModel model, PlateLimitMesh mesh, PlateLimitVariant variant,
        ILinearProgramSolver solver, Stopwatch sw, CancellationToken cancel)
    {
        var tDisc = sw.Elapsed;
        var (lp, layout) = PlateLimitLp.Assemble(model, mesh);
        if (lp is null)
            return PlateLimitResult.Fail(layout.Degenerate ? PlateLimitStatus.InvalidModel : PlateLimitStatus.NoMechanism,
                [layout.Error!], mesh, variant);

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
        if (res.Message != "") messages.Add(res.Message);
        var status = PlateLimitStatus.Ok;
        double mMax = new[] { model.Moments }.Concat(model.Zones.Select(z => z.Moments))
            .Concat(model.MomentField is null ? [] : mesh.TriangleMoments.OfType<PlateMoments>())
            .Max(m => Math.Max(Math.Max(m.MxPos, m.MyPos), Math.Max(m.MxNeg, m.MyNeg)));
        // Характерный масштаб λ: m·L / (полная эталонная нагрузка). Метод внутренней точки без crossover
        // вместо точного нуля даёт ~1e-8 от масштаба, поэтому сравнение — с долей 1e-6.
        double totalLoad = Enumerable.Range(0, mesh.Triangles.Length)
            .Where(t => !mesh.RigidTriangle[t]).Sum(t => Math.Abs(mesh.TriangleLoad[t]) * mesh.TriangleArea(t))
            + mesh.VertexForce.Sum(Math.Abs);
        double lambdaScale = totalLoad > 0 ? mMax * mesh.Scale / totalLoad : 0;
        if (res.Objective <= 1e-6 * lambdaScale)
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
