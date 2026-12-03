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
        Assert.Equal((0.0, -1.0), (edges[0].NU, edges[0].NV));
        Assert.Equal((6.0, 0.0, 6.0, 6.0, 1.0, 0.0), (edges[1].U1, edges[1].V1, edges[1].U2, edges[1].V2, edges[1].NU, edges[1].NV));
        Assert.Equal(["1", "2", "3", "4"], s.Items.OfType<SketchLabel>().Select(l => l.Text));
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
        Assert.Equal([SketchPlanSupport.Fixed, SketchPlanSupport.Pinned], edges.Select(e => e.Kind));
        Assert.Equal([(3.0, 4.0), (6.0, 4.0)], s.Items.OfType<SketchColumn>().Select(c => (c.U, c.V)));
        Assert.All(s.Items.OfType<SketchColumn>(), c => Assert.Equal(SketchPlanSupport.Fixed, c.Kind));
        // номера — как у генератора: силы всех загружений
        Assert.Equal(8, s.Items.OfType<SketchLabel>().Count());
        Assert.Equal(20.0, Assert.Single(s.Items.OfType<SketchNormalForce>()).Value);
        Assert.Equal([3.0, 3.0, 3.0], s.Items.OfType<SketchDimension>().Where(d => d.Row == 0).Select(d => d.Value));
        Assert.Equal(9.0, s.Items.OfType<SketchDimension>().Single(d => d.Row == 1).Value);
        Assert.Equal([4.0, 2.0], s.Items.OfType<SketchDimensionV>().Where(d => d.Col == 0).Select(d => d.Value));

        var g = PlateWizard.Generate(p);
        Assert.Equal(g.Nodes.Count, s.Items.OfType<SketchLabel>().Count());
        Assert.All(g.Nodes, n => Assert.Contains(s.Items.OfType<SketchLabel>(), l => l.Text == n.NodeTag && l.U == n.X && l.V == n.Y));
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
}
