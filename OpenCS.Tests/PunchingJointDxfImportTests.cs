using CScore;
using CScore.Grids;
using CScore.Import.Cad;
using CScore.Sp63Punching.Plan;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Services.Cad;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Импорт узлов продавливания из тестового плана DXF: привязка, геометрия, конфликты, запись, сброс результатов.</summary>
[Collection("Loc language")]
public class PunchingJointDxfImportTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjdxf_{Guid.NewGuid():N}.db");
    public void Dispose() { Loc.SetLanguage(null); SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    internal static string PlanFile => Path.Combine(AppContext.BaseDirectory, "TestData", "punching_joints_plan.dxf");

    internal static readonly PunchingPlanLayers Layers = new(
        new HashSet<string> { "КР_Колонны" }, new HashSet<string> { "КР_Стены" }, new HashSet<string> { "КР_Плита" },
        new HashSet<string> { "КР_Отверстия" }, new HashSet<string> { "КР_Капители" }, new HashSet<string>());

    static readonly PunchingJointDxfTemplate Template = new() { Slab = new PunchingSlabParams { H = 0.2, Ax = 0.035, Ay = 0.045 } };

    /// <summary>Сетка «План» из того же DXF (слои осей, марок и отметки тестового плана).</summary>
    internal static CoordinateGrid DxfGrid()
    {
        var d = DxfGridReader.Read(PlanFile);
        var r = GridDxfAnalyzer.Analyze(d.Segments, d.Texts, new GridDxfOptions(
            new HashSet<string> { "КР_Оси" }, new HashSet<string> { "КР_Оси_Марки" }, new HashSet<string> { "КР_Отметки" }, 0.001));
        var g = r.Grid!;
        g.Name = "План";
        return g;
    }

    static PunchingPlanResult Analyze(CoordinateGrid? grid, PunchingJointDxfTemplate? t = null)
    {
        var s = DxfSnapshotReader.Read(PlanFile, CadArcDiscretization.ByDeviation(0.1), 0.01);
        return PunchingPlanAnalyzer.Analyze(s, Layers, PunchingJointDxfImport.Options(t ?? Template, 0.001, grid));
    }

    static PunchingJointDxfRow Row(List<PunchingJointDxfRow> rows, double x, double y) =>
        rows.Single(r => Math.Abs(r.Plan.Origin.X - x) < 0.002 && Math.Abs(r.Plan.Origin.Y - y) < 0.002);

    [Fact]
    public void План_DXF_с_сеткой_из_того_же_файла()
    {
        using var db = new DatabaseService(_path);
        var grid = PunchingJointDxfImport.PrepareDxfGrid(db, DxfGrid());
        var level = Assert.Single(grid.Levels);
        var rows = PunchingJointDxfImport.Rows(db, Analyze(grid), Template, grid, level.Id);
        Assert.Equal(15, rows.Count);
        Assert.Equal(12, rows.Count(r => r.Include));

        var res = PunchingJointDxfImport.Apply(db, rows, grid, saveGrid: true, null, rebarLayersChosen: false, deleteResults: false);
        Assert.Equal(12, res.Created);
        Assert.Equal(3, res.Skipped);
        var saved = db.GetCoordinateGrids(null).Single();
        string Pos(PunchingJointDxfRow r) => PunchingJointLabel.Position(db.GetPunchingJoint(res.Saved.Single(s => s.GridId == saved.Id && s.Dx == r.Joint.Dx && s.Axis1Id == r.Joint.Axis1Id && s.Axis2Id == r.Joint.Axis2Id).Id)!, saved);
        Assert.Equal("А/1, +7,200", Pos(Row(rows, 0, 0)));
        Assert.Equal("Б/2, +7,200", Pos(Row(rows, 6, 6)));
        var v4 = Row(rows, 18, 12);
        Assert.Equal(30, v4.Joint.RotationDeg, 6);
        var a4 = Row(rows, 18.1, -0.1);
        Assert.Equal(0.1, a4.Joint.Dx, 6);
        Assert.Equal(-0.1, a4.Joint.Dy, 6);
        Assert.Equal(90, a4.Joint.RotationDeg, 6);
        Assert.Equal("А/4 (+0,100; −0,100), +7,200", Pos(a4));
    }

    [Fact]
    public void Геометрия_отверстий_стен_капители()
    {
        using var db = new DatabaseService(_path);
        var rows = PunchingJointDxfImport.Rows(db, Analyze(null), Template, null, null);
        var round = Assert.Single(Row(rows, 12, 12).Joint.Geometry.Holes);
        Assert.Equal(("circle", 0.4, 0.8), (round.Shape, Math.Round(round.D, 6), Math.Round(round.Cy, 6)));
        var rect = Assert.Single(Row(rows, 0, 6).Joint.Geometry.Holes);
        Assert.Equal(("rectangle", 0.9, 0.6, 0.8), (rect.Shape, Math.Round(rect.Cx, 6), Math.Round(rect.Bx, 6), Math.Round(rect.By, 6)));
        var wall = Row(rows, 6, 0).Joint.Geometry;
        Assert.Equal("end", wall.Wall.Kind);
        Assert.Equal(0.2, wall.Wall.A1, 6);
        var e = Assert.Single(wall.Edges);
        Assert.Equal(("-y", 0.4), (e.Side, Math.Round(e.C, 6)));
        var cap = Row(rows, 6, 6).Joint.Geometry.Capital;
        Assert.True(cap.Enabled);
        Assert.Equal((1.2, 0.15), (Math.Round(cap.Bx, 6), cap.Hc));
        var a1 = Row(rows, 0, 0).Joint.Geometry;
        Assert.Equal(["-x", "-y"], a1.Edges.Select(x => x.Side).Order());
        Assert.Equal(0.2, a1.Slab.H);
    }

    [Fact]
    public void Без_сетки_узлы_без_привязки()
    {
        using var db = new DatabaseService(_path);
        var rows = PunchingJointDxfImport.Rows(db, Analyze(null), Template, null, null);
        Assert.All(rows, r => Assert.Null(r.Joint.GridId));
        Assert.Equal("Узел (0; 0)", Row(rows, 0, 0).Joint.Name);
        Assert.All(rows, r => Assert.True(r.Include));
    }

    [Fact]
    public void Повторный_импорт_заменяет_геометрию_и_сохраняет_плиту()
    {
        using var db = new DatabaseService(_path);
        var grid = PunchingJointDxfImport.PrepareDxfGrid(db, DxfGrid());
        var level = grid.Levels[0].Id;
        PunchingJointDxfImport.Apply(db, PunchingJointDxfImport.Rows(db, Analyze(grid), Template, grid, level), grid, true, null, false, false);
        grid = db.GetCoordinateGrids(null).Single();

        // Узел 1/А: своя плита и задача с результатом.
        var a1 = db.GetPunchingJoints().Single(j => PunchingJointLabel.Position(j, grid) == "А/1, +7,200");
        a1.Geometry = a1.Geometry with { Slab = a1.Geometry.Slab with { H = 0.3 } };
        PunchingJointService.Save(db, a1, false);
        var t = new CalcTask { Num = CalcTaskAuthoring.NextNum(db), Tag = "П", Kind = "punching", ParamsJson = new PunchingTaskParams { JointId = a1.Id }.ToJson() };
        db.SaveCalcTask(t);
        db.SaveCalcResult(new CalcResult { TaskId = t.Id, TaskKind = t.Kind, TaskTag = t.Tag, Status = "ok", DataJson = "{}" });

        var thick = Template with { Slab = Template.Slab with { H = 0.4 } };
        var rows = PunchingJointDxfImport.Rows(db, Analyze(grid, thick), thick, grid, level);
        Assert.Equal(12, rows.Count(r => r.Existing is not null));
        var row = rows.Single(r => r.Existing?.Id == a1.Id);
        var merged = PunchingJointDxfImport.Merge(row.Existing!, row.Joint, false, false);
        Assert.Equal(0.3, merged.Geometry.Slab.H);                     // плита существующего узла
        Assert.Equal(0, PunchingJointDxfImport.AffectedResults(db, rows, false)); // края 1/А те же — исходные данные не изменились

        // Колонна 1/А в плане «сдвинута» — меняется край: результаты задачи затрагиваются.
        var moved = rows.Select(r => r).ToList();
        var shifted = new PunchingJointDxfRow
        {
            Plan = row.Plan, Existing = row.Existing,
            Joint = Clone(row.Joint, j => j.Geometry = j.Geometry with { Edges = [.. j.Geometry.Edges.Select(e => e with { C = e.C + 0.05 })] }),
        };
        moved[rows.IndexOf(row)] = shifted;
        Assert.Equal(1, PunchingJointDxfImport.AffectedResults(db, moved, false));
        // Вопрос перечисляет задачи, у которых удалятся результаты.
        var affected = Assert.Single(PunchingJointDxfImport.AffectedTasks(db, moved, false));
        Assert.Equal((t.Id, 1), (affected.Task.Id, affected.Results));
        Loc.SetLanguage(Loc.Russian);
        Assert.Equal("П — результатов: 1", PunchingJointDxfImport.DescribeAffected([affected]));
        var res = PunchingJointDxfImport.Apply(db, moved, grid, false, null, false, deleteResults: true);
        Assert.Equal(12, res.Replaced);
        Assert.Equal(1, res.ResultsDeleted);
        Assert.DoesNotContain(db.CalcResults, r => r.TaskId == t.Id);
        Assert.Equal(12, db.GetPunchingJoints().Count);

        foreach (var r in rows) r.Action = PunchingDxfConflict.Copy;
        Assert.Equal(12, PunchingJointDxfImport.Apply(db, rows, grid, false, null, false, false).Created);
        Assert.Equal(24, db.GetPunchingJoints().Count);
        foreach (var r in rows) r.Action = PunchingDxfConflict.Skip;
        Assert.Equal(0, PunchingJointDxfImport.Apply(db, rows, grid, false, null, false, false).Created);
    }

    static PunchingJoint Clone(PunchingJoint j, Action<PunchingJoint> edit)
    {
        var c = j.Clone();
        edit(c);
        return c;
    }

    [Fact]
    public void Замена_сетки_того_же_имени_сохраняет_Id_осей()
    {
        using var db = new DatabaseService(_path);
        var first = PunchingJointDxfImport.PrepareDxfGrid(db, DxfGrid());
        db.SaveCoordinateGrid(first);
        var again = PunchingJointDxfImport.PrepareDxfGrid(db, DxfGrid());
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Axes.Single(a => a.Name == "Б").Id, again.Axes.Single(a => a.Name == "Б").Id);
        Assert.Empty(PunchingJointService.GridRefLoss(db, first, again));
    }

    [Fact]
    public void Шаблон_через_JSON()
    {
        var t = Template with { Mu = 0.012, RebarMaterialId = 7, Hc = 0.2 };
        Assert.Equal(t, PunchingJointDxfTemplate.Parse(t.ToJson()));
        Assert.Null(PunchingJointDxfTemplate.Parse("не json"));
    }
}
