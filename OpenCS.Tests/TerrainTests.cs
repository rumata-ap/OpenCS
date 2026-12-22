using CSground.Geometry;
using CSground.Domain;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

public class TerrainTests
{
    static SurveyLabel Mark(double x, double y, string value) => new("MTEXT", "A", x, y, 999, value);
    static readonly DxfCoordTransform Identity = new(0, 0, 1, 0);
    static readonly SurveyLabel[] Plane = [Mark(0, 0, "10"), Mark(4, 0, "14"), Mark(0, 4, "10")];

    [Fact]
    public void FillMissingRespectsRoleManualValuesAndCoverage()
    {
        var natural = SurveyTerrainBuilder.Build(Plane, Identity, 1).Mesh;
        var design = SurveyTerrainBuilder.Build(Plane.Select(t => t with { Text = "12" }).ToArray(), Identity, 1).Mesh;
        StructureVertex[] vertices = [new() { X = 1, Y = 1 }, new() { X = 2, Y = 1, Black = 0, Red = 8 },
            new() { X = 5, Y = 5 }];
        Assert.Equal(1, SurveyTerrainBuilder.FillMissing(vertices, natural, null));
        Assert.Equal(11d, vertices[0].Black);
        Assert.Null(vertices[0].Red);
        Assert.Equal(1, SurveyTerrainBuilder.FillMissing(vertices, natural, design));
        Assert.Equal(12d, vertices[0].Red);
        Assert.Equal(0d, vertices[1].Black);
        Assert.Equal(8d, vertices[1].Red);
        Assert.Null(vertices[2].Black);
        Assert.Null(vertices[2].Red);
    }

    [Fact]
    public void RegistrationIsIndependentOfHeightAndInsertionZ()
    {
        var result = SurveyTerrainBuilder.Build(Plane, new(100, 200, 2, 90), 0.5);
        var mesh = Assert.IsType<SurfaceMesh>(result.Mesh);
        Assert.Equal(11, mesh.TrySampleElevation(99, 201)!.Value, 8);
        Assert.Null(mesh.TrySampleElevation(101, 201));
    }

    [Fact]
    public void OnlyCommonCoverageHasWorkingHeights()
    {
        var natural = SurveyTerrainBuilder.Build(Plane, Identity, 1).Mesh;
        var design = SurveyTerrainBuilder.Build(Plane.Select(t => t with { Text = "12,0" }).ToArray(), Identity, 1).Mesh;
        var terrain = new SiteTerrain(natural, design);
        Assert.Equal(1d, terrain.Sample(1, 1).WorkingHeight);
        Assert.Equal(-1d, terrain.Sample(3, 0).WorkingHeight);
        Assert.Equal(0d, terrain.Sample(2, 0).WorkingHeight);
        Assert.Null(terrain.Sample(5, 5).WorkingHeight);
        Assert.Null(new SiteTerrain(null, design).Sample(1, 1).WorkingHeight);
        Assert.Null(new SiteTerrain(natural, null).Sample(1, 1).WorkingHeight);
    }

    [Fact]
    public void ConflictsBlockTriangulationAndKeepSourceIndices()
    {
        var result = SurveyTerrainBuilder.Build([.. Plane, Mark(0, 0, "10"), Mark(4, 0, "15")], Identity, 1);
        Assert.Null(result.Mesh);
        Assert.Contains(result.Issues, i => i.Kind == SurveyIssueKind.Duplicate && i.Index == 3 && i.FirstIndex == 0);
        Assert.Contains(result.Issues, i => i.Kind == SurveyIssueKind.Conflict && i.Index == 4 && i.FirstIndex == 1);
    }

    [Fact]
    public void RepeatedAndNonNumericLabelsDoNotCreateVertices()
    {
        var result = SurveyTerrainBuilder.Build([.. Plane, Plane[0], Mark(10, 10, "A")], Identity, 1);
        Assert.Single(result.Mesh!.Triangles);
        Assert.Equal(2, result.Issues.Count);
        Assert.Null(result.Mesh.TrySampleElevation(10, 10));
    }

    [Fact]
    public void RejectsDegenerateGeometryAndUnknownScale()
    {
        Assert.Null(SurveyTerrainBuilder.Build([Plane[0], Plane[1], Mark(5, 0, "1")], Identity, 1).Mesh);
        Assert.Throws<ArgumentOutOfRangeException>(() => SurveyTerrainBuilder.Build(Plane, Identity, 0));
    }
}
