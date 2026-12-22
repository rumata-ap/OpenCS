using System.IO;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;

namespace OpenCS.Services.Pdf;

/// <summary>Начало и конец базовой линии текстовой операции в координатах видимого листа.</summary>
public sealed record PdfTextRun(int Id, string Layer, string Text, double X, double Y, double EndX, double EndY);

public readonly record struct PdfSegment(string Layer, double X1, double Y1, double X2, double Y2);

/// <summary>Координаты после CropBox и Rotate, начало внизу слева, ось Y вверх.</summary>
public sealed record VectorPdfPage(int Number, int PageCount, double Width, double Height, int Rotation,
    string[] Layers, PdfTextRun[] Texts, PdfSegment[] Lines);

/// <summary>Считывает выбранный лист без распознавания назначения объектов и единиц модели.</summary>
public static class VectorPdfReader
{
    public static VectorPdfPage Read(Stream input, int number = 1)
    {
        using var document = PdfDocument.Open(input);
        if (number < 1 || number > document.NumberOfPages)
            throw new ArgumentOutOfRangeException(nameof(number));
        var page = document.GetPage(number);
        var groups = page.GetOptionalContents();
        // Геометрически совпадающие объекты могут принадлежать разным слоям.
        var textLayers = new Dictionary<Letter, string>(ReferenceEqualityComparer.Instance);
        var pathLayers = new Dictionary<PdfPath, string>(ReferenceEqualityComparer.Instance);
        void Assign(MarkedContentElement element, string name)
        {
            foreach (var letter in element.Letters) textLayers[letter] = name;
            foreach (var path in element.Paths) pathLayers[path] = name;
            foreach (var child in element.Children) Assign(child, name);
        }
        foreach (var group in groups.Values.SelectMany(g => g).OrderBy(g => g.MarkedContent.Index))
            Assign(group.MarkedContent, group.Name ?? "");

        var texts = new List<PdfTextRun>();
        for (int i = 0; i < page.Letters.Count;)
        {
            var first = page.Letters[i];
            string layer = textLayers.GetValueOrDefault(first, "");
            var text = new System.Text.StringBuilder(first.Value);
            var last = first;
            while (++i < page.Letters.Count)
            {
                var next = page.Letters[i];
                if (next.TextSequence != first.TextSequence || textLayers.GetValueOrDefault(next, "") != layer)
                    break;
                text.Append(next.Value);
                last = next;
            }
            if (string.IsNullOrWhiteSpace(text.ToString())) continue;
            texts.Add(new(texts.Count + 1, layer, text.ToString(), first.StartBaseLine.X,
                first.StartBaseLine.Y, last.EndBaseLine.X, last.EndBaseLine.Y));
        }

        var lines = new List<PdfSegment>();
        foreach (var path in page.Paths)
        {
            if (path.IsClipping) continue;
            string layer = pathLayers.GetValueOrDefault(path, "");
            void Add(PdfPoint a, PdfPoint b)
            {
                if (!a.Equals(b)) lines.Add(new(layer, a.X, a.Y, b.X, b.Y));
            }
            foreach (var subpath in path)
            {
                PdfPoint? start = null, end = null;
                foreach (var command in subpath.Commands)
                {
                    switch (command)
                    {
                        case PdfSubpath.Move move:
                            start = end = move.Location;
                            break;
                        case PdfSubpath.Line line:
                            Add(line.From, line.To);
                            end = line.To;
                            break;
                        case PdfSubpath.BezierCurve curve:
                            foreach (var part in curve.ToLines(12)) Add(part.From, part.To);
                            end = curve.EndPoint;
                            break;
                        case PdfSubpath.Close when start.HasValue && end.HasValue:
                            Add(end.Value, start.Value);
                            end = start;
                            break;
                    }
                }
            }
        }
        return new(number, document.NumberOfPages, page.Width, page.Height, page.Rotation.Value,
            groups.Keys.Order().ToArray(), texts.ToArray(), lines.ToArray());
    }
}
