namespace CSground.Domain;

/// <summary>Параметры котлована в метрах. Заложение откоса — по горизонтали на единицу высоты.</summary>
public sealed record GroundPit(int Id, int StructureId, string Name, bool Design,
    double Bottom, double Margin, double Slope, double Step);
