using CSground.Geometry;
using CSground.Domain;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

public class TerrainTests
{
    static SurveyTerrainResult Confirmed(SurveyLabel[] labels, DxfCoordTransform transform, double units)
    {
        var preview = SurveyTerrainBuilder.Build(labels, transform, units);
        return preview.WithCoverage(preview.Candidates.Select(SurveyFace.From));
    }

    [Fact]
    public void InteriorHoleSurvivesJsonAndDoesNotFillNaturalOrWorkingHeight()
    {
        var labels = (from x in Enumerable.Range(0, 5)
                      from y in Enumerable.Range(0, 5) select Mark(x, y, "10")).ToArray();
        var survey = new SurveyDrawing("test", 1, labels) { Registration = Identity };
        var preview = SurveyTerrainBuilder.Build(survey);
        Assert.Null(preview.Mesh);
        Assert.Equal(32, preview.Candidates.Count);
        var faces = preview.Candidates.Select(SurveyFace.From).ToArray();
        var design = preview.WithCoverage(faces).Mesh;
        var center = new Point2d(2, 2);
        survey = survey with { CoverageV1 = faces.Where(f => f.A != center && f.B != center && f.C != center).ToArray() };
        var json = System.Text.Json.JsonSerializer.Serialize(survey);
        var restored = System.Text.Json.JsonSerializer.Deserialize<SurveyDrawing>(json)!;
        var natural = SurveyTerrainBuilder.Build(restored).Mesh;
        var terrain = new SiteTerrain(natural, design);
        Assert.Null(terrain.Sample(2.1, 2.1).WorkingHeight);
        Assert.Equal(0d, terrain.Sample(0.5, 0.5).WorkingHeight);
        var vertex = new StructureVertex { X = 2.1, Y = 2.1 };
        Assert.Equal(1, SurveyTerrainBuilder.FillMissing([vertex], natural, design));
        Assert.Null(vertex.Black);
        Assert.Equal(10d, vertex.Red);
        Assert.Null(SurveyTerrainBuilder.Build(restored with { Registration = new(100, 0, 1, 0) }).Mesh);
    }

    static SurveyLabel Mark(double x, double y, string value) => new("MTEXT", "A", x, y, 999, value);
    static readonly DxfCoordTransform Identity = new(0, 0, 1, 0);
    static readonly SurveyLabel[] Plane = [Mark(0, 0, "10"), Mark(4, 0, "14"), Mark(0, 4, "10")];

    [Fact]
    public void FillMissingRespectsRoleManualValuesAndCoverage()
    {
        var natural = Confirmed(Plane, Identity, 1).Mesh;
        var design = Confirmed(Plane.Select(t => t with { Text = "12" }).ToArray(), Identity, 1).Mesh;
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
        var result = Confirmed(Plane, new(100, 200, 2, 90), 0.5);
        var mesh = Assert.IsType<SurfaceMesh>(result.Mesh);
        Assert.Equal(11, mesh.TrySampleElevation(99, 201)!.Value, 8);
        Assert.Null(mesh.TrySampleElevation(101, 201));
    }

    [Fact]
    public void OnlyCommonCoverageHasWorkingHeights()
    {
        var natural = Confirmed(Plane, Identity, 1).Mesh;
        var design = Confirmed(Plane.Select(t => t with { Text = "12,0" }).ToArray(), Identity, 1).Mesh;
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
        Assert.Empty(result.Candidates);
        Assert.Null(result.Mesh);
        Assert.Contains(result.Issues, i => i.Kind == SurveyIssueKind.Duplicate && i.Index == 3 && i.FirstIndex == 0);
        Assert.Contains(result.Issues, i => i.Kind == SurveyIssueKind.Conflict && i.Index == 4 && i.FirstIndex == 1);
    }

    [Fact]
    public void RepeatedAndNonNumericLabelsDoNotCreateVertices()
    {
        var result = Confirmed([.. Plane, Plane[0], Mark(10, 10, "A")], Identity, 1);
        Assert.Single(result.Mesh!.Triangles);
        Assert.Equal(2, result.Issues.Count);
        Assert.Null(result.Mesh.TrySampleElevation(10, 10));
    }

    [Fact]
    public void RejectsDegenerateGeometryAndUnknownScale()
    {
        Assert.Empty(SurveyTerrainBuilder.Build([Plane[0], Plane[1], Mark(5, 0, "1")], Identity, 1).Candidates);
        Assert.Throws<ArgumentOutOfRangeException>(() => SurveyTerrainBuilder.Build(Plane, Identity, 0));
    }
}
