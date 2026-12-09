using CScore;
using CScore.Fem;
using CScore.Fem.Editing;
using CScore.Planar;
using CScore.PlateRebar;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Схема линий излома пластины: хранение в области, не влияет на отпечаток геометрии.</summary>
public sealed class PlanarRegionYieldLinesDbTests
{
    static YieldLinePolyline Line(params (double U, double V)[] pts) =>
        new() { Points = [.. pts.Select(p => new RebarZonePoint { U = p.U, V = p.V })] };

    [Fact]
    public void RoundTrip_AndFingerprintUnchanged()
    {
        string path = Path.Combine(Path.GetTempPath(), $"opencs-yl-{Guid.NewGuid():N}.db");
        try
        {
            using (var db = new DatabaseService(path))
            {
                var schema = new FemSchema { Tag = "С" };
                db.SaveFemSchema(schema);
                var region = PlanarRegion.CreateFromContour(new Contour { X = [0, 6, 6, 0], Y = [0, 0, 6, 6] });
                db.AddPlanarRegion(region, schema.Id);
                string fp = db.GetPlanarRegions(schema.Id).Single().GeometryFingerprint;

                region.YieldLines = [Line((0, 0), (3, 3), (6, 0)), Line((3, 3), (3, 6))];
                db.UpdatePlanarRegion(region, schema.Id);

                var back = db.GetPlanarRegions(schema.Id).Single();
                Assert.Equal(2, back.YieldLines.Count);
                Assert.Equal(3, back.YieldLines[0].Points.Count);
                Assert.Equal(3.0, back.YieldLines[0].Points[1].U);
                Assert.Equal(fp, back.GeometryFingerprint);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var s in new[] { "", "-wal", "-shm" }) try { File.Delete(path + s); } catch (IOException) { }
        }
    }

    /// <summary>База v108 без колонки: миграция добавляет её, у старых областей схемы нет.</summary>
    [Fact]
    public void V108Database_Migrates_EmptyLines()
    {
        string path = Path.Combine(Path.GetTempPath(), $"opencs-yl-{Guid.NewGuid():N}.db");
        try
        {
            int schemaId;
            using (var db = new DatabaseService(path))
            {
                var schema = new FemSchema { Tag = "С" };
                db.SaveFemSchema(schema);
                schemaId = schema.Id;
                db.AddPlanarRegion(PlanarRegion.CreateFromContour(new Contour { X = [0, 6, 6, 0], Y = [0, 0, 6, 6] }), schemaId);
            }
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "ALTER TABLE planar_regions DROP COLUMN yield_lines_json;"
                    + "UPDATE settings SET value_json='108' WHERE key='schema_version'";
                cmd.ExecuteNonQuery();
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            using (var db = new DatabaseService(path))
                Assert.Empty(db.GetPlanarRegions(schemaId).Single().YieldLines);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var s in new[] { "", "-wal", "-shm" }) try { File.Delete(path + s); } catch (IOException) { }
        }
    }

    [Fact]
    public void NewRegion_HasNoLines()
    {
        var region = PlanarRegion.CreateFromContour(new Contour { X = [0, 1, 1, 0], Y = [0, 0, 1, 1] });
        Assert.Empty(region.YieldLines);
    }

    /// <summary>Зеркало области (смена ориентации) отражает вершины линий так же, как зоны.</summary>
    [Fact]
    public void Mirror_KeepsLinesInSpace()
    {
        var region = PlanarRegion.CreateFromContour(new Contour { X = [0, 6, 6, 0], Y = [0, 0, 6, 6] });
        region.YieldLines = [Line((1, 2), (4, 5))];
        var (m, _) = FemOrientationFlip.MirrorRegion(region);
        var g0 = region.Frame.Origin + region.Frame.LocalX * 4 + region.Frame.LocalY * 5;
        var q = m.YieldLines.Single().Points[1];
        var g1 = m.Frame.Origin + m.Frame.LocalX * q.U + m.Frame.LocalY * q.V;
        Assert.True((g0 - g1).Length < 1e-9);
    }
}
