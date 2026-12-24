using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using Xunit;

namespace CSground.Tests;

public class InterpolationTests
{
    [Theory]
    [InlineData(GroundInterpStrategy.S2Boundary, GroundInterpStrategy.S2)]
    [InlineData(GroundInterpStrategy.S3Boundary, GroundInterpStrategy.S3)]
    public void BoundaryProfile_UsesNearestPointWithoutMovingQuery(GroundInterpStrategy strategy, GroundInterpStrategy original)
    {
        var (iges, bores) = CreateTwoBores();
        var line = BoreholeMapper.Map(bores, iges);
        var along = new InterpolationSettings(strategy).Prepare(line);
        Assert.Equal(along(4, 0).ZTop, along(4, -100).ZTop);
        bores.Add(new GroundBore { Id = 3, X = 0, Y = 10, ZTop = 101, Wl = 98, Layers = bores[0].Layers });
        var mapped = BoreholeMapper.Map(bores, iges);
        var extend = new InterpolationSettings(strategy).Prepare(mapped);
        var normal = new InterpolationSettings(original).Prepare(mapped);
        foreach (var (x, y, u, v) in new[] { (2, 2, 2, 2), (7, 9, 4, 6), (0, 0, 0, 0), (12, -3, 10, 0) })
        {
            var actual = extend(x, y);
            var expected = normal(u, v);
            Assert.Equal((x * 1d, y * 1d), (actual.X, actual.Y));
            Assert.Equal(expected.ZTop, actual.ZTop);
            Assert.Equal(expected.Wl, actual.Wl);
            Assert.Equal(expected.Layers.Select(l => (l.IgeId, l.AbsTop, l.AbsBot)),
                         actual.Layers.Select(l => (l.IgeId, l.AbsTop, l.AbsBot)));
        }
    }

    [Fact]
    public void Extrapolation_ChecksCenterAndRotatedFootprintAgainstLoggedBores()
    {
        GroundBore Log(double x, double y) => new()
        {
            X = x, Y = y, Layers = [new() { IgeId = 1, DepthTo = 10 }]
        };
        GroundBore[] bores = [Log(0, 0), Log(10, 0), Log(0, 10), Log(10, 10), new() { X = 15, Y = 5 }];
        var f = new GroundFoundation { X = 9, Y = 5, B = 2, L = 4 };
        Assert.Equal((0d, 0d), FoundationCentroid.Extrapolation(f, bores)!.Value);
        f.AlfaDeg = 90;
        Assert.Equal((0d, 1d), FoundationCentroid.Extrapolation(f, bores)!.Value);
        f.X = 13;
        Assert.Equal((3d, 5d), FoundationCentroid.Extrapolation(f, bores)!.Value);
        f.ContourJson = "[[8,8],[12,8],[12,12],[8,12]]";
        var atCorner = FoundationCentroid.Extrapolation(f, bores)!.Value;
        Assert.Equal(0, atCorner.Center);
        Assert.Equal(Math.Sqrt(8), atCorner.Extent, 8);
        Assert.Null(FoundationCentroid.Extrapolation(f, [Log(0, 0), Log(2, 0), Log(3, 0)]));
    }

    static (List<GroundIge>, List<GroundBore>) CreateTwoBores()
    {
        var iges = new List<GroundIge>
        {
            new() { Id = 1, Num = 1, Code = "ИГЭ-1", RoII = 18, E = 12, Color = "#C2B280" },
            new() { Id = 2, Num = 2, Code = "ИГЭ-2", RoII = 19, E = 22, Color = "#8B7355" }
        };
        var bores = new List<GroundBore>
        {
            new()
            {
                Id = 1, Name = "Скв.1", X = 0, Y = 0, ZTop = 100, Wl = 97,
                Layers =
                [
                    new() { SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = 4 },
                    new() { SortOrder = 1, IgeId = 2, DepthFrom = 4, DepthTo = 10 }
                ]
            },
            new()
            {
                Id = 2, Name = "Скв.2", X = 10, Y = 0, ZTop = 102, Wl = 99,
                Layers =
                [
                    new() { SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = 6 },
                    new() { SortOrder = 1, IgeId = 2, DepthFrom = 6, DepthTo = 12 }
                ]
            }
        };
        return (iges, bores);
    }

    [Fact]
    public void S2_AlternativeMiddleIges_ShareBoundariesAndPreserveThickness()
    {
        var (iges, bores) = CreateTwoBores();
        iges.Add(new GroundIge { Id = 3, Num = 3 });
        iges.Add(new GroundIge { Id = 4, Num = 4 });
        bores[0].Layers[1].IgeId = 4;
        foreach (var b in bores)
        {
            var start = b.Layers[1].DepthTo;
            b.Layers.Add(new GroundBoreLayer { SortOrder = 2, IgeId = 3, DepthFrom = start, DepthTo = start + 7 });
        }

        var mapped = BoreholeMapper.Map(bores, iges);
        var layers = InterpolateS2.Evaluate(mapped, 5, 0).Layers;
        Assert.Equal(new[] { 1, 2, 4, 3 }, layers.Select(l => l.IgeId));
        Assert.Equal(new[] { 5d, 8d, 11d, 18d }, layers.Select(l => l.DepthTo));
        for (int i = 1; i < layers.Count; i++)
        {
            Assert.Equal(layers[i - 1].AbsBot, layers[i].AbsTop);
            Assert.Equal(layers[i - 1].DepthTo, layers[i].DepthFrom);
        }
        Assert.Equal(new[] { 1, 4, 3 }, InterpolateS2.Evaluate(mapped, 0, 0).Layers.Select(l => l.IgeId));
    }

