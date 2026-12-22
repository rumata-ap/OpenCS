using System.IO;
using System.IO.Compression;
using System.Text.Json;
using OpenCS.Services.Cad;
using OpenCS.Services.Pdf;

namespace OpenCS.Services.Ground;

/// <summary>Перенос подписей без перевода единиц листа в метры и без повторного отражения Y.</summary>
public static class PdfSurveyImport
{
    public static VectorPdfPage? RestorePage(SurveyDrawing drawing)
    {
        if (drawing.PdfGeometryV1 == null) return null;
        using var data = new MemoryStream(drawing.PdfGeometryV1);
        using var reader = new BrotliStream(data, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<VectorPdfPage>(reader);
    }

    public static SurveyDrawing FromPage(string path, VectorPdfPage page)
    {
        var labels = page.Texts.Select(t =>
            new SurveyLabel("PDF", t.Layer, t.X, t.Y, 0, t.Text) { SourceId = t.Id }).ToArray();
        using var data = new MemoryStream();
        using (var writer = new BrotliStream(data, CompressionLevel.Fastest, true))
            JsonSerializer.Serialize(writer, page);
        return new(Path.GetFileName(path), null, labels)
        {
            PdfGeometryV1 = data.ToArray(),
            PageNumber = page.Number, Width = page.Width, Height = page.Height
        };
    }
}
