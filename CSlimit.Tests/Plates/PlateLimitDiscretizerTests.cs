using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;

namespace CSlimit.Tests.Plates;

public class PlateLimitDiscretizerTests
{
    static PlateLimitModel Square(double l, EdgeSupport s) => new()
    {
        Outer = PlateLoop.Rectangle(0, 0, l, l, s),
        Moments = PlateMoments.Isotropic(1, 1),
        AreaLoads = [new AreaLoad(1)],
    };

    static double TotalArea(PlateLimitMesh m) => Enumerable.Range(0, m.Triangles.Length).Sum(m.TriangleArea);

    [Fact]
    public void Square_IsExactCrissCross()
    {
        var mesh = PlateLimitDiscretizer.Build(Square(1, EdgeSupport.Simple), 0.25);
        Assert.Equal(41, mesh.Vertices.Length);  // 25 углов ячеек + 16 центров
        Assert.Equal(64, mesh.Triangles.Length); // по 4 в ячейке
        for (int t = 0; t < mesh.Triangles.Length; t++) Assert.Equal(0.25 * 0.25 / 4, mesh.TriangleArea(t), 12);
        Assert.Equal(16, mesh.FixedVertex.Count(f => f)); // точки контура
        Assert.Equal(0, mesh.UnmatchedBoundaryEdges);
        Assert.Equal(16, mesh.Edges.Count(e => e.Kind == MeshEdgeKind.SimpleBoundary));
    }

    [Fact]
    public void Hole_HasNoTrianglesAndNoLoad()
    {
        var m = Square(1, EdgeSupport.Simple);
        m.Holes.Add(PlateLoop.Rectangle(0.4, 0.4, 0.6, 0.6, EdgeSupport.Free));
        var mesh = PlateLimitDiscretizer.Build(m, 0.05);
        Assert.Equal(1 - 0.04, TotalArea(mesh), 9);
        for (int t = 0; t < mesh.Triangles.Length; t++)
            Assert.False(Geom2D.InsidePolygon(mesh.Centroid(t), m.Holes[0].Points));
        Assert.Equal(0, mesh.UnmatchedBoundaryEdges);
        Assert.Equal(16, mesh.Edges.Count(e => e.Kind == MeshEdgeKind.FreeBoundary)); // 4 стороны отверстия × 4 отрезка по 0,05 м
    }

    [Fact]
    public void CornerColumn_IsClippedToPlate()
    {
        var m = new PlateLimitModel
        {
            Outer = PlateLoop.Rectangle(0, 0, 6, 6, EdgeSupport.Free),
            Moments = PlateMoments.Isotropic(1, 1),
            AreaLoads = [new AreaLoad(1)],
            Columns = [ColumnTrace.Rectangle(0, 0, 0.5, 0.5), ColumnTrace.Rectangle(6, 6, 0.5, 0.5), ColumnTrace.Rectangle(3, 3, 0.5, 0.5)],
        };
        var mesh = PlateLimitDiscretizer.Build(m, 0.25);
        double rigid = Enumerable.Range(0, mesh.Triangles.Length).Where(t => mesh.RigidTriangle[t]).Sum(mesh.TriangleArea);
        Assert.Equal(2 * 0.0625 + 0.25, rigid, 9);
        Assert.Equal(36, TotalArea(mesh), 9);
        Assert.Equal(0, mesh.UnmatchedBoundaryEdges);
        // вершины на контуре следа закреплены
        Assert.True(mesh.Vertices.Select((p, i) => (p, i)).Where(x => Math.Abs(x.p.X - 2.75) < 1e-9 && x.p.Y > 2.74 && x.p.Y < 3.26).All(x => mesh.FixedVertex[x.i]));
    }

    [Fact]
    public void PointLoad_LandsOnVertex()
    {
        var m = Square(1, EdgeSupport.Simple);
        m.AreaLoads.Clear();
        m.PointLoads.Add(new PointLoad(new(0.37, 0.61), 5));
        var mesh = PlateLimitDiscretizer.Build(m, 0.25);
        Assert.Equal(5, mesh.VertexForce.Sum(), 12);
        int v = Array.FindIndex(mesh.VertexForce, f => f != 0);
        Assert.Equal(0.37, mesh.Vertices[v].X, 12);
        Assert.Equal(0.61, mesh.Vertices[v].Y, 12);
    }
}
