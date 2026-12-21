namespace CSgeometry;

/// <summary>
/// Построение эквидистанты (буфера) для выпуклого многоугольника/отрезка/точки со стилем соединения Mitre
/// (эквивалент <c>BufferOp.Buffer</c> с <c>JoinStyle.Mitre</c>, <c>EndCapStyle.Square</c> и ограничением <c>mitreLimit</c>).
/// </summary>
public static class PolygonBuffer2d
{
    /// <summary>
    /// Строит внешний буфер выпуклого набора точек (через выпуклую оболочку) на расстояние <paramref name="distance"/>.
    /// Для одной точки — квадрат 2d×2d; для коллинеарного набора — прямоугольник с квадратными торцами;
    /// для выпуклого многоугольника — сдвиг рёбер наружу с митр-соединением (или фаской при превышении <paramref name="mitreLimit"/>).
    /// </summary>
    public static Polygon2d BufferConvexHullMitre(IReadOnlyList<Vec2d> points, double distance, double mitreLimit = 5.0)
    {
        if (points.Count == 0 || distance <= 0.0) return Polygon2d.Empty;
        var hull = PolygonOps2d.ConvexHull(points);
        if (hull.Length == 0) return Polygon2d.Empty;

        if (hull.Length == 1)
        {
            var c = hull[0];
            return new Polygon2d(
            [
                new(c.X - distance, c.Y - distance),
                new(c.X + distance, c.Y - distance),
                new(c.X + distance, c.Y + distance),
                new(c.X - distance, c.Y + distance)
            ]);
        }

        if (hull.Length == 2)
        {
            var a = hull[0];
            var b = hull[1];
            var dir = (b - a).Normalized();
            var n = new Vec2d(-dir.Y, dir.X);
            return new Polygon2d(
            [
                a - dir * distance - n * distance,
                b + dir * distance - n * distance,
                b + dir * distance + n * distance,
                a - dir * distance + n * distance
            ]);
        }

        return OffsetConvexMitre(hull, distance, mitreLimit);
    }

    /// <summary>Смещает рёбра выпуклого CCW-многоугольника наружу на <paramref name="distance"/> с ограничением митра.</summary>
    public static Polygon2d OffsetConvexMitre(IReadOnlyList<Vec2d> convexRing, double distance, double mitreLimit = 5.0)
    {
        var ccw = PolygonOps2d.EnsureCcw(convexRing);
        int n = ccw.Length;
        if (n < 3 || distance <= 0.0) return Polygon2d.Empty;

        var normals = new Vec2d[n];
        for (int i = 0; i < n; i++)
        {
            var a = ccw[i];
            var b = ccw[(i + 1) % n];
            var dir = (b - a).Normalized();
            // Для CCW внешняя нормаль направлена вправо: (dir.Y, -dir.X).
            normals[i] = new Vec2d(dir.Y, -dir.X);
        }

        var result = new List<Vec2d>(n * 2);
        double maxMitreLen = Math.Max(1.0, mitreLimit) * distance;

        for (int i = 0; i < n; i++)
        {
            int prev = (i + n - 1) % n;
            var v = ccw[i];
            var n1 = normals[prev];
            var n2 = normals[i];

            var p1 = v + n1 * distance;
            var p2 = v + n2 * distance;

            // Вектор направления смещения угла: сумма нормалей / (1 + n1·n2)
            double cos = n1.Dot(n2);
            double denom = 1.0 + cos;
            if (denom <= 1e-12)
            {
                // Разворот почти на 180° — делаем квадратный срез (фаску).
                result.Add(p1);
                result.Add(p2);
                continue;
            }

            var miter = new Vec2d((n1.X + n2.X) * distance / denom, (n1.Y + n2.Y) * distance / denom);
            if (miter.Length <= maxMitreLen)
            {
                result.Add(v + miter);
            }
            else
            {
                // Ограничение длины митра (фаска на расстоянии mitreLimit * distance, перпендикулярно биссектрисе).
                var bisector = (n1 + n2).Normalized();
                var perp = new Vec2d(-bisector.Y, bisector.X);
                var c = v + bisector * maxMitreLen;
                // Пересечение касательной фаски со сдвинутыми линиями рёбер.
                if (TryIntersectLines(p1, new Vec2d(-n1.Y, n1.X), c, perp, out var b1) &&
                    TryIntersectLines(p2, new Vec2d(-n2.Y, n2.X), c, perp, out var b2))
                {
                    result.Add(b1);
                    result.Add(b2);
                }
                else
                {
                    result.Add(p1);
                    result.Add(p2);
                }
            }
        }

        var cleaned = PolygonOps2d.DedupRing(result, 1e-12);
        return cleaned.Length >= 3 ? new Polygon2d(cleaned, null, normalizeOrientation: true) : Polygon2d.Empty;
    }

    static bool TryIntersectLines(Vec2d p1, Vec2d d1, Vec2d p2, Vec2d d2, out Vec2d point)
    {
        double denom = d1.Cross(d2);
        if (Math.Abs(denom) <= 1e-14)
        {
            point = default;
            return false;
        }
        double t = (p2 - p1).Cross(d2) / denom;
        point = p1 + d1 * t;
        return true;
    }
}
