using CScore.Fem;
using Xunit;

namespace CScore.Tests.Fem;

public class FemViewPresetsTests
{
    static FemNode N(double x, double y, double z) => new() { X = x, Y = y, Z = z };

    [Fact]
    public void BeamAlongX_And_FrameXz_ArePlane()
    {
        Assert.True(FemViewPresets.IsPlaneXz([N(0, 0, 0), N(6, 0, 0)]));
        Assert.True(FemViewPresets.IsPlaneXz([N(0, 0, 0), N(0, 0, 3.3), N(6, 0, 3.3), N(6, 0, 0)]));
    }

    [Fact]
    public void OffPlane_Single_Coincident_AreNot()
    {
        Assert.False(FemViewPresets.IsPlaneXz([N(0, 0, 0), N(6, 1, 0)]));
        Assert.False(FemViewPresets.IsPlaneXz([N(1, 0, 1)]));
        Assert.False(FemViewPresets.IsPlaneXz([N(1, 0, 1), N(1, 0, 1)]));
    }
}
