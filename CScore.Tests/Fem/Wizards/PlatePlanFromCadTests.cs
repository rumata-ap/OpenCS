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

    /// <summary>Прямоугольник b × h (мм) с центром (cx; cy), сторона b под углом deg.</summary>
    static CadPolygon Rect(string layer, double cx, double cy, double b, double h, double deg)
    {
        double a = deg * Math.PI / 180, ux = Math.Cos(a), uy = Math.Sin(a);
        (double, double) P(double sb, double sh) => (cx + sb * b / 2 * ux - sh * h / 2 * uy, cy + sb * b / 2 * uy + sh * h / 2 * ux);
        return Poly(layer, P(-1, -1), P(1, -1), P(1, 1), P(-1, 1));
    }

    static PlatePlanCadOptions Roles(params (string Layer, PlatePlanLayerRole Role)[] roles) =>
        new(roles.ToDictionary(r => r.Layer, r => r.Role), 0.001, false);

    [Fact]
    public void Walls_from_axes_and_rectangles()
    {
        var s = new CadSnapshot();
        s.Paths.Add(new CadPath("СТЕНЫ", [new(0, 0), new(6000, 0), new(6000, 4000)], closed: false, width: 0));
        s.Polygons.Add(Rect("СТЕНЫ", 3000, 2000, 4000, 200, 30));
        s.Paths.Add(new CadPath("СТЕНЫ", Rect("СТЕНЫ", 3000, 2000, 4000, 200, 30).Points, closed: true, width: 0));  // замкнутая — не ось
        s.Polygons.Add(Rect("СТЕНЫ", 8000, 8000, 400, 400, 0));     // квадрат — замечание
        s.Circles.Add(new CadCircle("СТЕНЫ", 1000, 1000, 100));      // окружность — замечание
        s.Paths.Add(new CadPath("ДРУГОЕ", [new(0, 0), new(1000, 0)], closed: false, width: 0));

        var (lines, issues) = PlatePlanFromCad.Lines(s, Roles(("СТЕНЫ", PlatePlanLayerRole.Walls)), PlatePlanLayerRole.Walls, 1, 2);

        Assert.Equal(2, lines.Count);
        Assert.Equal([(1.0, 2.0), (7.0, 2.0), (7.0, 6.0)], lines[0].Points);
        Assert.Null(lines[0].Width);
        Assert.Equal(0.2, lines[1].Width!.Value, 9);
        var (c0, c1) = (lines[1].Points[0], lines[1].Points[1]);
        Assert.Equal((4.0, 4.0), ((c0.X + c1.X) / 2, (c0.Y + c1.Y) / 2));
        Assert.Equal(4.0, Math.Sqrt(Math.Pow(c1.X - c0.X, 2) + Math.Pow(c1.Y - c0.Y, 2)), 6);
        Assert.Equal(30, Math.Atan2(c1.Y - c0.Y, c1.X - c0.X) * 180 / Math.PI, 4);   // концы — до микрометра
        Assert.Equal([new PlatePlanIssue("WallShape", "2")], issues);

        var groups = PlatePlanFromCad.WallGroups(lines, "B30");
        Assert.Equal(["Стены", "Стены 200"], groups.Select(g => g.Name));
        Assert.All(groups, g => Assert.True(g.FromDxf && g.Kind == PlateWallKind.Line && g.Plate.Concrete == "B30"));
        Assert.Equal(0.2, groups[1].Plate.H, 9);
    }

    [Fact]
    public void Beams_grouped_by_width()
    {
        var s = new CadSnapshot();
        s.Paths.Add(new CadPath("БАЛКИ", [new(0, 0), new(6000, 0)], closed: false, width: 0));
        s.Polygons.Add(Rect("БАЛКИ", 3000, 3000, 6000, 400, 90));
        s.Polygons.Add(Rect("БАЛКИ", 3000, 5000, 6000, 400, 0));
        var (lines, issues) = PlatePlanFromCad.Lines(s, Roles(("БАЛКИ", PlatePlanLayerRole.Beams)), PlatePlanLayerRole.Beams, 0, 0);
        Assert.Empty(issues);
        var groups = PlatePlanFromCad.BeamGroups(lines, "B25");
        Assert.Equal(["Балки 300×600", "Балки 400×600"], groups.Select(g => g.Name));
        Assert.Equal((1, 2), (groups[0].Lines.Count, groups[1].Lines.Count));
        Assert.Equal((0.4, 0.6, "B25"), (groups[1].Section.B, groups[1].Section.H, groups[1].Section.Concrete));
    }

    [Fact]
    public void Guess_walls_and_beams()
    {
        Assert.Equal(PlatePlanLayerRole.Walls, PlatePlanFromCad.Guess("СТЕНЫ"));
        Assert.Equal(PlatePlanLayerRole.Walls, PlatePlanFromCad.Guess("Wall-1"));
        Assert.Equal(PlatePlanLayerRole.Beams, PlatePlanFromCad.Guess("БАЛКИ"));
        Assert.Equal(PlatePlanLayerRole.Beams, PlatePlanFromCad.Guess("Ригели"));
        Assert.Equal(PlatePlanLayerRole.Beams, PlatePlanFromCad.Guess("beam"));
        Assert.Equal(PlatePlanLayerRole.Columns, PlatePlanFromCad.Guess("КОЛОННЫ"));
    }

    [Fact]
    public void Columns_rectangles_circles_rest_noted_grouped_by_size()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Rect("КОЛОННЫ", 1000, 1000, 400, 400, 0));
        s.Polygons.Add(Rect("КОЛОННЫ", 7000, 1000, 400, 400, 30));
        s.Polygons.Add(Rect("КОЛОННЫ", 4000, 4000, 300, 600, 0));          // длинная сторона вдоль Y → угол 90
        var mid = Rect("КОЛОННЫ", 1000, 7000, 400, 400, 0);
        s.Polygons.Add(Poly("КОЛОННЫ", [.. mid.Points.SelectMany((q, i) => new[] { (q.X, q.Y),
            ((q.X + mid.Points[(i + 1) % 4].X) / 2, (q.Y + mid.Points[(i + 1) % 4].Y) / 2) })]));   // лишние вершины на сторонах
        s.Circles.Add(new CadCircle("КОЛОННЫ", 7000, 7000, 200));
        s.Polygons.Add(Poly("КОЛОННЫ", (0, 0), (500, 0), (0, 500)));
        s.Paths.Add(new CadPath("КОЛОННЫ", [new(0, 0), new(100, 0)], closed: false, width: 0));
        s.Polygons.Add(Rect("ПЛИТА", 4000, 4000, 400, 400, 0));             // не слой колонн

        var o = new PlatePlanCadOptions(new Dictionary<string, PlatePlanLayerRole> { ["колонны"] = PlatePlanLayerRole.Columns }, 0.001, false);
        var (cols, issues) = PlatePlanFromCad.Columns(s, o, -1, 0);
        Assert.Equal(5, cols.Count);
        Assert.Equal((0.0, 1.0, 0.0, 0.4, 0.4), (cols[0].X, cols[0].Y, cols[0].AngleDeg, cols[0].B, cols[0].H));
        Assert.Equal(30, cols[1].AngleDeg, 6);
        Assert.Equal((90.0, 0.6, 0.3), (cols[2].AngleDeg, cols[2].B, cols[2].H));
        Assert.Equal((0.0, 0.4), (cols[3].AngleDeg, cols[3].B));
        Assert.True(cols[4].Circle);
        Assert.Equal(0.4, cols[4].B, 9);
        Assert.Equal(["ColumnShape", "ColumnOpen"], issues.Select(i => i.Key));
        Assert.All(cols, c => Assert.Equal(Math.Round(c.X, 6), c.X));                      // без хвостов сдвига и единиц

        var groups = PlatePlanFromCad.Groups(cols, "B30");
        Assert.Equal(["Колонна 400×400", "Колонна 600×300", "Колонна Ø400"], groups.Select(g => g.Name));
        Assert.Equal(3, groups[0].Points.Count);
        Assert.All(groups, g => Assert.True(g.FromDxf));
        Assert.Equal((FemWizardSectionKind.RcRectangle, 0.6, 0.3, "B30"), (groups[1].Section.Kind, groups[1].Section.B, groups[1].Section.H, groups[1].Section.Concrete));
        Assert.Equal((FemWizardSectionKind.RcCircle, 0.4), (groups[2].Section.Kind, groups[2].Section.D));
        Assert.Equal(PlatePlanLayerRole.Columns, PlatePlanFromCad.Guess("S-КОЛОННЫ"));
        Assert.Equal(PlatePlanLayerRole.Columns, PlatePlanFromCad.Guess("Columns"));
    }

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

    [Fact]
    public void Zones_from_outlines_and_open_paths()
    {
        var s = new CadSnapshot();
        s.Polygons.Add(Poly("ЗОНЫ", (0, 0), (3000, 0), (3000, 2000), (0, 2000)));
        s.Polygons.Add(Poly("ЗОНЫ", (0, 0), (1000, 1000), (1000, 0), (0, 1000)));   // восьмёрка — замечание
        s.Circles.Add(new CadCircle("ЗОНЫ", 5000, 5000, 500));
        s.Paths.Add(new CadPath("ЗОНЫ", [new(0, 3000), new(6000, 3000)], closed: false, width: 0));
        var (zones, issues) = PlatePlanFromCad.Zones(s, Roles(("ЗОНЫ", PlatePlanLayerRole.Zones)), 1, 0);
        Assert.Equal(["ЗОНЫ-1", "ЗОНЫ-2", "ЗОНЫ-3"], zones.Select(z => z.Name));
        Assert.Equal([PlateZoneKind.Area, PlateZoneKind.Area, PlateZoneKind.Line], zones.Select(z => z.Kind));
        Assert.Equal([1.0, 0.0], zones[0].Points[0]);
        Assert.True(zones[1].Points.Count >= 16);
        Assert.Equal([7.0, 3.0], zones[2].Points[1]);
        Assert.All(zones, z => Assert.True(z.FromDxf));
        Assert.Equal([new PlatePlanIssue("ZoneInvalid", "1")], issues);
        Assert.Equal(PlatePlanLayerRole.Zones, PlatePlanFromCad.Guess("Зоны нагрузок"));
        Assert.Equal(PlatePlanLayerRole.Zones, PlatePlanFromCad.Guess("LOADS"));
    }}
