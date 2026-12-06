using System.Text.Json;
using CScore.Fem;
using CScore.Fem.Wizards;
using CScore.Planar;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class PlateWizardJsonTests
{
    [Fact]
    public void RoundTrip_KeepsAllFields()
    {
        var p = new PlateWizardParams
        {
            MeshStepM = 0.3,
            Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = 7.2, B = 4.8 }, 0.3),
            Plate = new() { Kind = FemWizardPlateKind.Existing, Tag = "Плита 200" },
            Sides = PlateContourPresets.RectSides(7.2, 4.8, PlateEdgeSupport.Fixed, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned),
            Columns = new() { CountX = 3, CountY = 1, StepX = 2.4, X0 = 1.2, Y0 = 2.4, Support = PlateColumnSupport.Fixed },
            LoadCases =
            [
                new() { Tag = "q", Kind = FemWizardLoadCaseKind.ShortTerm, Loads = [new() { Q = 5 }] },
                new() { Tag = "F", Loads = [new() { Kind = PlateLoadKind.Point, X = 3, Y = 2, F = 50 }] },
            ],
            Source = new()
            {
                Dxf = new() { Path = @"C:\планы\этаж 2.dxf", MetersPerUnit = 0.001, ShiftX = -1, ShiftY = -2,
                    Layers = new() { ["ПЛИТА"] = "hull", ["ОТВ"] = "holes" } },
            },
        };
        string json = FemWizardJson.Write(p);
        Assert.Equal(json, FemWizardJson.Write(FemWizardJson.Read<PlateWizardParams>(json)));
        Assert.Contains("\"metersPerUnit\": 0.001", json);
        Assert.Contains("\"kind\": \"existing\"", json);
        Assert.Contains("\"hull\"", json);
        Assert.Contains("\"x2\": 7.2", json);
        Assert.Contains("\"kind\": \"point\"", json);
        Assert.Contains("\"support\": \"fixed\"", json);
    }

    [Fact]
    public void Empty_Defaults_UnknownFieldFails()
    {
        var p = FemWizardJson.Read<PlateWizardParams>("{}");
        Assert.Equal(0.25, p.MeshStepM);
        Assert.Empty(p.Contour.Hull);
        Assert.Empty(p.Sides);
        Assert.Null(p.Columns);
        Assert.Equal((FemWizardPlateKind.New, 0.2, "B25"), (p.Plate.Kind, p.Plate.H, p.Plate.Concrete));
        Assert.Throws<JsonException>(() => FemWizardJson.Read<PlateWizardParams>("""{ "width": 3 }"""));
        Assert.Empty(p.Walls);
        Assert.Empty(p.Beams);
    }

    [Fact]
    public void Walls_and_beams_round_trip()
    {
        var p = new PlateWizardParams
        {
            Walls =
            [
                new()
                {
                    Name = "Стены", Kind = PlateWallKind.Plate, Support = PlateWallSupport.Fixed, Height = 2.8,
                    Plate = new() { H = 0.25, Concrete = "B30" },
                    Lines = [new() { Points = [[0, 0], [6, 0]] }, new() { Points = [[3, 0], [3, 4], [5, 4]] }],
                },
            ],
            Beams =
            [
                new()
                {
                    EndSupport = PlateBeamEndSupport.Pinned, FromDxf = true,
                    Section = new() { Kind = FemWizardSectionKind.SteelCatalog, Profile = "30Б1", Steel = "С255" },
                    Lines = [new() { Points = [[1, 1], [5, 1]] }],
                },
            ],
        };
        string json = FemWizardJson.Write(p);
        var back = FemWizardJson.Read<PlateWizardParams>(json);
        Assert.Equal(json, FemWizardJson.Write(back));
        Assert.Contains("\"kind\": \"plate\"", json);
        Assert.Contains("\"endSupport\": \"pinned\"", json);
        Assert.Equal(0.25, back.Walls[0].Plate.H);
        Assert.Equal([3.0, 4.0], back.Walls[0].Lines[1].Points[1]);
        Assert.Equal("30Б1", back.Beams[0].Section.Profile);
        Assert.Equal(("wall2", "beam1"), (PlateWizard.WallRole(1), PlateWizard.BeamRole(0)));
        Assert.Equal(("Стены", "Балки 1"), (PlateWizard.WallName(back, 0), PlateWizard.BeamName(back, 0)));
        Assert.Equal((4, 4 | 8 | 16, 7, 63, 0, 4), (PlateWizard.WallLineMask(PlateWallSupport.Pinned),
            PlateWizard.WallLineMask(PlateWallSupport.Fixed), PlateWizard.WallBottomMask(PlateWallSupport.Pinned),
            PlateWizard.WallBottomMask(PlateWallSupport.Fixed), PlateWizard.BeamEndMask(PlateBeamEndSupport.None),
            PlateWizard.BeamEndMask(PlateBeamEndSupport.Pinned)));
    }
}

