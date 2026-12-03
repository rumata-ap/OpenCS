using System.IO;
using CScore.Fem.Wizards;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using netDxf.Units;
using OpenCS.Cli;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Контур мастера плиты из DXF: чтение чертежа, роли слоёв, перенос условий сторон, консоль <c>--dxf</c>.</summary>
[Collection("Loc language")]
public sealed class PlateWizardDxfTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_plate_dxf_{Guid.NewGuid():N}");

    public PlateWizardDxfTests()
    {
        Directory.CreateDirectory(_dir);
        Loc.SetLanguage("ru-RU");
    }

    public void Dispose()
    {
        Loc.SetLanguage(null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>План в мм: Г-образная плита на слое «Плита», отверстие на «Отверстия», ось на «Оси».</summary>
    string Plan(bool units = true)
    {
        var d = new DxfDocument();
        if (units) d.DrawingVariables.InsUnits = DrawingUnits.Millimeters;
        var slab = new Layer("Плита");
        var holes = new Layer("Отверстия");
        var axes = new Layer("Оси");
        d.Layers.Add(slab); d.Layers.Add(holes); d.Layers.Add(axes);
        Polyline2D Poly(Layer l, params (double X, double Y)[] p) =>
            new(p.Select(q => new Polyline2DVertex(q.X, q.Y)), isClosed: true) { Layer = l };
        d.Entities.Add(Poly(slab, (1000, 1000), (10000, 1000), (10000, 5000), (5000, 5000), (5000, 9000), (1000, 9000)));
        d.Entities.Add(Poly(holes, (2000, 2000), (3000, 2000), (3000, 3000), (2000, 3000)));
        d.Entities.Add(new Line(new Vector2(0, 0), new Vector2(12000, 0)) { Layer = axes });
        string path = Path.Combine(_dir, units ? "plan.dxf" : "plan-nounits.dxf");
        d.Save(path);
        return path;
    }

    [Fact]
    public void Read_GuessedRoles_Shift_AllSidesPinned()
    {
        var (snap, mpu) = PlateWizardDxf.Read(Plan());
        Assert.Equal(0.001, mpu);
        var roles = snap.Layers().ToDictionary(l => l.Name, l => PlatePlanFromCad.Guess(l.Name));
        var p = FemWizardDefaults.Plate();
        p.Sides = [];
        var r = PlateWizardDxf.Apply(p, snap, new PlatePlanCadOptions(roles, mpu!.Value, ShiftToOrigin: true), out var messages);
        Assert.Empty(messages);
        Assert.Equal((-1.0, -1.0), (r.ShiftX, r.ShiftY));
        Assert.Equal(6, p.Contour.Hull.Count);
        Assert.Single(p.Contour.Holes);
        Assert.Equal(6, p.Sides.Count);
        Assert.All(p.Sides, s => Assert.Equal(PlateEdgeSupport.Pinned, s.Support));
        Assert.Contains(p.Contour.Hull, v => Math.Abs(v[0] - 9) < 1e-9 && Math.Abs(v[1] - 4) < 1e-9);
    }

    [Fact]
    public void Apply_KeepsMatchingSideConditions_ReportsLost()
    {
        var (snap, _) = PlateWizardDxf.Read(Plan());
        var p = FemWizardDefaults.Plate();
        p.Sides =
        [
            new() { X1 = 1, Y1 = 1, X2 = 10, Y2 = 1, Support = PlateEdgeSupport.Fixed },
            new() { X1 = 50, Y1 = 50, X2 = 60, Y2 = 50, Support = PlateEdgeSupport.Pinned },
        ];
        var roles = PlateWizardDxf.ParseRoles("Плита=hull; Отверстия=holes");
        PlateWizardDxf.Apply(p, snap, new PlatePlanCadOptions(roles, 0.001, false), out var messages);
        Assert.Equal(PlateEdgeSupport.Fixed, p.Sides.Single(s => s.Y1 == 1 && s.Y2 == 1).Support);
        Assert.Equal(5, p.Sides.Count(s => s.Support == PlateEdgeSupport.Free));
        Assert.Contains(messages, m => m.Contains("(1)"));
    }

    [Fact]
    public void DialogVM_GuessesRoles_RoleChangeRecomputes_ImportCarriesSource()
    {
        var vm = new OpenCS.ViewModels.Wizards.PlateDxfImportVM(Plan());
        Assert.True(vm.FileHasUnits);
        Assert.Equal(0, vm.UnitIndex);                            // мм
        Assert.Equal(PlatePlanLayerRole.Hull, vm.Layers.Single(l => l.Name == "Плита").Role);
        Assert.Equal(PlatePlanLayerRole.Holes, vm.Layers.Single(l => l.Name == "Отверстия").Role);
        Assert.DoesNotContain(vm.Layers, l => l.Name == "Оси");   // без замкнутых контуров
        Assert.True(vm.CanApply);
        Assert.Single(vm.Result!.Contour!.Holes);
        Assert.NotNull(vm.Preview);

        vm.Layers.Single(l => l.Name == "Отверстия").Role = PlatePlanLayerRole.None;
        Assert.Empty(vm.Result!.Contour!.Holes);
        vm.ShiftToOrigin = false;
        Assert.Equal(1.0, vm.Result!.Contour!.Hull.Min(v => v[0]), 9);

        var import = vm.Import()!;
        Assert.Equal(("hull", 0.001), (import.Source!.Dxf!.Layers["Плита"], import.Source.Dxf.MetersPerUnit));
        Assert.False(import.Source.Dxf.Layers.ContainsKey("Отверстия"));

        vm.Layers.Single(l => l.Name == "Плита").Role = PlatePlanLayerRole.None;
        Assert.False(vm.CanApply);
        Assert.Null(vm.Import());
        Assert.NotEmpty(vm.Issues);
    }

    [Fact]
    public void PoolVM_HullSelected_CheckedHolesTaken_SelfExcluded()
    {
        var hull = new CScore.Contour([0, 6, 6, 0, 0], [0, 0, 4, 4, 0], "Плита") { Type = CScore.ContourType.Hull };
        var hole = new CScore.Contour([1, 2, 2, 1, 1], [1, 1, 2, 2, 1], "Отв") { Type = CScore.ContourType.Hole };
        var vm = new OpenCS.ViewModels.Wizards.PlateContourPoolVM([hole, hull]);
        Assert.Same(hull, vm.Hull!.Contour);
        foreach (var i in vm.Items) i.IsHole = true;
        var r = vm.Import()!;
        Assert.Equal(4, r.Contour.Hull.Count);                    // замыкающая вершина снята
        Assert.Single(r.Contour.Holes);
        Assert.Null(r.Source);
    }

    [Fact]
    public void ParseRoles_RejectsUnknownRole()
    {
        var e = Assert.Throws<FormatException>(() => PlateWizardDxf.ParseRoles("ПЛИТА=slab"));
        Assert.Contains("ПЛИТА=slab", e.Message);
    }

    [Fact]
    public async Task Cli_NoHullLayer_IsUsage_ProjectUnchanged()
    {
        string project = Path.Combine(_dir, "p.db");
        var stdout = new StringWriter(); var stderr = new StringWriter();
        Assert.Equal(CliExitCode.Ok, await CliApp.RunAsync(["new", project], stdout, stderr));
        string json = Path.Combine(_dir, "plate.json");
        File.WriteAllText(json, FemWizardJson.Write(FemWizardDefaults.Plate()));
        stdout = new StringWriter(); stderr = new StringWriter();
        int code = await CliApp.RunAsync(["wizard", "plate", project, "--params", json, "--dxf", Plan(), "--layers", "Оси=hull"],
            stdout, stderr);
        Assert.Equal(CliExitCode.Usage, code);
        Assert.Contains("plan.dxf", stderr.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var db = new DatabaseService(project);
        db.LoadAll();
        Assert.Empty(db.FemSchemas);
    }

    /// <summary>
    /// Одно условие у всех сторон контура из --params (решение пользователя 03.12) — на все стороны чертежа, без
    /// замечания о потерянных условиях; параметры схемы хранят новые стороны.
    /// </summary>
    [Fact]
    public async Task Cli_UniformSupport_GoesToAllDxfSides_NoLostNote()
    {
        string project = Path.Combine(_dir, "p.db");
        Assert.Equal(CliExitCode.Ok, await CliApp.RunAsync(["new", project], new StringWriter(), new StringWriter()));
        var p = FemWizardDefaults.Plate();
        p.Sides = PlateContourSides.All(p.Contour.Hull, PlateEdgeSupport.Fixed);
        string json = Path.Combine(_dir, "plate.json");
        File.WriteAllText(json, FemWizardJson.Write(p));
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(["wizard", "plate", project, "--params", json, "--dxf", Plan(), "--tag", "Д"],
            new StringWriter(), stderr);
        Assert.True(code == CliExitCode.Ok, stderr.ToString());
        Assert.DoesNotContain("не совпали", stderr.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var db = new DatabaseService(project);
        db.LoadAll();
        var saved = FemWizardJson.Read<PlateWizardParams>(db.FemSchemas.Single(s => s.Tag == "Д").WizardParamsJson!);
        Assert.Equal(6, saved.Sides.Count);
        Assert.All(saved.Sides, s => Assert.Equal(PlateEdgeSupport.Fixed, s.Support));
    }

    [Fact]
    public async Task Cli_NoUnitsInFile_AsksForUnits()
    {
        string project = Path.Combine(_dir, "p.db");
        Assert.Equal(CliExitCode.Ok, await CliApp.RunAsync(["new", project], new StringWriter(), new StringWriter()));
        string json = Path.Combine(_dir, "plate.json");
        File.WriteAllText(json, FemWizardJson.Write(FemWizardDefaults.Plate()));
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(["wizard", "plate", project, "--params", json, "--dxf", Plan(units: false)],
            new StringWriter(), stderr);
        Assert.Equal(CliExitCode.Usage, code);
        Assert.Contains("--units", stderr.ToString());
    }
}
