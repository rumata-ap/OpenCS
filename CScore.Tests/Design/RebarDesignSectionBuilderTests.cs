using CScore;
using CScore.Design;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>Тесты сборки сечения по выбранному армированию.</summary>
public class RebarDesignSectionBuilderTests
{
    [Fact]
    public void Build_Uniaxial_PlacesBarsOnEdges()
    {
        var model = TestModels.UniaxialRectangle();
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(3, 20),
            [RebarDesignZoneKind.EdgeTop] = new(2, 12),
        });

        var built = new RebarDesignSectionBuilder(model).Build(candidate);
        var bars = built.Areas.Where(a => a.Category == AreaCategory.RebarGroup)
            .SelectMany(a => a.Fibers).ToList();

        Assert.Equal(5, bars.Count);
        Assert.Equal(3 * Math.PI * 0.02 * 0.02 / 4 + 2 * Math.PI * 0.012 * 0.012 / 4,
            bars.Sum(f => f.Area), 12);
        Assert.Equal(3, bars.Count(b => Math.Abs(b.Y + 0.21) < 1e-9));
        Assert.Equal(2, bars.Count(b => Math.Abs(b.Y - 0.21) < 1e-9));
    }

    [Fact]
    public void Build_Uniaxial_CopiesDiagramsAndHostArea()
    {
        var model = TestModels.UniaxialRectangle();
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(3, 20),
            [RebarDesignZoneKind.EdgeTop] = new(2, 12),
        });

        var built = new RebarDesignSectionBuilder(model).Build(candidate);

        var groups = built.Areas.Where(a => a.Category == AreaCategory.RebarGroup).ToList();
        Assert.Equal(2, groups.Count);
        Assert.All(groups, g =>
        {
            Assert.NotNull(g.Material);
            Assert.Equal(2, g.MaterialId);
            Assert.NotNull(g.HostArea);
            Assert.False(string.IsNullOrEmpty(g.HostArea!.Tag));
            Assert.Contains(CalcType.C, g.Diagramms.Keys);
        });
    }

    [Fact]
    public void Build_Biaxial_CornersAndIntermediate()
    {
        var model = TestModels.BiaxialRectangle();
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.Corner] = new(1, 20),
            [RebarDesignZoneKind.EdgeBottom] = new(1, 16),
            [RebarDesignZoneKind.EdgeTop] = new(1, 16),
        });

        var built = new RebarDesignSectionBuilder(model).Build(candidate);
        var bars = built.Areas.Where(a => a.Category == AreaCategory.RebarGroup)
            .SelectMany(a => a.Fibers).ToList();

        Assert.Equal(6, bars.Count);
        Assert.Equal(4, bars.Count(b => Math.Abs(b.Diameter - 0.02) < 1e-12));
        Assert.Equal(2, bars.Count(b => Math.Abs(b.X) < 1e-9));
        Assert.DoesNotContain(built.Areas, a => a.Category == AreaCategory.RebarGroup
            && a.Fibers.Count == 0);
    }

    [Fact]
    public void Build_ZeroCount_ZoneSkipped()
    {
        var model = TestModels.UniaxialRectangle();
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(3, 20),
            [RebarDesignZoneKind.EdgeTop] = new(0, 12),
        });

        var built = new RebarDesignSectionBuilder(model).Build(candidate);
        var bars = built.Areas.Where(a => a.Category == AreaCategory.RebarGroup)
            .SelectMany(a => a.Fibers).ToList();

        Assert.Equal(3, bars.Count);
    }

    [Fact]
    public void Positions_Uniaxial_MatchesBuiltFiberCoordinates()
    {
        var model = TestModels.UniaxialRectangle();
        var builder = new RebarDesignSectionBuilder(model);
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(3, 20),
            [RebarDesignZoneKind.EdgeTop] = new(2, 12),
        });

        var positions = builder.Positions(candidate);
        var built = builder.Build(candidate);
        var bars = built.Areas.Where(a => a.Category == AreaCategory.RebarGroup)
            .SelectMany(a => a.Fibers).ToList();

        Assert.Equal(positions.Count, bars.Count);
        foreach (var (x, y) in positions)
            Assert.Contains(bars, b => Math.Abs(b.X - x) < 1e-12 && Math.Abs(b.Y - y) < 1e-12);
    }
}
