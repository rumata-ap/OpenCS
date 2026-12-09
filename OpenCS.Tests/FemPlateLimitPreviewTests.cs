using System.IO;
using OpenCS.Services.Limit;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Подложка опор редактора пластины: соседние части составной плиты, колонны мастера, ошибка.</summary>
[Collection("Loc language")]
public sealed class FemPlateLimitPreviewTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_limit_preview_{Guid.NewGuid():N}");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void TwoParts_OtherPartAndNeighborLines()
    {
        var r1 = FemPlateLimitPartsTests.Region(1, 0, 0, 3, 6);
        var r2 = FemPlateLimitPartsTests.Region(2, 3, 0, 6, 6);
        r2.YieldLines = [new() { Points = [new() { U = 3, V = 3 }, new() { U = 6, V = 0 }] }];
        var data = FemPlateLimitPartsTests.Data([FemPlateLimitPartsTests.Plate(1, "П1", 1), FemPlateLimitPartsTests.Plate(2, "П2", 2)],
            [r1, r2], FemPlateLimitPartsTests.Edges6((x, _) => x < 3 ? "П1" : "П2"));

        var u = FemPlateLimitPreview.ForMember(data, "П1");
        Assert.Null(u.Error);
        var other = Assert.Single(u.OtherParts);
        Assert.Contains(other, p => Math.Abs(p.U - 6) < 1e-9);       // r1 с началом в 0: (u, v) = (x, y)
        Assert.Single(u.NeighborLines);
    }

    [Fact]
    public async Task Wizard_BarColumns_InUnderlay()
    {
        string cols = """, "columnGroups": [ { "source": "steps", "steps": { "x0": 0, "y0": 0, "stepsX": "6", "stepsY": "6" }, "kind": "bar", "section": { "kind": "rcRectangle", "b": 0.5, "h": 0.5, "concrete": "B25", "rebar": "A500" } } ]""";
        var (db, schema, _) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("free", cols));
        using var _db = db;
        string tag = db.GetFemMembers(schema.Id).Single(m => m.PlanarRegionId != null).ElemTag;
        var u = FemPlateLimitPreview.ForMember(db, schema.Id, tag);
        Assert.Null(u.Error);
        Assert.Equal(4, u.Columns.Count);
        Assert.Empty(u.OtherParts);
    }

    [Fact]
    public void UnknownMember_Error() =>
        Assert.NotNull(FemPlateLimitPreview.ForMember(FemPlateLimitPartsTests.Data([], [], []), "Нет").Error);
}
