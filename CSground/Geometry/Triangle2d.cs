namespace CSground.Geometry;

/// <summary>Треугольник поверхности вертикальной планировки с отметками вершин (м).</summary>
public sealed class Triangle2d
{
    public required Point2d A { get; init; }
    public required Point2d B { get; init; }
    public required Point2d C { get; init; }
    public required double Za { get; init; }
    public required double Zb { get; init; }
    public required double Zc { get; init; }

    /// <summary>Вычисляет отметку Z в точке (x, y), если она лежит внутри треугольника или на его границе.</summary>
    public bool TrySampleElevation(double x, double y, out double z, double tolerance = 1e-9)
    {
        var denom = (B.Y - C.Y) * (A.X - C.X) + (C.X - B.X) * (A.Y - C.Y);
        if (Math.Abs(denom) < 1e-12)
        {
            z = 0;
            return false;
        }

        var w1 = ((B.Y - C.Y) * (x - C.X) + (C.X - B.X) * (y - C.Y)) / denom;
        var w2 = ((C.Y - A.Y) * (x - C.X) + (A.X - C.X) * (y - C.Y)) / denom;
        var w3 = 1.0 - w1 - w2;

        if (w1 >= -tolerance && w2 >= -tolerance && w3 >= -tolerance)
        {
            z = w1 * Za + w2 * Zb + w3 * Zc;
            return true;
        }

        z = 0;
        return false;
    }
}
