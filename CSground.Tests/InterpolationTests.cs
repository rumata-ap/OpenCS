using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using Xunit;

namespace CSground.Tests;

public class InterpolationTests
{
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
}
