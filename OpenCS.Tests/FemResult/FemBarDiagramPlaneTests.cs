using System.Windows.Media.Media3D;
using OpenCS.Services;
using OpenCS.ViewModels.FemResult;
using Xunit;

namespace OpenCS.Tests.FemResult;

/// <summary>Эпюра продольных сил плоской схемы откладывается в её плоскости — видна в виде сбоку.</summary>
public class FemBarDiagramPlaneTests
{
    [Fact]
    public void PlaneNormal_TrussXZ_FrameXZ_BeamLine_Spatial()
    {
        // ферма в XZ: нормаль ±Y
        var truss = new[] { new Point3D(0, 0, 0), new Point3D(12, 0, 0), new Point3D(6, 0, 2), new Point3D(3, 0, 1) };
        var n = FemResultMesh.PlaneNormalOf(truss, 12.2)!.Value;
        Assert.Equal(1, Math.Abs(n.Y), 9);
        // балка вдоль X: вертикальная плоскость XZ
        var beam = new[] { new Point3D(0, 0, 0), new Point3D(6, 0, 0), new Point3D(10, 0, 0) };
        Assert.Equal(1, Math.Abs(FemResultMesh.PlaneNormalOf(beam, 10)!.Value.Y), 9);
        // вертикальная стойка — плоскость не определена; пространственная схема — тоже
        Assert.Null(FemResultMesh.PlaneNormalOf([new Point3D(0, 0, 0), new Point3D(0, 0, 3)], 3));
        Assert.Null(FemResultMesh.PlaneNormalOf([new Point3D(0, 0, 0), new Point3D(6, 0, 0), new Point3D(0, 6, 0), new Point3D(0, 0, 3)], 9));
    }

    [Fact]
    public void AxialOrdinate_InPlaneOfSchema_BendingUnchanged()
    {
        // стержень фермы в XZ: местная Ey — в плоскости (вверх), Ez — из плоскости (Y)
        var ey = new Vector3D(0, 0, 1);
        var ez = new Vector3D(0, -1, 0);
        var normal = new Vector3D(0, 1, 0);
        Assert.Equal(ey, FemResultLayer.DiagramAxis(ey, ez, FemForceComponent.N, normal));
        Assert.Equal(ey, FemResultLayer.DiagramAxis(ey, ez, FemForceComponent.Mx, normal));
        Assert.Equal(ey, FemResultLayer.DiagramAxis(ey, ez, FemForceComponent.Mz, normal));
        Assert.Equal(-ez, FemResultLayer.DiagramAxis(ey, ez, FemForceComponent.My, normal));
        Assert.Equal(ez, FemResultLayer.DiagramAxis(ey, ez, FemForceComponent.Qz, normal));
        // пространственная схема — как раньше, вдоль Ez
        Assert.Equal(ez, FemResultLayer.DiagramAxis(ey, ez, FemForceComponent.N));
        // Ez уже в плоскости — остаётся Ez
        Assert.Equal(ey, FemResultLayer.DiagramAxis(ez, ey, FemForceComponent.N, normal));
    }
}
