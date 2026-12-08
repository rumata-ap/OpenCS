using CSlimit.Geometry;
using OpenCS.Services.Limit;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Объединение касающихся частей плиты по сторонам (МПР, срез 1).</summary>
public sealed class PlanarOutlineUnionTests
{
    static IReadOnlyList<Pt> Sq(double x, double y, double s = 1) => [new(x, y), new(x + s, y), new(x + s, y + s), new(x, y + s)];

    static double Area(PlanarOutline o) => Geom2D.SignedArea(o.Outer) + o.Holes.Sum(h => Geom2D.SignedArea(h));

    [Fact]
    public void TwoSquares_OneRectangle()
    {
        var (o, err) = PlanarOutlineUnion.Union([Sq(0, 0), Sq(1, 0)]);
        Assert.Null(err);
        var r = Assert.Single(o);
        Assert.Equal(4, r.Outer.Count);
        Assert.Equal(2, Area(r), 9);
        Assert.Equal([0, 1], r.Pieces);
    }

    [Fact]
    public void FourSquares_OneSquare()
    {
        var (o, err) = PlanarOutlineUnion.Union([Sq(0, 0), Sq(1, 0), Sq(0, 1), Sq(1, 1)]);
        Assert.Null(err);
        var r = Assert.Single(o);
        Assert.Equal(4, r.Outer.Count);
        Assert.Empty(r.Holes);
    }

    [Fact]
    public void TJunction_SplitsLongSide()
    {
        // снизу прямоугольник 2 × 1, сверху два квадрата: длинная сторона делится вершиной (1; 1)
        IReadOnlyList<Pt> bottom = [new(0, 0), new(2, 0), new(2, 1), new(0, 1)];
        var (o, err) = PlanarOutlineUnion.Union([bottom, Sq(0, 1), Sq(1, 1)]);
        Assert.Null(err);
        var r = Assert.Single(o);
        Assert.Equal(4, r.Outer.Count);
        Assert.Equal(4, Area(r), 9);
    }

    [Fact]
    public void Ring_HasHole()
    {
        var pieces = new List<IReadOnlyList<Pt>>();
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                if (i != 1 || j != 1) pieces.Add(Sq(i, j));
        var (o, err) = PlanarOutlineUnion.Union(pieces);
        Assert.Null(err);
        var r = Assert.Single(o);
        var hole = Assert.Single(r.Holes);
        Assert.Equal(4, hole.Count);
        Assert.Equal(8, Area(r), 9);
    }

    [Fact]
    public void Disjoint_TwoOutlines_AndCornerTouchIsNotJoin()
    {
        var (o, err) = PlanarOutlineUnion.Union([Sq(0, 0), Sq(5, 0), Sq(1, 1)]);
        Assert.Null(err);
        Assert.Equal(3, o.Count);
        Assert.All(o, r => Assert.Single(r.Pieces));
    }

    [Fact]
    public void Overlap_IsError()
    {
        var (o, err) = PlanarOutlineUnion.Union([Sq(0, 0, 2), Sq(1, 1, 2)]);
        Assert.NotNull(err);
        Assert.Empty(o);
        Assert.NotNull(PlanarOutlineUnion.Union([Sq(0, 0), Sq(0, 0)]).Error);          // совпадающие
        Assert.NotNull(PlanarOutlineUnion.Union([Sq(0, 0, 3), Sq(1, 1)]).Error);       // одна внутри другой
    }

    [Fact]
    public void SmallGap_WithinTolerance_Joins()
    {
        IReadOnlyList<Pt> right = [new(1.0005, 0), new(2, 0), new(2, 1), new(1.0005, 1)];
        var (o, err) = PlanarOutlineUnion.Union([Sq(0, 0), right], tol: 1e-3);
        Assert.Null(err);
        Assert.Single(o);
    }

    [Fact]
    public void ClockwiseInput_Normalized()
    {
        var (o, err) = PlanarOutlineUnion.Union([Sq(0, 0).Reverse().ToList(), Sq(1, 0)]);
        Assert.Null(err);
        Assert.True(Geom2D.SignedArea(Assert.Single(o).Outer) > 0);
    }
}
