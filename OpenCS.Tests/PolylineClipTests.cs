using CSlimit.Geometry;
using OpenCS.Services.Limit;
using Xunit;

namespace OpenCS.Tests;

public sealed class PolylineClipTests
{
    static readonly Pt[] Left = [new(0, 0), new(3, 0), new(3, 6), new(0, 6)];

    [Fact]
    public void CrossesSeam_KeepsInnerPart()
    {
        var parts = PolylineClip.Inside([new(0, 0), new(6, 6)], Left, 1e-9);
        var p = Assert.Single(parts);
        Assert.Equal(new Pt(0, 0), p[0]);
        Assert.Equal(3, p[^1].X, 9);
        Assert.Equal(3, p[^1].Y, 9);
    }

    [Fact]
    public void Outside_Empty() => Assert.Empty(PolylineClip.Inside([new(4, 1), new(5, 5)], Left, 1e-9));

    [Fact]
    public void Polyline_InOutIn_TwoPieces()
    {
        var parts = PolylineClip.Inside([new(1, 1), new(5, 3), new(1, 5)], Left, 1e-9);
        Assert.Equal(2, parts.Count);
    }

    [Fact]
    public void Inside_Unchanged()
    {
        var p = Assert.Single(PolylineClip.Inside([new(1, 1), new(2, 2), new(1, 3)], Left, 1e-9));
        Assert.Equal(3, p.Count);
    }
}