public class PlateWizardValidatorTests
{
    static PlateWizardParams P(Action<PlateWizardParams>? change = null)
    {
        var p = new PlateWizardParams { LoadCases = [new() { Tag = "q", Loads = [new() { Q = 5 }] }] };
        FemWizardDefaultsForTests.SetRect(p, 6, 6);
        change?.Invoke(p);
        return p;
    }

    static List<string> Paths(PlateWizardParams p) => PlateWizardValidator.Validate(p).Select(i => i.Path).ToList();

    static List<PlateSideParams> Edges(PlateEdgeSupport b, PlateEdgeSupport r, PlateEdgeSupport t, PlateEdgeSupport l) =>
        FemWizardDefaultsForTests.Sides6(b, r, t, l);

    const PlateEdgeSupport F = PlateEdgeSupport.Free, H = PlateEdgeSupport.Pinned, C = PlateEdgeSupport.Fixed;

    [Fact]
    public void Defaults_NoErrors() => Assert.Empty(Paths(P()));

    [Fact]
    public void Sizes_AndMeshStep()
    {
        Assert.Equal(["contour.hull"], Paths(P(p => p.Contour.Hull.Clear())));
        Assert.Equal(["meshStepM"], Paths(P(p => p.MeshStepM = 4)));
        var fine = PlateWizardValidator.Validate(P(p => p.MeshStepM = 0.01)).Single();
        Assert.Equal(("meshStepM", "WizardErrPlateMeshFine"), (fine.Path, fine.Key));
    }

    [Fact]
    public void Plate_ByKind()
    {
        Assert.Equal(["plate.tag"], Paths(P(p => p.Plate = new() { Kind = FemWizardPlateKind.Existing })));
        Assert.Equal(["plate.h", "plate.concrete"], Paths(P(p => p.Plate = new() { H = 0, Concrete = " " })));
    }

    [Fact]
    public void Mechanism()
    {
        Assert.Equal(["sides"], Paths(P(p => p.Sides = Edges(F, F, F, F))));
        Assert.Equal(["sides"], Paths(P(p => p.Sides = Edges(H, F, F, F))));
        Assert.Empty(Paths(P(p => p.Sides = Edges(C, F, F, F))));
        Assert.Empty(Paths(P(p => p.Sides = Edges(H, F, H, F))));
        Assert.Empty(Paths(P(p => p.Sides = Edges(H, H, F, F))));
        Assert.Empty(Paths(P(p =>
        {
            p.Sides = Edges(F, F, F, F);
            p.Columns = new() { CountX = 2, CountY = 2, StepX = 3, StepY = 3, X0 = 1.5, Y0 = 1.5 };
        })));
        Assert.Equal(["sides"], Paths(P(p =>
        {
            p.Sides = Edges(F, F, F, F);
            p.Columns = new() { CountX = 3, CountY = 1, StepX = 2, X0 = 1, Y0 = 3 };
        })));
        Assert.Empty(Paths(P(p =>
        {
            p.Sides = Edges(F, F, F, F);
            p.Columns = new() { CountX = 1, CountY = 1, X0 = 3, Y0 = 3, Support = PlateColumnSupport.Fixed };
        })));
        // шарнирная кромка и колонна вне её прямой
        Assert.Empty(Paths(P(p =>
        {
            p.Sides = Edges(H, F, F, F);
            p.Columns = new() { CountX = 1, CountY = 1, X0 = 3, Y0 = 6 };
        })));
    }

