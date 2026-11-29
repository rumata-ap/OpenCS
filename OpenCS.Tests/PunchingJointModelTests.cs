using CScore.Grids;
using OpenCS.Tasks;
using Xunit;

namespace OpenCS.Tests;

public class PunchingJointModelTests
{
    static CoordinateGrid Grid()
    {
        var g = new CoordinateGrid { Id = 7, Name = "С1" };
        g.Axes.AddRange(GridBuilder.Orthogonal([6, 6], [6]));   // 1, 2, 3 и А, Б
        g.Levels.Add(new(Guid.NewGuid(), "+7,200", 7.2));
        return g;
    }

    static PunchingJoint Bound(CoordinateGrid g, string a1, string a2, bool level = true) => new()
    {
        GridId = g.Id,
        Axis1Id = g.Axes.Single(a => a.Name == a1).Id,
        Axis2Id = g.Axes.Single(a => a.Name == a2).Id,
        LevelId = level ? g.Levels[0].Id : null,
    };

    [Fact]
    public void Position_AxesAndLevel()
    {
        var g = Grid();
        Assert.Equal("Б/3, +7,200", PunchingJointLabel.Position(Bound(g, "Б", "3"), g));
    }

    [Fact]
    public void Position_WithOffset()
    {
        var g = Grid();
        var j = Bound(g, "Б", "3");
        j.Dx = 0.2; j.Dy = -0.15;
        Assert.Equal("Б/3 (+0,200; −0,150), +7,200", PunchingJointLabel.Position(j, g));
    }

    [Fact]
    public void Position_AxesOnly_LevelOnly_None()
    {
        var g = Grid();
        Assert.Equal("Б/3", PunchingJointLabel.Position(Bound(g, "Б", "3", level: false), g));
        Assert.Equal("+7,200", PunchingJointLabel.Position(new PunchingJoint { GridId = g.Id, LevelId = g.Levels[0].Id }, g));
        Assert.Equal("", PunchingJointLabel.Position(new PunchingJoint(), null));
    }

    [Fact]
    public void Display_NameThenPositionThenNumber()
    {
        var g = Grid();
        var j = Bound(g, "Б", "3"); j.Id = 4;
        Assert.Equal("Б/3, +7,200", PunchingJointLabel.Display(j, g));
        j.Name = "К-1";
        Assert.Equal("К-1", PunchingJointLabel.Display(j, g));
        Assert.Equal("Узел 5", PunchingJointLabel.Display(new PunchingJoint { Id = 5 }, null));
    }

    [Fact]
    public void Lost_UsesCacheAndFlags()
    {
        var g = Grid();
        var j = Bound(g, "Б", "3");
        j.LabelCache = "Б/3, +7,200";
        g.Axes.RemoveAll(a => a.Name == "Б");
        Assert.True(PunchingJointLabel.IsLost(j, g));
        Assert.True(PunchingJointLabel.IsLost(j, null));
        Assert.Equal("Б/3, +7,200", PunchingJointLabel.Display(j, g));
    }

    [Fact]
    public void Validate_OneAxis_Parallel_ForeignIds()
    {
        var g = Grid();
        var one = new PunchingJoint { GridId = g.Id, Axis1Id = g.Axes[0].Id };
        Assert.Contains("axis_single", one.Validate(g));
        var parallel = Bound(g, "1", "2");
        Assert.Contains("axes_parallel", parallel.Validate(g));
        Assert.Empty(Bound(g, "Б", "3").Validate(g));
        var noGrid = new PunchingJoint { LevelId = Guid.NewGuid() };
        Assert.Contains("grid_missing", noGrid.Validate(null));
    }

    [Fact]
    public void Geometry_RoundTripThroughTaskParams()
    {
        var p = new PunchingTaskParams
        {
            Area = new() { Shape = "circle", D = 0.5 },
            Slab = new() { H = 0.25, ConcreteMaterialId = 3 },
            Options = new() { Mu = 0.008, EccentricityX = "auto" },
            Forces = new() { F = 500 },
        };
        var geom = PunchingJointGeometry.From(p);
        var target = new PunchingTaskParams { Forces = new() { F = 100 }, Options = new() { EccentricityX = "ignore" } };
        var r = geom.ApplyTo(target);
        Assert.Equal(p.Area, r.Area);
        Assert.Equal(p.Slab, r.Slab);
        Assert.Equal(0.008, r.Options.Mu);
        Assert.Equal("ignore", r.Options.EccentricityX);   // настройки — задачи
        Assert.Equal(100, r.Forces.F);                      // усилия — задачи
    }
}
