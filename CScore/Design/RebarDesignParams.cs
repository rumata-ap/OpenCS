using System.Text.Json;

namespace CScore.Design;

/// <summary>
/// Параметры задачи подбора продольной арматуры (<c>rebar_design</c> и <c>rebar_design_batch</c>):
/// сортамент и конструктивные ограничения, режим симметрии, учёт η, ручные усилия.
/// Хранятся в <c>CalcTask.ParamsJson</c>; в <see cref="RebarDesignOptions"/> превращаются исполнителем задачи.
/// </summary>
public sealed class RebarDesignParams
{
    /// <summary>Допустимые диаметры стержней, мм.</summary>
    public int[] DiametersMm { get; set; } = [10, 12, 14, 16, 18, 20, 22, 25, 28, 32];

    /// <summary>Минимальное расстояние в свету между стержнями, мм.</summary>
    public double MinSpacingMm { get; set; } = 25;

    /// <summary>Минимальное число стержней в зоне.</summary>
    public int MinCount { get; set; }

    /// <summary>Максимальное число стержней в зоне.</summary>
    public int MaxCount { get; set; } = 6;

    /// <summary>"auto" | "none" | "mx" | "my" | "both".</summary>
    public string Symmetry { get; set; } = "auto";

    /// <summary>Переопределение минимального процента армирования, %; null — по СП 63.</summary>
    public double? MinPercentOverride { get; set; }

    /// <summary>Максимальный процент армирования, %.</summary>
    public double MaxPercent { get; set; } = 5.0;

    /// <summary>Параметры учёта продольного изгиба (η, п. 8.1.15 СП 63.13330); null — без учёта η.</summary>
    public CScore.Fem.FemEtaParams? Eta { get; set; }

    /// <summary>Усилия заданы вручную, а не строкой набора.</summary>
    public bool UseManualForces { get; set; }

    /// <summary>Ручная продольная сила N, кН.</summary>
    public double N { get; set; }

    /// <summary>Ручной момент Mx, кН·м.</summary>
    public double Mx { get; set; }

    /// <summary>Ручной момент My, кН·м.</summary>
    public double My { get; set; }

    /// <summary>Разобрать JSON-параметры задачи; null, пустая строка, «{}» и ошибка — умолчания.</summary>
    public static RebarDesignParams Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
            return new RebarDesignParams();

        try
        {
            return JsonSerializer.Deserialize<RebarDesignParams>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new RebarDesignParams();
        }
        catch
        {
            return new RebarDesignParams();
        }
    }

    /// <summary>Сериализовать параметры задачи (camelCase, как у остальных задач).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    });
}
