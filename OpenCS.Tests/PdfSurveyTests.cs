using System.IO;
using System.Text;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using OpenCS.Services.Pdf;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class PdfSurveyTests
{
    [Fact]
    public void GridAlignmentMapsBothPointsAndChecksThird()
    {
        var t = DxfCoordTransform.Align(new(10, 20), new(210, 20), new(100, 200), new(100, 250))!;
        Assert.Equal(0.25, t.Scale);
        Assert.Equal(90, t.RotationDeg);
        Assert.Equal(100, t.ToSite(10, 20).X, 9);
        Assert.Equal(250, t.ToSite(210, 20).Y, 9);
        Assert.Equal(50, t.ToSite(10, 220).X, 9);
        Assert.Equal(220, t.ToCad(50, 200).Y, 9);
        Assert.Null(DxfCoordTransform.Align(default, default, new(1, 2), new(2, 3)));
        Assert.Null(DxfCoordTransform.Align(new(1, 2), new(2, 3), default, default));
    }

    static MemoryStream Sheet(int rotation)
    {
        const string data = "/OC /L BDC 30 50 m 80 50 l S BT /F 10 Tf 30 50 Td (12,50) Tj ET EMC " +
            "BT /F 10 Tf 70 60 Td (12.50m) Tj ET";
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /Order [5 0 R] >> >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] /CropBox [10 20 210 120] /Rotate {rotation} " +
            "/Resources << /Properties << /L 5 0 R >> /Font << /F 6 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {data.Length} >>\nstream\n{data}\nendstream",
            "<< /Type /OCG /Name (Heights) >>",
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
        return new(Encoding.ASCII.GetBytes(pdf.ToString()));
    }

    [Theory]
    [InlineData(0, 20, 30)]
    [InlineData(90, 30, 180)]
    [InlineData(180, 180, 70)]
    [InlineData(270, 70, 20)]
    public void TextAndLineUseSameVisibleOrigin(int rotation, double x, double y)
    {
        using var stream = Sheet(rotation);
        var page = VectorPdfReader.Read(stream);
        Assert.Equal(rotation % 180 == 0 ? 200 : 100, page.Width);
        var line = Assert.Single(page.Lines);
        Assert.Equal(("Heights", x, y), (line.Layer, line.X1, line.Y1));
        var drawing = PdfSurveyImport.FromPage("dir/map.pdf", page);
        Assert.Null(drawing.MetersPerUnit);
        Assert.Equal("map.pdf", drawing.FileName);
        var label = Assert.Single(drawing.Labels, t => t.Elevation.HasValue);
        Assert.Equal(("Heights", x, y), (label.Layer, label.X, label.Y));
        Assert.Null(label.InsertionZ);
        Assert.Equal(12.5, label.Elevation);
        Assert.Equal("", drawing.Labels[1].Layer);
    }

    [Fact]
    public void ReopenKeepsSourceAndSelectionSeparate()
    {
        using var stream = Sheet(0);
        var source = PdfSurveyImport.FromPage("map.pdf", VectorPdfReader.Read(stream));
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".ocs");
        try
        {
            int id;
            using (var db = new DatabaseService(path))
            {
                id = new GroundProjectService(db).CreateSite().Id;
                db.SetSurvey(id, source with { SourceLabels = source.Labels, Labels = [source.Labels[0]],
                    Registration = new(1, 2, 0.25, 90) });
            }
            using var reopened = new DatabaseService(path);
            var saved = reopened.GetSurvey(id)!;
            Assert.Equal(1, saved.PageNumber);
            Assert.Equal(source.Labels, saved.SourceLabels);
            Assert.Equal(source.Labels[0], Assert.Single(saved.Labels));
            Assert.Equal(0.25, saved.Registration!.Scale);
            var restored = PdfSurveyImport.RestorePage(saved)!;
            using var original = Sheet(0);
            var page = VectorPdfReader.Read(original);
            Assert.Equal(page.Lines, restored.Lines);
            Assert.Equal(page.Texts, restored.Texts);
            Assert.Equal(page.Layers, restored.Layers);
            Assert.Null(PdfSurveyImport.RestorePage(saved with { PdfGeometryV1 = null }));
        }
        finally { File.Delete(path); }
    }
}
