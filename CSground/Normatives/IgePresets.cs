using CSground.Domain;

namespace CSground.Normatives;

/// <summary>Типовой набор характеристик ИГЭ в канонических единицах СИ (кН/м³, кПа, МПа, град).</summary>
public sealed class IgePreset
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string GroundType { get; init; }

    /// <summary>Удельный вес γII (кН/м³).</summary>
    public required double RoII { get; init; }

    /// <summary>Угол внутреннего трения φII (град).</summary>
    public required double FiII { get; init; }

    /// <summary>Удельное сцепление cII (кПа).</summary>
    public required double CII { get; init; }

    /// <summary>Модуль деформации E (МПа).</summary>
    public required double E { get; init; }

    /// <summary>Коэффициент Пуассона ν.</summary>
    public required double Nu { get; init; }

    /// <summary>Удельный вес частиц γs (кН/м³).</summary>
    public required double Ys { get; init; }

    /// <summary>Коэффициент пористости ke (e).</summary>
    public required double Ke { get; init; }

    /// <summary>Показатель текучести IL (null для песков).</summary>
    public double? IL { get; init; }

    public required bool WSaturation { get; init; }
    public string Color { get; init; } = IgePalette.Default;

    /// <summary>Применяет шаблон к сущности ИГЭ без изменения идентификаторов и номера.</summary>
    public void ApplyTo(GroundIge ige)
    {
        ige.Description = Description;
        ige.GroundType = GroundType;
        ige.GroundTypeIdx = Sp22GroundTypes.IndexOf(GroundType);
        ige.RoII = RoII;
        ige.FiII = FiII;
        ige.CII = CII;
        ige.E = E;
        ige.Nu = Nu;
        ige.Ys = Ys;
        ige.Ke = Ke;
        ige.IL = IL;
        ige.WSaturation = WSaturation;
        ige.Color = Color;
    }
}

/// <summary>Стандартные ориентировочные шаблоны ИГЭ (в канонических единицах СИ).</summary>
public static class IgePresets
{
    public static readonly IReadOnlyList<IgePreset> All =
    [
        new()
        {
            Name = "Насыпной грунт",
            Description = "Насыпной грунт",
            GroundType = Sp22GroundTypes.All[4],
            RoII = 17.0,
            FiII = 22.0,
            CII = 5.0,
            E = 8.0,
            Nu = 0.35,
            Ys = 18.0,
            Ke = 0.85,
            IL = 0.4,
            WSaturation = false,
            Color = "#C8B89A"
        },
        new()
        {
            Name = "Песок",
            Description = "Песок",
            GroundType = Sp22GroundTypes.All[1],
            RoII = 18.0,
            FiII = 32.0,
            CII = 0.0,
            E = 25.0,
            Nu = 0.30,
            Ys = 19.0,
            Ke = 0.65,
            IL = null,
            WSaturation = true,
            Color = "#F0E08A"
        },
        new()
        {
            Name = "Супесь",
            Description = "Супесь",
            GroundType = Sp22GroundTypes.All[6],
            RoII = 18.5,
            FiII = 22.0,
            CII = 12.0,
            E = 10.0,
            Nu = 0.35,
            Ys = 19.5,
            Ke = 0.75,
            IL = 0.55,
            WSaturation = true,
            Color = "#C2B280"
        },
        new()
        {
            Name = "Суглинок",
            Description = "Суглинок",
            GroundType = Sp22GroundTypes.All[5],
            RoII = 19.0,
            FiII = 18.0,
            CII = 25.0,
            E = 12.0,
            Nu = 0.35,
            Ys = 20.0,
            Ke = 0.70,
            IL = 0.2,
            WSaturation = true,
            Color = "#8B7355"
        },
        new()
        {
            Name = "Глина",
            Description = "Глина",
            GroundType = Sp22GroundTypes.All[7],
            RoII = 20.0,
            FiII = 14.0,
            CII = 45.0,
            E = 6.0,
            Nu = 0.42,
            Ys = 21.0,
            Ke = 0.95,
            IL = 0.75,
            WSaturation = true,
            Color = "#A0522D"
        }
    ];
}
