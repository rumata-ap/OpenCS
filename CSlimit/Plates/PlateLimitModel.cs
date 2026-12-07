using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Условие на участке контура плиты или отверстия.</summary>
public enum EdgeSupport { Free, Simple, Clamped }

/// <summary>Замкнутый контур (без повтора первой вершины); Edges[i] — условие на участке i → i+1.</summary>
public sealed record PlateLoop(IReadOnlyList<Pt> Points, IReadOnlyList<EdgeSupport> Edges)
{
    public static PlateLoop Uniform(IReadOnlyList<Pt> points, EdgeSupport support) =>
        new(points, Enumerable.Repeat(support, points.Count).ToArray());

    /// <summary>Прямоугольник против часовой стрелки от (x0; y0); стороны: низ, право, верх, лево.</summary>
    public static PlateLoop Rectangle(double x0, double y0, double x1, double y1, IReadOnlyList<EdgeSupport> sides) =>
        new([new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)], sides);

    public static PlateLoop Rectangle(double x0, double y0, double x1, double y1, EdgeSupport support) =>
        Rectangle(x0, y0, x1, y1, [support, support, support, support]);
}

/// <summary>Предельные моменты, кН·м/м: Pos — растяжение снизу, Neg — сверху; X — от арматуры вдоль оси x.</summary>
public sealed record PlateMoments(double MxPos, double MyPos, double MxNeg, double MyNeg)
{
    public static PlateMoments Isotropic(double mPos, double mNeg) => new(mPos, mPos, mNeg, mNeg);

    /// <summary>Момент на линии излома с единичной нормалью (nx; ny) по Йохансену.</summary>
    public double PositiveAcross(double nx, double ny) => MxPos * nx * nx + MyPos * ny * ny;
    public double NegativeAcross(double nx, double ny) => MxNeg * nx * nx + MyNeg * ny * ny;
}

public sealed record RebarZoneMoments(IReadOnlyList<Pt> Polygon, PlateMoments Moments);

/// <summary>Нагрузка по площади, кПа; Polygon = null — по всей плите. В отверстиях не действует.</summary>
public sealed record AreaLoad(double Q, IReadOnlyList<Pt>? Polygon = null);

/// <summary>Сосредоточенная сила, кН.</summary>
public sealed record PointLoad(Pt At, double P);

/// <summary>След колонны: жёсткий и неподвижный; часть вне плиты отсекается.</summary>
public sealed record ColumnTrace(IReadOnlyList<Pt> Polygon)
{
    public static ColumnTrace Rectangle(double cx, double cy, double bx, double by) => new(
        [new(cx - bx / 2, cy - by / 2), new(cx + bx / 2, cy - by / 2), new(cx + bx / 2, cy + by / 2), new(cx - bx / 2, cy + by / 2)]);
}

/// <summary>След стены: w = 0 по отрезку (поворот свободен).</summary>
public sealed record WallTrace(Pt A, Pt B);

/// <summary>Линия излома, заданная пользователем (ломаная): в режиме MeshPattern.UserLines изгиб — только по таким линиям,
/// в остальных режимах — обязательные стороны разбивки, которыми решатель может воспользоваться.</summary>
public sealed record UserYieldLine(IReadOnlyList<Pt> Points);

/// <summary>Контурная модель плиты для МПР. Единицы — кН, м.</summary>
public sealed class PlateLimitModel
{
    public required PlateLoop Outer { get; init; }
    public List<PlateLoop> Holes { get; init; } = [];
    public List<ColumnTrace> Columns { get; init; } = [];
    public List<WallTrace> Walls { get; init; } = [];
    public List<Pt> PointSupports { get; init; } = [];
    public required PlateMoments Moments { get; init; }
    /// <summary>Зоны армирования; при перекрытии действует последняя в списке.</summary>
    public List<RebarZoneMoments> Zones { get; init; } = [];
    public List<AreaLoad> AreaLoads { get; init; } = [];
    public List<PointLoad> PointLoads { get; init; } = [];
    /// <summary>Собственная схема излома пользователя (см. MeshPattern.UserLines).</summary>
    public List<UserYieldLine> UserYieldLines { get; init; } = [];
}
