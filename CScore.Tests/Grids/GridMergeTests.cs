using CScore.Grids;
using Xunit;

namespace CScore.Tests.Grids;

public class GridMergeTests
{
    static CoordinateGrid Grid(string axis, double x, int id = 0, int? owner = null)
    {
        var g = new CoordinateGrid { Id = id, OwnerSchemaId = owner, Name = "К1" };
        g.Axes.Add(new(Guid.NewGuid(), axis, x, 0, x, 1));
        return g;
    }

    [Fact]
    public void Replace_KeepsTargetIdentityAndAxisIdByName()
    {
        var target = Grid("1", 0, id: 5, owner: 2);
        var source = Grid("1", 7, id: 9);
        var r = GridMerge.Replace(target, source);
        Assert.Equal((5, (int?)2), (r.Id, r.OwnerSchemaId));
        Assert.Equal(target.Axes[0].Id, r.Axes[0].Id);
        Assert.Equal(7, r.Axes[0].X1);
    }

    [Fact]
    public void CopyFor_IsIndependent()
    {
        var source = Grid("1", 0, id: 9);
        var c = GridMerge.CopyFor(source, 3);
        c.Axes.Clear();
        Assert.Equal((0, (int?)3), (c.Id, c.OwnerSchemaId));
        Assert.Single(source.Axes);
    }

    [Fact]
    public void UniqueName_AddsNumber() => Assert.Equal("К1 (3)", GridMerge.UniqueName("К1", ["К1", "К1 (2)"]));

    // Цифровые оси горизонтальны (мастер), а импорт приходит в системе «X — по росту цифр» (разбор DXF):
    // (x, y) → (y, −x), поворот с отражением.
    [Fact]
    public void Supplement_AlignsImportedFrameByCommonAxes()
    {
        var target = new CoordinateGrid { Id = 5, Name = "К1" };
        target.Axes.AddRange(GridBuilder.Orthogonal([5], [6, 6, 6]));
        static GridAxis Swap(GridAxis a) => a with { Id = Guid.NewGuid(), X1 = a.Y1, Y1 = -a.X1, X2 = a.Y2, Y2 = -a.X2 };
        var imported = new CoordinateGrid();
        imported.Axes.AddRange(target.Axes.Where(a => a.Name != "4").Select(Swap));
        imported.Axes.Add(Swap(new(Guid.NewGuid(), "5", -1, 24, 6, 24)));

        var r = GridMerge.Supplement(target, imported, axes: true, levels: false)!;

        foreach (var old in target.Axes)
        {
            var now = r.Axes.Single(a => a.Name == old.Name);
            Assert.Equal(old.Id, now.Id);
            Assert.Equal(old.X1, now.X1, 9);
            Assert.Equal(old.Y1, now.Y1, 9);
            Assert.Equal(old.X2, now.X2, 9);
            Assert.Equal(old.Y2, now.Y2, 9);
        }
        var five = r.Axes.Single(a => a.Name == "5");
        Assert.Equal(24, five.Y1, 9);
        Assert.Equal(24, five.Y2, 9);
    }

    [Fact]
    public void Supplement_WithoutCommonCrossingAxesRejectsAxesButTakesLevels()
    {
        var target = Grid("1", 0, id: 5);
        var imported = Grid("9", 3);
        imported.Levels.Add(new(Guid.NewGuid(), "+3,000", 3));
        Assert.Null(GridMerge.Supplement(target, imported, axes: true, levels: true));
        Assert.Single(GridMerge.Supplement(target, imported, axes: false, levels: true)!.Levels);
    }
}
