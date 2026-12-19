namespace CSground.Geometry;

/// <summary>Триангулированная поверхность (красная или чёрная) вертикальной планировки.</summary>
public sealed class SurfaceMesh
{
    public SurfaceMesh(IReadOnlyList<Triangle2d> triangles)
    {
        Triangles = triangles;
    }

    /// <summary>Треугольники поверхности.</summary>
    public IReadOnlyList<Triangle2d> Triangles { get; }

    /// <summary>Минимальная отметка вершин поверхности (или null для пустой сетки).</summary>
    public double? MinElevation => Triangles.Count == 0
        ? null
        : Triangles.Min(t => Math.Min(t.Za, Math.Min(t.Zb, t.Zc)));

    /// <summary>Максимальная отметка вершин поверхности (или null для пустой сетки).</summary>
    public double? MaxElevation => Triangles.Count == 0
        ? null
        : Triangles.Max(t => Math.Max(t.Za, Math.Max(t.Zb, t.Zc)));

    /// <summary>Возвращает интерполированную отметку Z в точке (x, y), если она попадает в сетку.</summary>
    public double? TrySampleElevation(double x, double y, double tolerance = 1e-9)
    {
        foreach (var tri in Triangles)
        {
            if (tri.TrySampleElevation(x, y, out var z, tolerance))
                return z;
        }
        return null;
    }
}
