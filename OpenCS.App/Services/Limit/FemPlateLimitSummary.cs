using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCS.Services.Limit;

/// <summary>Линия излома в общих осях: Sign = +1 — растяжение снизу (пролётная), −1 — сверху (опорная).
/// Повороты — у механизма, нормированного на единичную работу эталонной нагрузки.</summary>
public sealed class FemLimitLineSummary
{
    public int Sign { get; set; }
    /// <summary>Точки [x, y, z], м — упрощённая ломаная (почти коллинеарные звенья слиты).</summary>
    public List<double[]> Points { get; set; } = [];
    public double Length { get; set; }
    public double MeanRotation { get; set; }
    public double MaxRotation { get; set; }
    /// <summary>Доля в работе внутренних сил, 0…1.</summary>
    public double WorkShare { get; set; }
}

/// <summary>Механизм для показа: точки разбивки [x, y, z] (м), треугольники, прогибы по <see cref="Down"/>
/// (наибольший по модулю = 1).</summary>
public sealed class FemLimitMechanism
{
    public List<double[]> Points { get; set; } = [];
    public List<int[]> Triangles { get; set; } = [];
    public List<double> W { get; set; } = [];
    public double[] Down { get; set; } = [0, 0, -1];
    /// <summary>Габарит плиты (наибольшая сторона описанного прямоугольника в осях плиты), м — масштаб показа.</summary>
    public double Span { get; set; }
}

/// <summary>Узор разбивки режима Auto и его λ.</summary>
public sealed record FemLimitVariantSummary(string Name, double Lambda, string Status);

/// <summary>Результат МПР одной плиты.</summary>
public sealed class FemLimitPlateSummary
{
    public string Tag { get; set; } = "";
    public List<string> MemberTags { get; set; } = [];
    /// <summary>«ok» или «error».</summary>
    public string Status { get; set; } = "ok";
    public List<string> Messages { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public double Lambda { get; set; } = double.NaN;
    /// <summary>Эталонная равномерная нагрузка по всей плите, кПа; null — нагрузка не одна равномерная.</summary>
    public double? ReferenceQ { get; set; }
    /// <summary>Сумма эталонной нагрузки по нормали, кН.</summary>
    public double ReferenceTotal { get; set; }
    public double H { get; set; }
    public string Variant { get; set; } = "";
    public int Variables { get; set; }
    public double Seconds { get; set; }
    public List<FemLimitVariantSummary> Variants { get; set; } = [];
    public List<FemLimitLineSummary> Lines { get; set; } = [];
    public FemLimitMechanism? Mechanism { get; set; }
    /// <summary>λ по схеме излома пользователя; null — линий нет или механизма по ним нет (<see cref="UserMessage"/>).</summary>
    public double? UserLambda { get; set; }
    public string? UserMessage { get; set; }
    public List<FemLimitLineSummary> UserLines { get; set; } = [];

    [JsonIgnore] public bool Ok => Status == "ok" && double.IsFinite(Lambda);
}

/// <summary>Сводка результата постановки МПР плит (<c>CalcResult.DataJson</c>).</summary>
public sealed class FemPlateLimitSummary
{
    /// <summary>Отпечаток входа: схема, нагрузка, сечения, параметры — результат устаревает при его изменении.</summary>
    public string Fingerprint { get; set; } = "";
    public double ElapsedSeconds { get; set; }
    public List<FemLimitPlateSummary> Plates { get; set; } = [];
    /// <summary>Общие ошибки и предупреждения (не привязанные к плите).</summary>
    public List<string> Errors { get; set; } = [];
    public List<string> Warnings { get; set; } = [];

    /// <summary>Определяющая плита — наименьший λ среди посчитанных; null — ни одной.</summary>
    [JsonIgnore]
    public FemLimitPlateSummary? Governing => Plates.Where(p => p.Ok).MinBy(p => p.Lambda);

    static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static FemPlateLimitSummary? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<FemPlateLimitSummary>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Итог словами: «Предельная нагрузка 16,6 кПа (λ = 2,08 к эталону), оценка сверху» — при одной равномерной
    /// нагрузке на определяющей плите; иначе «Предельная нагрузка — 2,08 × эталонная (ΣP = 1 234 кН → 2 567 кН),
    /// оценка сверху». Несколько плит — с названием определяющей. null — посчитанных плит нет.
    /// </summary>
    public string? Headline()
    {
        if (Governing is not { } g) return null;
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        string lambda = g.Lambda.ToString("0.00", ru);
        string text = g.ReferenceQ is double q
            ? $"Предельная нагрузка {(g.Lambda * q).ToString(q * g.Lambda >= 100 ? "0" : "0.0", ru)} кПа (λ = {lambda} к эталону), оценка сверху"
            : $"Предельная нагрузка — {lambda} × эталонная (ΣP = {g.ReferenceTotal.ToString("N0", ru)} кН → {(g.Lambda * g.ReferenceTotal).ToString("N0", ru)} кН), оценка сверху";
        return Plates.Count(p => p.Ok) > 1 ? $"{text}; плита «{g.Tag}»" : text;
    }

    /// <summary>Строки для журнала: итог, плиты, ошибки и предупреждения.</summary>
    public IEnumerable<string> Describe()
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        foreach (var e in Errors) yield return "Ошибка: " + e;
        if (Headline() is { } h) yield return h;
        foreach (var p in Plates)
        {
            if (!p.Ok)
            {
                foreach (var m in p.Messages)
                    yield return m.StartsWith("Плита «", StringComparison.Ordinal) ? "Ошибка: " + m : $"Ошибка: плита «{p.Tag}»: {m}";
                continue;
            }
            string q = p.ReferenceQ is double rq ? $", {(p.Lambda * rq).ToString("0.0", ru)} кПа" : "";
            yield return $"Плита «{p.Tag}»: λ = {p.Lambda.ToString("0.000", ru)}{q}; h = {p.H.ToString("0.###", ru)} м, {p.Variant}, " +
                $"переменных {p.Variables.ToString("N0", ru)}, {p.Seconds.ToString("0.0", ru)} с";
            if (p.UserLambda is double ul)
                yield return $"Плита «{p.Tag}»: по схеме пользователя λ = {ul.ToString("0.000", ru)} ({(ul / p.Lambda - 1).ToString("+0%;-0%", ru)} к найденной)";
            if (p.UserMessage is { } um) yield return $"Плита «{p.Tag}»: {um}";
            // Предупреждения построителя уже названы по элементу («Плита «P1»: …») — второй префикс не нужен.
            foreach (var w in p.Warnings) yield return w.StartsWith("Плита «", StringComparison.Ordinal) ? w : $"Плита «{p.Tag}»: {w}";
        }
        foreach (var w in Warnings) yield return w;
    }
}