    [Fact]
    public void S2_Midpoint_AveragesTopWlAndLayerThickness()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS2.Evaluate(mapped, 5.0, 0.0, power: 2.0);
        Assert.Equal(101.0, vb.ZTop, 4);
        Assert.Equal(98.0, vb.Wl!.Value, 4);
        Assert.Equal(2, vb.Layers.Count);
        Assert.Equal(5.0, vb.Layers[0].Thickness, 4);
    }

    [Fact]
    public void S2_DuplicateIgeInSingleBore_DoesNotThrow()
    {
        var (iges, bores) = CreateTwoBores();
        bores[0].Layers.Add(new GroundBoreLayer { SortOrder = 2, IgeId = 1, DepthFrom = 10, DepthTo = 12 });
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS2.Evaluate(mapped, 5.0, 0.0, power: 2.0);
        Assert.NotEmpty(vb.Layers);
    }

    [Fact]
    public void S3_ExactBoreholePoint_MatchesSourceBoreholeAndWl()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS3.Evaluate(mapped, 0.0, 0.0, power: 2.0, dz: 0.2);
        Assert.Equal(100.0, vb.ZTop, 4);
        Assert.Equal(97.0, vb.Wl!.Value, 4);
        Assert.NotEmpty(vb.Layers);
        Assert.Equal(1, vb.Layers[0].IgeId);
    }

    [Fact]
    public void S3_Midpoint_InterpolatesWl()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var vb = InterpolateS3.Evaluate(mapped, 5.0, 0.0, power: 2.0, dz: 0.2);
        Assert.Equal(98.0, vb.Wl!.Value, 4);
    }

    [Fact]
    public void BatchInterpolator_UsesPolygonCentroidWhenContourPresent()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var foundations = new List<GroundFoundation>
        {
            new() { Id = 1, Num = 1, Name = "Ф-1", ContourJson = "[[0,0],[10,0],[10,4],[0,4]]" }
        };
        var results = BatchInterpolator.EvaluateFoundations(mapped, foundations, new InterpolationSettings(GroundInterpStrategy.S2, 2.0, 0.1));
        Assert.Single(results);
        Assert.Equal(5.0, results[0].CentroidX, 4);
        Assert.Equal(2.0, results[0].CentroidY, 4);
        Assert.Equal(101.0, results[0].Borehole.ZTop, 4);
    }

    [Fact]
    public void SectionBuilder_TwoPointLine_SamplesStationsAndProjectsBores()
    {
        var (iges, bores) = CreateTwoBores();
        var mapped = BoreholeMapper.Map(bores, iges);
        var profile = SectionBuilder.BuildPolyline(
            mapped,
            [new Point2d(0, 0), new Point2d(10, 0)],
            stepM: 2.5,
            new InterpolationSettings(GroundInterpStrategy.S2, 2.0, 0.1));
        Assert.Equal(5, profile.Stations.Count);
        Assert.Equal(0.0, profile.Stations[0].Distance, 4);
        Assert.Equal(10.0, profile.Stations[^1].Distance, 4);
        Assert.Equal(2, profile.ProjectedBores.Count);
        Assert.Equal(0.0, profile.ProjectedBores[0].OffsetM, 4);
    }

    [Fact]
    public void S2_And_S3_WithEmptyLayerBoreholes_HaveNoGapsAndStartAtZTop()
    {
        var (iges, bores) = CreateTwoBores();
        // Добавляем пустые скважины без слоёв (аналог импорта из DXF/CSV до заполнения геологии).
        bores.Add(new GroundBore { Id = 3, Name = "Скв.10", X = 5, Y = 1, ZTop = 101.5, Wl = 98.5, Layers = [] });
        bores.Add(new GroundBore { Id = 4, Name = "Скв.11", X = 6, Y = -1, ZTop = 100.5, Wl = 97.5, Layers = [] });
        var mapped = BoreholeMapper.Map(bores, iges);

        var vbS2 = InterpolateS2.Evaluate(mapped, 5.0, 0.0, power: 2.0);
        Assert.Equal(2, vbS2.Layers.Count);
        Assert.Equal(vbS2.ZTop, vbS2.Layers[0].AbsTop, 3);
        Assert.Equal(0.0, vbS2.Layers[0].DepthFrom, 3);
        Assert.True(Math.Abs(vbS2.Layers[0].AbsBot - vbS2.Layers[1].AbsTop) < 0.05);

        var vbS3 = InterpolateS3.Evaluate(mapped, 5.0, 0.0, power: 2.0, dz: 0.2);
        Assert.NotEmpty(vbS3.Layers);
        Assert.Equal(vbS3.ZTop, vbS3.Layers[0].AbsTop, 3);
        for (var i = 0; i < vbS3.Layers.Count - 1; i++)
            Assert.True(Math.Abs(vbS3.Layers[i].AbsBot - vbS3.Layers[i + 1].AbsTop) < 0.25);

        // В точке самой пустой скважины геология также должна интерполироваться по скважинам со слоями.
        var vbOnEmpty = InterpolateS3.Evaluate(mapped, 5.0, 1.0, power: 2.0, dz: 0.2);
        Assert.Equal(101.5, vbOnEmpty.ZTop, 3);
        Assert.Equal(98.5, vbOnEmpty.Wl!.Value, 3);
        Assert.NotEmpty(vbOnEmpty.Layers);
    }
}
