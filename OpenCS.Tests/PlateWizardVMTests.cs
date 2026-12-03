using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Модель мастера плиты в окне: параметры туда и обратно, «все кромки», колонны, ошибки по полям, эскиз плана.</summary>
[Collection("Loc language")]
public sealed class PlateWizardVMTests : IDisposable
{
    public PlateWizardVMTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static PlateWizardVM New(PlateWizardParams? p = null, Func<PlateWizardParams, IEnumerable<FieldError>>? check = null)
    {
        var vm = new PlateWizardVM(["П-1"], CScore.Combinations.Sp20GammaDefaults.Standard, check);
        vm.Load(p ?? FemWizardDefaults.Plate());
        return vm;
    }

    [Fact]
    public void LoadToParams_RoundTrip()
    {
        var p = FemWizardDefaults.Plate();
        p.MeshStepM = 0.3;
        p.Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = 7.2, B = 4.8 }, 0.3);
        p.Plate = new() { Kind = FemWizardPlateKind.Existing, Tag = "П-1" };
        p.Sides = PlateContourPresets.RectSides(7.2, 4.8, PlateEdgeSupport.Fixed, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned);
        p.Columns = new() { CountX = 3, CountY = 1, StepX = 2.4, X0 = 1.2, Y0 = 2.4, Support = PlateColumnSupport.Fixed };
        p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Point, X = 3, Y = 2, F = 15 });
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
        Assert.Equal(FemWizardJson.Write(FemWizardDefaults.Plate()), FemWizardJson.Write(New().ToParams()));
    }

    [Fact]
    public void AllEdges_SetsFour_AndShowsNullWhenMixed()
    {
        var vm = New();
        Assert.Equal(PlateEdgeSupport.Pinned, vm.AllEdges);
        vm.AllEdges = PlateEdgeSupport.Fixed;
        Assert.Equal((PlateEdgeSupport.Fixed, PlateEdgeSupport.Fixed, PlateEdgeSupport.Fixed, PlateEdgeSupport.Fixed),
            (vm.Bottom, vm.Right, vm.Top, vm.Left));
        Assert.Equal(4, vm.Sketch!.Items.OfType<SketchEdgeSupport>().Count(e => e.Kind == SketchPlanSupport.Fixed));
        vm.Top = PlateEdgeSupport.Free;
        Assert.Null(vm.AllEdges);
        Assert.Equal(3, vm.Sketch!.Items.OfType<SketchEdgeSupport>().Count(e => e.Kind != SketchPlanSupport.Free));
    }

    [Fact]
    public void Mechanism_ErrorUnderEdges_KeepsLastSketch_ColumnsFixIt()
    {
        var vm = New();
        var sketch = vm.Sketch;
        vm.AllEdges = PlateEdgeSupport.Free;
        Assert.NotNull(vm.EdgesError);
        Assert.Same(sketch, vm.Sketch);
        Assert.Equal("Опирание кромок", vm.PathLabel(vm.Errors[0].Path));

        vm.HasColumns = true;
        vm.StepX = 3; vm.StepY = 3; vm.X0 = 1.5; vm.Y0 = 1.5;
        Assert.Empty(vm.Errors);
        Assert.Null(vm.EdgesError);
        Assert.Equal(4, vm.Sketch!.Items.OfType<SketchColumn>().Count());

        vm.StepX = 10;
        Assert.Contains("Колонны выходят", vm.ColumnsError);
    }

    [Fact]
    public void PlateCheck_OnlyOnTriggers_AndErrorUnderField()
    {
        int calls = 0;
        var vm = New(check: p =>
        {
            calls++;
            return p.Plate.Concrete == "B99" ? [new FieldError("plate.concrete", "нет класса")] : [];
        });
        int before = calls;
        vm.A = 7;
        Assert.Equal(before, calls);
        vm.Concrete = "B99";
        Assert.Equal(before + 1, calls);
        Assert.Equal("нет класса", vm.ConcreteError);
        Assert.Equal(Loc.S("WizardConcrete"), vm.PathLabel("plate.concrete"));
    }

    [Fact]
    public void LoadRows_PointErrorOnRow_NewPointInCentre()
    {
        var vm = New();
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[1];
        vm.LoadCases.AddLoadCommand.Execute("point");
        var row = Assert.IsType<PlateLoadRowVM>(vm.LoadCases.Cases[1].Loads[^1]);
        Assert.Equal((3.0, 3.0, 10.0), (row.X, row.Y, row.F));
        Assert.Single(vm.Sketch!.Items.OfType<SketchNormalForce>());
        row.X = 8;
        Assert.Contains("Точка силы вне плиты", row.Error);
        Assert.True(vm.LoadCases.Cases[1].HasLoadErrors);
    }
}
