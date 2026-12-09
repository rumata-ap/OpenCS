using CScore.PlateRebar;

namespace CScore.Planar;

/// <summary>Линия излома схемы пользователя (МПР плит): открытая ломаная в осях области (u, v), м. Знак линии
/// (пролётная/опорная) не задаётся — его определяет CSlimit.</summary>
public sealed class YieldLinePolyline
{
    /// <summary>Вершины ломаной в осях области (u, v), м.</summary>
    public List<RebarZonePoint> Points { get; set; } = [];

    /// <summary>Глубокая копия ломаной.</summary>
    public YieldLinePolyline Clone() => new() { Points = [.. Points.Select(p => new RebarZonePoint { U = p.U, V = p.V })] };
}
