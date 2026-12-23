using CSground.Geometry;
using CSground.Domain;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using Xunit;

namespace OpenCS.Tests;

public class TerrainTests
{
    [Fact]
    public void PlanningPairsIgnoreLegendAndAmbiguousColumn()
    {
        SurveyLabel[] labels = [Mark(0, 10, "163,42"), Mark(0, 11, "163.28"),
            Mark(1, 0, "163.34"), Mark(1, 1.01, "163.34"),
            Mark(2, 1, "162.00"), Mark(2, 0, "163.00"),
            Mark(3, 0, "163.87"), Mark(3, 1.13, "163.60"),
            Mark(4, 0, "161.00"), Mark(4, 1, "162.00"), Mark(4, 2, "163.00")];
        var pairs = SurveyPlanning.Pairs(labels);
        Assert.Equal(3, pairs.Count);
        Assert.Equal(0, pairs[1]);
        Assert.Equal(2, pairs[3]);
        Assert.Equal(5, pairs[4]);
        var preview = SurveyTerrainBuilder.Build(pairs.Keys.Select(i => labels[i]).ToArray(), Identity, 1);
        Assert.Null(preview.Mesh);
        Assert.Equal(163.28, preview.WithCoverage(preview.Candidates.Select(SurveyFace.From)).Mesh!.TrySampleElevation(0, 11));
    }

    [Fact]
    public void CommonSurveyUsesRegisteredNaturalXYAndRejectsOutlier()
    {
        SurveyLabel[] labels = [Mark(0, 0, "10"), Mark(3, 0, "11"), Mark(0, 4, "12"),
            Mark(3, 4, "13"), Mark(2, 2, "14"), Mark(1, 1, "15"), Mark(2, 3, "15")];
        var natural = new SurveyDrawing("ref", 0.001, labels) { Registration = new(50, -10, 2, 90) };
        var source = labels.Select(l => l with { X = l.X + 20 }).ToArray();
        source[4] = Mark(900, 0, "14");
        var match = SurveyPlanning.Match(source, natural)!.Value;
        Assert.Equal(4, match.Matches);
        Assert.Equal(5, match.Total);
        Assert.Equal(0, match.Rms, 8);
        var point = match.Transform.ToSite(23, 4);
        Assert.Equal(42, point.X, 8);
        Assert.Equal(-4, point.Y, 8);
        Assert.Null(SurveyPlanning.Match(source.Take(3), natural));
        Assert.Null(SurveyPlanning.Match(source, natural with { Registration = null }));
    }

    [Fact]
    public void CommonSurveyDeduplicatesCopiedLayersAndFallsBackToBestLayer()
    {
        SurveyLabel[] naturalMarks =
        [
            Mark(0, 0, "161.10"), Mark(10, 0, "162.20"), Mark(0, 10, "163.30"),
            Mark(10, 10, "164.40"), Mark(5, 5, "165.50"), Mark(7, 3, "166.60")
        ];
        var natural = new SurveyDrawing("nat", 1, naturalMarks) { Registration = new(100, 200, 1, 0) };

        // Все 6 отметок продублированы между PDF _Текст и OPENCS_TERRAIN_MARKS с совпадающими (X, Y, Z)
        var pdfLayer = naturalMarks.Select(l => l with { Layer = "PDF _Текст", X = l.X + 10, Y = l.Y - 5 }).ToArray();
        var copiedLayer = pdfLayer.Select(l => l with { Layer = "OPENCS_TERRAIN_MARKS" }).ToArray();
        var matchAll = SurveyPlanning.Match(pdfLayer.Concat(copiedLayer), natural)!.Value;
        Assert.Equal(6, matchAll.Matches);
        Assert.Equal(6, matchAll.Total);
        Assert.Equal(0, matchAll.Rms, 8);
        var pt = matchAll.Transform.ToSite(10, -5);
        Assert.Equal(100, pt.X, 8);
        Assert.Equal(200, pt.Y, 8);

        // Если на втором слое копии сдвинуты сверх допуска, fallback по лучшему отдельному слою всё равно находит 6/6
        var shiftedLayer = pdfLayer.Select(l => l with { Layer = "OPENCS_TERRAIN_MARKS", X = l.X + 0.5 }).ToArray();
        var matchShifted = SurveyPlanning.Match(pdfLayer.Concat(shiftedLayer), natural)!.Value;
        Assert.Equal(6, matchShifted.Matches);
        Assert.Equal(6, matchShifted.Total);
        Assert.Equal(0, matchShifted.Rms, 8);

        // Две реально разные точки с одинаковой высотой на одном слое по-прежнему отсеиваются как неоднозначные
        var ambiguous = naturalMarks.Take(4).Select(l => l with { Text = "161.10" }).ToArray();
        Assert.Null(SurveyPlanning.Match(ambiguous, natural));
    }