    static PlateLineParams L(params double[][] pts) => new() { Points = [.. pts] };

    static List<(string Path, string Key)> Issues(PlateWizardParams p) =>
        PlateWizardValidator.Validate(p).Select(i => (i.Path, i.Key)).ToList();

    [Fact]
    public void Walls_field_errors()
    {
        Assert.Equal([("walls[0].lines", "WizardErrPlateLinesEmpty")], Issues(P(p => p.Walls = [new()])));
        Assert.Equal([("walls[0].lines[0]", "WizardErrPlateLine")], Issues(P(p => p.Walls = [new() { Lines = [L([1, 1])] }])));
        Assert.Equal([("walls[0].lines[0]", "WizardErrPlateLine")],
            Issues(P(p => p.Walls = [new() { Lines = [L([1, 1], [1, 1.0005])] }])));
        Assert.Equal([("walls[0].height", "WizardErrPositive"), ("walls[0].plate.h", "WizardErrPositive")],
            Issues(P(p => p.Walls = [new() { Kind = PlateWallKind.Plate, Height = 0, Plate = new() { H = 0 }, Lines = [L([1, 1], [5, 1])] }])));
        Assert.Equal([("walls[0]", "WizardErrPlateWallsNone")], Issues(P(p => p.Walls = [new() { Lines = [L([7, 1], [9, 1])] }])));
        Assert.Equal([("walls[1]", "WizardErrPlateWallsOverlap")], Issues(P(p => p.Walls =
            [new() { Lines = [L([1, 1], [5, 1])] }, new() { Lines = [L([4, 1], [5.5, 1])] }])));
        // стена-пластина на том же месте — не наложение линий
        Assert.Empty(Issues(P(p => p.Walls =
            [new() { Lines = [L([1, 1], [5, 1])] }, new() { Kind = PlateWallKind.Plate, Lines = [L([4, 1], [5.5, 1])] }])));
    }

