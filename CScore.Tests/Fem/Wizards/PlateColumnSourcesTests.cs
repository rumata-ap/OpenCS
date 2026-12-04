using CScore.Fem;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using CScore.Grids;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

/// <summary>Подсрез 2 мастера плиты: группы колонн — модель, источники точек, проверка, генерация, эскиз.</summary>
public class PlateColumnSourcesTests
{
    static PlateWizardParams Plate(double a = 6, double b = 6, PlateEdgeSupport edges = PlateEdgeSupport.Pinned)
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = b }, 0.25);
        p.Sides = PlateContourSides.All(p.Contour.Hull, edges);
        return p;
    }

    static PlateColumnGroupParams Table(params (double X, double Y, double A)[] pts) => new()
    {
        Source = PlateColumnSource.Table, Points = [.. pts.Select(q => new PlateColumnPoint { X = q.X, Y = q.Y, Angle = q.A })],
    };

    /// <summary>Сетка: оси 1–4 вертикальные x = 0, 6, 12, 18 (длина 10), А–В горизонтальные y = 0, 5, 10; начало (100; 0).</summary>
    static CoordinateGrid Grid(double rotationDeg = 0) => new()
    {
        Name = "Сетка 1", X0 = 100, RotationDeg = rotationDeg,
        Axes =
        [
            .. new[] { "1", "2", "3", "4" }.Select((n, i) => new GridAxis(Guid.NewGuid(), n, 6 * i, -1, 6 * i, 11)),
            .. new[] { "А", "Б", "В" }.Select((n, i) => new GridAxis(Guid.NewGuid(), n, -1, 5 * i, 19, 5 * i)),
        ],
    };

    [Fact]
    public void ParseSteps_and_coordinates()
    {
        Assert.Equal([6, 6, 6, 7.2, 7.2], PlateColumnSources.ParseSteps("3×6; 2×7,2"));
        Assert.Equal([6, 7.5], PlateColumnSources.ParseSteps("6 7,5"));
        Assert.Equal([3, 3], PlateColumnSources.ParseSteps("2x3"));
        Assert.Empty(PlateColumnSources.ParseSteps("")!);
        Assert.Null(PlateColumnSources.ParseSteps("2×"));
        Assert.Null(PlateColumnSources.ParseSteps("0"));
        Assert.Null(PlateColumnSources.ParseSteps("abc"));
        Assert.Equal([1.0, 7, 13], PlateColumnSources.Coordinates(1, [6, 6]));
    }

    [Fact]
    public void Grid_ranges_intersections_and_dxf_shift()
    {
        var p = Plate(30, 30);
        p.Grids = [Grid()];
        p.ColumnGroups = [new() { Source = PlateColumnSource.Grid, Grid = new() { Name = "сетка 1", Axes1 = "2–3", Axes2 = "А-Б" } }];
        var (pts, err) = PlateColumnSources.Raw(p, 0);
        Assert.Null(err);
        Assert.Equal([(106.0, 0.0), (112, 0), (106, 5), (112, 5)], pts.Select(q => (q.X, q.Y)).OrderBy(q => q.Item2).ThenBy(q => q.Item1));

        p.Source = new() { Dxf = new() { ShiftX = -100, ShiftY = 0 } };
        Assert.Contains(PlateColumnSources.Raw(p, 0).Points, q => q.X == 6 && q.Y == 0);

        // пустые диапазоны — все оси: 4 × 3
        p.ColumnGroups[0].Grid = new() { Name = "Сетка 1" };
        Assert.Equal(12, PlateColumnSources.Raw(p, 0).Points.Count);

        p.ColumnGroups[0].Grid = new() { Name = "Сетка 1", Axes1 = "1–Б" };
        Assert.Equal("WizardErrPlateAxesFamily", PlateColumnSources.Raw(p, 0).Error!.Key);
        p.ColumnGroups[0].Grid = new() { Name = "Сетка 1", Axes1 = "7" };
        Assert.Equal(("grid.axes1", "WizardErrPlateAxisUnknown"), (PlateColumnSources.Raw(p, 0).Error!.Path, PlateColumnSources.Raw(p, 0).Error!.Key));
        p.ColumnGroups[0].Grid = new() { Name = "Сетка 1", Axes1 = "1", Axes2 = "3" };
        Assert.Equal("WizardErrPlateAxesParallel", PlateColumnSources.Raw(p, 0).Error!.Key);
        p.ColumnGroups[0].Grid = new() { Name = "Нет" };
        Assert.Equal("WizardErrPlateGridMissing", PlateColumnSources.Raw(p, 0).Error!.Key);
    }

    [Fact]
    public void Rotated_grid_goes_to_project_axes_with_angle()
    {
        var p = Plate(200, 200);
        p.Grids = [Grid(30)];
        p.ColumnGroups = [new() { Source = PlateColumnSource.Grid, Angle = 10, Grid = new() { Name = "Сетка 1", Axes1 = "2", Axes2 = "А" } }];
        var q = Assert.Single(PlateColumnSources.Raw(p, 0).Points);
        Assert.Equal(100 + 6 * Math.Cos(Math.PI / 6), q.X, 9);
        Assert.Equal(6 * Math.Sin(Math.PI / 6), q.Y, 9);
        Assert.Equal(40, q.AngleDeg, 9);
    }

    [Fact]
    public void Resolve_skips_outside_and_hole_keeps_edge_and_corner()
    {
        var p = Plate(12, 9);
        p.Contour.Holes.Add([[2, 2], [4, 2], [4, 4], [2, 4]]);
        p.ColumnGroups = [Table((6, 5, 0), (12, 4, 0), (0, 0, 0), (3, 3, 0), (13, 4, 0))];
        var (cols, skipped) = PlateColumnSources.Resolve(p);
        Assert.Equal([(6.0, 5.0), (12, 4), (0, 0)], cols.Select(c => (c.X, c.Y)));
        Assert.Equal(["hole", "outside"], skipped.Select(s => s.Reason));
        Assert.Equal(2, PlateWizard.ColumnNotes(p).Count);
    }

    [Fact]
    public void Legacy_columns_become_point_group_by_steps()
    {
        const string json = """
            { "contour": { "hull": [[0,0],[12,0],[12,10],[0,10]] },
              "columns": { "countX": 3, "countY": 2, "stepX": 6, "stepY": 5, "x0": 0, "y0": 0, "support": "fixed" } }
            """;
        var p = FemWizardJson.Read<PlateWizardParams>(json);
        var g = Assert.Single(p.ColumnGroups);
        Assert.Equal((PlateColumnSource.Steps, PlateColumnKind.Point, PlateColumnSupport.Fixed), (g.Source, g.Kind, g.Support));
        Assert.Equal(6, PlateWizard.ColumnPoints(p).Count);
        string written = FemWizardJson.Write(p);
        Assert.DoesNotContain("\"columns\"", written);
        Assert.Contains("\"columnGroups\"", written);
    }

    [Fact]
    public void Column_groups_round_trip_without_grids()
    {
        var p = Plate();
        p.Grids = [Grid()];
        p.ColumnGroups =
        [
            new() { Name = "По осям", Source = PlateColumnSource.Grid, Grid = new() { Name = "Сетка 1", Axes1 = "1-2" }, Above = true },
            Table((3, 3, 30)) is var t ? Fix(t) : t,
        ];
        static PlateColumnGroupParams Fix(PlateColumnGroupParams g)
        {
            g.Section = new() { Kind = FemWizardSectionKind.RcCircle, D = 0.5, Concrete = "B30" };
            return g;
        }
        string json = FemWizardJson.Write(p);
        Assert.Equal(json, FemWizardJson.Write(FemWizardJson.Read<PlateWizardParams>(json)));
        Assert.Contains("\"rcCircle\"", json);
        Assert.Contains("\"d\": 0.5", json);
        Assert.DoesNotContain("\"grids\"", json);
    }

    [Fact]
    public void Bar_columns_down_and_up()
    {
        var p = Plate();
        var g = Table((3, 3, 30));
        g.Above = true;
        g.HeightBelow = 3;
        g.HeightAbove = 2.5;
        p.ColumnGroups = [g];
        Assert.Empty(PlateWizardValidator.Validate(p));
        var m = PlateWizard.Generate(p);
        Assert.Equal(["1", "2", "3", "4", "5"], m.Nodes.Select(n => n.NodeTag));
        Assert.Equal((3.0, 3.0, 0.0, 0), (m.Nodes[2].X, m.Nodes[2].Y, m.Nodes[2].Z, m.Nodes[2].DofMask));
        Assert.Equal((-3.0, 63), (m.Nodes[3].Z, m.Nodes[3].DofMask));
        Assert.Equal((2.5, 63), (m.Nodes[4].Z, m.Nodes[4].DofMask));
        var bars = m.Members.Where(x => x.ElemType == "beam").ToList();
        Assert.Equal(["C1", "C2"], bars.Select(b => b.ElemTag));
        Assert.Equal(["[4,3]", "[3,5]"], bars.Select(b => b.NodeIdsJson));
        Assert.All(bars, b => Assert.Equal(30, b.RotationDeg, 6));
        Assert.All(bars, b => Assert.Equal("column1", m.MemberRoles[b.ElemTag]));

        g.Support = PlateColumnSupport.Pinned;
        Assert.Equal(7, PlateWizard.Generate(p).Nodes[3].DofMask);
    }

    [Fact]
    public void Point_group_mask_merges_with_force_node()
    {
        var p = Plate();
        var g = Table((3, 3, 0));
        g.Kind = PlateColumnKind.Point;
        g.Support = PlateColumnSupport.Pinned;
        p.ColumnGroups = [g];
        p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3, Y = 3, F = 10 });
        var m = PlateWizard.Generate(p);
        Assert.Equal(3, m.Nodes.Count);
        Assert.Equal(4, m.Nodes[2].DofMask);
        Assert.DoesNotContain(m.Members, x => x.ElemType == "beam");
    }

    [Fact]
    public void Errors_of_groups()
    {
        var p = Plate();
        p.ColumnGroups = [new() { Source = PlateColumnSource.Table }];
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Path == "columnGroups[0].points" && i.Key == "WizardErrPlateColumnsEmpty");

        p.ColumnGroups = [Table((3, 3, 0))];
        p.ColumnGroups[0].HeightBelow = 0;
        p.ColumnGroups[0].Section = new() { Kind = FemWizardSectionKind.RcCircle, D = 0 };
        var paths = PlateWizardValidator.Validate(p).Select(i => i.Path).ToList();
        Assert.Contains("columnGroups[0].heightBelow", paths);
        Assert.Contains("columnGroups[0].section.d", paths);

        p.ColumnGroups = [Table((3, 3, 0)), Table((3.0005, 3, 0))];
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Path == "columnGroups[1]" && i.Key == "WizardErrPlateColumnsDuplicate");

        p.ColumnGroups = [new() { Source = PlateColumnSource.Steps, Steps = new() { StepsX = "6;-1" } }];
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Path == "columnGroups[0].steps.stepsX");
    }

    [Fact]
    public void Pinned_bar_columns_make_free_slab_stable_with_three_points()
    {
        var p = Plate(edges: PlateEdgeSupport.Free);
        var g = Table((1, 1, 0), (5, 1, 0), (3, 5, 0));
        g.Support = PlateColumnSupport.Pinned;
        p.ColumnGroups = [g];
        Assert.DoesNotContain(PlateWizardValidator.Validate(p), i => i.Key == "WizardErrPlateMechanism");
        g.Points.RemoveAt(2);
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Key == "WizardErrPlateMechanism");
    }

    [Fact]
    public void Sketch_traces_labels_and_grid_axes()
    {
        var p = Plate(30, 30);
        p.Grids = [Grid()];
        p.Source = new() { Dxf = new() { ShiftX = -100 } };
        var rect = Table((3, 3, 90));
        rect.Name = "К1";
        rect.Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.6, H = 0.4 };
        var circle = Table((9, 3, 0));
        circle.Section = new() { Kind = FemWizardSectionKind.RcCircle, D = 0.4 };
        var grid = new PlateColumnGroupParams { Source = PlateColumnSource.Grid, Kind = PlateColumnKind.Point, Grid = new() { Name = "Сетка 1", Axes1 = "2", Axes2 = "Б" } };
        p.ColumnGroups = [rect, circle, grid];
        var s = PlateWizardSketch.Build(p, 0);

        var cols = s.Items.OfType<SketchColumn>().ToList();
        Assert.Equal(3, cols.Count);
        var trace = cols[0].Outline!;
        Assert.Equal(0.2, trace.Max(q => q.U) - 3, 9);   // b = 0,6 вдоль Y при угле 90°, h = 0,4 вдоль X
        Assert.Equal(0.3, trace.Max(q => q.V) - 3, 9);
        Assert.Equal(24, cols[1].Outline!.Count);
        Assert.Null(cols[2].Outline);
        Assert.Equal(7, s.Items.OfType<SketchGridAxis>().Count());
        Assert.Contains(s.Items.OfType<SketchGridAxis>(), a => a.Name == "2" && a.U1 == 6);
        Assert.Contains(s.Items.OfType<SketchLabel>(), l => l.Kind == SketchLabelKind.Member && l.Text == "К1");
        Assert.Contains(s.Items.OfType<SketchLabel>(), l => l.Kind == SketchLabelKind.Member && l.Text == "Колонны 2");
    }
}
