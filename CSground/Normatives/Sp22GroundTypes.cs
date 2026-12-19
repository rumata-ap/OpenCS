namespace CSground.Normatives;

/// <summary>Типы грунтов по таблице 5.4 СП 22.13330.</summary>
public static class Sp22GroundTypes
{
    /// <summary>Варианты типа грунта для выбора в UI и вычисления индекса ground_type_idx (1..8).</summary>
    public static readonly string[] All =
    [
        "Крупнообломочные с песчаным заполнителем и пески кроме мелких и пылеватых",
        "Пески мелкие",
        "Пески пылеватые маловлажные",
        "Пески пылеватые влажные насыщенные водой",
        "Пески рыхлые",
        "Глинистые, а также крупнообломочные с глинистым заполнителем при IL<=0.25",
        "Глинистые, а также крупнообломочные с глинистым заполнителем при 0.25<IL<=0.5",
        "Глинистые, а также крупнообломочные с глинистым заполнителем при 0.5<IL"
    ];

    /// <summary>Возвращает индекс типа (1..8) или 0, если строка не найдена.</summary>
    public static int IndexOf(string? groundType)
    {
        if (string.IsNullOrEmpty(groundType))
            return 0;

        for (var i = 0; i < All.Length; i++)
        {
            if (All[i] == groundType)
                return i + 1;
        }
        return 0;
    }
}
