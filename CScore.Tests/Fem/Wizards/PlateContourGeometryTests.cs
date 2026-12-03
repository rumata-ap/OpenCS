using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class PlateContourGeometryTests
{
    static PlateContourParams Square(params List<double[]>[] holes) =>
        new() { Hull = [[0, 0], [6, 0], [6, 6], [0, 6]], Holes = holes.ToList() };

    [Fact]
    public void Inside_excludes_hole_interior_but_includes_its_boundary()
    {
        var c = Square([[2, 2], [2, 4], [4, 4], [4, 2]]);
        Assert.True(PlateContourGeometry.Inside(c, 1, 1));
        Assert.False(PlateContourGeometry.Inside(c, 3, 3));
        Assert.True(PlateContourGeometry.Inside(c, 2, 3));     // на контуре отверстия
        Assert.True(PlateContourGeometry.Inside(c, 6, 6));     // угол
        Assert.False(PlateContourGeometry.Inside(c, 7, 1));
    }

    [Fact]
    public void Inside_concave_LShape()
    {
        var c = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.LShape, A = 6, B = 6, C = 2, D = 3 }, 0.25);
        Assert.True(PlateContourGeometry.Inside(c, 1, 5));
        Assert.False(PlateContourGeometry.Inside(c, 5, 5));     // в вырезе
        Assert.True(PlateContourGeometry.Inside(c, 5, 3));      // на стороне выреза
    }

    [Fact]
    public void Area_subtracts_holes() => Assert.Equal(32, PlateContourGeometry.Area(Square([[2, 2], [2, 4], [4, 4], [4, 2]])), 9);

    [Fact]
    public void Bounds_of_hull()
    {
        var c = new PlateContourParams { Hull = [[-1, 2], [5, 2], [5, 7]] };
        Assert.Equal((-1.0, 2.0, 5.0, 7.0), PlateContourGeometry.Bounds(c));
    }

    [Fact]
    public void Anchors_rect_A_origin_B_far_corner_fixed_in_Y()
    {
        var (a, b, ma, mb) = PlateContourGeometry.Anchors([[0, 0], [6, 0], [6, 4], [0, 4]]);
        Assert.Equal((0, 2), (a, b));
        Assert.Equal(1 | 2, ma);
        Assert.Equal(2, mb);   // AB ближе к X → закрепление по Y
    }

    [Fact]
    public void Anchors_tall_rect_B_fixed_in_X()
    {
        var (_, b, _, mb) = PlateContourGeometry.Anchors([[0, 4], [0, 0], [3, 0], [3, 9], [0, 9]]);
        Assert.Equal(3, b);
        Assert.Equal(1, mb);
    }

    [Fact]
    public void SegmentsCross_proper_and_touching()
    {
        Assert.True(PlateContourGeometry.SegmentsCross(0, 0, 2, 2, 0, 2, 2, 0));
        Assert.False(PlateContourGeometry.SegmentsCross(0, 0, 1, 0, 2, 0, 3, 0));
        Assert.True(PlateContourGeometry.SegmentsCross(0, 0, 2, 0, 1, 0, 1, 1));   // касание — тоже пересечение
    }
}
