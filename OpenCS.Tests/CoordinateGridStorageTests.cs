using CScore.Fem;
using CScore.Grids;
using Microsoft.Data.Sqlite;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class CoordinateGridStorageTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_grids_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }

    [Fact]
    public void SaveReadDeleteAndSchemaLifecycle()
    {
        var db = new DatabaseService(_path);
        var schema = new FemSchema { Tag = "С1" };
        db.SaveFemSchema(schema);
        if (!db.FemSchemas.Contains(schema)) db.FemSchemas.Add(schema);
        var grid = new CoordinateGrid { OwnerSchemaId = schema.Id, Name = "К1", X0 = 1.5, RotationDeg = 30, Visible = false };
        grid.Axes.AddRange(GridBuilder.Orthogonal([6], [6]));
        grid.Levels.Add(new(Guid.NewGuid(), "+3,000", 3));
        grid.DisplayLevelId = grid.Levels[0].Id;
        db.SaveCoordinateGrid(grid);

        var read = Assert.Single(db.GetCoordinateGrids(schema.Id));
        Assert.Equal(grid.Axes, read.Axes);
        Assert.Equal(grid.Levels, read.Levels);
        Assert.Equal((1.5, 30.0, false, grid.DisplayLevelId), (read.X0, read.RotationDeg, read.Visible, read.DisplayLevelId));
        Assert.Empty(db.GetCoordinateGrids(null));

        var copy = db.DuplicateFemSchema(schema.Id, "С2");
        Assert.Equal(grid.Axes[0].Id, Assert.Single(db.GetCoordinateGrids(copy.Id)).Axes[0].Id);

        db.DeleteFemSchema(schema);
        Assert.Empty(db.GetCoordinateGrids(schema.Id));
        Assert.Single(db.GetCoordinateGrids(copy.Id));
    }

    [Fact]
    public void NewAndOldDatabaseHaveGridTable()
    {
        Assert.Empty(new DatabaseService(_path).GetCoordinateGrids(null));
        SqliteConnection.ClearAllPools();
        using (var c = new SqliteConnection($"Data Source={_path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP TABLE coordinate_grids; UPDATE settings SET value_json = '103' WHERE key = 'schema_version';";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        Assert.Empty(new DatabaseService(_path).GetCoordinateGrids(null));
    }
}
