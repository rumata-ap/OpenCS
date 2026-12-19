namespace CSground.Domain;

/// <summary>Сохранённая линия геологического разреза площадки.</summary>
public sealed class GroundSection
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public int Num { get; set; }
    public string Name { get; set; } = "";

    /// <summary>JSON-массив точек ломаной [[x, y], ...] в метрах.</summary>
    public string PointsJson { get; set; } = "[]";

    /// <summary>Шаг выборки виртуальных скважин вдоль линии (м).</summary>
    public double StepM { get; set; } = 1.0;

    public string Description { get; set; } = "";
}
