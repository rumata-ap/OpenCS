using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Вкладка «Линии излома» редактора пластины: рисование, привязка, выбор, перетаскивание, удаление, сохранение.</summary>
[Collection("Loc language")]
public sealed class PlanarRegionMemberVmYieldLinesTests : IDisposable
{
    const double Px = 0.01; // 1 пиксель = 1 см

    public PlanarRegionMemberVmYieldLinesTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    [Fact]
    public void Draw_Finish_Undo_Cancel()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, _) =>
        {
            vm.SnapEnabled = false;
            vm.BeginYieldLineDrawing();
            vm.OnYieldCanvasClick(1, 1, Px);
            Assert.False(vm.FinishYieldLineDrawing());           // одна вершина — линия не создаётся
            Assert.Empty(vm.YieldLines);

            vm.BeginYieldLineDrawing();
            vm.OnYieldCanvasClick(0, 0, Px);
            vm.OnYieldCanvasClick(5, 5, Px);
            vm.OnYieldCanvasClick(7, 7, Px);
            vm.UndoYieldLinePoint();
            Assert.True(vm.FinishYieldLineDrawing());
            var l = Assert.Single(vm.YieldLines);
            Assert.Equal(2, l.Vertices.Count);
            Assert.Same(l, vm.SelectedYieldLine);
            Assert.Equal("Линия 1 — 2 верш.", l.Caption);

            vm.BeginYieldLineDrawing();
            vm.OnYieldCanvasClick(1, 9, Px);
            vm.CancelYieldLineDrawing();
            Assert.Single(vm.YieldLines);
        });
    }

    [Fact]
    public void Snap_ToHullCorner()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, _) =>
        {
            vm.SnapEnabled = true;
            vm.BeginYieldLineDrawing();
            vm.OnYieldCanvasClick(0.03, 9.98, Px);   // у угла (0, 10) пластины 10×10
            vm.OnYieldCanvasClick(5, 5, Px);
            vm.FinishYieldLineDrawing();
            Assert.Equal(0, vm.YieldLines[0].Vertices[0].U, 9);
            Assert.Equal(10, vm.YieldLines[0].Vertices[0].V, 9);
        });
    }

    [Fact]
    public void SelectByClick_DragVertex_Delete_Clear()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, _) =>
        {
            vm.SnapEnabled = false;
            Draw(vm, (0, 0), (5, 5));
            Draw(vm, (10, 0), (5, 5));
            vm.OnYieldCanvasClick(2.5, 2.5, Px);                     // щелчок по первой линии
            Assert.Equal(1, vm.SelectedYieldLine!.Number);

            Assert.True(vm.BeginVertexDrag(5.02, 5.0, Px));          // вершина (5, 5) выбранной линии
            vm.DragVertex(4, 6, Px);
            vm.EndVertexDrag();
            Assert.Equal(4, vm.YieldLines[0].Vertices[1].U);
            Assert.Equal(6, vm.YieldLines[0].Vertices[1].V);
            Assert.False(vm.BeginVertexDrag(9, 9, Px));              // мимо вершин — перетаскивания нет

            vm.DeleteSelectedYieldLine();
            Assert.Single(vm.YieldLines);
            Assert.Equal(1, vm.YieldLines[0].Number);                // перенумерация
            vm.ClearYieldLines();
            Assert.Empty(vm.YieldLines);
        });
    }

    [Fact]
    public void Save_WritesRegionYieldLines()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, app) =>
        {
            vm.SnapEnabled = false;
            Draw(vm, (0, 0), (5, 5), (10, 0));
            Assert.True(vm.TrySave(out var member));
            var region = app.db.GetPlanarRegions(member!.SchemaId).Single(r => r.Id == member.PlanarRegionId);
            Assert.Equal(3, Assert.Single(region.YieldLines).Points.Count);
        });
    }

    static void Draw(PlanarRegionMemberVM vm, params (double U, double V)[] pts)
    {
        vm.BeginYieldLineDrawing();
        foreach (var (u, v) in pts) vm.OnYieldCanvasClick(u, v, Px);
        Assert.True(vm.FinishYieldLineDrawing());
    }
}
