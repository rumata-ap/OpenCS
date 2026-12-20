using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Interpolation;
using CSground.Loads;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

public class GroundPasternakTests
{
    static VirtualBorehole Column(double x, double y) => new()
    {
        ZTop = 3,
        Layers = [new VirtualLayer
        {
            Name="",Color="",IgeId=1,DepthFrom=0,DepthTo=50,AbsTop=3,AbsBot=-47,
            Props=new(){["E"]=20,["Nu"]=.3,["RoII"]=18}
        }]
    };

    static PasternakReport Solve(GroundFoundation f, double? neighborZ = null, double? e = null,
        int grid = 10, double moment = 0, double padding = 6)
    {
        var other = new GroundFoundation { Id = 2, Fl = neighborZ, B = 2, L = 2, X = 2.5, Y = 0 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = neighborZ == null ? [f] : [f, other] },
            new Dictionary<int, List<GroundFoundationLoad>>
            {
                [1] = [new() { N = 1000, My = moment, InFoot = true }],
                [2] = [new() { N = 500, InFoot = true }]
            }, new Dictionary<int, List<GroundPile>>());
        var settings = new Sp22Options(2, Grid: grid, Pasternak: new(10000, 10000, e, .2, .3, padding));
        var profile = neighborZ == null ? null : ShallowCalculation.Run(GroundCalcKind.SubgradeField,
            f, new(), site, [], Column, [], settings);
        return PasternakAnalysis.Run(f, site, settings, profile, Column).Coupled!;
    }

    static GroundFoundation Square() => new() { Id = 1, Fl = 0, B = 2, L = 2, X = 0, Y = 0 };

    [Fact]
    public void RigidDisk_BookChapterII_17()
    {
        var f = Square();
        f.ContourJson = JsonSerializer.Serialize(Enumerable.Range(0, 128)
            .Select(i => new[] { Math.Cos(i * Math.PI / 64), Math.Sin(i * Math.PI / 64) }));
        var r = Solve(f, grid: 20, padding: 8);
        // Пастернак, приложение: при ξ₀=1 K₀=0,4210, K₁=0,6019.
        double expected = 1000 * 1000 / (Math.PI * 10000 * (1 + 2 * .6019 / .4210));
        Assert.InRange(r.MeanWmm / expected, .985, 1.015);
        Assert.InRange(r.OutsideKn / 1000, .73, .75);
        Assert.InRange(r.DomainChange, 0, .001);
        Assert.Equal(1000, r.InsideKn + r.OutsideKn, 6);
        Assert.Equal(1000, r.ContactKn, 6);
        Assert.Contains(r.Cells, t => !t.Plate);
    }

    [Fact]
    public void Plate_FlexibilityAndLoadTransfer()
    {
        var rigid = Solve(Square());
        var flexible = Solve(Square(), e: 30000);
        var plate = flexible.Nodes.Where(t => t.Area > 0).ToArray();
        Assert.True(plate.Max(t => t.Wmm) - plate.Min(t => t.Wmm) > .05);
        Assert.True(flexible.MeanWmm > rigid.MeanWmm);
        Assert.Equal(1000, flexible.ContactKn, 5);
        Assert.InRange(flexible.Residual, 0, 1e-7);
        var eccentric = Solve(Square(), moment: 100);
        Assert.Equal(100, Math.Abs(eccentric.Nodes.Sum(p => p.X * p.AppliedKn)), 4);
        Assert.Equal(100, Math.Abs(eccentric.Nodes.Where(p => p.Area > 0).Sum(p => p.X * p.ReactionKn)), 4);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Neighbors_AppliedExactlyOnce(double level)
    {
        var reference = Solve(Square());
        var r = Solve(Square(), level);
        Assert.Equal(level == 0 ? 1500 : 1000, r.AppliedKn, 5);
        Assert.Equal(1000, r.ContactKn, 5);
        Assert.Equal(level != 0, r.Nodes.Any(t => t.BackgroundMm > 0));
        Assert.True(r.MeanWmm > reference.MeanWmm);
        Assert.True(r.TiltX > 0);
        Assert.True(r.Balance < 1e-7);
    }

    [Fact]
    public void Ring_HoleHasSoilOnly()
    {
        var f = Square();
        f.ContourJson = "[[-1,-1],[1,-1],[1,1],[-1,1]]";
        f.ParamsJson = JsonSerializer.Serialize(new
        {
            sldMesh = new CSground.Formats.Sld.SldMesh([],
            [[new(-.4, -.4), new(.4, -.4), new(.4, .4), new(-.4, .4)]])
        });
        var r = Solve(f);
        Assert.Equal(4 - .64, r.Nodes.Sum(n => n.Area), 6);
        Assert.Contains(r.Nodes, n => Math.Abs(n.X) < .3 && Math.Abs(n.Y) < .3 && n.Area == 0 && n.Wmm > 0);
    }
}
