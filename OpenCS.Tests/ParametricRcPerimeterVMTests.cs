using CScore.ParametricRc;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Поля контурной раскладки по четырём граням в мастере параметрического сечения.</summary>
public sealed class ParametricRcPerimeterVMTests
{
    [Fact]
    public void BuildDefinition_WritesPerEdgeFields()
    {
        var vm = new ParametricRcSectionVM
        {
            Shape = ParametricRcShape.Rectangle,
            PerimeterEnabled = true,
            PerimeterCornerDiameterMm = 20,
            PerimeterCoverMm = 40,
            PerimeterTopCount = 2,
            PerimeterBottomCount = 1,
            PerimeterLeftCount = 1,
            PerimeterRightCount = 1,
            PerimeterTopDiameterMm = 25,
            PerimeterBottomDiameterMm = 12,
            PerimeterLeftDiameterMm = 18,
            PerimeterRightDiameterMm = 14,
        };

        var definition = vm.BuildDefinition();
        var perimeter = Assert.IsType<ParametricPerimeterRebar>(definition.PerimeterRebar);

        Assert.Equal(2, perimeter.TopCount);
        Assert.Equal(1, perimeter.BottomCount);
        Assert.Equal(1, perimeter.LeftCount);
        Assert.Equal(1, perimeter.RightCount);
        Assert.Equal(0.025, perimeter.TopIntermediateDiameterM!.Value, 6);
        Assert.Equal(0.012, perimeter.BottomIntermediateDiameterM!.Value, 6);
        Assert.Equal(0.018, perimeter.LeftIntermediateDiameterM!.Value, 6);
        Assert.Equal(0.014, perimeter.RightIntermediateDiameterM!.Value, 6);
        Assert.Equal(0.020, perimeter.CornerDiameterM, 6);
        Assert.Equal(0.040, perimeter.CoverM, 6);

        // 4 угла + 2 сверху + 1 снизу + 1 слева + 1 справа.
        Assert.Equal(9, ParametricRcSectionGenerator.GetPerimeterBars(definition).Count);
    }

    [Fact]
    public void LoadFrom_LegacyPerimeter_FillsNewFields()
    {
        var definition = ParametricRcSectionDefinition.Rectangle(0.30, 0.50) with
        {
            Tag = "Колонна К1",
            PerimeterRebar = new ParametricPerimeterRebar(0.02, 0.016, 0.04, 2, 1),
        };
        var vm = new ParametricRcSectionVM();
        vm.LoadDefinition(definition);

        Assert.True(vm.PerimeterEnabled);
        Assert.Equal(2, vm.PerimeterCountWidth);
        Assert.Equal(1, vm.PerimeterCountHeight);
        Assert.Equal(2, vm.PerimeterTopCount);
        Assert.Equal(2, vm.PerimeterBottomCount);
        Assert.Equal(1, vm.PerimeterLeftCount);
        Assert.Equal(1, vm.PerimeterRightCount);
        Assert.Equal(16, vm.PerimeterTopDiameterMm, 9);
        Assert.Equal(16, vm.PerimeterBottomDiameterMm, 9);
        Assert.Equal(16, vm.PerimeterLeftDiameterMm, 9);
        Assert.Equal(16, vm.PerimeterRightDiameterMm, 9);
        Assert.Equal(20, vm.PerimeterCornerDiameterMm, 9);
        Assert.Equal(40, vm.PerimeterCoverMm, 9);

        var rebuilt = Assert.IsType<ParametricPerimeterRebar>(vm.BuildDefinition().PerimeterRebar);
        Assert.Equal(2, rebuilt.TopCount);
        Assert.Equal(2, rebuilt.BottomCount);
        Assert.Equal(1, rebuilt.LeftCount);
        Assert.Equal(1, rebuilt.RightCount);
        Assert.Equal(0.016, rebuilt.TopIntermediateDiameterM!.Value, 6);
        Assert.Equal(0.016, rebuilt.LeftIntermediateDiameterM!.Value, 6);
    }
}
