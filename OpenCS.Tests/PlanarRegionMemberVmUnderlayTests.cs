using OpenCS.Services.Limit;
using OpenCS.Utilites;
using OpenCS.Views;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Подложка опор (колонны, стены, соседние части плиты) на планах редактора пластины и привязка к ней.</summary>
[Collection("Loc language")]
public sealed class PlanarRegionMemberVmUnderlayTests : IDisposable
{
    public PlanarRegionMemberVmUnderlayTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    [Fact]
    public void Underlay_AddsColumnsToAllPlans_AndSnap()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, _) =>
        {
            vm.Underlay = new FemPlateLimitUnderlay([], [[(4, 4), (5, 4), (5, 5), (4, 5)]], [((0, 0), (10, 0))], [(8, 8)], [], null);
            static bool IsColumn(PlotElement e) => e is PolygonElement p && p.Xs.Contains(4.0) && p.Xs.Contains(5.0);
            Assert.Contains(vm.GeometryPlotElements, IsColumn);
            Assert.Contains(vm.RebarPlotElements, IsColumn);
            Assert.Contains(vm.UnderlaySnapVertices(), q => q == (5.0, 5.0));

            vm.ShowSupports = false;
            try { Assert.DoesNotContain(vm.GeometryPlotElements, IsColumn); }
            finally { vm.ShowSupports = true; }
        });
    }

    [Fact]
    public void Underlay_Error_ShowsNotice()
    {
        PlanarRegionMemberVmFixture.WithVm((vm, _) =>
        {
            vm.Underlay = new FemPlateLimitUnderlay([], [], [], [], [], "нет сетки");
            Assert.Contains("нет сетки", vm.UnderlayNotice);
        });
    }
}
