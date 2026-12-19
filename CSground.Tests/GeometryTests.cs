using CSground.Geometry;
using Xunit;

namespace CSground.Tests;

public class GeometryTests
{
    [Fact]
    public void FanTriangulator_SquareSurface_InterpolatesCenterElevation()
    {
        var pts = new[] { new Point2d(0, 0), new Point2d(10, 0), new Point2d(10, 10), new Point2d(0, 10) };
        var z = new[] { 100.0, 102.0, 104.0, 102.0 };
        var mesh = FanTriangulator.Triangulate(pts, z);
        Assert.Equal(2, mesh.Triangles.Count);
        Assert.Equal(100.0, mesh.MinElevation!.Value, 4);
        Assert.Equal(104.0, mesh.MaxElevation!.Value, 4);

        var centerZ = mesh.TrySampleElevation(5.0, 5.0);
        Assert.NotNull(centerZ);
        Assert.Equal(102.0, centerZ!.Value, 4);
        Assert.Null(mesh.TrySampleElevation(20.0, 20.0));
    }
}
