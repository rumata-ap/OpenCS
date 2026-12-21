using CSgeometry;

namespace CScore.Planar;

/// <summary>Полуплоскость <c>Nu·u + Nv·v ≥ C</c> в осях плоской области.</summary>
public readonly record struct PlanarHalfPlane(double Nu, double Nv, double C)
{
    /// <summary>Отстояние со знаком (в единицах нормали): больше нуля — внутри.</summary>
    public double Eval(PlanarPoint2D p) => Nu * p.U + Nv * p.V - C;
}

/// <summary>Многоугольник с отверстиями: внешний контур и отверстия, открытые (без повтора первой вершины).</summary>
public sealed record PlanarPolygonWithHoles(
    IReadOnlyList<PlanarPoint2D> Outer, IReadOnlyList<IReadOnlyList<PlanarPoint2D>> Holes)
{
    /// <summary>Площадь: внешний контур минус отверстия.</summary>
    public double Area => Math.Abs(PlanarPolygonOps.SignedArea(Outer)) - Holes.Sum(h => Math.Abs(PlanarPolygonOps.SignedArea(h)));
}

/// <summary>
/// Отсечение многоугольника с отверстиями полуплоскостью (обрезка стен полосой фрагмента этажа).
/// Алгоритм делегируется общему геометрическому ядру <see cref="PolygonClip2d"/>.
/// </summary>
public static class PlanarHalfPlaneClip
{
    /// <summary>
    /// Куски <paramref name="polygon"/> в полуплоскости <paramref name="keep"/>: внешний контур против часовой,
    /// отверстия по часовой; порядок — по (min V, min U). Куски площадью меньше <paramref name="minArea"/> отбрасываются.
    /// </summary>
    public static IReadOnlyList<PlanarPolygonWithHoles> Clip(
        PlanarPolygonWithHoles polygon, PlanarHalfPlane keep, double tol, double minArea = 1e-12)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        var outer = ToVecs(polygon.Outer);
        var holes = polygon.Holes.Select(ToVecs).ToArray();
        var pieces = PolygonClip2d.ClipByHalfPlane(
            new Polygon2d(outer, holes),
            new HalfPlane2d(keep.Nu, keep.Nv, keep.C),
            tol,
            minArea);
        return pieces
            .Select(p => new PlanarPolygonWithHoles(
                FromVecs(p.Outer),
                p.Holes.Select(h => (IReadOnlyList<PlanarPoint2D>)FromVecs(h)).ToList()))
            .ToList();
    }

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
