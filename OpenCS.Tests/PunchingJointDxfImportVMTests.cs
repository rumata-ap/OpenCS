using CScore;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Окно импорта узлов из DXF без окна: догадка ролей, строки, итог, пересчёт по шаблону, одиночный режим.</summary>
[Collection("Loc language")]
public sealed class PunchingJointDxfImportVMTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjdvm_{Guid.NewGuid():N}.db");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    static string CatalogDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenCS.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "OpenCS.App", "DataSource");
    }

    [Theory]
    [InlineData("КР_Колонны", PunchingDxfRoles.Columns)]
    [InlineData("КР_Оси_Марки", PunchingDxfRoles.Labels)]
    [InlineData("КР_Оси", PunchingDxfRoles.Axes)]
    [InlineData("КР_Отметки", PunchingDxfRoles.Levels)]
    [InlineData("КР_Плита", PunchingDxfRoles.Slab)]
    [InlineData("КР_Отверстия", PunchingDxfRoles.Holes)]
    [InlineData("КР_Капители", PunchingDxfRoles.Capitals)]
    [InlineData("КР_Стены", PunchingDxfRoles.Walls)]
    [InlineData("КР_Поперечная_арматура", PunchingDxfRoles.Rebar)]
    [InlineData("0", PunchingDxfRoles.None)]
    public void Догадка_роли_по_имени(string layer, string role) => Assert.Equal(role, PunchingDxfRoles.Guess(layer));

    PunchingJointDxfImportVM Vm(DatabaseService db, PunchingJointGeometry? single = null)
    {
        var concrete = MaterialCatalog.CreateHeavyConcrete("B25", CatalogDirectory())!;
        db.AddMaterial(concrete);
        var source = PunchingJointDxfSource.Load(PunchingJointDxfImportTests.PlanFile);
        return new PunchingJointDxfImportVM(db, source, new AcadImportSettings(), db.Materials, [], single);
    }

    [Fact]
    public void Тестовый_план_строки_итог_и_пересчёт()
    {
        Loc.SetLanguage(Loc.Russian);
        using var db = new DatabaseService(_path);
        var vm = Vm(db);
        Assert.True(vm.SelectedGrid!.FromDxf);
        Assert.Equal("+7,200", vm.SelectedLevel!.Name);
        Assert.Equal("", vm.ErrorText);
        Assert.Equal(15, vm.Rows.Count);
        Assert.Equal(12, vm.Rows.Count(r => r.Include));
        Assert.Equal("Будет создано 12, заменено 0, пропущено 3", vm.Summary);
        Assert.True(vm.CanAccept);
        var v1 = vm.Rows.Single(r => r.Title == "В/1, +7,200");
        Assert.Equal("−x 0,300", v1.Edges);

        vm.H = 400;                                              // h0 = 0,36 → край +y на 2,000 учитывается
        v1 = vm.Rows.Single(r => r.Title == "В/1, +7,200");
        Assert.Contains("+y 2,000", v1.Edges);
        // Угол скоса — со знаком, как в окне узла.
        var b4 = vm.Rows.Single(r => r.Title == "Б/4, +7,200");
        double a = b4.Row.Joint.Geometry.Edges.Single().AngleDeg;
        Assert.Equal(15, Math.Abs(a), 1);
        Assert.Contains("α" + (a < 0 ? "−" : "") + Math.Abs(a).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + "°", b4.Edges);
        Assert.Equal(12, vm.Rows.Count(r => r.Include));

        // Снятая строка не теряет выбор при пересчёте.
        vm.Rows.Single(r => r.Title == "А/1, +7,200").Include = false;
        vm.Ay = 40;
        Assert.False(vm.Rows.Single(r => r.Title == "А/1, +7,200").Include);
        Assert.Equal("Будет создано 11, заменено 0, пропущено 4", vm.Summary);

        var r = vm.Apply(_ => true, (_, _) => true)!;
        Assert.Equal(11, r.Created);
        Assert.Equal(11, db.GetPunchingJoints().Count);
    }

    [Fact]
    public void Без_слоя_опор_и_без_бетона_ошибки()
    {
        using var db = new DatabaseService(_path);
        var source = PunchingJointDxfSource.Load(PunchingJointDxfImportTests.PlanFile);
        var vm = new PunchingJointDxfImportVM(db, source, new AcadImportSettings(), [], []);
        Assert.NotEqual("", vm.ErrorText);
        Assert.False(vm.CanAccept);
        Assert.Equal(15, vm.Rows.Count);                         // строки видны и без бетона — выбрать его можно потом
        foreach (var l in vm.Layers.Where(l => l.Role is PunchingDxfRoles.Columns or PunchingDxfRoles.Walls)) l.RoleIndex = 0;
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public void Одиночный_режим_подставляет_повёрнутую_колонну()
    {
        using var db = new DatabaseService(_path);
        var vm = Vm(db, new PunchingJointGeometry { Slab = new PunchingSlabParams { H = 0.25, Ax = 0.03, Ay = 0.04 } });
        Assert.True(vm.IsSingle);
        Assert.DoesNotContain(vm.GridChoices, g => g.FromDxf);
        Assert.Equal(250, vm.H);
        vm.SelectedRow = vm.Rows.Single(r => r.Kind == "колонна 400×600");
        var res = vm.SingleResult()!.Value;
        Assert.Equal(30, res.Position.RotationDeg, 6);
        Assert.Equal(0.4, res.Geometry.Area.Bx, 6);
        Assert.Equal(0.25, res.Geometry.Slab.H, 6);
    }

    [Fact]
    public void Окно_узла_подставляет_геометрию_и_сохраняет_плиту()
    {
        using var db = new DatabaseService(_path);
        var concrete = MaterialCatalog.CreateHeavyConcrete("B25", CatalogDirectory())!;
        db.AddMaterial(concrete);
        var joint = new PunchingJoint { Geometry = new PunchingJointGeometry { Slab = new PunchingSlabParams { H = 0.3, ConcreteMaterialId = concrete.Id } } };
        PunchingJointService.Save(db, joint, false);
        var form = PunchingParamsVM.ForJoint(joint, db.GetCoordinateGrids(null), db.Materials, []);
        var imported = new PunchingJointGeometry
        {
            Area = new PunchingAreaParams { Shape = "circle", D = 0.5 },
            Edges = [new PunchingEdgeParams { Side = "-x", C = 0.3 }],
        };
        form.ApplyDxf(imported, new PunchingJoint { RotationDeg = 15 }, false);
        var after = form.ToJoint();
        Assert.Equal("circle", after.Geometry.Area.Shape);
        Assert.Equal(0.5, after.Geometry.Area.D, 6);
        Assert.Equal(0.3, after.Geometry.Slab.H, 6);
        Assert.Single(after.Geometry.Edges);
        Assert.Equal(15, after.RotationDeg, 6);
    }
}
