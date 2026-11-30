using CScore.Import.Cad;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using netDxf.Tables;
using OpenCS.Services.Cad;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Снимок DXF читает точки (POINT) и точки вставки блоков-значков — стержни поперечной арматуры на плане.</summary>
public sealed class DxfSnapshotPointsTests
{
    [Fact]
    public void Точки_и_блоки_значки()
    {
        var d = new DxfDocument();
        var a = new Layer("А");
        d.Layers.Add(a);
        d.Entities.Add(new Point(new Vector3(10, 20, 0)) { Layer = a });
        var cross = new Block("Крест");
        cross.Entities.Add(new Line(new Vector2(-5, -5), new Vector2(5, 5)));
        cross.Entities.Add(new Line(new Vector2(-5, 5), new Vector2(5, -5)));
        d.Entities.Add(new Insert(cross, new Vector3(100, 200, 0)) { Layer = a });
        var dot = new Block("Кружок");
        dot.Entities.Add(new Circle(Vector2.Zero, 4));
        d.Entities.Add(new Insert(dot, new Vector3(300, 400, 0)) { Layer = a });

        string path = Path.Combine(Path.GetTempPath(), $"opencs-points-{Guid.NewGuid():N}.dxf");
        try
        {
            d.Save(path);
            var s = DxfSnapshotReader.Read(path, CadArcDiscretization.ByDeviation(0.1), 0.01);
            Assert.Equal(2, s.Points.Count);
            Assert.Contains(s.Points, p => p.Layer == "А" && Math.Abs(p.X - 10) < 1e-9 && Math.Abs(p.Y - 20) < 1e-9);
            Assert.Contains(s.Points, p => Math.Abs(p.X - 100) < 1e-9 && Math.Abs(p.Y - 200) < 1e-9);
            var c = Assert.Single(s.Circles);
            Assert.Equal(300, c.X, 9);
            Assert.Equal("А", c.Layer);
            Assert.Equal(2, s.Layers().Single(l => l.Name == "А").Points);
        }
        finally { File.Delete(path); }
    }
}
