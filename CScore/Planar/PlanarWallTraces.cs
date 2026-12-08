namespace CScore.Planar;

/// <summary>След плоской стены на плите: отрезок пересечения контура стены с плоскостью плиты. Общий код опор полосы
/// плиты и МПР плит.</summary>
public static class PlanarWallTraces
{
    /// <summary>
    /// Отрезок пересечения контура стены с плоскостью плиты (w = 0) в координатах плиты; <paramref name="loop"/> —
    /// вершины внешнего контура стены в координатах плиты (u, v, w). Вершина в плоскости — одна точка, примыкающие к ней
    /// рёбра новых точек не дают (без двойного учёта); ребро со строгой сменой знака w — точка интерполяции. Точки
    /// дедуплицируются и упорядочиваются вдоль линии пересечения; берётся отрезок между крайними. Для невыпуклой стены это
    /// оболочка нескольких отрезков — консервативно в сторону «опора есть». null — стена не пересекает плоскость.
    /// </summary>
    public static (PlanarPoint2D A, PlanarPoint2D B)? IntersectWithPlane(IReadOnlyList<PlanarVector3> loop, double tol)
    {
        var points = new List<PlanarPoint2D>();
        for (int i = 0; i < loop.Count; i++)
        {
            var p = loop[i];
            var q = loop[(i + 1) % loop.Count];
            if (Math.Abs(p.Z) <= tol)
                points.Add(new(p.X, p.Y));
            else if (Math.Abs(q.Z) > tol && p.Z * q.Z < 0.0)
            {
                double t = p.Z / (p.Z - q.Z);
                points.Add(new(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t));
            }
        }

        var unique = new List<PlanarPoint2D>();
        foreach (var point in points)
            if (unique.All(u => Distance(u, point) > tol))
                unique.Add(point);
        if (unique.Count < 2) return null;

        // Направление линии — от первой точки к самой удалённой; проекции на него упорядочивают точки.
        var origin = unique[0];
        var far = unique.MaxBy(u => Distance(origin, u))!;
        double du = far.U - origin.U, dv = far.V - origin.V;
        var sorted = unique.OrderBy(u => (u.U - origin.U) * du + (u.V - origin.V) * dv).ToList();
        return (sorted[0], sorted[^1]);
    }

    static double Distance(PlanarPoint2D a, PlanarPoint2D b) => Math.Sqrt((a.U - b.U) * (a.U - b.U) + (a.V - b.V) * (a.V - b.V));
}
