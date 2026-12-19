namespace CSground.Domain;

/// <summary>Сооружение на строительной площадке.</summary>
public sealed class GroundStructure
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int Num { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Признак жёсткости сооружения (0 — гибкое, 1 — жёсткое по СП 22).</summary>
    public int FlexType { get; set; }

    /// <summary>Длина сооружения L (м).</summary>
    public double? Length { get; set; }

    /// <summary>Высота сооружения H (м).</summary>
    public double? Height { get; set; }

    /// <summary>Абсолютная отметка уровня чистого пола 0.000 (м).</summary>
    public double? NullLevel { get; set; }
}