    [Fact]
    public void Beams_field_errors()
    {
        Assert.Equal([("beams[0].lines", "WizardErrPlateLinesEmpty"), ("beams[0].section.h", "WizardErrPositive")],
            Issues(P(p => p.Beams = [new() { Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.3, H = 0 } }])));
        Assert.Equal([("beams[0].lines[0]", "WizardErrPlateBeamOutside")], Issues(P(p => p.Beams = [new() { Lines = [L([1, 1], [7, 1])] }])));
        Assert.Equal([("beams[0].lines[0]", "WizardErrPlateBeamOnWall")], Issues(P(p =>
        {
            p.Walls = [new() { Lines = [L([0, 3], [6, 3])] }];
            p.Beams = [new() { Lines = [L([1, 1], [1, 3], [4, 3])] }];
        })));
        Assert.Empty(Issues(P(p => p.Beams = [new() { Lines = [L([0, 3], [6, 3])] }])));
    }

    [Fact]
    public void Walls_and_beam_ends_in_stability()
    {
        // свободные стороны: одна шарнирная стена — механизм, две параллельные — устойчиво
        Assert.Equal(["sides"], Paths(P(p => { p.Sides = Edges(F, F, F, F); p.Walls = [new() { Lines = [L([1, 0], [1, 6])] }]; })));
        Assert.Empty(Paths(P(p => { p.Sides = Edges(F, F, F, F); p.Walls = [new() { Lines = [L([1, 0], [1, 6]), L([5, 0], [5, 6])] }]; })));
        Assert.Empty(Paths(P(p =>
        {
            p.Sides = Edges(F, F, F, F);
            p.Walls = [new() { Support = PlateWallSupport.Fixed, Lines = [L([1, 0], [1, 6])] }];
        })));
        // шарнирная сторона + шарнирный свободный конец балки вне её прямой
        Assert.Equal(["sides"], Paths(P(p => { p.Sides = Edges(H, F, F, F); p.Beams = [new() { Lines = [L([3, 0], [3, 5])] }]; })));
        Assert.Empty(Paths(P(p =>
        {
            p.Sides = Edges(H, F, F, F);
            p.Beams = [new() { EndSupport = PlateBeamEndSupport.Pinned, Lines = [L([3, 0], [3, 5])] }];
        })));
    }

    [Fact]
    public void Wall_notes_outside_and_hole()
    {
        var p = P(p =>
        {
            p.Contour.Holes = [[[2, 2], [3, 2], [3, 3], [2, 3]]];
            p.Walls = [new() { Name = "Наружные", Lines = [L([-1, 2.5], [5, 2.5])] }];
        });
        Assert.Empty(Paths(p));
        var notes = PlateWizard.Notes(p);
        Assert.Equal(["WizardNotePlateWallOutside", "WizardNotePlateWallInHole"], notes.Select(n => n.Key));
        Assert.Equal("Наружные", notes[0].Args[0]);
    }

    [Fact]
    public void Columns_StepsAndInside()
    {
        // старая сетка колонн — группа «точка» шагами; колонна вне плиты — пропуск, не ошибка
        Assert.Empty(Paths(P(p => p.Columns = new() { CountX = 2, CountY = 1, StepX = 7 })));
        Assert.Equal(["columnGroups[0]"], Paths(P(p => p.Columns = new() { CountX = 1, CountY = 1, X0 = 7 })));
        Assert.Equal(["columnGroups[0].steps.stepsY"], Paths(P(p => p.Columns = new() { CountX = 1, CountY = 2, StepY = 0 })));
        Assert.Empty(Paths(P(p => p.Columns = new() { CountX = 2, CountY = 2, StepX = 6, StepY = 6 }))); // в углах
    }

    [Fact]
    public void Loads_PointInsideAndCases()
    {
        Assert.Equal(["loadCases[0].loads[1].x"],
            Paths(P(p => p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = -1, Y = 3, F = 10 }))));
        Assert.Equal(["loadCases[0].loads[1].x"],
            Paths(P(p => p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 1, Y = 6.5, F = 10 }))));
        Assert.Equal(["loadCases"], Paths(P(p => p.LoadCases.Clear())));
        // точка в отверстии — вне плиты
        Assert.Equal(["loadCases[0].loads[1].x"], Paths(P(p =>
        {
            p.Contour.Holes.Add([[2, 2], [4, 2], [4, 4], [2, 4]]);
            p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3, Y = 3, F = 10 });
        })));
    }

    [Fact]
    public void Self_intersecting_hull_is_contour_error()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Hull = [[0, 0], [6, 6], [6, 0], [0, 6]];
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Path == "contour.hull" && i.Key == "WizardErrPlateContour");
    }

    [Fact]
    public void Coincident_neighbour_vertices_are_contour_error()
    {
        // две одинаковые соседние вершины — ребро нулевой длины: стороны сливаются, сетка получает микроотрезок
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Hull = [[0, 0], [0, 0], [6, 0], [6, 6], [0, 6]];
        var issue = Assert.Single(PlateWizardValidator.Validate(p), i => i.Path == "contour.hull");
        Assert.Equal("WizardErrPlateContour", issue.Key);
        Assert.Contains("1 и 2", issue.Args[0]?.ToString());

        var hole = FemWizardDefaultsForTests.Plate();
        hole.Contour.Holes.Add([[1, 1], [2, 1], [2, 2], [2, 2], [1, 2]]);
        Assert.Contains(PlateWizardValidator.Validate(hole), i => i.Path == "contour.holes[0]" && i.Key == "WizardErrPlateContour");

        // последняя = первая — тоже ребро нулевой длины (по кругу)
        var closed = FemWizardDefaultsForTests.Plate();
        closed.Contour.Hull = [[0, 0], [6, 0], [6, 6], [0, 6], [0, 0]];
        var last = Assert.Single(PlateWizardValidator.Validate(closed), i => i.Path == "contour.hull");
        Assert.Contains("5 и 1", last.Args[0]?.ToString());
    }

    [Fact]
    public void Hole_outside_hull_is_error()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Holes.Add([[7, 1], [8, 1], [8, 2], [7, 2]]);
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Path == "contour.holes[0]" && i.Key == "WizardErrPlateHole");
    }

    [Fact]
    public void Holes_touching_hull_or_each_other_are_errors_inside_is_fine()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Holes.Add([[1, 1], [2, 1], [2, 2], [1, 2]]);
        p.Contour.Holes.Add([[0, 3], [1, 3], [1, 4], [0, 4]]);          // касается контура
        p.Contour.Holes.Add([[1.5, 1.5], [3, 1.5], [3, 3], [1.5, 3]]);  // пересекает первое
        p.Contour.Holes.Add([[4, 4], [5, 4], [5, 5], [4, 5]]);
        Assert.Equal(["contour.holes[1]", "contour.holes[2]"], PlateWizardValidator.Validate(p).Select(i => i.Path));
    }

    [Fact]
    public void Only_one_pinned_side_is_mechanism()
    {
        var p = FemWizardDefaultsForTests.Plate();
        foreach (var s in p.Sides) s.Support = PlateEdgeSupport.Free;
        p.Sides[0].Support = PlateEdgeSupport.Pinned;
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Key == "WizardErrPlateMechanism");
    }

    [Fact]
    public void Circle_pinned_is_stable()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Circle, A = 6 }, 0.25);
        p.Sides = PlateContourSides.Reassign([], PlateContourSides.Split(p.Contour.Hull), out _);
        p.Sides[0].Support = PlateEdgeSupport.Pinned;
        Assert.DoesNotContain(PlateWizardValidator.Validate(p), i => i.Key == "WizardErrPlateMechanism");
    }

    [Fact]
    public void Column_in_hole_is_outside()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Holes.Add([[2, 2], [4, 2], [4, 4], [2, 4]]);
        p.Columns = new() { CountX = 1, CountY = 1, X0 = 3, Y0 = 3 };
        Assert.Contains(PlateWizardValidator.Validate(p), i => i.Path == "columnGroups[0]" && i.Key == "WizardErrPlateColumnsNone");
        var note = Assert.Single(PlateWizard.ColumnNotes(p));
        Assert.Equal("WizardNotePlateColumnInHole", note.Key);
    }
}

