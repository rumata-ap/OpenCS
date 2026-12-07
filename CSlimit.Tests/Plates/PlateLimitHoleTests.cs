using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;
using Xunit.Abstractions;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

public class PlateLimitHoleTests(ITestOutputHelper output)
{
    static readonly EdgeSupport F = EdgeSupport.Free, S = EdgeSupport.Simple;

    static PlateLimitModel SquareWithHole(double c, EdgeSupport holeEdges)
    {
        var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        double a = 0.5 - c / 2, b = 0.5 + c / 2;
        m.Holes.Add(PlateLoop.Rectangle(a, a, b, b, holeEdges));
        return m;
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.2)]
    [InlineData(0.4)]
    public void CentralHole_NotAboveTrapezoidScheme(double c)
    {
        var r = Solve(SquareWithHole(c, F), 0.05);
        double formula = HoleFormula(1, c, 1);
        output.WriteLine($"c = {c}: λ = {r.Lambda:F4}, схема трапеций {formula:F4}");
        Assert.True(r.Lambda <= formula * 1.001, $"{r.Lambda} > {formula}");
        var mesh = r.Mesh!;
        double loaded = Enumerable.Range(0, mesh.Triangles.Length).Where(t => mesh.TriangleLoad[t] != 0).Sum(mesh.TriangleArea);
        Assert.Equal(1 - c * c, loaded, 9); // нагрузка в отверстии не действует
    }

    [Fact]
    public void SupportedHoleEdges_NotWeakerThanFree()
    {
        double free = Solve(SquareWithHole(0.4, F), 0.05).Lambda;
        double simple = Solve(SquareWithHole(0.4, S), 0.05).Lambda;
        output.WriteLine($"края отверстия свободны {free:F4}, опёрты {simple:F4}");
        Assert.True(simple >= free * (1 - 1e-9), $"{simple} < {free}");
    }

    [Fact]
    public void SeveralHoles_NonConvexHole_Solve()
    {
        var m = Rect(2, 2, All(S), PlateMoments.Isotropic(1, 1));
        m.Holes.Add(PlateLoop.Rectangle(0.3, 0.3, 0.6, 0.6, F));
        m.Holes.Add(PlateLoop.Uniform([new(1.2, 1.2), new(1.7, 1.2), new(1.7, 1.35), new(1.35, 1.35), new(1.35, 1.7), new(1.2, 1.7)], F)); // «Г»
        var r = Solve(m, 0.05);
        var mesh = r.Mesh!;
        double holes = 0.09 + Math.Abs(Geom2D.SignedArea(m.Holes[1].Points));
        Assert.Equal(4 - holes, Enumerable.Range(0, mesh.Triangles.Length).Sum(mesh.TriangleArea), 9);
        Assert.True(r.Lambda > 0);
        Assert.Equal(0, mesh.UnmatchedBoundaryEdges);
    }

    [Fact]
    public void HoleNextToColumn_ReducesCapacity()
    {
        PlateLimitModel Model(bool hole)
        {
            var m = Rect(3, 3, All(F), PlateMoments.Isotropic(1, 1));
            m.Columns.Add(ColumnTrace.Rectangle(1.5, 1.5, 0.3, 0.3));
            if (hole) m.Holes.Add(PlateLoop.Rectangle(1.65, 1.35, 1.95, 1.65, F)); // вплотную к грани колонны
            return m;
        }
        double without = Solve(Model(false), 0.15).Lambda;
        double with = Solve(Model(true), 0.15).Lambda;
        output.WriteLine($"без отверстия {without:F4}, с отверстием {with:F4}");
        Assert.True(with < without, $"{with} ≥ {without}");
    }

    [Fact]
    public void HoleErrors_AreMessages()
    {
        var notch = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        notch.Holes.Add(PlateLoop.Rectangle(0, 0.4, 0.2, 0.6, F));
        var r = PlateLimitSolver.Solve(notch, new PlateLimitOptions(0.05), PlateCases.Lp);
        Assert.Equal(PlateLimitStatus.InvalidModel, r.Status);
        Assert.Contains(r.Messages, s => s.Contains("касается внешнего контура"));
    }

    [Fact]
    public void CornerColumns_HalfOutside_AreClipped()
    {
        var m = Rect(6, 6, All(F), PlateMoments.Isotropic(1, 1));
        foreach (var (x, y) in new[] { (0.0, 0.0), (6.0, 0.0), (6.0, 6.0), (0.0, 6.0) })
            m.Columns.Add(ColumnTrace.Rectangle(x, y, 0.5, 0.5));
        var r = Solve(m, 0.25);
        var mesh = r.Mesh!;
        Assert.Equal(0.25, Enumerable.Range(0, mesh.Triangles.Length).Where(t => mesh.RigidTriangle[t]).Sum(mesh.TriangleArea), 9);
        Assert.True(r.Lambda > 0);
        // опорные линии излома (растяжение сверху) опираются на грани следов
        Assert.Contains(r.YieldLines, l => l.Sign < 0 && l.Points.Any(p => Math.Abs(p.X - 0.25) < 1e-9 || Math.Abs(p.Y - 0.25) < 1e-9));
    }
}
