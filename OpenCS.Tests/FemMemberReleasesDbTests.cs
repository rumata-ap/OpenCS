using CScore.Fem;
using Microsoft.Data.Sqlite;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Шарниры концов родных КонЭ (v106): запись, обновление, копия схемы.</summary>
public sealed class FemMemberReleasesDbTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs-releases-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }

    [Fact]
    public void Releases_RoundTrip_SaveUpdateDuplicate()
    {
        using var db = new DatabaseService(_path);
        var schema = new FemSchema { Tag = "Р" };
        db.SaveFemSchema(schema);
        var m = new FemMember { SchemaId = schema.Id, ElemTag = "1", NodeIdsJson = "[1,2]", ReleaseI = 0b110000 };
        db.SaveFemMember(m);
        Assert.Equal(0b110000, db.GetFemMembers(schema.Id).Single().ReleaseI);

        m.ReleaseI = null;
        m.ReleaseJ = 0b111000;
        db.SaveFemMember(m);
        var back = db.GetFemMembers(schema.Id).Single();
        Assert.Null(back.ReleaseI);
        Assert.Equal(0b111000, back.ReleaseJ);

        db.LoadAll();
        var copy = db.DuplicateFemSchema(schema.Id, "Р2");
        Assert.Equal(0b111000, db.GetFemMembers(copy.Id).Single().ReleaseJ);
    }
}
