namespace CSground.Domain;

/// <summary>Инженерно-геологическая скважина площадки.</summary>
public sealed class GroundBore
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int Num { get; set; }

    /// <summary>Номер / наименование скважины.</summary>
    public string Name { get; set; } = "";

    /// <summary>Координата X (м).</summary>
    public double X { get; set; }

    /// <summary>Координата Y (м).</summary>
    public double Y { get; set; }

    /// <summary>Абсолютная отметка устья (м).</summary>
    public double ZTop { get; set; }

    /// <summary>Абсолютная отметка установившегося уровня грунтовых вод (м); null — вода не вскрыта.</summary>
    public double? Wl { get; set; }

    /// <summary>Смещение/поправка по вертикали (м).</summary>
    public double Dz { get; set; }

    /// <summary>Примечание к скважине.</summary>
    public string Description { get; set; } = "";

    /// <summary>Слои скважины сверху вниз.</summary>
    public List<GroundBoreLayer> Layers { get; set; } = [];
}

/// <summary>Форматирование подписей скважин для дерева проекта.</summary>
public static class BoreNaming
{
    /// <summary>Формирует заголовок скважины с координатами.</summary>
    public static string TreeTitle(GroundBore bore, int fallbackIndex)
    {
        var name = string.IsNullOrWhiteSpace(bore.Name) ? $"Скв. {fallbackIndex}" : bore.Name.Trim();
        return $"{name} ({bore.X:F1}, {bore.Y:F1}, {bore.ZTop:F2})";
    }
}
