using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>H — шаг разбивки, м. Pattern = Auto (основной режим) — несколько узоров, берётся наименьшее λ;
/// прочие значения, LatticeAngleDeg и Jitter — ручной выбор одного узора.</summary>
public sealed record PlateLimitOptions(double H, MeshPattern Pattern = MeshPattern.Auto, double Jitter = 0, double LatticeAngleDeg = 0)
{
    /// <summary>Разрешить грубое решение и местное сгущение до H у найденных линий излома («конверт»).
    /// Сгущение включается само, только когда равномерная задача велика (RefineAboveVariables): на равномерной
    /// разбивке λ точнее (на «Плита_упругое» 16,59 против 16,88, −1,75 %). false — всегда равномерно.</summary>
    public bool Adaptive { get; init; } = true;
    /// <summary>Порог сгущения: оценка числа переменных ЛП равномерного «конверта» на шаге H, выше которой
    /// включается сгущение. 0 — сгущать всегда (при Adaptive). Подбор замером — см. PlateLimitSolver.</summary>
    public int RefineAboveVariables { get; init; } = PlateLimitSolver.DefaultRefineAboveVariables;
    /// <summary>Сгущать у сторон с |θ| больше этой доли наибольшего поворота.</summary>
    public double RefineThreshold { get; init; } = 0.02;
    /// <summary>Полуширина полосы сгущения в шагах текущего (грубого) уровня.</summary>
    public double RefineBand { get; init; } = 1.5;
    /// <summary>Режим Auto: узор, на грубой ступени отстающий от лучшего больше чем на эту долю, дальше не сгущается.</summary>
    public double PruneMargin { get; init; } = 0.02;
}

/// <summary>Узор разбивки, на котором получен результат.</summary>
public sealed record PlateLimitVariant(MeshPattern Pattern, double LatticeAngleDeg, string Name);

public enum PlateLimitStatus { Ok, InvalidModel, NoMechanism, ZeroCapacity, SolverFailure }

/// <summary>Линия излома — ломаная одного знака: Sign = +1 — растяжение снизу, −1 — сверху.
/// Повороты — у нормированного механизма (работа эталонной нагрузки = 1).</summary>
public sealed record YieldLine(int Sign, IReadOnlyList<Pt> Points, double Length,
    double MeanRotation, double MaxRotation, double Work, double WorkShare);

/// <summary>Результат: Lambda — множитель эталонной нагрузки (оценка сверху). В режиме Auto — лучший
/// (наименьший) из узоров, все узоры — в Variants; проверка по схеме пользователя — в UserPatternCheck.</summary>
public sealed class PlateLimitResult
{
    public PlateLimitStatus Status { get; init; }
    public IReadOnlyList<string> Messages { get; init; } = [];
    public double Lambda { get; init; } = double.NaN;
    public PlateLimitMesh? Mesh { get; init; }
    /// <summary>Узор, давший этот результат.</summary>
    public PlateLimitVariant? Variant { get; init; }
    public double[] Deflection { get; init; } = [];
    public double[] EdgeRotation { get; init; } = [];
    public double[] EdgeWork { get; init; } = [];
    /// <summary>Двойственные цены строк связи по сторонам — задел для оценки снизу (срез 3).</summary>
    public double[] EdgeDual { get; init; } = [];
    public IReadOnlyList<YieldLine> YieldLines { get; init; } = [];
    public int Variables { get; init; }
    public int Constraints { get; init; }
    public int Iterations { get; init; }
    public TimeSpan DiscretizationTime { get; init; }
    public TimeSpan SolverTime { get; init; }
    /// <summary>Полное время: одного узора, а в режиме Auto — всех узоров (параллельно).</summary>
    public TimeSpan TotalTime { get; init; }
    /// <summary>Режим Auto: результаты всех узоров.</summary>
    public IReadOnlyList<PlateLimitResult> Variants { get; init; } = [];
    /// <summary>Режим Auto при заданных линиях пользователя: λ по его схеме излома (дополнительная проверка).</summary>
    public PlateLimitResult? UserPatternCheck { get; init; }

    internal static PlateLimitResult Fail(PlateLimitStatus status, IReadOnlyList<string> messages,
        PlateLimitMesh? mesh = null, PlateLimitVariant? variant = null) =>
        new() { Status = status, Messages = messages, Mesh = mesh, Variant = variant };

    /// <summary>Сгущение: λ и число переменных по ступеням.</summary>
    public IReadOnlyList<string> RefinementSteps { get; init; } = [];

    internal PlateLimitResult WithTimes(TimeSpan disc, TimeSpan lp, TimeSpan total, IReadOnlyList<string> steps) => new()
    {
        Status = Status, Messages = Messages, Lambda = Lambda, Mesh = Mesh, Variant = Variant,
        Deflection = Deflection, EdgeRotation = EdgeRotation, EdgeWork = EdgeWork, EdgeDual = EdgeDual,
        YieldLines = YieldLines, Variables = Variables, Constraints = Constraints, Iterations = Iterations,
        DiscretizationTime = disc, SolverTime = lp, TotalTime = total, RefinementSteps = steps,
    };

    internal PlateLimitResult With(IReadOnlyList<PlateLimitResult> variants, PlateLimitResult? userCheck, TimeSpan total) => new()
    {
        Status = Status, Messages = Messages, Lambda = Lambda, Mesh = Mesh, Variant = Variant,
        Deflection = Deflection, EdgeRotation = EdgeRotation, EdgeWork = EdgeWork, EdgeDual = EdgeDual,
        YieldLines = YieldLines, Variables = Variables, Constraints = Constraints, Iterations = Iterations,
        DiscretizationTime = DiscretizationTime, SolverTime = SolverTime, TotalTime = total,
        Variants = variants, UserPatternCheck = userCheck, RefinementSteps = RefinementSteps,
    };
}
