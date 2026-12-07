using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;

namespace CSlimit.Tests.Plates;

public class PlateLimitModelValidatorTests
{
    static PlateLimitModel Valid() => new()
    {
        Outer = PlateLoop.Rectangle(0, 0, 4, 4, EdgeSupport.Simple),
        Moments = PlateMoments.Isotropic(10, 10),
        AreaLoads = [new AreaLoad(1)],
    };

    static PlateLoop Box(double x0, double y0, double x1, double y1) =>
        PlateLoop.Rectangle(x0, y0, x1, y1, EdgeSupport.Free);

    static void AssertError(PlateLimitModel m, string fragment)
    {
        var errors = PlateLimitModelValidator.Validate(m, 0.5);
        Assert.Contains(errors, e => e.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidModel_NoErrors() => Assert.Empty(PlateLimitModelValidator.Validate(Valid(), 0.5));

    [Fact]
    public void SelfIntersectingOuter() => AssertError(new PlateLimitModel
    {
        Outer = PlateLoop.Uniform([new(0, 0), new(1, 1), new(1, 0), new(0, 1)], EdgeSupport.Simple),
        Moments = PlateMoments.Isotropic(1, 1),
        AreaLoads = [new AreaLoad(1)],
    }, "самопересечение");

    [Fact]
    public void HoleTouchingOuter()
    {
        var m = Valid(); m.Holes.Add(Box(0, 1, 1, 2));
        AssertError(m, "касается внешнего контура");
    }

    [Fact]
    public void OverlappingHoles()
    {
        var m = Valid(); m.Holes.Add(Box(1, 1, 2, 2)); m.Holes.Add(Box(1.5, 1.5, 2.5, 2.5));
        AssertError(m, "пересекаются");
    }

    [Fact]
    public void PointLoadInHole()
    {
        var m = Valid(); m.Holes.Add(Box(1, 1, 2, 2)); m.PointLoads.Add(new PointLoad(new(1.5, 1.5), 5));
        AssertError(m, "в отверстии");
    }

    [Fact]
    public void NoSupports()
    {
        var free = new PlateLimitModel { Outer = Box(0, 0, 4, 4), Moments = PlateMoments.Isotropic(10, 10), AreaLoads = [new AreaLoad(1)] };
        AssertError(free, "не закреплена");
    }

    [Fact]
    public void NoLoad()
    {
        var m = new PlateLimitModel { Outer = PlateLoop.Rectangle(0, 0, 4, 4, EdgeSupport.Simple), Moments = PlateMoments.Isotropic(1, 1) };
        AssertError(m, "Нет нагрузки");
    }

    [Fact]
    public void ColumnOutside()
    {
        var m = Valid(); m.Columns.Add(ColumnTrace.Rectangle(10, 10, 0.5, 0.5));
        AssertError(m, "вне плиты");
    }

    [Fact]
    public void EdgeColumn_PartlyOutside_IsValid()
    {
        var m = Valid(); m.Columns.Add(ColumnTrace.Rectangle(0, 0, 0.5, 0.5));
        Assert.Empty(PlateLimitModelValidator.Validate(m, 0.5));
    }
}
