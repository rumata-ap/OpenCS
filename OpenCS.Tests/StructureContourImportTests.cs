using System.IO;
using System.Text;
using CScore.Import.Cad;
using CSground.Domain;
using CSground.Geometry;
using netDxf;
using netDxf.Entities;
using netDxf.Units;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using OpenCS.Services.Pdf;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class StructureContourImportTests
{
    static readonly DxfCoordTransform Identity = new(0, 0, 1, 0);

    static SurfaceMesh RectMesh(double x0, double y0, double x1, double y1, double z)
    {
        SurveyLabel[] labels =
        [
            new("TEXT", "H", x0, y0, 0, z.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("TEXT", "H", x1, y0, 0, z.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("TEXT", "H", x1, y1, 0, z.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("TEXT", "H", x0, y1, 0, z.ToString(System.Globalization.CultureInfo.InvariantCulture))
        ];
        var preview = SurveyTerrainBuilder.Build(labels, Identity, 1);
        return preview.WithCoverage(preview.Candidates.Select(SurveyFace.From)).Mesh!;
    }

    [Fact]
    public void StitchesLineSegmentsOnlyOnSelectedLayersAndRemovesCollinearVertices()
    {
        PdfSegment[] segs =
        [
            // Слой BLDG: прямоугольник 20x10 с лишней коллинеарной точкой (10, 0) на нижней стороне
            new("BLDG", 0, 0, 10, 0),
            new("BLDG", 10, 0, 20, 0),
            new("BLDG", 20, 0, 20, 10),
            new("BLDG", 20, 10, 0, 10),
            new("BLDG", 0, 10, 0, 0),
            // Слой NOISE: другой прямоугольник, который не должен попасть в выборку
            new("NOISE", 100, 100, 120, 100),
            new("NOISE", 120, 100, 120, 120),
            new("NOISE", 120, 120, 100, 120),
            new("NOISE", 100, 120, 100, 100),
        ];
        var drawing = new SurveyDrawing("plan.dwg", 1.0, []) { CadLines = segs };
        var source = GroundStructureCadImport.FromSurvey(drawing)!;

        Assert.Equal(2, source.Layers.Count);
        var res = GroundStructureCadImport.Extract(source, ["BLDG"], Identity);
        var cand = Assert.Single(res.Candidates);
        Assert.Equal("BLDG", cand.Layer);
        Assert.Equal(200.0, cand.AreaM2, 6);
        Assert.Equal(4, cand.Outer.Count);
        Assert.Empty(cand.Holes);
    }

    [Fact]
    public void ReadsClosedPolylineCircleAndAutoNameFromDxf()
    {
        string path = Path.Combine(Path.GetTempPath(), $"struct_{Guid.NewGuid():N}.dxf");
        try
        {
            var doc = new DxfDocument();
            doc.DrawingVariables.InsUnits = DrawingUnits.Millimeters;
            var poly = new Polyline2D([
                new Vector2(0, 0), new Vector2(20000, 0), new Vector2(20000, 10000), new Vector2(0, 10000)
            ], true);
            poly.Layer = new netDxf.Tables.Layer("CONTOUR");
            doc.Entities.Add(poly);

            var txt = new Text("Корпус ФОК", new Vector3(10000, 5000, 0), 500);
            txt.Layer = new netDxf.Tables.Layer("TEXTS");
            doc.Entities.Add(txt);

            var circle = new Circle(new Vector3(40000, 5000, 0), 5000);
            circle.Layer = new netDxf.Tables.Layer("CONTOUR");
            doc.Entities.Add(circle);

            // Маленький контур 0.5x0.5 м = 0.25 м² — должен быть отсеян по MinAreaM2 = 1.0
            var tiny = new Polyline2D([
                new Vector2(60000, 0), new Vector2(60500, 0), new Vector2(60500, 500), new Vector2(60000, 500)
            ], true);
            tiny.Layer = new netDxf.Tables.Layer("CONTOUR");
            doc.Entities.Add(tiny);

            doc.Save(path);

            var source = GroundStructureCadImport.FromDxf(path);
            Assert.Equal(0.001, source.MetersPerUnit);
            var presets = GroundStructureCadImport.BuildTransformPresets(null, null, null, source.MetersPerUnit);
            var tr = Assert.Single(presets).Transform;
            Assert.Equal(0.001, tr.Scale, 9);

            var res = GroundStructureCadImport.Extract(source, ["CONTOUR"], tr, new StructureContourOptions(MinAreaM2: 1.0));
            Assert.Equal(1, res.SkippedSmall);
            Assert.Equal(2, res.Candidates.Count);

            var rect = res.Candidates.Single(c => c.SuggestedName == "Корпус ФОК");
            Assert.Equal(200.0, rect.AreaM2, 4);
            Assert.Equal(4, rect.Outer.Count);

            var circ = res.Candidates.Single(c => c.SuggestedName != "Корпус ФОК");
            Assert.InRange(circ.AreaM2, Math.PI * 25 * 0.99, Math.PI * 25 * 1.001);
            Assert.InRange(circ.Outer.Count, 16, 72);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void NestsValidHolesAndRejectsOverlappingOrTouchingHoles()
    {
        var snap = new CadSnapshot { Source = "holes.dxf", MetersPerUnit = 1.0 };
        void AddRect(double x0, double y0, double x1, double y1) =>
            snap.Polygons.Add(new CadPolygon("S", [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)]));

        AddRect(0, 0, 40, 40);     // внешний 1600 м²
        AddRect(5, 5, 13, 13);     // валидное отверстие 64 м² (8x8)
        AddRect(10, 8, 16, 14);    // пересекается с первым отверстием (36 м²) -> должно быть отброшено
        AddRect(30, 0, 35, 5);     // касается нижней границы y=0 (25 м²) -> должно быть отброшено

        var source = GroundStructureCadImport.FromCadSnapshot(snap);
        var nested = GroundStructureCadImport.Extract(source, ["S"], Identity, new StructureContourOptions(NestHoles: true));
        var cand = Assert.Single(nested.Candidates);
        Assert.Single(cand.Holes);
        Assert.Equal(1600.0 - 64.0, cand.AreaM2, 6);
        Assert.Equal(2, cand.SkippedHoles);
        Assert.Equal(2, nested.SkippedInvalidHoles);
        Assert.NotEmpty(nested.Warnings);

        var verts = GroundStructureCadImport.ToVertices(cand, null, null, false, false).Vertices;
        var poly = StructureVertex.Boundary(verts);
        Assert.NotNull(poly);
        Assert.Equal(1536.0, poly!.Area, 6);

        // При отключении вложенности все 4 контура — самостоятельные
        var flat = GroundStructureCadImport.Extract(source, ["S"], Identity, new StructureContourOptions(NestHoles: false));
        Assert.Equal(4, flat.Candidates.Count);
        Assert.All(flat.Candidates, c => Assert.Empty(c.Holes));
    }

    [Fact]
    public void BuildTransformPresetsOrdersByPriority()
    {
        var site = new GroundSite { DxfOffsetX = 10, DxfOffsetY = 20, DxfScale = 2, DxfRotation = 15 };
        var nat = new SurveyDrawing("nat", 1, []) { Registration = new(1, 2, 0.5, 5) };
        var des = new SurveyDrawing("des", 1, []) { Registration = new(3, 4, 12.7, -0.1) };

        var all = GroundStructureCadImport.BuildTransformPresets(site, nat, des, 0.001);
        Assert.Equal(4, all.Count);
        Assert.Equal(StructureTransformPresetKind.DesignSurvey, all[0].Kind);
        Assert.Equal(12.7, all[0].Transform.Scale, 9);
        Assert.Equal(StructureTransformPresetKind.NaturalSurvey, all[1].Kind);
        Assert.Equal(StructureTransformPresetKind.SiteDxf, all[2].Kind);
        Assert.Equal(0.002, all[2].Transform.Scale, 9);
        Assert.Equal(10, all[2].Transform.OffsetX, 9);
        Assert.Equal(StructureTransformPresetKind.Identity, all[3].Kind);
        Assert.Equal(0.001, all[3].Transform.Scale, 9);

        var noDes = GroundStructureCadImport.BuildTransformPresets(site, nat, null, null);
        Assert.Equal(StructureTransformPresetKind.NaturalSurvey, noDes[0].Kind);
        Assert.Equal(2.0, noDes[1].Transform.Scale, 9);
    }

    [Fact]
    public void EvaluatesCoverageAndFillsVerticesWithoutFakeZeros()
    {
        var natural = RectMesh(0, 0, 50, 50, 163.0);
        var design = RectMesh(0, 0, 30, 50, 164.5);

        var snap = new CadSnapshot { Source = "cov.dxf", MetersPerUnit = 1.0 };
        snap.Polygons.Add(new CadPolygon("S", [new(5, 5), new(25, 5), new(25, 25), new(5, 25)]));     // Full (400)
        snap.Polygons.Add(new CadPolygon("S", [new(20, 5), new(40, 5), new(40, 20), new(20, 20)]));    // Partial (300)
        snap.Polygons.Add(new CadPolygon("S", [new(60, 60), new(70, 60), new(70, 70), new(60, 70)]));  // Outside (100)

        var source = GroundStructureCadImport.FromCadSnapshot(snap);
        var res = GroundStructureCadImport.Extract(source, ["S"], Identity, null, natural, design);
        Assert.Equal(3, res.Candidates.Count);

        var full = res.Candidates[0];
        Assert.Equal(StructureCoverageState.Full, full.Coverage);
        var fullVerts = GroundStructureCadImport.ToVertices(full, natural, design, true, true);
        Assert.Equal(8, fullVerts.FilledCount);
        Assert.Equal(0, fullVerts.MissingBlack);
        Assert.Equal(0, fullVerts.MissingRed);
        Assert.All(fullVerts.Vertices, v => { Assert.Equal(163.0, v.Black!.Value, 6); Assert.Equal(164.5, v.Red!.Value, 6); });

        var partial = res.Candidates[1];
        Assert.Equal(StructureCoverageState.Partial, partial.Coverage);
        var partialVerts = GroundStructureCadImport.ToVertices(partial, natural, design, true, true);
        Assert.Equal(6, partialVerts.FilledCount);
        Assert.Equal(0, partialVerts.MissingBlack);
        Assert.Equal(2, partialVerts.MissingRed);
        Assert.Equal(2, partialVerts.Vertices.Count(v => v.Red == null));

        var outside = res.Candidates[2];
        Assert.Equal(StructureCoverageState.Outside, outside.Coverage);
        var outVerts = GroundStructureCadImport.ToVertices(outside, natural, design, true, true);
        Assert.Equal(0, outVerts.FilledCount);
        Assert.Equal(4, outVerts.MissingBlack);
        Assert.Equal(4, outVerts.MissingRed);

        var noTerrain = GroundStructureCadImport.Extract(source, ["S"], Identity, null, null, null);
        Assert.All(noTerrain.Candidates, c => Assert.Equal(StructureCoverageState.NoTerrain, c.Coverage));
    }

    [Fact]
    public void ExtractsContourFromVectorPdfAndSurvivesDatabaseRoundTrip()
    {
        const string data = "/OC /L BDC 10 10 m 50 10 l 50 30 l 10 30 l h S " +
            "20 15 m 30 15 l 30 25 l 20 25 l h S " +
            "BT /F 10 Tf 40 20 Td (Building A) Tj ET EMC";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /Order [5 0 R] >> >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Properties << /L 5 0 R >> /Font << /F 6 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {data.Length} >>\nstream\n{data}\nendstream",
            "<< /Type /OCG /Name (Plan) >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        ];
        var pdf = new StringBuilder("%PDF-1.6\n");
        var offsets = new List<int>();
        foreach (var obj in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{obj}\nendobj\n");
        }
        int start = pdf.Length;
        pdf.Append("xref\n0 7\n0000000000 65535 f \n");
        foreach (int offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        var bytes = Encoding.ASCII.GetBytes(pdf.ToString());

        using var ms = new MemoryStream(bytes);
        var source = GroundStructureCadImport.FromPdf(ms, "site.pdf", 1);
        var natural = RectMesh(0, 0, 100, 100, 150.0);
        var design = RectMesh(0, 0, 100, 100, 151.5);

        var res = GroundStructureCadImport.Extract(source, ["Plan"], Identity, null, natural, design);
        var cand = Assert.Single(res.Candidates);
        Assert.Equal("Building A", cand.SuggestedName);
        Assert.Equal(40 * 20 - 10 * 10, cand.AreaM2, 6);
        Assert.Single(cand.Holes);
        Assert.Equal(StructureCoverageState.Full, cand.Coverage);

        var verts = GroundStructureCadImport.ToVertices(cand, natural, design, true, true);
        Assert.Equal(16, verts.FilledCount);

        string dbPath = Path.Combine(Path.GetTempPath(), $"struct_db_{Guid.NewGuid():N}.ocs");
        try
        {
            int siteId, structId;
            using (var db = new DatabaseService(dbPath))
            {
                siteId = new GroundProjectService(db).CreateSite().Id;
                var st = new GroundStructure { SiteId = siteId, Num = 1, Name = cand.SuggestedName };
                structId = db.InsertGroundStructure(st);
                db.ReplaceGroundPlanningVertices(structId, verts.Vertices.SelectMany(v => v.Split()).ToList());
            }
            using var reopened = new DatabaseService(dbPath);
            var loadedStruct = reopened.GetGroundStructures(siteId).Single(s => s.Id == structId);
            Assert.Equal("Building A", loadedStruct.Name);
            var combined = StructureVertex.Combine(reopened.GetGroundPlanningVertices(structId));
            Assert.Equal(8, combined.Count);
            Assert.Equal(4, combined.Count(v => v.RingIndex == 0));
            Assert.Equal(4, combined.Count(v => v.RingIndex == 1));
            Assert.All(combined, v => { Assert.Equal(150.0, v.Black!.Value, 6); Assert.Equal(151.5, v.Red!.Value, 6); });
            Assert.Equal(700.0, StructureVertex.Boundary(combined)!.Area, 6);
        }
        finally { if (File.Exists(dbPath)) File.Delete(dbPath); }
    }
}
