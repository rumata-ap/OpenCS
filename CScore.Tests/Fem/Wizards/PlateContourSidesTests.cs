using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class PlateContourSidesTests
{
    static List<double[]> Rect => [[0, 0], [6, 0], [6, 4], [0, 4]];

    [Fact]
    public void Rect_has_four_sides_starting_at_vertex_0()
    {
        var s = PlateContourSides.Split(Rect);
        Assert.Equal(4, s.Count);
        Assert.Equal((0, 1, 6.0), (s[0].StartVertex, s[0].EndVertex, s[0].Length));
        Assert.Equal((3, 0), (s[3].StartVertex, s[3].EndVertex));
    }

    [Fact]
    public void Circle_is_one_side()
    {
        var c = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Circle, A = 6 }, 0.25);
        var s = Assert.Single(PlateContourSides.Split(c.Hull));
        Assert.Equal(s.StartVertex, s.EndVertex);           // замкнутая сторона
        Assert.Equal(Math.PI * 6, s.Length, 1);
        Assert.Equal(c.Hull.Count, PlateContourSides.Edges(s, c.Hull.Count).Count());
    }

    [Fact]
    public void Collinear_midpoint_does_not_split_side()
    {
        var s = PlateContourSides.Split([[0, 0], [3, 0], [6, 0], [6, 4], [0, 4]]);
        Assert.Equal(4, s.Count);
        Assert.Equal((0, 2), (s[0].StartVertex, s[0].EndVertex));
        Assert.Equal([0, 1], PlateContourSides.Edges(s[0], 5));
    }

    [Fact]
    public void Arc_between_straight_sides_is_one_side()
    {
        // прямоугольник со скруглённым углом: дуга R=1 из 18 граней по 5° — изломы 5° между хордами и 2,5° на стыке с прямыми
        List<double[]> hull = [[0, 0], [5, 0]];
        for (int i = 1; i < 18; i++) { double a = -Math.PI / 2 + i * Math.PI / 36; hull.Add([5 + Math.Cos(a), 1 + Math.Sin(a)]); }
        hull.Add([6, 1]); hull.Add([6, 4]); hull.Add([0, 4]);
        var s = PlateContourSides.Split(hull);
        Assert.Equal(3, s.Count);                            // низ+дуга+правая слились: изломы ≤ 10°
    }

    [Fact]
    public void Reassign_keeps_support_by_ends_and_reports_lost()
    {
        var sides = PlateContourSides.Split(Rect);
        var old = new List<PlateSideParams>
        {
            new() { X1 = 0, Y1 = 0, X2 = 6, Y2 = 0, Support = PlateEdgeSupport.Fixed },
            new() { X1 = 9, Y1 = 9, X2 = 9, Y2 = 0, Support = PlateEdgeSupport.Pinned },
        };
        var fresh = PlateContourSides.Reassign(old, sides, out var lost);
        Assert.Equal(PlateEdgeSupport.Fixed, PlateContourSides.SupportOf(sides[0], fresh));
        Assert.Equal(PlateEdgeSupport.Free, PlateContourSides.SupportOf(sides[1], fresh));
        Assert.Equal([1], lost);
    }

    [Fact]
    public void Uniform_support_goes_to_all_new_sides()
    {
        // решение пользователя 03.12: одно условие у всех сторон старого контура — на все стороны нового
        var old = PlateContourSides.All(Rect, PlateEdgeSupport.Pinned);
        Assert.Equal(PlateEdgeSupport.Pinned, PlateContourSides.Uniform(Rect, old));
        List<double[]> lHull = [[0, 0], [12, 0], [12, 6], [9, 6], [9, 9], [0, 9]];
        var fresh = PlateContourSides.Reassign(old, PlateContourSides.Split(lHull), out var lost, PlateContourSides.Uniform(Rect, old));
        Assert.Equal(6, fresh.Count);
        Assert.All(fresh, s => Assert.Equal(PlateEdgeSupport.Pinned, s.Support));
        Assert.Empty(lost);

        // разные условия, все свободны или перечислены не все стороны — правила нет
        old[0].Support = PlateEdgeSupport.Fixed;
        Assert.Null(PlateContourSides.Uniform(Rect, old));
        Assert.Null(PlateContourSides.Uniform(Rect, PlateContourSides.All(Rect, PlateEdgeSupport.Free)));
        Assert.Null(PlateContourSides.Uniform(Rect, [old[1]]));
    }

    [Fact]
    public void Reversed_ends_match_same_side()
    {
        var sides = PlateContourSides.Split(Rect);
        var old = new List<PlateSideParams> { new() { X1 = 6, Y1 = 0, X2 = 0, Y2 = 0, Support = PlateEdgeSupport.Fixed } };
        Assert.Equal(PlateEdgeSupport.Fixed, PlateContourSides.SupportOf(sides[0], old));
    }
}
