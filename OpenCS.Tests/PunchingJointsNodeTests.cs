using CScore;
using CScore.Grids;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointsNodeTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjn_{Guid.NewGuid():N}.db");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    [Fact]
    public void Items_SortedByLevelThenAxes_WithCountsAndLost()
    {
        using var db = new DatabaseService(_path);
        var g = new CoordinateGrid { Name = "С1" };
        g.Axes.AddRange(GridBuilder.Orthogonal([6, 6], [6]));
        g.Levels.Add(new(Guid.NewGuid(), "+3,000", 3));
        g.Levels.Add(new(Guid.NewGuid(), "+7,200", 7.2));
        db.SaveCoordinateGrid(g);
        Guid A(string n) => g.Axes.Single(a => a.Name == n).Id;
        var high = new PunchingJoint { GridId = g.Id, Axis1Id = A("Б"), Axis2Id = A("3"), LevelId = g.Levels[1].Id };
        var low = new PunchingJoint { GridId = g.Id, Axis1Id = A("А"), Axis2Id = A("1"), LevelId = g.Levels[0].Id };
        var free = new PunchingJoint { Name = "Без привязки" };
        foreach (var j in new[] { free, high, low }) PunchingJointService.Save(db, j, false);

        var node = new PunchingJointsNode(db);
        var t = new CalcTask { Num = 1, Tag = "П", Kind = "punching", ParamsJson = new PunchingTaskParams { JointId = high.Id }.ToJson() };
        db.SaveCalcTask(t);                            // добавление задачи — перезагрузка

        Assert.Equal(["А/1, +3,000", "Б/3, +7,200", "Без привязки"], node.Items.Select(i => i.Title));
        Assert.Equal(1, node.Items[1].TaskCount);
        Assert.Equal(3, node.Count);

        var edited = g.Clone(); edited.Axes = [.. g.Axes.Where(a => a.Name != "Б")];
        db.SaveCoordinateGrid(edited);                 // событие сеток — перезагрузка
        var lost = node.Items.Single(i => i.Joint.Id == high.Id);
        Assert.True(lost.IsLost);
        Assert.Equal("Б/3, +7,200", lost.Title);       // подпись из кэша
    }
}
