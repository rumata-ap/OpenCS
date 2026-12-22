using System.IO;
using OpenCS.Services.Cad;
using OpenCS.Services.Pdf;

namespace OpenCS.Services.Ground;

/// <summary>Перенос подписей без перевода единиц листа в метры и без повторного отражения Y.</summary>
public static class PdfSurveyImport
{
    public static SurveyDrawing FromPage(string path, VectorPdfPage page)
    {
        var labels = page.Texts.Select(t =>
            new SurveyLabel("PDF", t.Layer, t.X, t.Y, 0, t.Text) { SourceId = t.Id }).ToArray();
        return new(Path.GetFileName(path), null, labels)
        {
            PageNumber = page.Number, Width = page.Width, Height = page.Height
        };
    }
}
