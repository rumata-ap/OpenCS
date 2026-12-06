using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class PlateWizardSketchTests
{
    static PlateWizardParams P(Action<PlateWizardParams>? change = null)
    {
        var p = new PlateWizardParams { LoadCases = [new() { Tag = "q", Loads = [new() { Q = 5 }, new() { Q = 1 }] }] };
        FemWizardDefaultsForTests.SetRect(p, 6, 6);
        change?.Invoke(p);
        return p;
    }

    static PlateLineParams L(params double[][] pts) => new() { Points = [.. pts] };

    [Fact]
    public void Sketch_walls_and_beams()
    {
        var s = PlateWizardSketch.Build(P(p =>
        {
            p.Walls =
            [
                new() { Name = "Внутренняя", Lines = [L([3, 0], [3, 6])] },
                new() { Kind = PlateWallKind.Plate, Support = PlateWallSupport.Fixed, Plate = new() { H = 0.2 }, Lines = [L([-1, 4], [5, 4])] },
            ];
            p.Beams = [new() { Lines = [L([1, 1], [5, 1], [5, 2])], EndSupport = PlateBeamEndSupport.Pinned }];
        }), 0);
        var lines = s.Items.OfType<SketchPlanLine>().ToList();
        Assert.Equal([SketchPlanLineKind.WallLine, SketchPlanLineKind.WallPlate, SketchPlanLineKind.Beam, SketchPlanLineKind.Beam],
            lines.Select(l => l.Kind));
        Assert.Equal((0.0, 0.2, 0.3), (lines[0].Width, lines[1].Width, lines[2].Width));
        Assert.Equal((0.0, 4.0, 5.0, 4.0), (lines[1].U1, lines[1].V1, lines[1].U2, lines[1].V2));   // кусок в плите
        Assert.Equal((SketchPlanSupport.Pinned, SketchPlanSupport.Fixed, SketchPlanSupport.Pinned),
            (lines[0].Support, lines[1].Support, lines[2].Support));
        var members = s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Member).Select(l => l.Text).ToList();
        Assert.Equal(["Внутренняя", "Стены 2", "Балки 1"], members);
    }

    [Fact]
    public void Sketch_node_numbers_match_generate()
    {
        var p = P(p =>
        {
            p.ColumnGroups = [new() { Kind = PlateColumnKind.Point, Source = PlateColumnSource.Table, Points = [new() { X = 3, Y = 3 }] }];
            p.Beams = [new() { Lines = [L([3, 3], [3, 5], [5, 5])] }];
        });
        var m = PlateWizard.Generate(p);
        var labels = PlateWizardSketch.Build(p, 0).Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node).ToList();
        foreach (var l in labels)
            Assert.Equal(l.Text, m.Nodes.Single(n => Math.Abs(n.X - l.U) < 1e-9 && Math.Abs(n.Y - l.V) < 1e-9).NodeTag);
        Assert.Equal(5, labels.Count);   // A, B, колонна, две вершины балки (первая — на колонне)
    }

    [Fact]
    public void Defaults_PlanContourEdgesGridLoadLabelsDims()
    {
        var s = PlateWizardSketch.Build(P(), 0);
        Assert.True(s.IsPlan);
        Assert.Equal((0.0, 6.0, 0.0, 6.0), (s.UMin, s.UMax, s.VMin, s.VMax));
        Assert.Single(s.Items.OfType<SketchPlate>());
        Assert.Equal(0.25, Assert.Single(s.Items.OfType<SketchMeshGrid>()).Step);
        Assert.Equal(6.0, Assert.Single(s.Items.OfType<SketchAreaLoad>()).Q);
        var edges = s.Items.OfType<SketchEdgeSupport>().ToList();
        Assert.Equal(4, edges.Count);
        Assert.All(edges, e => Assert.Equal(SketchPlanSupport.Pinned, e.Kind));
        Assert.Equal(["1", "2", "3", "4"], edges.Select(e => e.Label));
        Assert.Equal((0.0, -1.0), edges[0].Normals.Single());
        Assert.Equal([(6.0, 0.0), (6.0, 6.0)], edges[1].Points);
        Assert.Equal((1.0, 0.0), edges[1].Normals.Single());
        Assert.Equal((6.0, 3.0, 1.0, 0.0), (edges[1].LabelU, edges[1].LabelV, edges[1].LabelNU, edges[1].LabelNV));
        var plate = Assert.Single(s.Items.OfType<SketchPlate>());
        Assert.Equal(4, plate.Hull.Count);
        Assert.Empty(plate.Holes);
        Assert.Equal(["1", "2"], s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node).Select(l => l.Text));
        Assert.Equal(0, Assert.Single(s.Items.OfType<SketchDimension>()).Row);
        Assert.Equal(6.0, Assert.Single(s.Items.OfType<SketchDimensionV>()).Value);
    }

    [Fact]
    public void Columns_FreeEdges_Forces_AndChains()
    {
        var p = P(p =>
        {
            FemWizardDefaultsForTests.SetRect(p, 9, 6, PlateEdgeSupport.Fixed, PlateEdgeSupport.Free, PlateEdgeSupport.Free);
            p.Columns = new() { CountX = 2, CountY = 1, StepX = 3, X0 = 3, Y0 = 4, Support = PlateColumnSupport.Fixed };
            p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 1, Y = 1, F = 20 });
            p.LoadCases.Add(new() { Tag = "F", Loads = [new() { Kind = PlateLoadKind.Point, X = 2, Y = 2, F = 5 }] });
        });
        var s = PlateWizardSketch.Build(p, 0);
        var edges = s.Items.OfType<SketchEdgeSupport>().ToList();
        Assert.Equal([SketchPlanSupport.Fixed, SketchPlanSupport.Free, SketchPlanSupport.Free, SketchPlanSupport.Pinned],
            edges.Select(e => e.Kind));
        Assert.Equal([(3.0, 4.0), (6.0, 4.0)], s.Items.OfType<SketchColumn>().Select(c => (c.U, c.V)));
        Assert.All(s.Items.OfType<SketchColumn>(), c => Assert.Equal(SketchPlanSupport.Fixed, c.Kind));
        // номера — как у генератора: силы всех загружений
        Assert.Equal(6, s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node).Count());
        Assert.Equal(20.0, Assert.Single(s.Items.OfType<SketchNormalForce>()).Value);
        Assert.Equal([3.0, 3.0, 3.0], s.Items.OfType<SketchDimension>().Where(d => d.Row == 0).Select(d => d.Value));
        Assert.Equal(9.0, s.Items.OfType<SketchDimension>().Single(d => d.Row == 1).Value);
        Assert.Equal([4.0, 2.0], s.Items.OfType<SketchDimensionV>().Where(d => d.Col == 0).Select(d => d.Value));

        var g = PlateWizard.Generate(p);
        Assert.Equal(g.Nodes.Count, s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node).Count());
        Assert.All(g.Nodes, n => Assert.Contains(s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node), l => l.Text == n.NodeTag && l.U == n.X && l.V == n.Y));
    }

    [Fact]
    public void ColumnsOnEdge_NoChainDuplicatingTotal()
    {
        var s = PlateWizardSketch.Build(P(p => p.Columns = new() { CountX = 2, CountY = 1, StepX = 3, X0 = 1.5, Y0 = 6 }), 0);
        Assert.Equal(6.0, Assert.Single(s.Items.OfType<SketchDimensionV>()).Value);
        Assert.Equal(0, s.Items.OfType<SketchDimensionV>().Single().Col);
        Assert.Equal(3, s.Items.OfType<SketchDimension>().Count(d => d.Row == 0));
    }

    [Fact]
    public void FineMesh_NoGrid_OtherCase_NoLoads()
    {
        var s = PlateWizardSketch.Build(P(p => p.MeshStepM = 0.04), 5);
        Assert.Empty(s.Items.OfType<SketchMeshGrid>());
        Assert.Empty(s.Items.OfType<SketchAreaLoad>());
    }

    [Fact]
    public void LShape_WithHole_HullSixNumberedSides_HoleAndBounds()
    {
        var p = P(p =>
        {
            p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.LShape, A = 6, B = 6, C = 2, D = 3 }, 0.25);
            p.Contour.Holes = [[[1, 1], [2, 1], [2, 2], [1, 2]]];
            p.Sides = PlateContourSides.All(p.Contour.Hull, PlateEdgeSupport.Pinned);
            p.Sides[3].Support = PlateEdgeSupport.Free;
        });
        var s = PlateWizardSketch.Build(p, 0);
        var plate = s.Items.OfType<SketchPlate>().Single();
        Assert.Equal(6, plate.Hull.Count);
        Assert.Equal(4, Assert.Single(plate.Holes).Count);
        var sides = s.Items.OfType<SketchEdgeSupport>().ToList();
        Assert.Equal(["1", "2", "3", "4", "5", "6"], sides.Select(e => e.Label));
        Assert.Equal(SketchPlanSupport.Free, sides[3].Kind);
        // входящий угол: грань (6;3)→(4;3) — нормаль вверх, (4;3)→(4;6) — вправо
        Assert.Equal((0.0, 1.0), sides[2].Normals.Single());
        Assert.Equal((1.0, 0.0), sides[3].Normals.Single());
    }

    [Fact]
    public void Bounds_NotAtOrigin_FrameAndDimensionsFollowContour()
    {
        var p = P(p =>
        {
            p.Contour.Hull = [[2, 1], [8, 1], [8, 5], [2, 5]];
            p.Sides = PlateContourSides.All(p.Contour.Hull, PlateEdgeSupport.Pinned);
        });
        var s = PlateWizardSketch.Build(p, 0);
        Assert.Equal((2.0, 8.0, 1.0, 5.0), (s.UMin, s.UMax, s.VMin, s.VMax));
        var dx = Assert.Single(s.Items.OfType<SketchDimension>());
        Assert.Equal((2.0, 8.0, 6.0), (dx.U1, dx.U2, dx.Value));
        Assert.Equal(4.0, Assert.Single(s.Items.OfType<SketchDimensionV>()).Value);
    }

    [Fact]
    public void ClosedSide_Circle_OnePolylineWithAllEdges()
    {
        var p = P(p =>
        {
            p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Circle, A = 4, N = 48 }, 0.25);
            p.Sides = PlateContourSides.All(p.Contour.Hull, PlateEdgeSupport.Fixed);
        });
        var side = Assert.Single(PlateWizardSketch.Build(p, 0).Items.OfType<SketchEdgeSupport>());
        Assert.Equal(49, side.Points.Count);
        Assert.Equal(side.Points[0], side.Points[^1]);
        Assert.Equal(48, side.Normals.Count);
        Assert.Equal(SketchPlanSupport.Fixed, side.Kind);
    }

    [Fact]
    public void CloseNodeLabels_AreSpread_OthersStayAtNodes()
    {
        var spread = PlateWizardSketch.SpreadLabels([(3, 3, "6"), (3.05, 3.02, "9"), (0, 0, "1")], minGapM: 0.3);
        double d = Math.Sqrt(Math.Pow(spread[0].X - spread[1].X, 2) + Math.Pow(spread[0].Y - spread[1].Y, 2));
        Assert.True(d >= 0.3 - 1e-9);
        Assert.Equal((0.0, 0.0, "1"), spread[2]);
        Assert.Equal(["6", "9", "1"], spread.Select(l => l.Text));

        var same = PlateWizardSketch.SpreadLabels([(1, 1, "a"), (1, 1, "b"), (1, 1, "c")], 0.2);
        for (int i = 0; i < 3; i++)
            for (int j = i + 1; j < 3; j++)
                Assert.True(Math.Sqrt(Math.Pow(same[i].X - same[j].X, 2) + Math.Pow(same[i].Y - same[j].Y, 2)) >= 0.2 - 1e-6);
    }

    [Fact]
    public void ForceNearColumn_LabelMovedAwayFromNode()
    {
        var p = P(p =>
        {
            p.Columns = new() { CountX = 1, CountY = 1, X0 = 3, Y0 = 3 };
            p.LoadCases[0].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3.05, Y = 3.02, F = 10 });
        });
        var labels = PlateWizardSketch.Build(p, 0).Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node).ToList();
        var col = labels.Single(l => l.U == 3 && l.V == 3);
        var force = labels.Single(l => l.U == 3.05);
        Assert.NotNull(col.AtU);
        double d = Math.Sqrt(Math.Pow(col.AtU!.Value - force.AtU!.Value, 2) + Math.Pow(col.AtV!.Value - force.AtV!.Value, 2));
        Assert.True(d >= PlateWizardSketch.LabelGapShare * 6 - 1e-9);
    }
}
