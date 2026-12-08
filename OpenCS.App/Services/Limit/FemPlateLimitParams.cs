using System.Text.Json.Serialization;
using CScore;

namespace OpenCS.Services.Limit;

/// <summary>Параметры постановки «Предельное равновесие плит (МПР)» (часть <see cref="OpenCS.Tasks.FemAnalysisParams"/>).</summary>
public sealed class FemPlateLimitParams
{
    /// <summary>Шаг скрытой разбивки, м; null — подбирается по площади плиты (<see cref="FemPlateLimitRunner.AutoH"/>).</summary>
    public double? H { get; set; }

    /// <summary>Теги пластинчатых КонЭ, по которым считается МПР; пусто — все плиты схемы.</summary>
    public List<string> Plates { get; set; } = [];

    /// <summary>Модель полосы для предельных моментов.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PlateLimitMomentModel Moments { get; set; } = PlateLimitMomentModel.Formulas;

    /// <summary>Вид расчёта для характеристик материалов: C — расчётные сопротивления (как в упрощённых проверках ПС1).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CalcType CalcType { get; set; } = CalcType.C;

    /// <summary>Линии излома пользователя: ломаные [x, y] в общих осях (проекция на плиту вдоль Z).</summary>
    public List<List<double[]>> YieldLines { get; set; } = [];

    public FemPlateLimitParams Clone() => new()
    {
        H = H, Plates = [.. Plates], Moments = Moments, CalcType = CalcType,
        YieldLines = YieldLines.Select(l => l.Select(p => (double[])p.Clone()).ToList()).ToList(),
    };
}