public class PlateWizardTests
{
    static PlateLineParams L(params double[][] pts) => new() { Points = [.. pts] };

    [Fact]
    public void Generate_inner_wall_line_curve_and_support()
    {
        var m = PlateWizard.Generate(P(p =>
        {
            FemWizardDefaultsForTests.SetRect(p, 12, 1, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned);
            p.Walls = [new() { Lines = [L([6, 0], [6, 1])] }];
        }));
        var region = Assert.Single(m.Regions);
        var curve = Assert.Single(region.ConstraintObjects);
        Assert.Equal(("wall:0", PlanarMeshKind.EmbeddedCurve, "Стены 1"), (curve.Id, curve.MeshFacet.Kind, curve.Tag));
        var inner = Assert.Single(m.LineSupports, s => s.Loop == BoundaryLoop.Inner);
        Assert.Equal(("P1", 0, 0, 4, true), (inner.MemberTag, inner.HoleIndex, inner.StartVertex, inner.Mask, inner.FixEdgeRotation));
        Assert.Equal((6.0, 0.0, 6.0, 1.0), (inner.X1, inner.Y1, inner.X2, inner.Y2));
        Assert.Equal(2, m.LineSupports.Count(s => s.Loop == BoundaryLoop.Outer));
    }

    [Fact]
    public void Generate_wall_along_edge_splits_contour()
    {
        var m = PlateWizard.Generate(P(p =>
        {
            p.Sides = FemWizardDefaultsForTests.Sides6(PlateEdgeSupport.Free, PlateEdgeSupport.Free, PlateEdgeSupport.Free, PlateEdgeSupport.Free);
            p.Walls =
            [
                new() { Support = PlateWallSupport.Fixed, Lines = [L([0, 0], [3, 0])] },
                new() { Lines = [L([6, 0], [6, 6])] },
            ];
        }));
        var region = Assert.Single(m.Regions);
        Assert.Equal(5, PlanarRegionTopologyValidator.ToOpenLoop(region.Hull!.X, region.Hull.Y).X.Length);
        Assert.Empty(region.ConstraintObjects);
        var fixedEdge = Assert.Single(m.LineSupports, s => s.Mask == (4 | 8 | 16));
        Assert.Equal(3, Math.Abs(fixedEdge.X2 - fixedEdge.X1), 9);
        Assert.Equal(0, fixedEdge.Y1 + fixedEdge.Y2, 9);
        Assert.False(fixedEdge.FixEdgeRotation);
        Assert.Equal(2, m.LineSupports.Count);   // (3;0)–(6;0) — без связи
        var pinned = m.LineSupports.Single(s => s.Mask == 4);
        Assert.True(pinned.FixEdgeRotation);
        Assert.Equal((6.0, 6.0), (pinned.X1, pinned.X2));
    }

