using CScore;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointServiceTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjs_{Guid.NewGuid():N}.db");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    static CalcTask NewTask(DatabaseService db, PunchingTaskParams p, string tag = "П1")
    {
        var t = new CalcTask { Num = CalcTaskAuthoring.NextNum(db), Tag = tag, Kind = "punching", ParamsJson = p.ToJson() };
        db.SaveCalcTask(t);
        return t;
    }

    static void AddResult(DatabaseService db, CalcTask t) =>
        db.SaveCalcResult(new CalcResult { TaskId = t.Id, TaskKind = t.Kind, TaskTag = t.Tag, Status = "ok", DataJson = "{}" });

    [Fact]
    public void Extract_MovesSections_KeepsResults()
    {
        using var db = new DatabaseService(_path);
        var p = new PunchingTaskParams { Area = new() { Bx = 0.5, By = 0.3 }, Options = new() { Mu = 0.01 }, Forces = new() { F = 200 } };
        var t = NewTask(db, p, "Колонна Б/3");
        AddResult(db, t);

        var j = PunchingJointService.Extract(db, t);

        Assert.Equal("Колонна Б/3", j.Name);
        Assert.Equal(0.5, j.Geometry.Area.Bx);
        Assert.Equal(0.01, j.Geometry.Mu);
        var tp = PunchingTaskParams.Parse(t.ParamsJson);
        Assert.Equal(j.Id, tp.JointId);
        Assert.Null(tp.Options.Mu);
        Assert.Equal(200, tp.Forces.F);
        Assert.Equal(1, PunchingJointService.ResultCount(db, j.Id));
        Assert.Throws<InvalidOperationException>(() => PunchingJointService.Extract(db, t));
    }

    [Fact]
    public void Save_DeleteResultsOnlyWhenAsked()
    {
        using var db = new DatabaseService(_path);
        var j = new PunchingJoint(); db.SavePunchingJoint(j);
        var t1 = NewTask(db, new PunchingTaskParams { JointId = j.Id });
        var t2 = NewTask(db, new PunchingTaskParams { JointId = j.Id }, "П2");
        var other = NewTask(db, new PunchingTaskParams(), "чужая");
        AddResult(db, t1); AddResult(db, t2); AddResult(db, other);

        Assert.Equal(2, PunchingJointService.Tasks(db, j.Id).Count);
        var edited = j.Clone(); edited.Geometry = edited.Geometry with { Slab = new() { H = 0.3 } };
        Assert.True(PunchingJointService.GeometryChanged(j, edited));
        Assert.False(PunchingJointService.GeometryChanged(j, j.Clone()));
        PunchingJointService.Save(db, edited, deleteResults: false);
        Assert.Equal(2, PunchingJointService.ResultCount(db, j.Id));
        PunchingJointService.Save(db, edited, deleteResults: true);
        Assert.Equal(0, PunchingJointService.ResultCount(db, j.Id));
        Assert.Single(db.CalcResults, r => r.TaskId == other.Id);
    }

    [Fact]
    public void Delete_GivesTasksEmbeddedCopy()
    {
        using var db = new DatabaseService(_path);
        var j = new PunchingJoint { Geometry = new() { Area = new() { Shape = "circle", D = 0.6 }, Mu = 0.007 } };
        db.SavePunchingJoint(j);
        var t = NewTask(db, new PunchingTaskParams { JointId = j.Id, Forces = new() { F = 300 } });
        AddResult(db, t);

        Assert.Equal(1, PunchingJointService.Delete(db, j));

        var p = PunchingTaskParams.Parse(db.CalcTasks.Single(x => x.Id == t.Id).ParamsJson);
        Assert.Null(p.JointId);
        Assert.Equal(("circle", 0.6, 0.007, 300.0), (p.Area.Shape, p.Area.D, p.Options.Mu!.Value, p.Forces.F));
        Assert.Empty(db.GetPunchingJoints());
        Assert.Equal(1, db.CalcResults.Count(r => r.TaskId == t.Id));
    }

    [Fact]
    public void Duplicate_SameBindingNoTasks()
    {
        using var db = new DatabaseService(_path);
        var j = new PunchingJoint { Name = "К-1", GridId = 2, LevelId = Guid.NewGuid() };
        db.SavePunchingJoint(j);
        NewTask(db, new PunchingTaskParams { JointId = j.Id });
        var c = PunchingJointService.Duplicate(db, j);
        Assert.NotEqual(j.Id, c.Id);
        Assert.Equal((j.GridId, j.LevelId), (c.GridId, c.LevelId));
        Assert.Empty(PunchingJointService.Tasks(db, c.Id));
    }
}
