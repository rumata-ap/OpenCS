using CScore;
using CScore.Grids;
using CScore.Sp63Punching;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointGlyphsTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjg_{Guid.NewGuid():N}.db");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    static readonly Guid AxA = Guid.NewGuid(), Ax1 = Guid.NewGuid(), Lvl = Guid.NewGuid();

    /// <summary>Сетка: ось «А» вдоль X (y = 6), ось «1» вдоль Y (x = 3), отметка +7,200; начало (100; 200; 0,5), поворот.</summary>
    static CoordinateGrid Grid(double rotDeg = 0) => new()
    {
        Name = "Сетка", X0 = 100, Y0 = 200, Z0 = 0.5, RotationDeg = rotDeg,
        Axes = [new(AxA, "А", -10, 6, 20, 6), new(Ax1, "1", 3, -10, 3, 20)],
        Levels = [new(Lvl, "+7,200", 7.2)],
    };

    static PunchingJoint Joint(CoordinateGrid g, double dx = 0, double dy = 0, double rot = 0) => new()
    {
        GridId = g.Id, Axis1Id = AxA, Axis2Id = Ax1, LevelId = Lvl, Dx = dx, Dy = dy, RotationDeg = rot,
        Geometry = new PunchingJointGeometry { Area = new() { Shape = "rectangle", Bx = 0.6, By = 0.4 }, Slab = new() { H = 0.2, Ax = 0.04, Ay = 0.04 } },
    };

    static CalcTask NewTask(DatabaseService db, int jointId, string kind = "punching")
    {
        var t = new CalcTask { Num = CalcTaskAuthoring.NextNum(db), Tag = "П", Kind = kind, ParamsJson = new PunchingTaskParams { JointId = jointId }.ToJson() };
        db.SaveCalcTask(t);
        return t;
    }

    static void Result(DatabaseService db, CalcTask t, string json, string status = "ok") =>
        db.SaveCalcResult(new CalcResult { TaskId = t.Id, TaskKind = t.Kind, TaskTag = t.Tag, Status = status, DataJson = json });

    [Fact]
    public void Placement_IntersectionPlusOffset_InGridAxes_AndLevel()
    {
        var g = Grid(rotDeg: 90);
        var p = PunchingJointGlyphs.Placement(Joint(g, dx: 0.2, dy: -0.1, rot: 30), g)!.Value;
        // В осях сетки (3,2; 5,9); поворот сетки 90° → (−5,9; 3,2) + начало (100; 200).
        Assert.Equal(94.1, p.Origin.X, 9);
        Assert.Equal(203.2, p.Origin.Y, 9);
        Assert.Equal(7.7, p.Z, 9);
        Assert.Equal(120, p.AngleDeg, 9);
    }

    [Fact]
    public void Placement_NullWithoutAxesOrLevel()
    {
        var g = Grid();
        var j = Joint(g); j.LevelId = null;
        Assert.Null(PunchingJointGlyphs.Placement(j, g));
        j = Joint(g); j.Axis2Id = null;
        Assert.Null(PunchingJointGlyphs.Placement(j, g));
        Assert.Null(PunchingJointGlyphs.Placement(Joint(g), null));
    }

    [Fact]
    public void Build_RotatedRectangle_SupportAndContoursAtLevel()
    {
        using var db = new DatabaseService(_path);
        var g = Grid(); db.SaveCoordinateGrid(g);
        var j = Joint(g, rot: 30); db.SavePunchingJoint(j);

        var set = PunchingJointGlyphs.Build(db);

        var glyph = Assert.Single(set.Glyphs);
        Assert.Equal(1, set.Total);
        var support = Assert.Single(glyph.Lines, l => l.Kind == PunchingGlyphLineKind.Support);
        Assert.All(glyph.Lines.SelectMany(l => l.Points), p => Assert.Equal(7.7, p.Z, 9));
        // Угол площади (0,3; 0,2) в осях узла → поворот на 30° → + точка (103; 206).
        var c = CScore.Sp63Punching.Plan.PunchingPlanGeometry.Rotate(new PlanPoint(0.3, 0.2), 30);
        Assert.Contains(support.Points, p => Math.Abs(p.X - (103 + c.X)) < 1e-9 && Math.Abs(p.Y - (206 + c.Y)) < 1e-9);
        Assert.Equal(support.Points[0], support.Points[^1]);
        var contour = Assert.Single(glyph.Lines, l => l.Kind == PunchingGlyphLineKind.Contour);
        Assert.Equal("closed", contour.VariantId);
        double rmax = contour.Points.Max(p => Math.Sqrt((p.X - 103) * (p.X - 103) + (p.Y - 206) * (p.Y - 206)));
        Assert.True(rmax > Math.Sqrt(0.3 * 0.3 + 0.2 * 0.2));
        // Подпись — за габаритом контуров и выше плиты; выноска — от угла опоры на отметке.
        Assert.Equal(7.7 + PunchingJointGlyphs.LabelLift, glyph.LabelPoint.Z, 9);
        Assert.True(Math.Sqrt((glyph.LabelPoint.X - 103) * (glyph.LabelPoint.X - 103) + (glyph.LabelPoint.Y - 206) * (glyph.LabelPoint.Y - 206)) > rmax);
        Assert.Equal(7.7, glyph.LabelAnchor.Z, 9);
        Assert.Equal(103 + c.X, glyph.LabelAnchor.X, 9);
        Assert.Equal(206 + c.Y, glyph.LabelAnchor.Y, 9);
        Assert.Null(glyph.Results.Utilization);
        Assert.Equal(0, glyph.Results.TaskCount);
    }

    [Fact]
    public void Build_CircleAndCapital()
    {
        using var db = new DatabaseService(_path);
        var g = Grid(); db.SaveCoordinateGrid(g);
        var j = Joint(g);
        j.Geometry = j.Geometry with
        {
            Area = new() { Shape = "circle", D = 0.5 },
            Capital = new() { Enabled = true, Bx = 1.2, By = 1.2, D = 1.2, Hc = 0.15 },
        };
        db.SavePunchingJoint(j);

        var glyph = Assert.Single(PunchingJointGlyphs.Build(db).Glyphs);
        var support = Assert.Single(glyph.Lines, l => l.Kind == PunchingGlyphLineKind.Support);
        Assert.All(support.Points, p => Assert.Equal(0.25, Math.Sqrt((p.X - 103) * (p.X - 103) + (p.Y - 206) * (p.Y - 206)), 9));
        Assert.Single(glyph.Lines, l => l.Kind == PunchingGlyphLineKind.Capital);
        Assert.True(glyph.Lines.Count(l => l.Kind == PunchingGlyphLineKind.Contour) >= 2);
    }

    [Fact]
    public void Build_SkipsWithoutLevel_Lost_AndUnbound()
    {
        using var db = new DatabaseService(_path);
        var g = Grid(); db.SaveCoordinateGrid(g);
        var noLevel = Joint(g); noLevel.LevelId = null; db.SavePunchingJoint(noLevel);
        var lost = Joint(g); lost.RefLost = true; db.SavePunchingJoint(lost);
        db.SavePunchingJoint(new PunchingJoint { Name = "без привязки" });
        db.SavePunchingJoint(Joint(g));

        var set = PunchingJointGlyphs.Build(db);

        Assert.Single(set.Glyphs);
        Assert.Equal(4, set.Total);
        Assert.Equal(2, set.SkippedNoPosition);
        Assert.Equal(1, set.SkippedLost);
        Assert.Equal(0, set.SkippedGeometry);
    }

    [Fact]
    public void Summarize_MaxUtilizationOverSingleAndBatch()
    {
        var s = PunchingJointGlyphs.Summarize([
            (1, """{"ratio":0.7,"governing":"closed","status":"concrete_sufficient"}"""),
            (2, """{"utilization":0.92,"utilization_inf":false,"governing_variant":"open_edge_0","design":{"state":"by_calculation","governing":"open_edge_0","layout":"uniform","qsw_req":125.5}}"""),
            (1, """{"ratio":0.8,"governing":"closed","status":"concrete_sufficient"}"""),
        ]);
        Assert.Equal(0.92, s.Utilization);
        Assert.Equal("open_edge_0", s.UtilizationGoverning);
        Assert.Equal(125.5, s.QswReq);
        Assert.Equal(125.5 / 170_000 * 1e4, s.AswReq!.Value, 9); // без rsw_conv — A240 по умолчанию
        Assert.Equal("open_edge_0", s.QswGoverning);
        Assert.Equal(2, s.TaskCount);
    }

    [Fact]
    public void Summarize_MaxByAswPerSw_RswOfEachTask()
    {
        // Задача 1: qsw 140 при A400 (280 МПа) → 5 см²/м; задача 2: qsw 100 без rsw_conv → по умолчанию A240 → 5,88 см²/м.
        var s = PunchingJointGlyphs.Summarize([
            (1, """{"ratio":1.1,"governing":"closed","status":"reinforcement_required","design":{"state":"by_calculation","governing":"closed","layout":"uniform","qsw_req":140,"rsw_conv":280000,"rsw_conv_label":"A400","rsw_conv_src":"material"}}"""),
            (2, """{"ratio":1.05,"governing":"open_edge_0","status":"reinforcement_required","design":{"state":"by_calculation","governing":"open_edge_0","layout":"uniform","qsw_req":100}}"""),
        ], defaultRsw: 170_000);
        Assert.Equal(100 / 170_000.0 * 1e4, s.AswReq!.Value, 9);
        Assert.Equal(100, s.QswReq);
        Assert.Equal("open_edge_0", s.QswGoverning);
        // Класс по умолчанию A500 — задача 2 даёт 3,33 см²/м, определяет задача 1.
        var s500 = PunchingJointGlyphs.Summarize([
            (1, """{"ratio":1.1,"governing":"closed","status":"reinforcement_required","design":{"state":"by_calculation","governing":"closed","layout":"uniform","qsw_req":140,"rsw_conv":280000}}"""),
            (2, """{"ratio":1.05,"governing":"open_edge_0","status":"reinforcement_required","design":{"state":"by_calculation","governing":"open_edge_0","layout":"uniform","qsw_req":100}}"""),
        ], defaultRsw: 300_000);
        Assert.Equal(5, s500.AswReq!.Value, 9);
        Assert.Equal(140, s500.QswReq);
    }

    [Fact]
    public void Summarize_CrossTakesLargerArm_AndNoDesignMeansZero()
    {
        var cross = PunchingJointGlyphs.Summarize([(1, """{"ratio":1.2,"governing":"closed","status":"reinforcement_required","design":{"state":"by_calculation","governing":"closed","layout":"cross","qsw_x_req":80,"qsw_y_req":140}}""")]);
        Assert.Equal(140, cross.QswReq);
        var none = PunchingJointGlyphs.Summarize([(1, """{"ratio":0.5,"governing":"closed","status":"concrete_sufficient"}""")]);
        Assert.Equal(0, none.QswReq);
        Assert.Equal(0, none.AswReq);
    }

    [Fact]
    public void Summarize_InfinityAndBrokenResults()
    {
        var s = PunchingJointGlyphs.Summarize([
            (1, """{"ratio":null,"governing":"closed","status":"not_ensured","design":{"state":"not_ensured","governing":"closed","layout":"uniform","qsw_req":null}}"""),
            (2, "не json"),
        ]);
        Assert.Equal(double.PositiveInfinity, s.Utilization);
        Assert.Equal(double.PositiveInfinity, s.QswReq);
        Assert.Equal(double.PositiveInfinity, s.AswReq);
        Assert.Equal(1, s.TaskCount);
        var batchInf = PunchingJointGlyphs.Summarize([(1, """{"utilization":null,"utilization_inf":true,"governing_variant":"closed"}""")]);
        Assert.Equal(double.PositiveInfinity, batchInf.Utilization);
        Assert.Equal(PunchingJointResultSummary.None, PunchingJointGlyphs.Summarize([]));
    }

    [Fact]
    public void Build_ReadsResultsOfJointTasksOnly_SkipsErrors()
    {
        using var db = new DatabaseService(_path);
        var g = Grid(); db.SaveCoordinateGrid(g);
        var j = Joint(g); db.SavePunchingJoint(j);
        var t1 = NewTask(db, j.Id);
        var t2 = NewTask(db, j.Id, "punching_batch");
        var other = new CalcTask { Num = CalcTaskAuthoring.NextNum(db), Tag = "чужая", Kind = "punching", ParamsJson = new PunchingTaskParams().ToJson() };
        db.SaveCalcTask(other);
        Result(db, t1, """{"ratio":0.6,"governing":"closed","status":"concrete_sufficient"}""");
        Result(db, t2, """{"ratio":5}""", status: "error");
        Result(db, other, """{"ratio":3,"governing":"closed","status":"not_ensured"}""");

        var r = Assert.Single(PunchingJointGlyphs.Build(db).Glyphs).Results;
        Assert.Equal(0.6, r.Utilization);
        Assert.Equal(1, r.TaskCount);

        // Пакет, не прошедший проверку (статус not_passed), — тоже результат узла.
        var t3 = NewTask(db, j.Id, "punching_batch");
        Result(db, t3, """{"utilization":1.345,"utilization_inf":false,"governing_variant":"closed"}""", status: "not_passed");
        r = Assert.Single(PunchingJointGlyphs.Build(db).Glyphs).Results;
        Assert.Equal(1.345, r.Utilization);
        Assert.Equal(2, r.TaskCount);
    }
}
