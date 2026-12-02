using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Модель мастера фермы в окне: параметры туда и обратно, узлы поясов для нагрузок, шарниры текстом, пресет.</summary>
[Collection("Loc language")]
public sealed class TrussWizardVMTests : IDisposable
{
    public TrussWizardVMTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static TrussWizardVM New(TrussWizardParams? p = null)
    {
        var vm = new TrussWizardVM(existingSections: ["К-1"], sortament: null, gammaDefaults: CScore.Combinations.Sp20GammaDefaults.Standard);
        vm.Load(p ?? FemWizardDefaults.Truss());
        return vm;
    }

    [Fact]
    public void LoadToParams_RoundTrip()
    {
        var p = FemWizardDefaults.Truss();
        p.Outline = TrussOutline.Mono; p.RidgeHeight = 2; p.Joints = TrussJoints.Rigid;
        p.HingedMembers = ["BC2", "W5"]; p.HingedNodes = ["3"];
        p.LoadCases[1].Loads.Add(new() { Chord = TrussChord.Bottom, Node = "2", Fz = 4, Fx = 1 });
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
    }

    [Fact]
    public void NodeOptions_ShowSketchNumbers()
    {
        var vm = New();
        var t = TrussWizard.Layout(vm.ToParams());
        Assert.Equal("Все узлы пояса", vm.TopNodeOptions[0].Label);
        Assert.Equal(t.Top.Count + 1, vm.TopNodeOptions.Count);
        Assert.Equal(("1", $"Узел {t.Top[0] + 1}"), (vm.TopNodeOptions[1].Value, vm.TopNodeOptions[1].Label));
        vm.Panels = 8;
        Assert.Equal(TrussWizard.Layout(vm.ToParams()).Top.Count + 1, vm.TopNodeOptions.Count);
    }

    [Fact]
    public void HingedText_UnknownTagShownUnderField_SketchKept()
    {
        var vm = New();
        var before = vm.Sketch;
        vm.HingedMembersText = "BC2, X9";
        Assert.Contains("X9", vm.HingedMembersError);
        Assert.Same(before, vm.Sketch);
        vm.HingedMembersText = "BC2";
        Assert.Null(vm.HingedMembersError);
        Assert.Equal(["BC2"], vm.ToParams().HingedMembers);
    }

    [Fact]
    public void OddPanelsForGable_ErrorUnderPanels()
    {
        var vm = New();
        vm.Outline = TrussOutline.Gable;
        vm.Panels = 7;
        Assert.NotNull(vm.PanelsError);
        Assert.True(vm.HasRidge);
        Assert.Equal("Высота в коньке, м", vm.RidgeLabel);
    }

    [Theory]
    [InlineData(18, 12)]
    [InlineData(30, 20)]
    public void Preset_SetsSeriesGeometry_KeepsLoads(double span, int panels)
    {
        var vm = New();
        int cases = vm.LoadCases.Cases.Count;
        vm.ApplyPresetCommand.Execute(span);
        Assert.Equal((TrussOutline.Gable, TrussChord.Top, panels), (vm.Outline, vm.Supports, vm.Panels));
        Assert.Equal(cases, vm.LoadCases.Cases.Count);
        Assert.Empty(vm.Errors);
        Assert.True(vm.Sketch!.IsPlane);
    }

    [Fact]
    public void ChordSwitch_SwapsNodeOptions()
    {
        var vm = New();
        vm.LoadCases.AddLoadCommand.Execute("node");
        var row = (TrussLoadRowVM)vm.LoadCases.SelectedCase!.Loads[^1];
        Assert.Same(vm.TopNodeOptions, row.NodeOptions);
        row.Node = "3";
        row.Chord = TrussChord.Bottom;
        Assert.Same(vm.BottomNodeOptions, row.NodeOptions);
        Assert.Equal("all", row.Node);   // номера поясов разные — узел сбрасывается явно
        Assert.Equal("all", vm.ToParams().LoadCases[vm.LoadCases.SelectedCaseIndex].Loads[^1].Node);
    }
}
