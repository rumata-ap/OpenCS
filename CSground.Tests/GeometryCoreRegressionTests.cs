using CSgeometry;
using CSground.Domain;
using CSground.Geometry;
using CSground.Loads;
using Xunit;

namespace CSground.Tests;

/// <summary>
/// Регрессионные тесты численной надёжности собственного ядра CSgeometry и совместимости с СП 22 / SLD.
/// </summary>
public sealed class GeometryCoreRegressionTests
{
    [Fact]
    public void Covers_RespectsInteriorBoundaryVerticesAndHoles_OnLargeCoordinates()
    {
        const double ox = 500_000.0;
        const double oy = 4_200_000.0;
        Point2d[] outer = [new(ox, oy), new(ox + 10, oy), new(ox + 10, oy + 10), new(ox, oy + 10)];
        Point2d[][] holes = [[new(ox + 3, oy + 3), new(ox + 7, oy + 3), new(ox + 7, oy + 7), new(ox + 3, oy + 7)]];

        // Внутренняя точка
        Assert.True(PolygonMoments.Covers(outer, holes, new(ox + 1, oy + 1)));
        // На границе внешнего контура и в углу
        Assert.True(PolygonMoments.Covers(outer, holes, new(ox + 5, oy)));
        Assert.True(PolygonMoments.Covers(outer, holes, new(ox, oy)));
        Assert.True(PolygonMoments.Covers(outer, holes, new(ox + 10, oy + 10)));
        // На границе отверстия и в углу отверстия
        Assert.True(PolygonMoments.Covers(outer, holes, new(ox + 5, oy + 3)));
        Assert.True(PolygonMoments.Covers(outer, holes, new(ox + 3, oy + 3)));
        // Строго внутри отверстия
        Assert.False(PolygonMoments.Covers(outer, holes, new(ox + 5, oy + 5)));
        // Снаружи
        Assert.False(PolygonMoments.Covers(outer, holes, new(ox - 0.01, oy + 5)));
        Assert.False(PolygonMoments.Covers(outer, holes, new(ox + 10.01, oy + 5)));
    }

    [Fact]
    public void Locate_DistinguishesInteriorBoundaryAndExterior()
    {
        var outer = new Vec2d[] { new(0, 0), new(10, 0), new(10, 10), new(0, 10) };
        var hole = new Vec2d[] { new(3, 3), new(7, 3), new(7, 7), new(3, 7) };
        var poly = new Polygon2d(outer, [hole], normalizeOrientation: true);

        Assert.Equal(Location2d.Interior, poly.Locate(new Vec2d(1, 5)));
        Assert.Equal(Location2d.Boundary, poly.Locate(new Vec2d(0, 5)));
        Assert.Equal(Location2d.Boundary, poly.Locate(new Vec2d(3, 5)));
        Assert.Equal(Location2d.Boundary, poly.Locate(new Vec2d(7, 7)));
        Assert.Equal(Location2d.Exterior, poly.Locate(new Vec2d(5, 5)));
        Assert.Equal(Location2d.Exterior, poly.Locate(new Vec2d(12, 5)));
    }

    [Fact]
    public void SmallElements_MomentsAndContactPlaneAndUnion_RemainAccurate()
    {
        const double s = 0.02; // 20 мм
        Point2d[] outer = [new(0, 0), new(s, 0), new(s, s), new(0, s)];
        var m = PolygonMoments.Compute(outer);
        Assert.Equal(s * s, m.Area, 10);
        Assert.Equal(s * 0.5, m.CentroidX, 10);
        Assert.Equal(Math.Pow(s, 4) / 12.0, m.Ixx, 12);

        var a = new Polygon2d([new(0, 0), new(s, 0), new(s, s), new(0, s)]);
        var b = new Polygon2d([new(s, 0), new(2 * s, 0), new(2 * s, s), new(s, s)]);
        var u = PolygonBoolean2d.UnaryUnion([a, b], snap: 1e-6, minArea: 1e-12);
        Assert.Single(u.Polygons);
        Assert.Equal(2 * s * s, u.Area, 10);
    }

