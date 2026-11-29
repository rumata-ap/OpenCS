using CScore.Fem;
using CScore.Grids;
using Microsoft.Data.Sqlite;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class CoordinateGridImportServiceTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_gridimp_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }

    static CoordinateGrid Grid(int? owner, double step)
    {
        var g = new CoordinateGrid { OwnerSchemaId = owner, Name = "К1" };
        g.Axes.AddRange(GridBuilder.Orthogonal([step], [step]));
        return g;
    }

    [Fact]
    public void ImportBetweenNodesAndNameConflicts()
    {
        var db = new DatabaseService(_path);
        var first = new FemSchema { Tag = "С1" };
        var second = new FemSchema { Tag = "С2" };
        foreach (var s in new[] { first, second })
        {
            db.SaveFemSchema(s);
            if (!db.FemSchemas.Contains(s)) db.FemSchemas.Add(s);
        }
        var project = Grid(null, 6);
        db.SaveCoordinateGrid(project);

        Assert.Equal(1, CoordinateGridImportService.Import(db, first.Id, [project], _ => GridImportMode.Skip));
        Assert.Equal(1, CoordinateGridImportService.Import(db, second.Id,
            db.GetCoordinateGrids(first.Id), _ => GridImportMode.Skip));

        var sources = CoordinateGridImportService.Sources(db, first.Id, "Проект");
        Assert.Equal(["Проект", "С2"], sources.Select(s => s.OwnerName));

        var target = db.GetCoordinateGrids(first.Id).Single();
        var other = Grid(null, 7);
        Assert.Equal(0, CoordinateGridImportService.Import(db, first.Id, [other], _ => GridImportMode.Skip));
        Assert.Equal(1, CoordinateGridImportService.Import(db, first.Id, [other], _ => GridImportMode.Replace));
        var replaced = db.GetCoordinateGrids(first.Id).Single();
        Assert.Equal(target.Id, replaced.Id);
        Assert.Equal(target.Axes.Select(a => a.Id), replaced.Axes.Select(a => a.Id));
        Assert.Contains(replaced.Axes, a => a.X1 == 7);

        Assert.Equal(1, CoordinateGridImportService.Import(db, first.Id, [other], _ => GridImportMode.Rename));
        Assert.Equal(["К1", "К1 (2)"], db.GetCoordinateGrids(first.Id).Select(g => g.Name));
    }
}
