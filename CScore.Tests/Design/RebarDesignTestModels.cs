using CScore.Design;
using CScore.ParametricRc;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>Общие модели и параметры для тестов подбора продольной арматуры.</summary>
internal static class TestModels
{
    /// <summary>Базовые параметры подбора: сортамент, число стержней, без симметрии.</summary>
    public static RebarDesignOptions Options() => new()
    {
        DiametersMm = [12, 16, 20, 25],
        MinCount = 2,
        MaxCount = 4,
        MinSpacingM = 0.025,
        Symmetry = RebarDesignSymmetry.None,
    };

    /// <summary>Одноосная модель прямоугольника 300×500, cover 40 мм.</summary>
    public static RebarDesignModel UniaxialRectangle()
    {
        var d = ParametricRcSectionDefinition.Rectangle(0.3, 0.5) with
        {
            ConcreteMaterialId = 1,
            LongitudinalMaterialId = 2,
            PerimeterRebar = new ParametricPerimeterRebar(0.016, 0.016, 0.04, 1, 1),
        };
        var section = RebarDesignTestSections.ParametricRectangle();
        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, Options(), biaxial: false,
            out var model, out var error), error);
        return model!;
    }

    /// <summary>Двухосная модель прямоугольника 300×500, cover 40 мм.</summary>
    public static RebarDesignModel BiaxialRectangle()
    {
        var d = ParametricRcSectionDefinition.Rectangle(0.3, 0.5) with
        {
            ConcreteMaterialId = 1,
            LongitudinalMaterialId = 2,
            PerimeterRebar = new ParametricPerimeterRebar(0.016, 0.016, 0.04, 1, 1),
        };
        var section = RebarDesignTestSections.ParametricRectangle();
        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, Options(), biaxial: true,
            out var model, out var error), error);
        return model!;
    }

    /// <summary>Одноосная модель тавра 500×800 со стенкой 200 мм.</summary>
    public static RebarDesignModel UniaxialTee(double bottomY = -0.38)
    {
        var d = ParametricRcSectionDefinition.Tee(0.5, 0.8, 0.2, 0.15) with
        {
            ConcreteMaterialId = 1,
            LongitudinalMaterialId = 2,
            UpperRebar = ParametricLongitudinalLayer.Physical(2, 0.012, 0.25),
            LowerRebar = ParametricLongitudinalLayer.Physical(2, 0.016, bottomY),
        };
        var section = RebarDesignTestSections.ParametricTee(bottomY: bottomY);
        Assert.True(RebarDesignLayoutFactory.TryCreate(section, d, Options(), biaxial: false,
            out var model, out var error), error);
        return model!;
    }

    /// <summary>Гибкая колонна 300×500 для проверки η (расчётная длина задаётся в опциях).</summary>
    public static RebarDesignModel SlenderRectangle() => UniaxialRectangle();
}
