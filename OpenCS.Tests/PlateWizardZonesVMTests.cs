using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.ViewModels.Wizards;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Мастер плиты в окне, подсрез 4: зоны и линии нагрузок, строки нагрузок «по зоне» и «по линии», эскиз.</summary>
[Collection("Loc language")]
public sealed class PlateWizardZonesVMTests : IDisposable
{
    public PlateWizardZonesVMTests() => Loc.SetLanguage("ru-RU");
    public void Dispose() => Loc.SetLanguage(null);

    static PlateWizardVM New(PlateWizardParams? p = null)
    {
        var vm = new PlateWizardVM(["П-1"], CScore.Combinations.Sp20GammaDefaults.Standard);
        vm.Load(p ?? FemWizardDefaults.Plate());
        return vm;
    }

    [Fact]
    public void Zones_round_trip_with_zone_loads()
    {
        var p = FemWizardDefaults.Plate();
        p.Zones = [new() { Name = "Склад", Points = [[0, 0], [2, 0], [2, 2], [0, 2]] }, new() { Name = "Л", Kind = PlateZoneKind.Line, Points = [[1, 1], [4, 1]] }];
        p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Zone, Zone = "Склад", Q = 4 });
        p.LoadCases[1].Loads.Add(new() { Kind = PlateLoadKind.Line, Zone = "Л", Q = 2 });
        var vm = New(p);
        Assert.Equal(FemWizardJson.Write(p), FemWizardJson.Write(vm.ToParams()));
        var rows = vm.LoadCases.Cases[1].Loads.OfType<PlateLoadRowVM>().ToList();
        Assert.Equal(["Склад"], rows.Single(r => r.IsZone).ZoneOptions);
        Assert.Equal(["Л"], rows.Single(r => r.IsLine).ZoneOptions);
        Assert.Equal("q, кН/м", rows.Single(r => r.IsLine).QCaption);
    }

    [Fact]
    public void Adding_zone_load_creates_zone_and_sketch_fills_it()
    {
        var vm = New();
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[1];
        vm.LoadCases.AddLoadCommand.Execute("zone");
        var zone = Assert.Single(vm.Zones);
        Assert.Equal("Зона 1", zone.Name);
        var row = vm.LoadCases.Cases[1].Loads.OfType<PlateLoadRowVM>().Last();
        Assert.Equal("Зона 1", row.Zone);
        Assert.Empty(vm.Errors);
        var sz = Assert.Single(vm.Sketch!.Items.OfType<SketchZone>());
        Assert.Equal(5, sz.Q);
        Assert.Equal(4, sz.Points.Count);

        vm.LoadCases.AddLoadCommand.Execute("line");
        Assert.Equal(2, vm.Zones.Count);
        Assert.Single(vm.Sketch!.Items.OfType<SketchLoadLine>(), l => l.Q == 3);
    }

    [Fact]
    public void Renaming_zone_breaks_reference_until_row_follows()
    {
        var vm = New();
        vm.LoadCases.SelectedCase = vm.LoadCases.Cases[1];
        vm.LoadCases.AddLoadCommand.Execute("zone");
        vm.Zones[0].Name = "Архив";
        var row = vm.LoadCases.Cases[1].Loads.OfType<PlateLoadRowVM>().Last();
        Assert.Equal(["Архив"], row.ZoneOptions);
        Assert.NotNull(row.Error);
        row.Zone = "Архив";
        Assert.Null(row.Error);
    }

    [Fact]
    public void Zone_errors_and_warning()
    {
        var vm = New();
        var z = vm.AddZone(PlateZoneKind.Area);
        z.Points.RemoveAt(0);
        z.Points.RemoveAt(0);
        Assert.NotNull(z.PointsError);
        Assert.True(vm.SketchStale);
        Assert.Contains("Зоны", vm.ZonesError);
        z.Points.Add(new PlateLineVertexRowVM(z.Points[1].X, -2));
        z.Points.Add(new PlateLineVertexRowVM(z.Points[0].X, -2));
        Assert.Null(z.PointsError);
        Assert.NotNull(vm.ZonesWarning);   // зона частично вне плиты
    }

    [Fact]
    public void Zone_paste_replaces_vertices()
    {
        var vm = New();
        var z = vm.AddZone(PlateZoneKind.Area);
        Assert.True(z.Paste("0 0\n1 0\n1 1"));
        Assert.Equal(3, z.Points.Count);
        Assert.False(z.Paste("abc"));
        Assert.Equal(3, z.Points.Count);
    }
}
