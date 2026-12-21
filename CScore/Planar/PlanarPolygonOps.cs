using CSgeometry;

namespace CScore.Planar;

/// <summary>
/// Операции с простыми многоугольниками в осях плоской области (открытый контур, без повтора первой вершины).
/// Реализация делегируется общему геометрическому ядру <c>CSgeometry</c>.
/// </summary>
public static class PlanarPolygonOps
{
    /// <summary>Ориентированная площадь (Гаусс): больше нуля — обход против часовой стрелки.</summary>
    public static double SignedArea(IReadOnlyList<PlanarPoint2D> p) =>
        PolygonOps2d.SignedArea(ToVecs(p));

    /// <summary>Тот же контур с обходом против часовой стрелки.</summary>
    public static IReadOnlyList<PlanarPoint2D> Ccw(IReadOnlyList<PlanarPoint2D> p) =>
        SignedArea(p) < 0 ? p.Reverse().ToArray() : p;

    /// <summary>Выпуклая оболочка (монотонная цепь Эндрю) против часовой стрелки, без коллинеарных вершин.</summary>
    public static IReadOnlyList<PlanarPoint2D> ConvexHull(IEnumerable<PlanarPoint2D> pts, double tol = 1e-9) =>
        FromVecs(PolygonOps2d.ConvexHull(pts.Select(q => new Vec2d(q.U, q.V)), tol));

    /// <summary>Многоугольник выпуклый (допускаются коллинеарные вершины).</summary>
    public static bool IsConvex(IReadOnlyList<PlanarPoint2D> p, double tol = 1e-12) =>
        PolygonOps2d.IsConvex(ToVecs(p), tol);

    /// <summary>Точка внутри или на границе (ближе <paramref name="tol"/> к ребру); отрицательный допуск — только строго внутри.</summary>
    public static bool Contains(IReadOnlyList<PlanarPoint2D> p, PlanarPoint2D q, double tol)
    {
        var ring = ToVecs(p);
        var pt = new Vec2d(q.U, q.V);
        if (tol < 0)
            return Predicates2d.LocateInRing(ring, pt, -tol) == Location2d.Interior;
        return Predicates2d.LocateInRing(ring, pt, tol) != Location2d.Exterior;
    }

    /// <summary>
    /// Часть многоугольника слева (<paramref name="keepLeft"/>) или справа от направленной прямой a→b.
    /// Вершины на прямой (в пределах допуска) попадают в обе стороны — общее ребро не порождает щелей.
    /// </summary>
    public static IReadOnlyList<PlanarPoint2D> ClipHalfPlane(
        IReadOnlyList<PlanarPoint2D> p, PlanarPoint2D a, PlanarPoint2D b, bool keepLeft) =>
        FromVecs(PolygonClip2d.ClipRingByHalfPlane(ToVecs(p), new Vec2d(a.U, a.V), new Vec2d(b.U, b.V), keepLeft));

    /// <summary>
    /// Сазерленд–Ходжмен: часть <paramref name="subject"/> внутри выпуклого окна. Если пересечение несвязно,
    /// куски соединены вырожденными рёбрами вдоль границы окна — площадь при этом верна.
    /// </summary>
    public static IReadOnlyList<PlanarPoint2D> ClipByConvex(
        IReadOnlyList<PlanarPoint2D> subject, IReadOnlyList<PlanarPoint2D> convexWindow) =>
        FromVecs(PolygonClip2d.ClipRingByConvex(ToVecs(subject), ToVecs(convexWindow)));

    /// <summary>Разбиение простого многоугольника на треугольники (отсечение ушей), все против часовой стрелки.</summary>
    public static IReadOnlyList<IReadOnlyList<PlanarPoint2D>> Triangulate(IReadOnlyList<PlanarPoint2D> simple) =>
        PolygonOps2d.TriangulateEarClip(ToVecs(simple))
            .Select(t => (IReadOnlyList<PlanarPoint2D>)FromVecs(t))
            .ToList();

    /// <summary>
    /// Выпуклые куски <paramref name="convex"/> \ <paramref name="hole"/>. Невыпуклое отверстие режется на
    /// треугольники; каждый вычитаемый выпуклый многоугольник отнимается отсечением по его рёбрам.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<PlanarPoint2D>> SubtractFromConvex(
        IReadOnlyList<PlanarPoint2D> convex, IReadOnlyList<PlanarPoint2D> hole, double minArea) =>
        PolygonClip2d.SubtractFromConvex(ToVecs(convex), ToVecs(hole), minArea)
            .Select(t => (IReadOnlyList<PlanarPoint2D>)FromVecs(t))
            .ToList();

    static Vec2d[] ToVecs(IReadOnlyList<PlanarPoint2D> pts)
    {
        var arr = new Vec2d[pts.Count];
        for (int i = 0; i < pts.Count; i++) arr[i] = new Vec2d(pts[i].U, pts[i].V);
        return arr;
    }

    static PlanarPoint2D[] FromVecs(IReadOnlyList<Vec2d> pts)
    {
        var arr = new PlanarPoint2D[pts.Count];
        for (int i = 0; i < pts.Count; i++) arr[i] = new PlanarPoint2D(pts[i].X, pts[i].Y);
        return arr;
    }
}