    [Fact]
    public void Generate_side_and_wall_on_same_edge_merge()
    {
        var m = PlateWizard.Generate(P(p => p.Walls = [new() { Support = PlateWallSupport.Fixed, Lines = [L([0, 0], [6, 0])] }]));
        Assert.Equal(4, m.LineSupports.Count);
        var bottom = m.LineSupports.Single(s => Math.Abs(s.Y1) < 1e-9 && Math.Abs(s.Y2) < 1e-9);
        Assert.Equal((4 | 8 | 16, false), (bottom.Mask, bottom.FixEdgeRotation));
    }

    [Fact]
    public void Generate_wall_plate_region_and_bottom_support()
    {
        var m = PlateWizard.Generate(P(p => p.Walls = [new() { Kind = PlateWallKind.Plate, Support = PlateWallSupport.Fixed, Lines = [L([1, 3], [5, 3])] }]));
        Assert.Equal(["P1", "W1"], m.Regions.Select(r => r.Tag));
        var wall = m.Regions[1];
        Assert.Equal(new PlanarVector3(1, 3, -3), wall.Frame.Origin);
        Assert.Equal(new PlanarVector3(0, 0, 1), wall.Frame.LocalY);
        var member = m.Members.Single(x => x.ElemTag == "W1");
        Assert.Equal(("shell", "wall"), (member.ElemType, member.Kind));
        Assert.Equal("wall1", m.PlateRoles["W1"]);
        var bottom = Assert.Single(m.LineSupports, s => s.MemberTag == "W1");
        Assert.Equal(63, bottom.Mask);
        Assert.Equal((-3.0, -3.0), (bottom.Z1, bottom.Z2));
        Assert.Equal(4, Math.Abs(bottom.X2 - bottom.X1), 9);
        Assert.Empty(m.Regions[0].ConstraintObjects);
    }

    [Fact]
    public void Generate_beams_bars_and_end_supports()
    {
        var m = PlateWizard.Generate(P(p => p.Beams =
        [
            new() { Lines = [L([0, 3], [3, 3], [6, 3])] },
            new() { EndSupport = PlateBeamEndSupport.Pinned, Lines = [L([1, 1], [1, 5])] },
        ]));
        var beams = m.Members.Where(x => x.ElemType == "beam").ToList();
        Assert.Equal(["B1", "B2", "B3"], beams.Select(b => b.ElemTag));
        Assert.Equal(["beam1", "beam1", "beam2"], beams.Select(b => m.MemberRoles[b.ElemTag]));
        FemNode At(double x, double y) => m.Nodes.Single(n => Math.Abs(n.X - x) < 1e-9 && Math.Abs(n.Y - y) < 1e-9);
        Assert.Equal(0, At(0, 3).DofMask);     // на шарнирной стороне — опирается через неё
        Assert.Equal(0, At(3, 3).DofMask);
        Assert.Equal(4, At(1, 1).DofMask);     // свободный конец — опора группы
        Assert.Equal(4, At(1, 5).DofMask);
        Assert.Equal($"[{At(0, 3).NodeTag},{At(3, 3).NodeTag}]", beams[0].NodeIdsJson);
        // балка вдоль Y — сторона b вдоль X: местная ось сечения горизонтальна
        var (_, y, _) = BeamLocalAxisConvention.Frame(new PlanarVector3(1, 1, 0), new PlanarVector3(1, 5, 0), beams[2].RotationDeg);
        Assert.Equal(0, y.Z, 9);
    }

