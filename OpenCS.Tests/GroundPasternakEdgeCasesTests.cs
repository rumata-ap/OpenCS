using System.Text.Json;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Проверка численной надёжности расчёта Пастернака на собственных CSgeometry и CDT.</summary>
public sealed class GroundPasternakEdgeCasesTests
{
    static VirtualBorehole Column(double x, double y) => new()
    {
        ZTop = 3,
        Layers =
        [
            new VirtualLayer
            {
                Name = "", Color = "", IgeId = 1, DepthFrom = 0, DepthTo = 50, AbsTop = 3, AbsBot = -47,
                Props = new() { ["E"] = 20, ["Nu"] = .3, ["RoII"] = 18 }
            }
        ]
    };

    [Fact]
    public void LargeGeodeticCoordinates_MatchOriginSolution()
    {
        const double ox = 500_000.0;
        const double oy = 4_200_000.0;

        PasternakReport RunAt(double cx, double cy)
        {
            var f = new GroundFoundation { Id = 1, Fl = 0, B = 2, L = 2, X = cx, Y = cy };
            var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
                new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
                new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 1000, My = 300, InFoot = true }] },
                new Dictionary<int, List<GroundPile>>());
            var settings = new Sp22Options(2, Grid: 10, Pasternak: new(10000, 10000, null, .2, .3, 6));
            return PasternakAnalysis.Run(f, site, settings, null, Column).Coupled!;
        }

        var origin = RunAt(0, 0);
        var shifted = RunAt(ox, oy);

        Assert.Equal(origin.MeanWmm, shifted.MeanWmm, 6);
        Assert.Equal(origin.TiltX, shifted.TiltX, 6);
        Assert.Equal(origin.ContactKn, shifted.ContactKn, 5);
        Assert.InRange(shifted.Balance, 0, 1e-10);
        Assert.InRange(shifted.MomentBalance, 0, 1e-10);
    }

    [Fact]
    public void NonConvexLPlateWithHole_ConservesAreaAndEquilibrium()
    {
        // L-плита [0..4]x[0..4] \ [2..4]x[2..4] (S = 12) с отверстием [0.5..1.5]x[0.5..1.5] (S = 1) => 11 м²
        var f = new GroundFoundation
        {
            Id = 1, Fl = 0, B = 4, L = 4, X = 2, Y = 2,
            ContourJson = "[[0,0],[4,0],[4,2],[2,2],[2,4],[0,4]]",
            ParamsJson = JsonSerializer.Serialize(new
            {
                sldMesh = new SldMesh([], [[new(0.5, 0.5), new(1.5, 0.5), new(1.5, 1.5), new(0.5, 1.5)]])
            })
        };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 1100, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var settings = new Sp22Options(2, Grid: 12, Pasternak: new(10000, 10000, null, .2, .3, 6));
        var r = PasternakAnalysis.Run(f, site, settings, null, Column).Coupled!;

        Assert.Equal(11.0, r.Nodes.Sum(n => n.Area), 6);
        Assert.Equal(1100.0, r.ContactKn, 5);
        Assert.InRange(r.Balance, 0, 1e-10);
        Assert.Contains(r.Nodes, n => Math.Abs(n.X - 1.0) < 0.3 && Math.Abs(n.Y - 1.0) < 0.3 && n.Area == 0);
    }

    [Fact]
    public void BuildPlateOnly_WithHole_CutsHoleOutCompletely()
    {
        Point2d[] outer = [new(0, 0), new(4, 0), new(4, 4), new(0, 4)];
        Point2d[][] holes = [[new(1, 1), new(3, 1), new(3, 3), new(1, 3)]];
        var plate = PasternakMesh.PolygonOf(outer, holes);
        var (nodes, cells) = PasternakMesh.BuildPlateOnly(plate, 0.5);

        Assert.All(cells, c => Assert.True(c.Plate));
        double area = 0;
        foreach (var (a, b, c, _) in cells)
        {
            double cx = (nodes[a][0] + nodes[b][0] + nodes[c][0]) / 3.0;
            double cy = (nodes[a][1] + nodes[b][1] + nodes[c][1]) / 3.0;
            Assert.False(cx > 1.01 && cx < 2.99 && cy > 1.01 && cy < 2.99);
            area += 0.5 * Math.Abs(
                (nodes[b][0] - nodes[a][0]) * (nodes[c][1] - nodes[a][1]) -
                (nodes[b][1] - nodes[a][1]) * (nodes[c][0] - nodes[a][0]));
        }
        Assert.Equal(12.0, area, 6);
    }

    [Fact]
    public void SmallFooting_0_5m_WithRotation_MaintainsBalance()
    {
        var f = new GroundFoundation { Id = 1, Fl = 0, B = 0.5, L = 0.5, X = 10, Y = -20, AlfaDeg = 35 };
        var site = SiteLoadFieldBuilder.BuildSite(new(), [new() { Id = 1 }],
            new Dictionary<int, List<GroundFoundation>> { [1] = [f] },
            new Dictionary<int, List<GroundFoundationLoad>> { [1] = [new() { N = 100, My = 10, InFoot = true }] },
            new Dictionary<int, List<GroundPile>>());
        var settings = new Sp22Options(2, Grid: 8, Pasternak: new(10000, 10000, null, .2, .3, 6));
        var r = PasternakAnalysis.Run(f, site, settings, null, Column).Coupled!;

        Assert.Equal(0.25, r.Nodes.Sum(n => n.Area), 6);
        Assert.Equal(100.0, r.ContactKn, 5);
        Assert.InRange(r.Balance, 0, 1e-10);
    }
}