    [Fact]
    public void RotatedFoundation_MomentsAndLiftOff_PreserveEquilibrium()
    {
        double angle = 37.0 * Math.PI / 180.0;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        Vec2d Rot(double x, double y) => new(1000 + x * cos - y * sin, 2000 + x * sin + y * cos);

        double b = 2.0, l = 4.0;
        Vec2d[] rotPts = [Rot(-b / 2, -l / 2), Rot(b / 2, -l / 2), Rot(b / 2, l / 2), Rot(-b / 2, l / 2)];
        Point2d[] rect = rotPts.Select(v => new Point2d(v.X, v.Y)).ToArray();

        var m = PolygonMoments.Compute(rect);
        Assert.Equal(b * l, m.Area, 8);
        Assert.Equal(1000.0, m.CentroidX, 8);
        Assert.Equal(2000.0, m.CentroidY, 8);

        // Момент вдоль повёрнутой длинной оси (e_local = (0, 1)) с гарантированным отрывом
        double forceN = 1200.0;
        double mx = forceN * cos;
        double my = -forceN * sin;
        var sol = PolygonMoments.SolveContactPlane(rect, [], forceN, mx, my);
        Assert.True(sol.HasPartialLiftOff);
        Assert.False(sol.IsOverturning);
        Assert.Equal(forceN, sol.PressureAvg * sol.ActiveArea, 3);
        Assert.True(sol.PressureMin >= -1e-4);
    }

    [Fact]
    public void TouchingCorners_And_IslandInsideHole_PreserveDisjointComponents()
    {
        // Два квадрата, касающихся в одной точке (1,1)
        var a = new Polygon2d([new(0, 0), new(1, 0), new(1, 1), new(0, 1)]);
        var b = new Polygon2d([new(1, 1), new(2, 1), new(2, 2), new(1, 2)]);
        var unionTouch = PolygonBoolean2d.UnaryUnion([a, b]);
        Assert.Equal(2, unionTouch.Polygons.Length);
        Assert.Equal(2.0, unionTouch.Area, 9);

        // Рамка с отверстием + независимый остров внутри отверстия
        var frameOuter = new Vec2d[] { new(0, 0), new(5, 0), new(5, 5), new(0, 5) };
        var frameHole = new Vec2d[] { new(1, 1), new(4, 1), new(4, 4), new(1, 4) };
        var frame = new Polygon2d(frameOuter, [frameHole], normalizeOrientation: true);
        var island = new Polygon2d([new(2, 2), new(3, 2), new(3, 3), new(2, 3)]);
        var withIsland = PolygonBoolean2d.UnaryUnion([frame, island]);
        Assert.Equal(2, withIsland.Polygons.Length);
        Assert.Equal(25.0 - 9.0 + 1.0, withIsland.Area, 9);
    }

    [Fact]
    public void NonConvex_UShape_InteriorPointAndHalfPlaneClip_SplitIntoTwoPieces()
    {
        // U-образный контур, центроид лежит в вырезе
        Vec2d[] uShape =
        [
            new(0, 0), new(6, 0), new(6, 5), new(4, 5),
            new(4, 1), new(2, 1), new(2, 5), new(0, 5)
        ];
        var poly = new Polygon2d(uShape, null, normalizeOrientation: true);
        Assert.Equal(22.0, poly.Area, 9); // 6*5 - 2*4 = 22

        var inner = poly.InteriorPoint();
        Assert.Equal(Location2d.Interior, poly.Locate(inner));

        // Горизонтальное отсечение y >= 2 разрезает U-контур на 2 несвязных прямоугольника 2x3 = 6 каждый
        var clipped = PolygonClip2d.ClipByHalfPlane(poly, new HalfPlane2d(0, 1, 2));
        Assert.Equal(2, clipped.Count);
        Assert.Equal(12.0, clipped.Sum(p => p.Area), 9);
    }