    static PlateWizardParams P(Action<PlateWizardParams>? change = null)
    {
        var p = new PlateWizardParams
        {
            LoadCases =
            [
                new() { Tag = "G", SelfWeight = true },
                new() { Tag = "q", Kind = FemWizardLoadCaseKind.ShortTerm, Loads = [new() { Q = 5 }] },
            ],
        };
        FemWizardDefaultsForTests.SetRect(p, 6, 6);
        change?.Invoke(p);
        return p;
    }

    [Fact]
    public void Defaults_AnchorsRegionMemberSupportsLoads()
    {
        var m = PlateWizard.Generate(P());
        Assert.Equal(["1", "2"], m.Nodes.Select(n => n.NodeTag));
        Assert.Equal([3, 2], m.Nodes.Select(n => n.DofMask));
        Assert.Equal((6.0, 6.0), (m.Nodes[1].X, m.Nodes[1].Y));
        Assert.All(m.Nodes, n => Assert.Equal(0, n.Z));

        var member = Assert.Single(m.Members);
        Assert.Equal(("P1", "shell", "[]", "plate"), (member.ElemTag, member.ElemType, member.NodeIdsJson, member.Kind));
        Assert.Equal("plate", m.PlateRoles["P1"]);
        Assert.Empty(m.MemberRoles);
        var region = Assert.Single(m.Regions);
        Assert.Equal(("P1", 0.25), (region.Tag, region.MeshMaxElementSizeM));
        Assert.Equal(0.25, m.MeshPlateStepM);

        Assert.Equal(4, m.LineSupports.Count);
        Assert.All(m.LineSupports, s => Assert.Equal(("P1", 4, true, BoundaryLoop.Outer), (s.MemberTag, s.Mask, s.FixEdgeRotation, s.Loop)));
        Assert.Equal([0, 1, 2, 3], m.LineSupports.Select(s => s.StartVertex));
        var right = m.LineSupports[1];
        Assert.Equal((6.0, 0.0, 6.0, 6.0), (right.X1, right.Y1, right.X2, right.Y2));

        Assert.Equal(2, m.LoadCases.Count);
        Assert.Equal(1.0, m.LoadCases[0].SelfWeightFactor);
        var load = Assert.Single(m.ElementLoads);
        Assert.Equal((m.LoadCases[1].Id, FemLoadTargetKinds.Members, "z", "global"), (load.LoadCaseId, load.TargetKind, load.Axis, load.CoordinateSystem));
        Assert.Equal(["P1"], load.TargetTags);
        Assert.Equal([-5000.0], load.Values);
        Assert.Empty(m.NodeLoads);
    }

    [Fact]
    public void FixedEdge_FullMask_FreeEdgeSkipped()
    {
        var m = PlateWizard.Generate(P(p => p.Sides = FemWizardDefaultsForTests.Sides6(PlateEdgeSupport.Fixed, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned)));
        Assert.Equal(3, m.LineSupports.Count);
        var bottom = m.LineSupports.Single(s => s.StartVertex == 0);
        Assert.Equal((28, false), (bottom.Mask, bottom.FixEdgeRotation));
        Assert.DoesNotContain(m.LineSupports, s => s.StartVertex == 2);
    }

    [Fact]
    public void Columns_Nodes_AndCornerColumnMergesMask()
    {
        var m = PlateWizard.Generate(P(p => p.Columns = new() { CountX = 2, CountY = 2, StepX = 3, StepY = 3, X0 = 1.5, Y0 = 1.5 }));
        Assert.Equal(6, m.Nodes.Count);
        Assert.Equal([(1.5, 1.5), (4.5, 1.5), (1.5, 4.5), (4.5, 4.5)], m.Nodes.Skip(2).Select(n => (n.X, n.Y)));
        Assert.All(m.Nodes.Skip(2), n => Assert.Equal(4, n.DofMask));

        var corner = PlateWizard.Generate(P(p =>
            p.Columns = new() { CountX = 1, CountY = 1, Support = PlateColumnSupport.Fixed }));
        Assert.Equal(2, corner.Nodes.Count);
        Assert.Equal(3 | 28, corner.Nodes[0].DofMask);
    }

