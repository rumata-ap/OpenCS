using CScore;
using CScore.ParametricRc;

namespace CScore.Tests.Design;

/// <summary>
/// Тестовые сечения для задач подбора продольной арматуры.
/// Материалы — из <see cref="TestMaterials"/> (B25, A500).
/// </summary>
internal static class RebarDesignTestSections
{
    /// <summary>Прямоугольник с верхним и нижним рядами по два стержня.</summary>
    public static CrossSection RectWithTopBottom(double h, double b, double d)
    {
        var concrete = TestMaterials.Concrete("B25");
        var rebar = TestMaterials.Rebar("A500");
        var c = new MaterialArea
        {
            Id = 1, Tag = "concrete", Category = AreaCategory.Region,
            Material = concrete, MaterialId = concrete.Id, DiagrammType = DiagrammType.L2,
            Hull = new Contour(
                [-b / 2, b / 2, b / 2, -b / 2, -b / 2],
                [-h / 2, -h / 2, h / 2, h / 2, -h / 2], "outer"),
        };
        c.SetWKT();
        var bottom = new MaterialArea
        {
            Id = 2, Tag = "bottom", Category = AreaCategory.RebarGroup,
            Material = rebar, MaterialId = rebar.Id, DiagrammType = DiagrammType.L2,
            Fibers =
            [
                Fiber.CreatePoint(d, -b / 2 + 0.05, -h / 2 + 0.04),
                Fiber.CreatePoint(d, b / 2 - 0.05, -h / 2 + 0.04),
            ],
        };
        var top = new MaterialArea
        {
            Id = 3, Tag = "top", Category = AreaCategory.RebarGroup,
            Material = rebar, MaterialId = rebar.Id, DiagrammType = DiagrammType.L2,
            Fibers =
            [
                Fiber.CreatePoint(d, -b / 2 + 0.05, h / 2 - 0.04),
                Fiber.CreatePoint(d, b / 2 - 0.05, h / 2 - 0.04),
            ],
        };
        var section = new CrossSection { Areas = [c, bottom, top] };
        section.ResolveAndBuildDiagramms(0.85, pool: null, rebarDifferentialDiagram: false);
        return section;
    }

    /// <summary>Параметрический прямоугольник 300×500 с контурной раскладкой Ø16.</summary>
    public static CrossSection ParametricRectangle(double b = 0.3, double h = 0.5)
    {
        var definition = ParametricRcSectionDefinition.Rectangle(b, h) with
        {
            ConcreteMaterialId = 1,
            LongitudinalMaterialId = 2,
            PerimeterRebar = new ParametricPerimeterRebar(0.016, 0.016, 0.04, 1, 1),
        };
        var result = ParametricRcSectionGenerator.Generate(definition);
        var section = result.Section;
        var concrete = TestMaterials.Concrete("B25");
        var rebar = TestMaterials.Rebar("A500");
        foreach (var area in section.Areas)
            area.Material = area.MaterialId == 1 ? concrete : rebar;
        section.ResolveAndBuildDiagramms(0.85, pool: null, rebarDifferentialDiagram: false);
        return section;
    }

    /// <summary>Параметрический тавр 500×800 со стенкой 200 мм и полкой 150 мм.</summary>
    public static CrossSection ParametricTee(double b = 0.5, double h = 0.8, double tw = 0.2, double tf = 0.15,
        double bottomY = -0.38)
    {
        var definition = ParametricRcSectionDefinition.Tee(b, h, tw, tf) with
        {
            ConcreteMaterialId = 1,
            LongitudinalMaterialId = 2,
            UpperRebar = ParametricLongitudinalLayer.Physical(2, 0.012, 0.25),
            LowerRebar = ParametricLongitudinalLayer.Physical(2, 0.016, bottomY),
        };
        var result = ParametricRcSectionGenerator.Generate(definition);
        Xunit.Assert.Empty(result.Diagnostics);
        var section = result.Section;
        var concrete = TestMaterials.Concrete("B25");
        var rebar = TestMaterials.Rebar("A500");
        foreach (var area in section.Areas)
            area.Material = area.MaterialId == 1 ? concrete : rebar;
        section.ResolveAndBuildDiagramms(0.85, pool: null, rebarDifferentialDiagram: false);
        return section;
    }
}