    [Fact]
    public void DegenerateAndInvalidPolygons_AreRejectedByBoundaryValidator()
    {
        // Самопересекающаяся «бабочка»
        StructureVertex[] bowtie =
        [
            new() { RingIndex = 0, X = 0, Y = 0 },
            new() { RingIndex = 0, X = 2, Y = 2 },
            new() { RingIndex = 0, X = 2, Y = 0 },
            new() { RingIndex = 0, X = 0, Y = 2 }
        ];
        Assert.Null(StructureVertex.Boundary(bowtie));

        // Коллинеарные (вырожденные) точки
        StructureVertex[] collinear =
        [
            new() { RingIndex = 0, X = 0, Y = 0 },
            new() { RingIndex = 0, X = 1, Y = 1 },
            new() { RingIndex = 0, X = 2, Y = 2 }
        ];
        Assert.Null(StructureVertex.Boundary(collinear));

        // Отверстие совпадает по ребру с внешним контуром
        StructureVertex[] edgeTouchHole =
        [
            new() { RingIndex = 0, X = 0, Y = 0 },
            new() { RingIndex = 0, X = 4, Y = 0 },
            new() { RingIndex = 0, X = 4, Y = 4 },
            new() { RingIndex = 0, X = 0, Y = 4 },
            new() { RingIndex = 1, X = 0, Y = 1 },
            new() { RingIndex = 1, X = 2, Y = 1 },
            new() { RingIndex = 1, X = 2, Y = 2 },
            new() { RingIndex = 1, X = 0, Y = 2 }
        ];
        Assert.Null(StructureVertex.Boundary(edgeTouchHole));

        // NaN
        StructureVertex[] nanPoly =
        [
            new() { RingIndex = 0, X = 0, Y = 0 },
            new() { RingIndex = 0, X = double.NaN, Y = 0 },
            new() { RingIndex = 0, X = 1, Y = 1 }
        ];
        Assert.Null(StructureVertex.Boundary(nanPoly));
    }

    [Fact]
    public void ConvexHull_And_MitreBuffer_HandleCollinearSingleAndLargeCoords()
    {
        const double ox = 500_000.0, oy = 4_200_000.0;
        var single = PolygonBuffer2d.BufferConvexHullMitre([new Vec2d(ox, oy)], 0.5);
        Assert.Equal(1.0, single.Area, 9);

        var line = PolygonBuffer2d.BufferConvexHullMitre(
            [new Vec2d(ox, oy), new Vec2d(ox + 2, oy), new Vec2d(ox + 4, oy)], 0.5);
        Assert.Equal(5.0, line.Area, 9); // (4 + 2*0.5) * (2*0.5) = 5

        // Квадрат 2x2 с буфером 0.5 => квадрат 3x3 = 9
        var sq = PolygonBuffer2d.BufferConvexHullMitre(
            [new Vec2d(ox, oy), new Vec2d(ox + 2, oy), new Vec2d(ox + 2, oy + 2), new Vec2d(ox, oy + 2)], 0.5);
        Assert.Equal(9.0, sq.Area, 9);

        // Острый треугольник — митр ограничен mitreLimit
        var sharp = PolygonBuffer2d.BufferConvexHullMitre(
            [new Vec2d(0, 0), new Vec2d(10, 0), new Vec2d(10, 0.2)], 1.0, mitreLimit: 5.0);
        Assert.True(sharp.Area > 0);
        Assert.True(sharp.Outer.Length >= 4); // фаска добавляет вершину
    }

    [Fact]
    public void FixPolygon_PinchPointEncodingHole_RecoversAreaAndHole()
    {
        // Квадрат 4x4 с разрезом к внутреннему отверстию [1..3]x[1..3] (самокасание в (1,1) и ребре)
        var raw = new Polygon2d(
        [
            new(0, 0), new(4, 0), new(4, 4), new(0, 4), new(0, 0),
            new(1, 1), new(1, 3), new(3, 3), new(3, 1), new(1, 1)
        ]);
        var fixedPoly = PolygonBoolean2d.FixPolygon(raw);
        Assert.NotNull(fixedPoly);
        Assert.Equal(12.0, fixedPoly!.Area, 6);
        Assert.Single(fixedPoly.Holes);
    }

    [Fact]
    public void SpatialIndex2d_IsDeterministicAndThreadSafe()
    {
        var idx = new SpatialIndex2d<int>();
        for (int i = 0; i < 100; i++)
            idx.Insert(new Bounds2d(i, 0, i + 1, 1), i);
        idx.Build();

        var results = new int[100];
        Parallel.For(0, 100, i =>
        {
            var hits = idx.Query(new Bounds2d(i + 0.2, 0.2, i + 0.8, 0.8));
            results[i] = hits.Single();
        });
        for (int i = 0; i < 100; i++)
            Assert.Equal(i, results[i]);
    }
}
