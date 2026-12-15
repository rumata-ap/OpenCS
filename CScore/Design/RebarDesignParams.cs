using System.Text.Json;

namespace CScore.Design;

/// <summary>
/// Параметры задачи подбора продольной арматуры (<c>rebar_design</c> и <c>rebar_design_batch</c>):
/// сортамент и конструктивные ограничения, режим симметрии, учёт η, ручные усилия.
/// Хранятся в <c>CalcTask.ParamsJson</c>; в <see cref="RebarDesignOptions"/> превращаются исполнителем задачи.
/// </summary>
public sealed class RebarDesignParams
{
    /// <summary>Максимум рядов у каждой грани.</summary>
    public int MaxRows { get; set; } = 1;
    /// <summary>Минимальный просвет по вертикали, мм.</summary>
    public double VerticalSpacingMm { get; set; } = 30;
    /// <summary>Слой до наружной поверхности каркаса, мм. Пустое значение сохраняет оси.</summary>
    public double? SurfaceCoverMm { get; set; }
    /// <summary>Диаметр хомута, мм.</summary>
    public double StirrupMm { get; set; }
    /// <summary>Вертикальное положение стержней при бетонировании.</summary>
    public bool VerticalCasting { get; set; }
    /// <summary>Один диаметр во всех рядах.</summary>
    public bool SameDiameter { get; set; }
    /// <summary>Во внутренних рядах не увеличивать число стержней.</summary>
    public bool NonIncreasing { get; set; }
    /// <summary>Точный поиск без лимита оценок.</summary>
    public bool Exact { get; set; }
    /// <summary>Бюджет оценок быстрого поиска.</summary>
    public int Budget { get; set; } = 400;
    /// <summary>Количество выдаваемых раскладок.</summary>
    public int TopK { get; set; } = 5;
    /// <summary>Критерий area, count, diameters, practical или combined.</summary>
    public string Objective { get; set; } = "area";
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

    /// <summary>Проверка диапазонов расширенных настроек.</summary>
    public bool ValidSearch() => MaxRows is >= 1 and <= 10 && TopK is >= 1 and <= 10 &&
        Budget > 0 && VerticalSpacingMm > 0 && SurfaceCoverMm is not <= 0 && StirrupMm >= 0 &&
        (StirrupMm == 0 || SurfaceCoverMm.HasValue) && MaxCount <= 1000 &&
        Objective is "area" or "count" or "diameters" or "practical" or "combined";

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
