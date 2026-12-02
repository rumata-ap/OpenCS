using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Модель мастера рамы в окне: параметры туда и обратно, списки этажей и осей, ошибки под полями, эскиз.</summary>
[Collection("Loc language")]
public sealed class FrameWizardVMTests : IDisposable
{
    public FrameWizardVMTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static FrameWizardVM New(FrameWizardParams? p = null)
    {
        var vm = new FrameWizardVM(existingSections: ["К-1"], sortament: null, gammaDefaults: CScore.Combinations.Sp20GammaDefaults.Standard);
        vm.Load(p ?? FemWizardDefaults.Frame());
        return vm;
    }

    [Fact]
    public void LoadToParams_RoundTrip()
    {
        var p = FemWizardDefaults.Frame();
        p.Spans = [6, 4]; p.Storeys = [4, 3]; p.ConsoleRight = 1.5; p.BaseSupport = FrameBaseSupport.Pinned;
        p.Beams = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.25, H = 0.5, Concrete = "B30", Rebar = "A500" };
        p.LoadCases[1].Loads.Add(new() { Kind = FrameLoadKind.Node, Storey = "2", Axis = "right", Fz = 7, My = 2 });
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
    }

    [Fact]
    public void AddStorey_UpdatesOptions_RemoveMakesLoadError()
    {
        var vm = New();
        vm.AddStoreyCommand.Execute(null);
        Assert.Equal("Этаж 2", vm.Storeys[1].Title);
        Assert.Contains(vm.StoreyOptions, o => o.Label == "Этаж 2");
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[1];
        var row = (FrameLoadRowVM)vm.LoadCases.SelectedCase.Loads[0];
        row.Storey = "2";
        Assert.Empty(vm.Errors);
        vm.RemoveStoreyCommand.Execute(vm.Storeys[1]);
        Assert.DoesNotContain(vm.StoreyOptions, o => o.Label == "Этаж 2");
        Assert.Contains("Этаж", row.Error);
        Assert.False(vm.RemoveStoreyCommand.CanExecute(vm.Storeys[0]));
    }

    [Fact]
    public void Mechanism_ShownUnderJoints_SketchKept()
    {
        var vm = New();
        var before = vm.Sketch;
        Assert.NotNull(before);
        vm.Joints = FrameJoints.Pinned;
        Assert.NotSame(before, vm.Sketch);
        var withHinges = vm.Sketch;
        vm.BaseSupport = FrameBaseSupport.Pinned;
        Assert.NotNull(vm.JointsError);
        Assert.Same(withHinges, vm.Sketch);
        Assert.Equal("Узлы ригелей", vm.PathLabel("joints"));
    }

    [Fact]
    public void ConsoleOff_AxisRightBecomesError()
    {
        var vm = New();
        vm.HasConsoleRight = true;
        Assert.Contains(vm.AxisOptions, o => o.Value == "right");
        var wind = vm.LoadCases.Cases[2];
        var row = (FrameLoadRowVM)wind.Loads[0];
        row.Axis = "right";
        Assert.Empty(vm.Errors);
        vm.HasConsoleRight = false;
        Assert.DoesNotContain(vm.AxisOptions, o => o.Value == "right");
        Assert.NotNull(row.Error);
        Assert.True(wind.HasLoadErrors);
        Assert.Contains("Ось", vm.PathLabel(vm.Errors[0].Path));
    }

    [Fact]
    public void SelectingWind_SketchHasForceU_AddNodeLoad()
    {
        var vm = New();
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[2];
        Assert.True(vm.Sketch!.IsPlane);
        Assert.Contains(vm.Sketch.Items.OfType<SketchPoint>(), x => x.Kind == SketchPointKind.ForceU && x.Value == 5);
        vm.LoadCases.AddLoadCommand.Execute("node");
        var added = Assert.IsType<FrameLoadRowVM>(vm.LoadCases.SelectedCase!.Loads[^1]);
        Assert.True(added.IsNode);
        Assert.Equal(2, vm.ToParams().LoadCases[2].Loads.Count);
    }

    [Fact]
    public void SectionErrors_ByRolePrefix()
    {
        var vm = New();
        vm.Columns.BMm = -1;
        Assert.NotNull(vm.Columns.BError);
        Assert.Null(vm.Beams.BError);
        Assert.Equal("Сечение колонн", vm.PathLabel(vm.Errors[0].Path));
    }
}
