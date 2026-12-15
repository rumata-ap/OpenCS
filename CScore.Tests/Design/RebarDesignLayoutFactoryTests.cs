using CScore.Design;
using CScore.ParametricRc;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>
/// Тесты фабрики раскладки подбора: прямоугольник (одноосный и двухосный),
/// тавр (одноосный) и неподдерживаемые формы.
/// </summary>
public class RebarDesignLayoutFactoryTests
{
    static (CScore.CrossSection Section, ParametricRcSectionDefinition Definition) Rectangle()
    {
        var d = ParametricRcSectionDefinition.Rectangle(0.3, 0.5) with
        {
            ConcreteMaterialId = 1, LongitudinalMaterialId = 2,
            PerimeterRebar = new ParametricPerimeterRebar(0.016, 0.016, 0.04, 1, 1),
        };
        return (RebarDesignTestSections.ParametricRectangle(), d);
    }

    [Fact]
    public void DifferentInsets_MatchGeneratedRows()
    {
        var (section, d) = Rectangle();
        d = d with
        {
            PerimeterRebar = null,
            UpperRebar = ParametricLongitudinalLayer.Physical(2, 0.016, 0.21),
            LowerRebar = ParametricLongitudinalLayer.Physical(2, 0.016, -0.19),
        };
        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d,
            new RebarDesignOptions { DiametersMm = [16] }, false, out var model, out var error), error);
        var bottom = model!.Layout.Edges.Single(e => e.Kind == RebarDesignZoneKind.EdgeBottom);
        Assert.Equal(0.18, bottom.LengthM, 9);
        Assert.Equal(-0.09, bottom.StartX, 9);
        Assert.Equal(0.06, bottom.CoverM, 9);
    }

    [Fact]
    public void Create_RectangleUniaxial_TopBottomEdges()
    {
        var (section, d) = Rectangle();
        var options = new RebarDesignOptions { DiametersMm = [12, 16, 20] };

        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: false,
            out var model, out var error), error);
        Assert.False(model!.Layout.IsBiaxial);
        Assert.Equal(2, model.Layout.Edges.Count);
        Assert.Equal(RebarDesignZoneKind.EdgeBottom, model.Layout.Edges[0].Kind);
        Assert.Equal(0.3 - 2 * 0.04, model.Layout.Edges[0].LengthM, 9);
        Assert.Empty(model.Layout.Corners);
        Assert.DoesNotContain(model.Template.Areas, a => a.Category == AreaCategory.RebarGroup);
    }

    [Fact]
    public void Create_RectangleBiaxial_FourEdgesAndCorners()
    {
        var (section, d) = Rectangle();
        var options = new RebarDesignOptions { DiametersMm = [12, 16, 20] };

        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: true,
            out var model, out var error), error);
        Assert.True(model!.Layout.IsBiaxial);
        Assert.Equal(4, model.Layout.Corners.Count);
        Assert.Equal(4, model.Layout.Edges.Count);
        Assert.All(model.Layout.Edges, e => Assert.False(e.CountIncludesEnds));
        // Все четыре грани: низ, верх, лево, право.
        Assert.Equal(
            [RebarDesignZoneKind.EdgeBottom, RebarDesignZoneKind.EdgeTop,
             RebarDesignZoneKind.EdgeLeft, RebarDesignZoneKind.EdgeRight],
            model.Layout.Edges.Select(e => e.Kind));
    }

    [Fact]
    public void Create_UnsupportedShape_ReturnsError()
    {
        var section = RebarDesignTestSections.RectWithTopBottom(0.5, 0.3, 0.016);
        var d = ParametricRcSectionDefinition.Circle(0.3);
        var options = new RebarDesignOptions { DiametersMm = [16] };

        Assert.False(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: false,
            out var model, out var error));
        Assert.Null(model);
        Assert.Contains("прямоугольник", error);
    }

    [Fact]
    public void Create_BiaxialWithoutPerimeter_ReturnsError()
    {
        var (section, _) = Rectangle();
        var d = ParametricRcSectionDefinition.Rectangle(0.3, 0.5) with
        {
            ConcreteMaterialId = 1, LongitudinalMaterialId = 2,
            UpperRebar = ParametricLongitudinalLayer.Physical(2, 0.016, 0.21),
            LowerRebar = ParametricLongitudinalLayer.Physical(2, 0.016, -0.21),
        };
        var options = new RebarDesignOptions { DiametersMm = [16] };

        Assert.False(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: true,
            out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Create_ConcreteArea_MatchesRectangle()
    {
        var (section, d) = Rectangle();
        var options = new RebarDesignOptions { DiametersMm = [16] };

        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: false,
            out var model, out _));
        Assert.Equal(0.3 * 0.5, model!.Layout.ConcreteAreaM2, 9);
    }

    [Fact]
    public void Create_Tee_TopFlangeAndBottomWeb()
    {
        var section = RebarDesignTestSections.ParametricTee();
        var d = ParametricRcSectionDefinition.Tee(0.5, 0.8, 0.2, 0.15) with
        {
            ConcreteMaterialId = 1, LongitudinalMaterialId = 2,
            UpperRebar = ParametricLongitudinalLayer.Physical(2, 0.012, 0.25),
            LowerRebar = ParametricLongitudinalLayer.Physical(2, 0.016, -0.38),
        };
        var options = new RebarDesignOptions { DiametersMm = [12, 16, 20, 25] };

        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: false,
            out var model, out var error), error);
        Assert.False(model!.Layout.IsBiaxial);
        Assert.Equal(2, model.Layout.Edges.Count);
        Assert.Equal(RebarDesignZoneKind.EdgeTop, model.Layout.Edges[0].Kind);
        double centroidFromTop = (0.075 * 0.075 + 0.13 * 0.475) / 0.205;
        Assert.Equal(0.5 - 2 * (centroidFromTop - 0.25), model.Layout.Edges[0].LengthM, 9);
        Assert.Equal(0.2 - 2 * (0.8 - centroidFromTop - 0.38), model.Layout.Edges[1].LengthM, 9);
        Assert.Equal(0.25, model.Layout.Edges[0].StartY, 9);
        Assert.Equal(-0.38, model.Layout.Edges[1].StartY, 9);

        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d with { UpperRebar = null, LowerRebar = null },
            options, false, out var fallback, out error), error);
        Assert.Equal(0.42, fallback!.Layout.Edges[0].LengthM, 9);
        Assert.Equal(0.12, fallback.Layout.Edges[1].LengthM, 9);
    }

    [Fact]
    public void Create_TeeBiaxial_ReturnsError()
    {
        var section = RebarDesignTestSections.ParametricTee();
        var d = ParametricRcSectionDefinition.Tee(0.5, 0.8, 0.2, 0.15);
        var options = new RebarDesignOptions { DiametersMm = [16] };

        Assert.False(RebarDesignLayoutFactory.TryCreate(section, d, options, biaxial: true,
            out _, out var error));
        Assert.Contains("не поддерживается", error);
    }
}
