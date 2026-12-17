using System;
using System.Collections.Generic;

namespace CScore.Design;

/// <summary>Итоговый статус подбора армирования.</summary>
public enum RebarDesignStatus
{
    /// <summary>Подобрано армирование, проходящее все сочетания и конструктивные ограничения.</summary>
    Ok,
    /// <summary>Армирование не проходит все сочетания или ограничения.</summary>
    NotPassed,
    /// <summary>Сечение или сочетания неприменимы для подбора.</summary>
    NotApplicable,
    /// <summary>Ошибка расчёта.</summary>
    Error,
}

/// <summary>Определяющий критерий в проверке сочетания.</summary>
public enum RebarDesignGoverning
{
    /// <summary>Критерий не определён.</summary>
    None,
    /// <summary>Прочность сжатого бетона (ε_b/ε_b,ult).</summary>
    Concrete,
    /// <summary>Прочность растянутой арматуры (ε_s/ε_s,ult).</summary>
    Rebar,
    /// <summary>Потеря устойчивости по η (п. 8.1.15).</summary>
    Stability,
}

/// <summary>Результат армирования одной зоны раскладки.</summary>
/// <param name="Kind">Вид зоны.</param>
/// <param name="Count">Число стержней.</param>
/// <param name="DiameterMm">Диаметр стержней, мм.</param>
/// <param name="AreaM2">Суммарная площадь стержней зоны, м².</param>
/// <param name="Positions">Координаты центров стержней, м.</param>
/// <param name="CenterCoordinateM">Координата центра зоны (Y для горизонтальной грани, X для вертикальной), м.</param>
/// <param name="ClearSpacingM">Минимальное расстояние в свету между стержнями зоны, м.</param>
public sealed record RebarDesignZoneResult(
    RebarDesignZoneKind Kind, int Count, int DiameterMm, double AreaM2,
    IReadOnlyList<(double X, double Y)> Positions,
    double? CenterCoordinateM, double? ClearSpacingM)
{
    /// <summary>Номер ряда от поверхности.</summary>
    public int Row { get; init; } = 1;
    public double? RowGapM { get; init; }
}

/// <summary>Результат проверки одного сочетания усилий.</summary>
/// <param name="Index">Индекс сочетания (0-based).</param>
/// <param name="Label">Метка сочетания.</param>
/// <param name="N">Продольная сила, кН.</param>
/// <param name="Mx">Момент Mx, кН·м.</param>
/// <param name="My">Момент My, кН·м.</param>
/// <param name="Passed">Проходит ли сочетание.</param>
/// <param name="Utilization">Запас по прочности (η).</param>
/// <param name="Governing">Определяющий критерий.</param>
public sealed record RebarDesignCombinationResult(
    int Index, string Label, double N, double Mx, double My,
    bool Passed, double Utilization, RebarDesignGoverning Governing)
{
    /// <summary>Состояние при проверке сочетания для трассировки без повторного решения.</summary>
    public NdmCheckResult? Check { get; init; }
}

/// <summary>Оценка варианта армирования по набору сочетаний.</summary>
/// <param name="Passed">Проходит ли вариант все сочетания.</param>
/// <param name="Utilization">Максимальный запас η по сочетаниям.</param>
/// <param name="WorstLoad">Худшее сочетание.</param>
/// <param name="Governing">Определяющий критерий худшего сочетания.</param>
/// <param name="Zones">Результат по зонам.</param>
/// <param name="TotalAreaM2">Суммарная площадь арматуры, м².</param>
/// <param name="Percent">Процент армирования, %.</param>
public sealed record CandidateEvaluation(
    bool Passed, double Utilization, LoadItem? WorstLoad,
    RebarDesignGoverning Governing,
    IReadOnlyList<RebarDesignZoneResult> Zones,
    double TotalAreaM2, double Percent)
{
    /// <summary>Результаты по всем проверенным сочетаниям.</summary>
    public IReadOnlyList<RebarDesignCombinationResult> Combinations { get; init; } = [];

    /// <summary>Индекс худшего сочетания (0-based), null — сочетаний нет.</summary>
    public int? WorstCombinationIndex { get; init; }
}

/// <summary>
/// Публичный результат подбора продольной арматуры: рекомендация по зонам,
/// процент армирования, запас и худшее сочетание.
/// </summary>
public sealed class RebarDesignResult
{
    /// <summary>Минимум для грани или всего сечения. Размеры в метрах.</summary>
    public sealed record MinimumCheck(string? Face, double Percent, double? WidthM,
        double? EffectiveDepthM, double ActualM2, double RequiredM2, bool Passed);

    /// <summary>Проверки минимальной площади показанного варианта по п. 10.3.6.</summary>
    public IReadOnlyList<MinimumCheck> MinimumChecks { get; init; } = [];

    /// <summary>Оптимум доказан для заданного пространства рядов и критериев.</summary>
    public bool Optimal { get; init; }
    public bool BudgetExhausted { get; init; }
    public int Unresolved { get; init; }
    public long Visited { get; init; }
    public long GeometryRejected { get; init; }
    public long BoundRejected { get; init; }
    public bool ExplicitPositions { get; init; }
    public IReadOnlyList<CandidateEvaluation> Alternatives { get; init; } = [];
    public required RebarDesignStatus Status { get; init; }

    /// <summary>Причина статуса (для NotApplicable/Error/NotPassed).</summary>
    public string? Reason { get; init; }

    /// <summary>Рекомендуемое армирование по зонам.</summary>
    public required IReadOnlyList<RebarDesignZoneResult> Zones { get; init; }

    /// <summary>Суммарная площадь продольной арматуры, м².</summary>
    public double TotalAreaM2 { get; init; }

    /// <summary>Процент армирования от площади бетона, %.</summary>
    public double Percent { get; init; }

    /// <summary>Максимальный запас η по сочетаниям.</summary>
    public double Utilization { get; init; }

    /// <summary>Индекс худшего сочетания (0-based), null — сочетаний нет.</summary>
    public int? WorstCombinationIndex { get; init; }

    /// <summary>Результаты по сочетаниям.</summary>
    public IReadOnlyList<RebarDesignCombinationResult> Combinations { get; init; } = [];

    /// <summary>Сколько вариантов армирования проверено.</summary>
    public int VariantsChecked { get; init; }

    /// <summary>Время поиска.</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>Двухосная контурная раскладка (иначе — верх/низ).</summary>
    public bool IsBiaxial { get; init; }

    /// <summary>Защитный слой, м — для применения к параметрическому сечению.</summary>
    public double CoverM { get; init; }

    /// <summary>Создаёт неприменимый результат с причиной.</summary>
    public static RebarDesignResult NotApplicable(string reason) => new()
    {
        Status = RebarDesignStatus.NotApplicable,
        Reason = reason,
        Zones = [],
    };
}
