using CScore.Import.Cad;
using OpenCS.Services.Cad;
using OpenCS.Services.Pdf;

namespace OpenCS.Services.Ground;

/// <summary>Оси проектных горизонталей в координатах чертежа. Не соединяет линии через разрывы.</summary>
public static class SurveyContours
{
    static double Length(CadPoint a, CadPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    // Некоторые PDF передают толстый штрих двумя треугольниками с общей диагональю.
    static IEnumerable<PdfSegment> Axes(PdfSegment[] lines)
    {
        static CadPoint A(PdfSegment s) => new(s.X1, s.Y1);
        static CadPoint B(PdfSegment s) => new(s.X2, s.Y2);
        static CadPoint Mid(CadPoint p, CadPoint q) => new((p.X + q.X) / 2, (p.Y + q.Y) / 2);
        for (int i = 0; i < lines.Length; i++)
        {
            var s = lines[i];
            if (i + 5 < lines.Length && lines[i + 1] == lines[i + 3] &&
                B(s) == A(lines[i + 1]) && B(lines[i + 1]) == A(lines[i + 2]) &&
                B(lines[i + 2]) == A(s) && B(lines[i + 3]) == A(lines[i + 4]) &&
                B(lines[i + 4]) == A(lines[i + 5]) && B(lines[i + 5]) == B(s))
            {
                var a = Mid(A(s), B(s));
                var b = Mid(A(lines[i + 4]), B(lines[i + 4]));
                if (Length(a, b) > 2 * Length(A(s), B(s)))
                {
                    yield return new(s.Layer, a.X, a.Y, b.X, b.Y);
                    i += 5;
                    continue;
                }
            }
            yield return s;
        }
    }

    static IEnumerable<CadPoint[]> Chains(IEnumerable<PdfSegment> lines)
    {
        var links = new Dictionary<CadPoint, HashSet<CadPoint>>();
        void Link(CadPoint a, CadPoint b)
        {
            if (!links.TryGetValue(a, out var set)) links[a] = set = [];
            set.Add(b);
        }
        foreach (var s in lines)
        {
            var a = new CadPoint(s.X1, s.Y1);
            var b = new CadPoint(s.X2, s.Y2);
            if (a == b || !double.IsFinite(Length(a, b))) continue;
            Link(a, b);
            Link(b, a);
        }
        var ends = links.Where(k => k.Value.Count != 2).Select(k => k.Key).ToHashSet();
        foreach (var start in ends.Concat(links.Keys))
        {
            while (links[start].Count > 0)
            {
                var points = new List<CadPoint> { start };
                var p = start;
                do
                {
                    var q = links[p].First();
                    links[p].Remove(q);
                    links[q].Remove(p);
                    points.Add(q);
                    p = q;
                } while (!ends.Contains(p) && links[p].Count > 0);
                yield return points.ToArray();
            }
        }
    }

    /// <summary>Только кандидаты. Для двух цифр нужна введённая пользователем целая часть в метрах.</summary>
    public static SurveyLabel[] Recognize(PdfSegment[] lines, IEnumerable<SurveyLabel> labels,
        PdfTextRun[]? runs, double? whole, double radius)
    {
        if (lines.Length == 0) return [];
        var paths = Chains(runs == null ? lines : Axes(lines)).ToArray();
        var votes = paths.Select(_ => new Dictionary<double, string>()).ToArray();
        var texts = runs?.ToDictionary(r => r.Id);
        foreach (var label in labels)
        {
            var raw = label.Text.Trim();
            if (label.Path != null || label.Elevation is not double z) continue;
            if (raw.Length == 2 && raw.All(char.IsAsciiDigit))
            {
                if (whole == null) continue;
                z = whole.Value + z / 100;
            }
            else if (raw.IndexOfAny(['.', ',']) < 0) continue;
            double x = label.X, y = label.Y, ux = 0, uy = 0, limit = radius;
            if (texts != null && label.SourceId is int id && texts.TryGetValue(id, out var t))
            {
                double len = double.Hypot(t.EndX - x, t.EndY - y);
                if (len <= 0) continue;
                ux = (t.EndX - x) / len;
                uy = (t.EndY - y) / len;
                // Базовая линия проходит ниже центра цифр. Смещение учитывает поворот.
                double digit = len / raw.Length;
                x = (x + t.EndX) / 2 - 0.7 * digit * uy;
                y = (y + t.EndY) / 2 + 0.7 * digit * ux;
                if (limit <= 0) limit = 2.8 * digit;
            }
            if (limit <= 0) continue;
            int best = -1;
            double first = double.PositiveInfinity, second = double.PositiveInfinity;
            for (int i = 0; i < paths.Length; i++)
            {
                var path = paths[i];
                double score = double.PositiveInfinity;
                for (int j = 1; j < path.Length; j++)
                {
                    var a = path[j - 1];
                    double dx = path[j].X - a.X, dy = path[j].Y - a.Y;
                    double len = double.Hypot(dx, dy);
                    double sin = Math.Abs(dx * uy - dy * ux) / len;
                    if (sin > 0.20) continue;
                    double f = ((x - a.X) * dx + (y - a.Y) * dy) / (len * len);
                    // У соседних коротких параллельных линий концы могут оказаться ближе своей оси.
                    if (texts != null && (f < 0 || f > 1)) continue;
                    f = Math.Clamp(f, 0, 1);
                    double d = double.Hypot(x - a.X - f * dx, y - a.Y - f * dy);
                    score = Math.Min(score, d + limit * sin);
                }
                if (score < first) (best, first, second) = (i, score, first);
                else second = Math.Min(second, score);
            }
            if (best >= 0 && first <= limit && second > limit)
                votes[best][z] = raw;
        }
        return paths.Select((path, i) =>
        {
            var v = votes[i];
            return new SurveyLabel("LINE", lines[0].Layer, path[0].X, path[0].Y, 0,
                string.Join(" / ", v.Values)) { SourceId = -1 - i, Path = path, Level = v.Count == 1 ? v.Keys.First() : null };
        }).ToArray();
    }
}
