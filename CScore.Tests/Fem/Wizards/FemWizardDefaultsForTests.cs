using CScore.Fem.Wizards;

namespace CScore.Tests.Fem.Wizards;

/// <summary>Параметры мастеров для тестов ядра (<c>FemWizardDefaults</c> лежит в OpenCS.App и отсюда недоступен).</summary>
static class FemWizardDefaultsForTests
{
    /// <summary>Квадрат 6 × 6 м, шарнир по четырём сторонам, новое сечение, шаг 0,25; загружение «q» с q = 5 кПа.</summary>
    public static PlateWizardParams Plate()
    {
        var p = new PlateWizardParams { LoadCases = [new() { Tag = "q", Loads = [new() { Q = 5 }] }] };
        SetRect(p, 6, 6);
        return p;
    }

    /// <summary>Контур — прямоугольник a × b, условия сторон низ/право/верх/лево (по умолчанию — шарнир).</summary>
    public static void SetRect(PlateWizardParams p, double a, double b,
        PlateEdgeSupport bottom = PlateEdgeSupport.Pinned, PlateEdgeSupport right = PlateEdgeSupport.Pinned,
        PlateEdgeSupport top = PlateEdgeSupport.Pinned, PlateEdgeSupport left = PlateEdgeSupport.Pinned)
    {
        p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = a, B = b }, p.MeshStepM);
        p.Sides = PlateContourPresets.RectSides(a, b, bottom, right, top, left);
    }

    /// <summary>Условия четырёх сторон квадрата 6 × 6: низ, право, верх, лево.</summary>
    public static List<PlateSideParams> Sides6(PlateEdgeSupport bottom, PlateEdgeSupport right, PlateEdgeSupport top,
        PlateEdgeSupport left) => PlateContourPresets.RectSides(6, 6, bottom, right, top, left);
}
