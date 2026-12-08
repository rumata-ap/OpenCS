using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

/// <summary>Поле предельных моментов (IPlateMomentField) и угол осей армирования (PlateMoments.AngleDeg).</summary>
public class MomentFieldTests
{
    static readonly EdgeSupport S = EdgeSupport.Simple;
    const double H = 0.25;

    /// <summary>Поле: внутри квадрата Inner — моменты Inside, снаружи — Outside; считает вызовы At.</summary>
    sealed class SquareField(IReadOnlyList<Pt> inner, PlateMoments inside, PlateMoments outside) : IPlateMomentField
    {
        public int Calls;
        public IReadOnlyList<IReadOnlyList<Pt>> Boundaries { get; } = [inner];
        public PlateMoments At(Pt p)
        {
            Interlocked.Increment(ref Calls);
            return Geom2D.InsidePolygon(p, inner) ? inside : outside;
        }
    }

    static IReadOnlyList<Pt> Square(double x0, double y0, double x1, double y1) => [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    [Fact]
    public void IsotropicMoments_AnyAngle_SameLambda()
    {
        double a = Solve(Rect(4, 4, All(S), PlateMoments.Isotropic(1, 1)), H).Lambda;
        double b = Solve(Rect(4, 4, All(S), new PlateMoments(1, 1, 1, 1, AngleDeg: 37)), H).Lambda;
        Assert.Equal(a, b, 1e-6 * a);
    }

    [Fact]
    public void Orthotropic_Rotated90_SameAsSwapped()
    {
        double a = Solve(Rect(4, 3, All(S), new PlateMoments(0.5, 1, 0.5, 1)), H).Lambda;
        double b = Solve(Rect(4, 3, All(S), new PlateMoments(1, 0.5, 1, 0.5, AngleDeg: 90)), H).Lambda;
        Assert.Equal(a, b, 1e-6 * a);
    }

    [Fact]
    public void Field_SameAsZones_AndCalledOncePerTriangle()
    {
        var inner = Square(1, 1, 3, 3);
        var strong = PlateMoments.Isotropic(2, 2);
        var weak = PlateMoments.Isotropic(1, 1);
        var zones = Rect(4, 4, All(S), weak);
        zones.Zones.Add(new RebarZoneMoments(inner, strong));
        double a = Solve(zones, H).Lambda;

        var field = new SquareField(inner, strong, weak);
        var m = Rect(4, 4, All(S), weak);
        m.MomentField = field;
        var mesh = PlateLimitDiscretizer.Build(m, H);
        int triangles = mesh.RigidTriangle.Count(r => !r);
        Assert.Equal(triangles, field.Calls);

        double b = Solve(m, H).Lambda;
        Assert.Equal(a, b, 1e-9 * a);
        Assert.True(a > Solve(Rect(4, 4, All(S), weak), H).Lambda * 1.01, "сильная зона должна поднимать λ");
    }

    [Fact]
    public void Validator_RejectsBadAngleAndBoundary()
    {
        var m = Rect(4, 4, All(S), new PlateMoments(1, 1, 1, 1, double.NaN));
        Assert.Contains(PlateLimitModelValidator.Validate(m, H), e => e.Contains("угол", StringComparison.OrdinalIgnoreCase));
        var f = Rect(4, 4, All(S), PlateMoments.Isotropic(1, 1));
        f.MomentField = new SquareField([new(1, 1), new(2, 2)], PlateMoments.Isotropic(1, 1), PlateMoments.Isotropic(1, 1));
        Assert.Contains(PlateLimitModelValidator.Validate(f, H), e => e.Contains("Граница поля моментов"));
    }
}
