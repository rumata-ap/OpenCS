using CScore.Grids;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointGridRefsTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pjg_{Guid.NewGuid():N}.db");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { File.Delete(_path); } catch (IOException) { } }

    (DatabaseService db, CoordinateGrid g, PunchingJoint j) Setup()
    {
        var db = new DatabaseService(_path);
        var g = new CoordinateGrid { Name = "С1" };
        g.Axes.AddRange(GridBuilder.Orthogonal([6, 6], [6]));
        g.Levels.Add(new(Guid.NewGuid(), "+7,200", 7.2));
        db.SaveCoordinateGrid(g);
        var j = new PunchingJoint
        {
            GridId = g.Id, Axis1Id = g.Axes.Single(a => a.Name == "Б").Id, Axis2Id = g.Axes.Single(a => a.Name == "3").Id,
            LevelId = g.Levels[0].Id, Dx = 0.2,
        };
        PunchingJointService.Save(db, j, false);
        return (db, g, j);
    }

    [Fact]
    public void DeleteGrid_ClearsAllBinding_KeepsCacheAndOffset()
    {
        var (db, g, j) = Setup();
        using var scope = db;
        var loss = PunchingJointService.GridRefLoss(db, g, null);
        var l = Assert.Single(loss);
        Assert.True(l.LosesAxes && l.LosesLevel);
        PunchingJointService.ApplyGridRefLoss(db, loss);
        var r = db.GetPunchingJoint(j.Id)!;
        Assert.Equal(((int?)null, (Guid?)null, (Guid?)null), (r.GridId, r.Axis1Id, r.LevelId));
        Assert.Equal(0.2, r.Dx);
        Assert.Equal("Б/3 (+0,200; +0,000), +7,200", r.LabelCache);
        Assert.True(r.RefLost);
        Assert.True(PunchingJointLabel.IsLost(r, null));
        Assert.Equal(r.LabelCache, PunchingJointLabel.Display(r, null));
    }

    [Fact]
    public void RemoveAxis_ClearsAxesOnly()
    {
        var (db, g, j) = Setup();
        using var scope = db;
        var edited = g.Clone();
        edited.Axes = [.. g.Axes.Where(a => a.Name != "3")];
        var loss = Assert.Single(PunchingJointService.GridRefLoss(db, g, edited));
        Assert.True(loss.LosesAxes);
        Assert.False(loss.LosesLevel);
        PunchingJointService.ApplyGridRefLoss(db, [loss]);
        var r = db.GetPunchingJoint(j.Id)!;
        Assert.Equal((g.Id, (Guid?)null, (Guid?)null, g.Levels[0].Id), (r.GridId!.Value, r.Axis1Id, r.Axis2Id, r.LevelId!.Value));
        // Осталась одна отметка — это уже не то место: пометка и подпись из кэша, а не «+7,200».
        Assert.True(PunchingJointLabel.IsLost(r, edited));
        Assert.Equal("Б/3 (+0,200; +0,000), +7,200", PunchingJointLabel.Display(r, edited));
        Assert.Equal("", PunchingJointLabel.Position(r, edited));
    }

    [Fact]
    public void ReplaceByImport_SameNamesKeepRefs()
    {
        var (db, g, _) = Setup();
        using var scope = db;
        var source = new CoordinateGrid { Name = "С1" };
        source.Axes.AddRange(GridBuilder.Orthogonal([6, 6], [6]));    // новые Guid, те же имена
        source.Levels.Add(new(Guid.NewGuid(), "+7,200", 7.2));
        var replaced = GridMerge.Replace(g, source);
        Assert.Empty(PunchingJointService.GridRefLoss(db, g, replaced));
    }

    [Fact]
    public void Import_ReplaceDeclined_KeepsGrid_AcceptedClearsRefs()
    {
        var (db, g, j) = Setup();
        using var scope = db;
        var source = new CoordinateGrid { Name = "С1", OwnerSchemaId = 99 };
        source.Axes.AddRange(GridBuilder.Orthogonal([6], [6]));        // оси «3» и «Б» исчезнут
        int n = CoordinateGridImportService.Import(db, null, [source], _ => GridImportMode.Replace, (_, _) => false);
        Assert.Equal(0, n);
        Assert.Equal(g.Axes, db.GetCoordinateGrids(null).Single().Axes);

        n = CoordinateGridImportService.Import(db, null, [source], _ => GridImportMode.Replace, (_, _) => true);
        Assert.Equal(1, n);
        var r = db.GetPunchingJoint(j.Id)!;
        Assert.Null(r.Axis1Id);
        Assert.Null(r.LevelId);
        Assert.Null(r.GridId);
    }

    [Fact]
    public void SchemaGrids_AreIgnored()
    {
        var (db, _, _) = Setup();
        using var scope = db;
        var schemaGrid = new CoordinateGrid { Id = 1, Name = "Схемная", OwnerSchemaId = 5 };
        Assert.Empty(PunchingJointService.GridRefLoss(db, schemaGrid, null));
    }
}
