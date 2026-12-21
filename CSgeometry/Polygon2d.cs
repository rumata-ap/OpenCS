namespace CSgeometry;

/// <summary>
/// Простой многоугольник с возможными отверстиями.
/// Кольца хранятся открытыми (без повтора первой вершины). В нормализованном виде
/// внешний контур ориентирован против часовой стрелки (CCW), отверстия — по часовой (CW).
/// </summary>
public sealed class Polygon2d
{
    public Vec2d[] Outer { get; }
    public Vec2d[][] Holes { get; }
    public Bounds2d Bounds { get; }
    public double Area { get; }
    public Vec2d Centroid { get; }
    public bool IsEmpty => Outer.Length < 3 || Area <= 0.0;

    public static Polygon2d Empty { get; } = new([], []);

    public Polygon2d(Vec2d[] outer, Vec2d[][]? holes = null, bool normalizeOrientation = false)
    {
        var openOuter = PolygonOps2d.StripClosingDuplicate(outer);
        var openHoles = holes is { Length: > 0 }
            ? holes.Select(h => PolygonOps2d.StripClosingDuplicate(h)).Where(h => h.Length >= 3).ToArray()
            : [];

        if (normalizeOrientation && openOuter.Length >= 3)
        {
            openOuter = PolygonOps2d.EnsureCcw(openOuter);
            for (int i = 0; i < openHoles.Length; i++)
                openHoles[i] = PolygonOps2d.EnsureCw(openHoles[i]);
        }

        Outer = openOuter;
        Holes = openHoles;
        Bounds = Bounds2d.FromPoints(Outer);

        var (area, cx, cy) = PolygonOps2d.ComputeAreaAndCentroid(Outer, Holes);
        Area = Math.Max(0.0, area);
        Centroid = new Vec2d(cx, cy);
    }

    public bool IsValid(double tolerance = 1e-9) => Predicates2d.IsValidPolygon(Outer, Holes, tolerance);

    public Location2d Locate(Vec2d point, double tolerance = 1e-9) => Predicates2d.LocateInPolygon(Outer, Holes, point, tolerance);

    public bool Covers(Vec2d point, double tolerance = 1e-9) => Locate(point, tolerance) != Location2d.Exterior;

    public bool ContainsInterior(Vec2d point, double tolerance = 1e-9) => Locate(point, tolerance) == Location2d.Interior;

    public Vec2d InteriorPoint() => PolygonOps2d.FindInteriorPoint(this);

    public double DistanceToBoundary(Vec2d point) => Predicates2d.DistanceToPolygonBoundary(Outer, Holes, point);

    public double DistanceTo(Vec2d point) => Covers(point) ? 0.0 : DistanceToBoundary(point);

    public double DistanceTo(Polygon2d other) => Predicates2d.DistanceBetweenPolygons(this, other);

    public bool Intersects(Polygon2d other, double tolerance = 1e-9) => Predicates2d.PolygonsIntersect(this, other, tolerance);

    public bool Covers(Polygon2d other, double tolerance = 1e-9) => Predicates2d.PolygonCovers(this, other, tolerance);

    public Polygon2d Shifted(double dx, double dy)
    {
        var outR = new Vec2d[Outer.Length];
        for (int i = 0; i < Outer.Length; i++) outR[i] = new(Outer[i].X + dx, Outer[i].Y + dy);
        var hR = new Vec2d[Holes.Length][];
        for (int hi = 0; hi < Holes.Length; hi++)
        {
            var src = Holes[hi];
            var dst = new Vec2d[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = new(src[i].X + dx, src[i].Y + dy);
            hR[hi] = dst;
        }
        return new Polygon2d(outR, hR);
    }

    public IEnumerable<Vec2d[]> AllRings()
    {
        if (Outer.Length >= 3) yield return Outer;
        foreach (var h in Holes)
            if (h.Length >= 3) yield return h;
    }

    public static Polygon2d FromRing(IReadOnlyList<Vec2d> ring, bool normalizeOrientation = false) =>
        new(ring is Vec2d[] arr ? arr : ring.ToArray(), null, normalizeOrientation);
}

/// <summary>Набор несвязных многоугольников с отверстиями.</summary>
public sealed class MultiPolygon2d
{
    public Polygon2d[] Polygons { get; }
    public Bounds2d Bounds { get; }
    public double Area { get; }
    public bool IsEmpty => Polygons.Length == 0 || Area <= 0.0;

    public static MultiPolygon2d Empty { get; } = new([]);

    public MultiPolygon2d(IReadOnlyList<Polygon2d> polygons)
    {
        Polygons = polygons.Where(p => !p.IsEmpty).ToArray();
        var b = Bounds2d.Empty;
        double a = 0.0;
        foreach (var p in Polygons)
        {
            b = b.ExpandToInclude(p.Bounds);
            a += p.Area;
        }
        Bounds = b;
        Area = a;
    }

    public bool Covers(Vec2d point, double tolerance = 1e-9)
    {
        if (!Bounds.Contains(point, tolerance)) return false;
        foreach (var p in Polygons)
            if (p.Covers(point, tolerance)) return true;
        return false;
    }

    public bool Intersects(Polygon2d other, double tolerance = 1e-9)
    {
        if (!Bounds.Intersects(other.Bounds, tolerance)) return false;
        foreach (var p in Polygons)
            if (p.Intersects(other, tolerance)) return true;
        return false;
    }

    public bool Covers(Polygon2d other, double tolerance = 1e-9)
    {
        if (!Bounds.Contains(other.Bounds, tolerance)) return false;
        if (Polygons.Length == 1) return Polygons[0].Covers(other, tolerance);
        // Для нескольких компонент проверяем через разницу площадей (надёжнее при касающихся компонентах).
        var inter = PolygonBoolean2d.Intersection(this, other);
        return Math.Abs(inter.Area - other.Area) <= Math.Max(1e-9, 1e-7 * other.Area);
    }

    public Polygon2d? Largest()
    {
        Polygon2d? best = null;
        foreach (var p in Polygons)
            if (best is null || p.Area > best.Area) best = p;
        return best;
    }
}
