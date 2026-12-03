using Microsoft.Data.Sqlite;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointStorageTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_pj_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }

    [Fact]
    public void SaveReadUpdateDelete()
    {
        using var db = new DatabaseService(_path);
        int events = 0;
        db.PunchingJointsChanged += () => events++;
        var j = new PunchingJoint
        {
            Name = "К-1", GridId = 3, Axis1Id = Guid.NewGuid(), Axis2Id = Guid.NewGuid(), LevelId = Guid.NewGuid(),
            Dx = 0.2, Dy = -0.1, RotationDeg = 15, LabelCache = "Б/3, +7,200", RefLost = true,
            Geometry = new() { Area = new() { Shape = "circle", D = 0.5 }, Mu = 0.01, Holes = [new() { Cx = 1 }] },
        };
        db.SavePunchingJoint(j);
        Assert.NotEqual(0, j.Id);

        PunchingJoint r;
        using (var other = new DatabaseService(_path)) r = Assert.Single(other.GetPunchingJoints());
        Assert.Equal((j.Name, j.GridId, j.Axis1Id, j.Axis2Id, j.LevelId, j.Dx, j.Dy, j.RotationDeg, j.LabelCache),
                     (r.Name, r.GridId, r.Axis1Id, r.Axis2Id, r.LevelId, r.Dx, r.Dy, r.RotationDeg, r.LabelCache));
        Assert.True(r.RefLost);
        Assert.Equal(0.5, r.Geometry.Area.D);
        Assert.Equal(0.01, r.Geometry.Mu);
        Assert.Equal(1, Assert.Single(r.Geometry.Holes).Cx);

        j.Name = "К-2"; j.GridId = null; j.Axis1Id = j.Axis2Id = j.LevelId = null;
        db.SavePunchingJoint(j);
        var u = db.GetPunchingJoint(j.Id)!;
        Assert.Equal(("К-2", (int?)null, (Guid?)null), (u.Name, u.GridId, u.LevelId));

        db.DeletePunchingJoint(j.Id);
        Assert.Empty(db.GetPunchingJoints());
        Assert.Equal(3, events);
    }

    [Fact]
    public void SaveMany_OneEvent()
    {
        using var db = new DatabaseService(_path);
        int events = 0;
        db.PunchingJointsChanged += () => events++;
        db.SavePunchingJoints([new PunchingJoint { Name = "1" }, new PunchingJoint { Name = "2" }]);
        Assert.Equal(2, db.GetPunchingJoints().Count);
        Assert.Equal(1, events);
    }

    /// <summary>База v105 первых сборок (без ref_lost) получает столбец при открытии.</summary>
    [Fact]
    public void EarlyV105Table_GetsRefLostColumn()
    {
        using (new DatabaseService(_path)) { }
        SqliteConnection.ClearAllPools();
        using (var c = new SqliteConnection($"Data Source={_path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                DROP TABLE punching_joints;
                CREATE TABLE punching_joints (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL DEFAULT '', grid_id INTEGER,
                    axis1_id TEXT, axis2_id TEXT, level_id TEXT, dx REAL NOT NULL DEFAULT 0, dy REAL NOT NULL DEFAULT 0,
                    rotation_deg REAL NOT NULL DEFAULT 0, label_cache TEXT NOT NULL DEFAULT '', geometry_json TEXT NOT NULL DEFAULT '{}');
                INSERT INTO punching_joints (name) VALUES ('старый');
                """;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        using var db = new DatabaseService(_path);
        var j = Assert.Single(db.GetPunchingJoints());
        Assert.Equal(("старый", false), (j.Name, j.RefLost));
    }

    [Fact]
    public void OldDatabase_GetsTable()
    {
        using (new DatabaseService(_path)) { }
        SqliteConnection.ClearAllPools();
        using (var c = new SqliteConnection($"Data Source={_path}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP TABLE punching_joints; UPDATE settings SET value_json = '104' WHERE key = 'schema_version';";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        using var db = new DatabaseService(_path);
        Assert.Empty(db.GetPunchingJoints());
        db.SavePunchingJoint(new PunchingJoint { RefLost = true });
        Assert.True(Assert.Single(db.GetPunchingJoints()).RefLost);
        Assert.True(DatabaseService.SchemaVersion >= 105);
    }
}
