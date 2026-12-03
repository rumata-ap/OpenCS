using CScore.Fem.Wizards;
using CScore.Import.Cad;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class PlatePlanFromCadTests
{
    static CadPolygon Poly(string layer, params (double X, double Y)[] p) => new(layer, p.Select(q => new CadPoint(q.X, q.Y)).ToList());

    static PlatePlanCadOptions Opt(bool shift = false, double mpu = 0.001) => new(new Dictionary<string, PlatePlanLayerRole>
    {
        ["ПЛИТА"] = PlatePlanLayerRole.Hull, ["ОТВ"] = PlatePlanLayerRole.Holes,
    }, mpu, shift);

    [Fact]
    public void Largest_hull_polygon_is_outer_smaller_on_hull_layer_are_holes_units_mm()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (1000, 1000), (7000, 1000), (7000, 7000), (1000, 7000)));
        s.Polygons.Add(Poly("ПЛИТА", (2000, 2000), (3000, 2000), (3000, 3000), (2000, 3000)));
        s.Polygons.Add(Poly("ОТВ", (5000, 5000), (6000, 5000), (6000, 6000), (5000, 6000)));
        s.Polygons.Add(Poly("ОСИ", (0, 0), (9000, 0), (9000, 9000)));
        var r = PlatePlanFromCad.Contour(s, Opt());
        Assert.Equal(4, r.Contour!.Hull.Count);
        Assert.Equal(1.0, r.Contour.Hull.Min(v => v[0]), 9);
        Assert.Equal(2, r.Contour.Holes.Count);
        Assert.Empty(r.Issues);
    }

    [Fact]
    public void Shift_to_origin_moves_bounds_corner_and_reports_shift()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (1000, 2000), (7000, 2000), (7000, 8000), (1000, 8000)));
        var r = PlatePlanFromCad.Contour(s, Opt(shift: true));
        Assert.Equal((-1.0, -2.0), (r.ShiftX, r.ShiftY));
        Assert.Equal(0, r.Contour!.Hull.Min(v => v[0]), 9);
    }

    [Fact]
    public void Hole_outside_is_skipped_with_issue()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (0, 0), (6000, 0), (6000, 6000), (0, 6000)));
        s.Polygons.Add(Poly("ОТВ", (7000, 0), (8000, 0), (8000, 1000), (7000, 1000)));
        var r = PlatePlanFromCad.Contour(s, Opt());
        Assert.Empty(r.Contour!.Holes);
        Assert.Contains(r.Issues, i => i.Key == "HoleOutside");
    }

    /// <summary>Второй замкнутый контур слоя плиты вне внешнего — не «отверстие», а лишняя плита; на кромке — отверстие.</summary>
    [Fact]
    public void Second_slab_outline_is_HullExtra_hole_on_edge_is_HoleOutside()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (0, 0), (6000, 0), (6000, 6000), (0, 6000)));
        s.Polygons.Add(Poly("ПЛИТА", (8000, 0), (12000, 0), (12000, 4000), (8000, 4000)));
        s.Polygons.Add(Poly("ОТВ", (0, 2000), (1000, 2000), (1000, 3000), (0, 3000)));
        var r = PlatePlanFromCad.Contour(s, Opt());
        Assert.Equal(6000, r.Contour!.Hull.Max(v => v[0]) * 1000, 6);
        Assert.Empty(r.Contour.Holes);
        Assert.Equal(["HullExtra", "HoleOutside"], r.Issues.Select(i => i.Key));
    }

    /// <summary>CIRCLE на слое отверстий — круглое отверстие (многоугольник), на слое плиты — круглая плита.</summary>
    [Fact]
    public void Circles_become_round_hole_and_round_slab()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (0, 0), (8000, 0), (8000, 6000), (0, 6000)));
        s.Circles.Add(new CadCircle("ОТВ", 3000, 3000, 400));
        var r = PlatePlanFromCad.Contour(s, Opt());
        var hole = Assert.Single(r.Contour!.Holes);
        Assert.InRange(hole.Count, 16, 72);
        Assert.All(hole, v => Assert.Equal(0.4, Math.Sqrt((v[0] - 3) * (v[0] - 3) + (v[1] - 3) * (v[1] - 3)), 9));
        Assert.Empty(r.Issues);

        var round = new CadSnapshot();
        round.Circles.Add(new CadCircle("ПЛИТА", 0, 0, 3000));
        var rr = PlatePlanFromCad.Contour(round, Opt());
        Assert.Equal(72, rr.Contour!.Hull.Count);
    }

    [Fact]
    public void Overlapping_hole_is_skipped_with_issue()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (0, 0), (6000, 0), (6000, 6000), (0, 6000)));
        s.Polygons.Add(Poly("ОТВ", (1000, 1000), (3000, 1000), (3000, 3000), (1000, 3000)));
        s.Polygons.Add(Poly("ОТВ", (2000, 2000), (4000, 2000), (4000, 4000), (2000, 4000)));
        var r = PlatePlanFromCad.Contour(s, Opt());
        Assert.Single(r.Contour!.Holes);
        Assert.Contains(r.Issues, i => i.Key == "HoleOverlap");
    }

    [Fact]
    public void Self_intersecting_hull_gives_null_and_issue()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ПЛИТА", (0, 0), (6000, 6000), (6000, 0), (0, 6000)));
        var r = PlatePlanFromCad.Contour(s, Opt());
        Assert.Null(r.Contour);
        Assert.Contains(r.Issues, i => i.Key == "HullInvalid" && i.Arg.Length > 0);
    }

    [Fact]
    public void No_hull_polygon_gives_null_and_issue()
    {
        var r = PlatePlanFromCad.Contour(new CadSnapshot(), Opt());
        Assert.Null(r.Contour);
        Assert.Contains(r.Issues, i => i.Key == "NoHull");
    }

    [Theory]
    [InlineData("Плита перекрытия", PlatePlanLayerRole.Hull)]
    [InlineData("SLAB", PlatePlanLayerRole.Hull)]
    [InlineData("Отверстия", PlatePlanLayerRole.Holes)]
    [InlineData("проёмы", PlatePlanLayerRole.Holes)]
    [InlineData("Оси", PlatePlanLayerRole.None)]
    public void Guess_by_layer_name(string layer, PlatePlanLayerRole role) => Assert.Equal(role, PlatePlanFromCad.Guess(layer));
}
