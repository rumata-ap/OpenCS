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

    /// <summary>Проверять схемы линий излома пластин (<see cref="CScore.Planar.PlanarRegion.YieldLines"/>) вместе с
    /// автопоиском; false — только автопоиск.</summary>
    public bool UseUserYieldLines { get; set; } = true;

    public FemPlateLimitParams Clone() => new()
    {
        H = H, Plates = [.. Plates], Moments = Moments, CalcType = CalcType, UseUserYieldLines = UseUserYieldLines,
    };
}