    [Fact]
    public void DxfSnapshotPreservesInsertionHeightSeparately()
    {
        var doc = new netDxf.DxfDocument();
        doc.Entities.Add(new netDxf.Entities.Text("163,45", new netDxf.Vector3(1, 2, 999), 1));
        var snapshot = DxfSnapshotReader.Read(doc, CScore.Import.Cad.CadArcDiscretization.Fixed(16), 0.001, "a.dxf");
        var label = Assert.Single(DwgSurveyReader.FromSnapshot(snapshot).Labels);
        Assert.Equal(999, label.InsertionZ);
        Assert.Equal(163.45, label.Elevation);
        Assert.Equal(1, label.SourceId);
    }

    [Fact]
    public void ContoursNeedDatumAndRespectEdgesAfterJson()
    {
        OpenCS.Services.Pdf.PdfSegment[] lines = [new("L", 0, 0, 10, 0), new("L", 10, 0, 20, 1)];
        SurveyLabel[] text = [Mark(4, 0.1, "10"), Mark(12, 0.2, "10")];
        Assert.Null(Assert.Single(SurveyContours.Recognize(lines, text, null, null, 1)).Elevation);
        var path = Assert.Single(SurveyContours.Recognize(lines, text, null, 163, 1));
        Assert.Equal(163.10, path.Elevation);
        Assert.Equal(3, path.Path!.Length);
        var survey = new SurveyDrawing("test", 1, [path, Mark(5, 1, "164"), Mark(5, -1, "162")])
            { Registration = Identity };
        var json = System.Text.Json.JsonSerializer.Serialize(survey);
        var result = SurveyTerrainBuilder.Build(System.Text.Json.JsonSerializer.Deserialize<SurveyDrawing>(json)!);
        Assert.Null(result.Mesh);
        Assert.Contains(result.Candidates, t => new[] { t.A, t.B, t.C }.Contains(new Point2d(0, 0))
            && new[] { t.A, t.B, t.C }.Contains(new Point2d(10, 0)));
        Assert.Equal(163.10, result.WithCoverage(result.Candidates.Select(SurveyFace.From)).Mesh!.TrySampleElevation(5, 0));
        Assert.Empty(SurveyTerrainBuilder.Build([.. survey.Labels, Mark(5, 0, "164")], Identity, 1).Candidates);
        Assert.Null(Assert.Single(SurveyContours.Recognize(lines, [.. text, Mark(3, 0.1, "20")], null, 163, 1)).Level);
    }

    [Fact]
    public void PdfThickStrokeBecomesAxisAndRotatedTextRequiresParallelLine()
    {
        OpenCS.Services.Pdf.PdfSegment[] lines = [new("L", 10, 0, 10, 2), new("L", 10, 2, 0, 0),
            new("L", 0, 0, 10, 0), new("L", 10, 2, 0, 0), new("L", 0, 0, 0, 2), new("L", 0, 2, 10, 2)];
        var mark = Mark(3, 2, "164.00") with { SourceId = 1 };
        var run = new OpenCS.Services.Pdf.PdfTextRun(1, "A", mark.Text, 3, 2, 9, 2);
        var path = Assert.Single(SurveyContours.Recognize(lines, [mark], [run], null, 0));
        Assert.Equal(164, path.Level);
        Assert.All(path.Path!, p => Assert.Equal(1, p.Y));
        Assert.Null(Assert.Single(SurveyContours.Recognize(lines, [mark], [run with { EndX = 3, EndY = 8 }], null, 0)).Level);
    }

    [Fact]
    public void AdjacentContoursDoNotCompeteByDistanceToEnd()
    {
        OpenCS.Services.Pdf.PdfSegment[] lines = [new("L", 0, 10, 5, 10), new("L", 0, 0, 30, 0)];
        var mark = Mark(3, 5, "20") with { SourceId = 1 };
        var run = new OpenCS.Services.Pdf.PdfTextRun(1, "A", mark.Text, 3, 5, 11, 5);
        var found = SurveyContours.Recognize(lines, [mark], [run], 163, 11);
        Assert.Null(found[0].Level);
        Assert.Equal(163.20, found[1].Level);
        lines[0] = lines[0] with { X2 = 30 };
        Assert.All(SurveyContours.Recognize(lines, [mark], [run], 163, 11), l => Assert.Null(l.Level));
    }

    [Fact]
    public void RotatedContoursJoinAtRoundingGapAndBlockConflictingHeights()
    {
        var a = Mark(0, 0, "50") with { Path = [new(0, 0), new(10, 0)], Level = 163.5 };
        var b = Mark(10, 0, "50") with { Path = [new(10, -0.0000004), new(10, 20)], Level = 163.5 };
        var tr = new DxfCoordTransform(97.58, 59, 0.176, -0.001);
        Assert.Single(SurveyTerrainBuilder.Build([a, b], tr, 1).Candidates);
        var conflict = SurveyTerrainBuilder.Build([a, b with { Level = 164 }], tr, 1);
        Assert.Empty(conflict.Candidates);
        Assert.Equal(SurveyIssueKind.Conflict, Assert.Single(conflict.Issues).Kind);
    }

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