    [Fact]
    public void PointLoads_OnCornerAndSummedInOnePoint()
    {
        var m = PlateWizard.Generate(P(p =>
        {
            p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 0, Y = 0, F = 10 });
            p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3, Y = 2, F = 4 });
            p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3, Y = 2, F = 6 });
        }));
        Assert.Equal(3, m.Nodes.Count);
        Assert.Equal((3.0, 2.0, 0), (m.Nodes[2].X, m.Nodes[2].Y, m.Nodes[2].DofMask));
        Assert.Equal(2, m.NodeLoads.Count);
        Assert.Equal(-10000, m.NodeLoads.Single(l => l.NodeId == m.Nodes[0].Id).Fz);
        Assert.Equal(-10000, m.NodeLoads.Single(l => l.NodeId == m.Nodes[2].Id).Fz);
    }

    [Fact]
    public void Deterministic_AndInvalidThrows()
    {
        var p = P(p => p.Columns = new() { CountX = 2, CountY = 1, StepX = 2, X0 = 2, Y0 = 3 });
        var a = PlateWizard.Generate(p);
        var b = PlateWizard.Generate(p);
        Assert.Equal(a.Nodes.Select(n => (n.NodeTag, n.X, n.Y, n.DofMask)), b.Nodes.Select(n => (n.NodeTag, n.X, n.Y, n.DofMask)));
        Assert.Throws<ArgumentException>(() => PlateWizard.Generate(P(p => p.Contour.Hull.Clear())));
    }

    [Fact]
    public void LShape_pinned_all_sides_gives_line_support_per_edge_and_two_anchor_nodes()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.LShape, A = 6, B = 6, C = 2, D = 3 }, 0.25);
        p.Sides = PlateContourSides.All(p.Contour.Hull, PlateEdgeSupport.Pinned);
        var m = PlateWizard.Generate(p);
        Assert.Equal(6, m.LineSupports.Count);
        Assert.Equal(["1", "2"], m.Nodes.Select(n => n.NodeTag));
        Assert.Equal(3, m.Nodes[0].DofMask);                 // A (0,0): X|Y
        // B — дальняя от A вершина (4,6): |AB|² = 52 > 45 у (6,3); |ΔX| < |ΔY| → закрепление по X
        Assert.Equal((4.0, 6.0, 1), (m.Nodes[1].X, m.Nodes[1].Y, m.Nodes[1].DofMask));
    }

    [Fact]
    public void Clockwise_hull_keeps_side_supports_by_ends()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Hull.Reverse();                              // обход по часовой — область развернёт его
        p.Sides = FemWizardDefaultsForTests.Sides6(PlateEdgeSupport.Fixed, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free);
        var m = PlateWizard.Generate(p);
        Assert.Equal(2, m.LineSupports.Count);
        var bottom = m.LineSupports.Single(s => s.Y1 == 0 && s.Y2 == 0);
        Assert.Equal(28, bottom.Mask);
        var top = m.LineSupports.Single(s => s.Y1 == 6 && s.Y2 == 6);
        Assert.Equal((4, true), (top.Mask, top.FixEdgeRotation));
    }

    [Fact]
    public void Hole_goes_to_region_and_plate_z_is_applied()
    {
        var p = FemWizardDefaultsForTests.Plate();
        p.Contour.Z = 3.3;
        p.Contour.Holes.Add([[2, 2], [2, 3], [3, 3], [3, 2]]);
        var m = PlateWizard.Generate(p);
        var r = Assert.Single(m.Regions);
        Assert.Single(r.Holes);
        Assert.All(m.Nodes, n => Assert.Equal(3.3, n.Z));
        Assert.Equal(3.3, r.Frame.Origin.Z);
    }
}
