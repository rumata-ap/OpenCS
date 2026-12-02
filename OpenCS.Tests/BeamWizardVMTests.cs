using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Модель мастера балки в окне: параметры туда и обратно, опоры по пролётам, ошибки под полями, эскиз.</summary>
[Collection("Loc language")]
public sealed class BeamWizardVMTests : IDisposable
{
    public BeamWizardVMTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static BeamWizardVM New(BeamWizardParams? p = null)
    {
        var vm = new BeamWizardVM(existingSections: ["Б-1"], sortament: null, gammaDefaults: CScore.Combinations.Sp20GammaDefaults.Standard);
        vm.Load(p ?? FemWizardDefaults.Beam());
        return vm;
    }

    [Fact]
    public void LoadToParams_RoundTrip()
    {
        var p = FemWizardDefaults.Beam();
        p.Spans = [6, 4]; p.ConsoleRight = 1.5; p.Spatial = true; p.Supports = [63, 6, 6];
        p.Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.25, H = 0.5, Concrete = "B30", Rebar = "A500" };
        p.LoadCases[1].Loads.Add(new() { Kind = BeamLoadKind.Point, Span = "2", X = 1, Fz = 5, My = 2 });
        p.LoadCases[1].Loads.Add(new() { Span = "right", From = 0.5, Q1 = 3, Q2 = 4, Direction = BeamLoadDirection.Y });
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(New(p).ToParams()));
    }

    [Fact]
    public void AddingSpan_AddsSupportRow_WithDefaultPreset()
    {
        var vm = New();
        vm.AddSpanCommand.Execute(null);
        Assert.Equal(2, vm.Spans.Count);
        Assert.Equal(3, vm.Supports.Count);
        Assert.Equal(SupportPreset.PinnedSliding, vm.Supports[2].Preset);
        Assert.Equal(["all", "1", "2"], vm.SpanOptions.Select(o => o.Value));
        vm.RemoveSpanCommand.Execute(vm.Spans[1]);
        Assert.Equal(2, vm.Supports.Count);
        Assert.Equal(["all", "1"], vm.SpanOptions.Select(o => o.Value));
    }

    [Fact]
    public void SupportPreset_SetsFlags_AndFlagsMatchPreset()
    {
        var vm = New();
        var s = vm.Supports[1];
        s.Preset = SupportPreset.Fixed;
        Assert.True(s.Ry);
        s.Ry = false;
        Assert.Equal(SupportPreset.PinnedFixed, s.Preset); // плоский режим: Y, UX, UZ не сравниваются
        s.Tx = false;
        Assert.Equal(SupportPreset.PinnedSliding, s.Preset);
        vm.Spatial = true;
        Assert.Equal(SupportPreset.Custom, s.Preset);      // в пространственном Ty, Rz сняты — своя
    }

    [Fact]
    public void InvalidInput_KeepsLastSketch_AndShowsErrorUnderField()
    {
        var vm = New();
        var good = vm.Sketch;
        Assert.NotNull(good);
        vm.Spans[0].Length = 0;
        Assert.Same(good, vm.Sketch);
        Assert.Equal("Должно быть больше нуля", vm.Spans[0].Error);
        vm.Spans[0].Length = 5;
        Assert.Null(vm.Spans[0].Error);
        Assert.Equal(5, vm.Sketch!.UMax);
    }

    [Fact]
    public void Mechanism_ShownAboveSupports()
    {
        var vm = New();
        vm.Spatial = true;
        foreach (var s in vm.Supports) { s.Tx = false; s.Rx = false; }
        Assert.Contains("X", vm.SupportsError);
        vm.Supports[0].Preset = SupportPreset.PinnedFixed;
        Assert.Null(vm.SupportsError);
    }

    [Fact]
    public void LoadError_UnderRow_AndCaseMarked()
    {
        var vm = New();
        var live = vm.LoadCases.Cases[1];
        ((BeamLoadRowVM)live.Loads[0]).To = 99;
        Assert.Contains("до, м", live.Loads[0].Error);
        Assert.True(live.HasLoadErrors);
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[0];
        Assert.True(live.HasLoadErrors);
        ((BeamLoadRowVM)live.Loads[0]).To = null;
        Assert.False(live.HasLoadErrors);
    }

    [Fact]
    public void XyView_OnlyInSpatial()
    {
        var vm = New();
        vm.SketchView = SketchView.XY;
        Assert.Equal(SketchView.XZ, vm.SketchView);
        vm.Spatial = true;
        vm.SketchView = SketchView.XY;
        Assert.Equal(SketchView.XY, vm.SketchView);
        vm.Spatial = false;
        Assert.Equal(SketchView.XZ, vm.SketchView);
    }

    [Fact]
    public void SelectingLoadCase_RedrawsSketchWithItsLoads()
    {
        var vm = New();
        Assert.Same(vm.LoadCases.Cases[1], vm.LoadCases.SelectedCase); // открывается загружение с нагрузками
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[0];   // «Постоянная» — только собственный вес
        Assert.Empty(vm.Sketch!.Items.OfType<SketchDistributed>());
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[1];   // «Полезная» 10 кН/м
        Assert.Single(vm.Sketch!.Items.OfType<SketchDistributed>());
    }

    [Fact]
    public void AddPoint_GoesToFirstSpan_AndShowsOnSketch()
    {
        var vm = New();
        vm.AddSpanCommand.Execute(null);
        vm.LoadCases.AddLoadCommand.Execute("point");
        var row = (BeamLoadRowVM)vm.LoadCases.SelectedCase!.Loads[^1];
        Assert.Equal("1", row.Span);
        row.Span = "2";
        row.X = 1;
        row.Fz = 20;
        Assert.Contains(new SketchPoint(7, SketchPointKind.ForceV, 20), vm.Sketch!.Items.OfType<SketchPoint>());
    }

    [Fact]
    public void ConsoleToggle_UpdatesSpanOptionsInPlace_AndKeepsLoadSpan()
    {
        var vm = New();
        var options = vm.SpanOptions;
        vm.HasConsoleRight = true;
        Assert.Same(options, vm.SpanOptions);
        Assert.Equal(["all", "1", "right"], vm.SpanOptions.Select(o => o.Value));
        var load = (BeamLoadRowVM)vm.LoadCases.Cases[1].Loads[0];
        load.Span = "right";
        vm.HasConsoleRight = false;
        Assert.Equal("right", load.Span);
        Assert.NotNull(load.Error); // участка больше нет — ошибка под строкой
    }

    [Fact]
    public void YLoad_InPlanarMode_IsFlaggedAsIgnored()
    {
        var vm = New();
        vm.Spatial = true;
        var q = (BeamLoadRowVM)vm.LoadCases.Cases[1].Loads[0];
        q.Direction = BeamLoadDirection.Y;
        vm.LoadCases.AddLoadCommand.Execute("point");
        var f = (BeamLoadRowVM)vm.LoadCases.SelectedCase!.Loads[^1];
        f.Fz = 5;
        Assert.False(q.IgnoredInPlane);
        Assert.False(f.IgnoredInPlane);

        var changed = new List<string?>();
        q.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Spatial = false;
        Assert.True(q.IgnoredInPlane);     // распределённая по Y в плоской схеме не учитывается
        Assert.Contains(nameof(BeamLoadRowVM.IgnoredInPlane), changed);
        Assert.False(f.IgnoredInPlane);    // только Fz — учитывается
        f.Mz = 2;
        Assert.True(f.IgnoredInPlane);
        q.Direction = BeamLoadDirection.Z;
        Assert.False(q.IgnoredInPlane);
    }
}
