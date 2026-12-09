using CScore;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using CScore.PlateStrip;
using OpenCS.Services;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Диалог плоского КонЭ: привязка точек, рисование зоны армирования мышью и вкладка «Полоса» —
/// указание оси мышью и построение эквивалентного сечения по КЭ сетки схемы.
/// </summary>
public sealed class PlanarRegionMemberVmStripTests
{
    static void WithVm(Action<PlanarRegionMemberVM, AppViewModel> test) => PlanarRegionMemberVmFixture.WithVm(test);

    [Fact]
    public void ZoneDrawing_SnapsToHullCornersAndCreatesZone() => WithVm((vm, _) =>
    {
        vm.BeginZoneDrawing();
        // Пиксель 0,05 м: допуск привязки 0,5 м — точки рядом с углами контура встают точно в углы.
        vm.AddDrawingPoint(0.2, 0.1, 0.05);
        vm.AddDrawingPoint(9.8, 0.2, 0.05);
        vm.AddDrawingPoint(9.9, 9.9, 0.05);
        Assert.Equal(3, vm.DrawingPointCount);

        Assert.True(vm.FinishZoneDrawing());

        Assert.False(vm.IsDrawingZone);
        var zone = Assert.Single(vm.RebarZones).Model;
        Assert.Equal([(0.0, 0.0), (10.0, 0.0), (10.0, 10.0)], zone.Polygon.Select(p => (p.U, p.V)).ToArray());
        Assert.Equal(vm.ActiveRebarFace, zone.Face);
        Assert.True(vm.RebarLayoutDirty);
    });

    /// <summary>Новый слой сечения ставится у грани активной подвкладки: «Верх» — z > 0, «Низ» — z < 0 (ручная проверка
    /// 08.12: слой «Верх» получал координаты низа −70/−60 мм).</summary>
    [Fact]
    public void AddSectionRebarLayer_CoordinatesFollowActiveFace() => WithVm((vm, _) =>
    {
        vm.ActiveRebarFace = RebarFace.PlusN;
        vm.AddSectionRebarLayerCommand.Execute(null);
        var top = vm.SelectedSectionRebarLayer!.Model;
        Assert.Equal(RebarFace.PlusN, top.Face);
        Assert.Equal(0.15 - 0.03, top.Zsx, 12);
        Assert.Equal(0.15 - 0.04, top.Zsy, 12);

        vm.ActiveRebarFace = RebarFace.MinusN;
        vm.AddSectionRebarLayerCommand.Execute(null);
        var bottom = vm.SelectedSectionRebarLayer!.Model;
        Assert.Equal(-(0.15 - 0.03), bottom.Zsx, 12);
        Assert.Equal(-(0.15 - 0.04), bottom.Zsy, 12);
    });

    [Fact]
    public void ZoneDrawing_LessThanThreePoints_IsCancelled() => WithVm((vm, _) =>
    {
        vm.BeginZoneDrawing();
        vm.AddDrawingPoint(2, 2, 0.01);
        vm.AddDrawingPoint(5, 2, 0.01);

        Assert.False(vm.FinishZoneDrawing());

        Assert.False(vm.IsDrawingZone);
        Assert.Empty(vm.RebarZones);
    });

    [Fact]
    public void ZoneDrawing_UndoRemovesLastPoint() => WithVm((vm, _) =>
    {
        vm.SnapEnabled = false;
        vm.BeginZoneDrawing();
        vm.AddDrawingPoint(1, 1, 0.01);
        vm.AddDrawingPoint(4, 1, 0.01);
        vm.UndoDrawingPoint();

        Assert.Equal(1, vm.DrawingPointCount);
        vm.CancelZoneDrawing();
        Assert.False(vm.IsDrawingZone);
    });

    [Fact]
    public void StripAxis_PickedWithMouse_SnapsOrthogonallyAndBuildsSection() => WithVm((vm, app) =>
    {
        vm.EnsureStripInitialized();
        Assert.True(vm.CanBuildStrip);
        // У схемы SCAD без файлов армирования — только раскладка региона и сечение-шаблон.
        Assert.Contains(vm.StripRebarSources, o => o.Key == "");

        vm.BeginStripAxisPicking();
        Assert.True(vm.IsPickingStripAxis);
        vm.OnStripCanvasClick(2.0, 5.0, 0.001);
        // Конец почти на той же отметке V: ортогональная привязка выравнивает V по началу.
        vm.OnStripCanvasClick(8.0, 5.01, 0.001);

        Assert.False(vm.IsPickingStripAxis);
        Assert.Equal((2.0, 5.0), (vm.StripStartU!.Value, vm.StripStartV!.Value));
        Assert.Equal((8.0, 5.0), (vm.StripEndU!.Value, vm.StripEndV!.Value));
        Assert.Equal(6.0, vm.StripLengthM, 9);

        vm.StripName = "Полоса X";
        vm.StripWidthM = 2.0;
        vm.StripRebarSourceKey = FemCheckRebarSource.Section;
        vm.BuildStrip();

        Assert.DoesNotContain(vm.StripDiagnostics, d => d.IsError);
        var built = Assert.Single(app.db.EquivalentSections);
        Assert.Equal("Полоса X", built.Tag);
        Assert.True(built.IsCalculable);
        Assert.Equal(FemCheckRebarSource.Section, built.RebarSourceKey);
        Assert.Equal(6.0, built.Strip.Geometry.LengthM, 9);
        Assert.Equal(2.0, built.Strip.ExplicitWidthM, 9);
        Assert.Same(built, vm.SelectedEquivalent);
        Assert.Single(vm.RegionEquivalentSections);
    });

    [Fact]
    public void BuildStrip_WithoutAxis_ReportsDiagnostic() => WithVm((vm, app) =>
    {
        vm.EnsureStripInitialized();

        vm.BuildStrip();

        Assert.Contains(vm.StripDiagnostics, d => d.Code == "strip_axis_not_set");
        Assert.Empty(app.db.EquivalentSections);
    });

    [Fact]
    public void SelectingExistingSection_LoadsItsParameters_AndRebuildUpdatesInPlace() => WithVm((vm, app) =>
    {
        vm.EnsureStripInitialized();
        vm.BeginStripAxisPicking();
        vm.OnStripCanvasClick(1.0, 4.0, 0.001);
        vm.OnStripCanvasClick(9.0, 4.0, 0.001);
        vm.StripName = "S1";
        vm.BuildStrip();
        var first = Assert.Single(app.db.EquivalentSections);

        vm.SelectedEquivalent = null;
        vm.SelectedEquivalent = first;

        Assert.Equal("S1", vm.StripName);
        Assert.Equal(8.0, vm.StripLengthM, 9);

        vm.StripWidthM = 1.5;
        vm.BuildStrip();

        var only = Assert.Single(app.db.EquivalentSections);
        Assert.Equal(first.Id, only.Id);
        Assert.Equal(1.5, only.Strip.ExplicitWidthM, 9);
    });
}
