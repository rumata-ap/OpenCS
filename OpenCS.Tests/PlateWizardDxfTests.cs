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

    /// <summary>План <see cref="Plan"/> со слоем «Колонны»: 400×400 в (4; 4) и (8; 3), 600×300 по Y в (3; 7), Ø400 в вырезе
    /// Г (8; 7) и 400×400 в отверстии (2,5; 2,5) — пропуски, треугольник — не прямоугольник.</summary>
    string PlanWithColumns()
    {
        var d = DxfDocument.Load(Plan());
        var cols = new Layer("Колонны");
        d.Layers.Add(cols);
        Polyline2D Rect(double cx, double cy, double w, double h) => new(
            new Polyline2DVertex[] { new(cx - w / 2, cy - h / 2), new(cx + w / 2, cy - h / 2), new(cx + w / 2, cy + h / 2), new(cx - w / 2, cy + h / 2) },
            isClosed: true) { Layer = cols };
        d.Entities.Add(Rect(4000, 4000, 400, 400));
        d.Entities.Add(Rect(8000, 3000, 400, 400));
        d.Entities.Add(Rect(3000, 7000, 300, 600));
        d.Entities.Add(Rect(2500, 2500, 400, 400));
        d.Entities.Add(new Circle(new Vector2(8000, 7000), 200) { Layer = cols });
        d.Entities.Add(new Polyline2D(new Polyline2DVertex[] { new(6000, 2000), new(6500, 2000), new(6000, 2500) }, isClosed: true) { Layer = cols });
        string path = Path.Combine(_dir, "plan-columns.dxf");
        d.Save(path);
        return path;
    }

    /// <summary>План <see cref="Plan"/> со слоями «Стены» (ось по левой кромке, прямоугольник 3000×200 у (7; 4)) и «Балки»
    /// (ось x = 4 м через всю плиту, квадрат — не балка).</summary>
    string PlanWithWallsBeams()
    {
        var d = DxfDocument.Load(Plan());
        var walls = new Layer("Стены");
        var beams = new Layer("Балки");
        d.Layers.Add(walls); d.Layers.Add(beams);
        Polyline2D Rect(Layer l, double cx, double cy, double w, double h) => new(
            new Polyline2DVertex[] { new(cx - w / 2, cy - h / 2), new(cx + w / 2, cy - h / 2), new(cx + w / 2, cy + h / 2), new(cx - w / 2, cy + h / 2) },
            isClosed: true) { Layer = l };
        d.Entities.Add(new Polyline2D(new Polyline2DVertex[] { new(1000, 1000), new(1000, 9000) }) { Layer = walls });
        d.Entities.Add(Rect(walls, 7000, 4000, 3000, 200));
        d.Entities.Add(new Line(new Vector2(4000, 1000), new Vector2(4000, 9000)) { Layer = beams });
        d.Entities.Add(Rect(beams, 8000, 2000, 500, 500));
        string path = Path.Combine(_dir, "plan-walls.dxf");
        d.Save(path);
        return path;
    }

    [Fact]
    public void Apply_walls_and_beams_groups_repeat_replaces_only_dxf_groups()
    {
        var (snap, mpu) = PlateWizardDxf.Read(PlanWithWallsBeams());
        var roles = snap.Layers().ToDictionary(l => l.Name, l => PlatePlanFromCad.Guess(l.Name));
        Assert.Equal((PlatePlanLayerRole.Walls, PlatePlanLayerRole.Beams), (roles["Стены"], roles["Балки"]));
        var p = FemWizardDefaults.Plate();
        p.Walls = [new() { Name = "Ручная", Lines = [new() { Points = [[1, 1], [2, 1]] }] }];
        var options = new PlatePlanCadOptions(roles, mpu!.Value, ShiftToOrigin: true);
        PlateWizardDxf.Apply(p, snap, options, out var messages);
        Assert.Equal(["Ручная", "Стены", "Стены 200"], p.Walls.Select(g => g.Name));
        Assert.Equal([[0.0, 0.0], [0.0, 8.0]], p.Walls[1].Lines.Single().Points);   // сдвиг (−1; −1)
        Assert.Equal(["Балки 300×600"], p.Beams.Select(g => g.Name));
        Assert.Contains(messages, m => m.Contains("Слой балок"));
        PlateWizardDxf.Apply(p, snap, options, out _);
        Assert.Equal(3, p.Walls.Count);
        Assert.Single(p.Beams);
        var layers = PlateWizardDxf.Source("x.dxf", options, PlatePlanFromCad.Contour(snap, options)).Dxf!.Layers;
        Assert.Equal(("walls", "beams"), (layers["Стены"], layers["Балки"]));
        Assert.Equal(PlatePlanLayerRole.Walls, PlateWizardDxf.ParseRoles("С=walls;Б=beams")["С"]);
        Assert.Equal(PlatePlanLayerRole.Zones, PlateWizardDxf.ParseRoles("З=zones")["З"]);
    }

    [Fact]
    public async Task Cli_dxf_walls_and_beams_layers_create_schema()
    {
        string project = Path.Combine(_dir, "pw.db");
        Assert.Equal(CliExitCode.Ok, await CliApp.RunAsync(["new", project], new StringWriter(), new StringWriter()));
        string json = Path.Combine(_dir, "plate-w.json");
        var p = FemWizardDefaults.Plate();
        p.MeshStepM = 0.5;
        File.WriteAllText(json, FemWizardJson.Write(p));
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(["wizard", "plate", project, "--params", json, "--dxf", PlanWithWallsBeams(),
            "--layers", "Плита=hull;Отверстия=holes;Стены=walls;Балки=beams", "--tag", "СБ"], new StringWriter(), stderr);
        Assert.True(code == CliExitCode.Ok, stderr.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var db = new DatabaseService(project);
        db.LoadAll();
        var schema = db.FemSchemas.Single(s => s.Tag == "СБ");
        Assert.Equal(["B1"], db.GetFemMembers(schema.Id).Where(m => m.ElemType == "beam").Select(m => m.ElemTag));
        Assert.Contains(db.CrossSections, s => s.Tag == "Балка 300×600 B25");
        Assert.Single(db.GetFemLineSupports(schema.Id), l => l.Loop == CScore.Planar.BoundaryLoop.Inner);
    }

    [Fact]
    public void Apply_columns_groups_by_size_shift_repeat_replaces_only_dxf_groups()
    {
        var (snap, mpu) = PlateWizardDxf.Read(PlanWithColumns());
        var roles = snap.Layers().ToDictionary(l => l.Name, l => PlatePlanFromCad.Guess(l.Name));
        Assert.Equal(PlatePlanLayerRole.Columns, roles["Колонны"]);
        var p = FemWizardDefaults.Plate();
        p.ColumnGroups = [new() { Name = "Ручная", Source = PlateColumnSource.Table, Points = [new() { X = 1, Y = 1 }] }];
        var options = new PlatePlanCadOptions(roles, mpu!.Value, ShiftToOrigin: true);
        PlateWizardDxf.Apply(p, snap, options, out var messages);
        Assert.Equal(["Ручная", "Колонна 400×400", "Колонна 600×300"], p.ColumnGroups.Select(g => g.Name));
        Assert.Equal(2, p.ColumnGroups[1].Points.Count);
        Assert.Contains(p.ColumnGroups[1].Points, q => Math.Abs(q.X - 3) < 1e-9 && Math.Abs(q.Y - 3) < 1e-9);   // сдвиг (−1; −1)
        Assert.Equal(90, p.ColumnGroups[2].Points.Single().Angle, 6);
        Assert.Contains(messages, m => m.Contains("не прямоугольной"));

        PlateWizardDxf.Apply(p, snap, options, out _);
        Assert.Equal(3, p.ColumnGroups.Count);
        Assert.Equal("columns", PlateWizardDxf.Source("x.dxf", options, PlatePlanFromCad.Contour(snap, options)).Dxf!.Layers["Колонны"]);

        // колонны в отверстии и в вырезе Г — в группы не попали, замечания
        Assert.Contains(messages, m => m.Contains("в отверстии"));
        Assert.Contains(messages, m => m.Contains("вне плиты"));
        Assert.Empty(PlateWizard.ColumnNotes(p));
    }

    [Fact]
    public async Task Cli_dxf_columns_layer_creates_column_bars()
    {
        string project = Path.Combine(_dir, "p.db");
        Assert.Equal(CliExitCode.Ok, await CliApp.RunAsync(["new", project], new StringWriter(), new StringWriter()));
        string json = Path.Combine(_dir, "plate.json");
        var p = FemWizardDefaults.Plate();
        p.MeshStepM = 0.5;
        File.WriteAllText(json, FemWizardJson.Write(p));
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(["wizard", "plate", project, "--params", json, "--dxf", PlanWithColumns(),
            "--layers", "Плита=hull;Отверстия=holes;Колонны=columns", "--tag", "К"], new StringWriter(), stderr);
        Assert.True(code == CliExitCode.Ok, stderr.ToString());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var db = new DatabaseService(project);
        db.LoadAll();
        var schema = db.FemSchemas.Single(s => s.Tag == "К");
        Assert.Equal(["C1", "C2", "C3"], db.GetFemMembers(schema.Id).Where(m => m.ElemType == "beam").Select(m => m.ElemTag).Order());
        Assert.Contains(db.CrossSections, s => s.Tag == "Колонна 400×400 B25");
        var saved = FemWizardJson.Read<PlateWizardParams>(schema.WizardParamsJson!);
        Assert.Equal(2, saved.ColumnGroups.Count);   // Ø400 в вырезе Г отсеян при импорте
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
        // слой открытых линий виден (оси стен и балок), но без роли
        Assert.Equal(PlatePlanLayerRole.None, vm.Layers.Single(l => l.Name == "Оси").Role);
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

    /// <summary>Окно DXF разбирает разметку; Enter из таблицы слоёв применяет (таблица не забирает его себе).</summary>
    [Fact]
    public void DialogWindow_EnterFromLayersGrid_Applies()
    {
        string path = PlanWithColumns();
        StaThread.Run(() =>
        {
            var vm = new OpenCS.ViewModels.Wizards.PlateDxfImportVM(path);
            var w = new OpenCS.Views.Wizards.PlateDxfImportWindow(vm) { ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -10000 };
            bool? result = null;
            w.Loaded += (_, _) =>
            {
                var grid = (System.Windows.Controls.DataGrid)System.Windows.LogicalTreeHelper.GetChildren((System.Windows.Controls.DockPanel)
                    ((System.Windows.Controls.Grid)w.Content).Children[0]).OfType<System.Windows.Controls.DataGrid>().Single();
                grid.Focus();
                var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    System.Windows.PresentationSource.FromVisual(grid)!, 0, System.Windows.Input.Key.Enter)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                grid.RaiseEvent(args);
            };
            result = w.ShowDialog();
            Assert.True(result);
        });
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
