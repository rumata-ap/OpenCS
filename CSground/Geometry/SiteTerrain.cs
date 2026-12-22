namespace CSground.Geometry;

/// <summary>Поверхности одной площадки в общей системе координат, в метрах.
/// Отсутствие съёмки не меняет интерполяцию геологических колонок.</summary>
public sealed record SiteTerrain(SurfaceMesh? Natural, SurfaceMesh? Design)
{
    /// <summary>Отметки каждой поверхности в пределах её покрытия, без экстраполяции.</summary>
    public TerrainSample Sample(double x, double y) =>
        new(Natural?.TrySampleElevation(x, y), Design?.TrySampleElevation(x, y));
}

/// <summary>Абсолютные отметки природного и проектного рельефа в одной точке, м.</summary>
public readonly record struct TerrainSample(double? Natural, double? Design)
{
    /// <summary>Положительная рабочая отметка означает насыпь, отрицательная — выемку.
    /// За пределами пересечения поверхностей рабочая отметка не определена.</summary>
    public double? WorkingHeight => Design - Natural;
}
