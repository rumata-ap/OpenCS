using CSground.Geometry;
using OpenCS.Services.Cad;

namespace OpenCS.Services.Ground;

/// <summary>Проверяемые подсказки для планировки. Исходные подписи и принятые грани не изменяются.</summary>
public static class SurveyPlanning
{
    /// <summary>Индексы верхней и нижней строк с повторяющимся шагом в одном слое (Y вверх).</summary>
    public static Dictionary<int, int> Pairs(IReadOnlyList<SurveyLabel> labels)
    {
        var result = new Dictionary<int, int>();
        var marks = labels.Select((l, i) => (l, i)).Where(p => p.l.Path == null && p.l.Elevation.HasValue &&
            p.l.Text.IndexOfAny(['.', ',']) >= 0 && double.IsFinite(p.l.X) && double.IsFinite(p.l.Y));
        foreach (var layer in marks.GroupBy(p => p.l.Layer))
        {
            var gaps = new List<(int Top, int Bottom, double Gap)>();
            foreach (var column in layer.GroupBy(p => p.l.X))
            {
                var rows = column.OrderByDescending(p => p.l.Y).ToArray();
                for (int i = 1; i < rows.Length; i++)
                {
                    double gap = rows[i - 1].l.Y - rows[i].l.Y;
                    if (gap > 0) gaps.Add((rows[i - 1].i, rows[i].i, gap));
                }
            }
            // Допуск на округление при печати. Единицы листа и масштаб привязки неизвестны.
            gaps.Sort((a, b) => a.Gap.CompareTo(b.Gap));
            int start = 0, count = 0;
            for (int left = 0, right = 0; right < gaps.Count; right++)
            {
                while (gaps[right].Gap > gaps[left].Gap * 1.04) left++;
                if (right - left + 1 > count) (start, count) = (left, right - left + 1);
            }
            if (count < 3) continue;
            var candidates = gaps.GetRange(start, count);
            var used = candidates.SelectMany(g => new[] { g.Top, g.Bottom }).CountBy(i => i).ToDictionary();
            foreach (var g in candidates)
                if (used[g.Top] == 1 && used[g.Bottom] == 1) result.Add(g.Top, g.Bottom);
        }
        return result;
    }

    static bool IsValidMark(SurveyLabel l) =>
        l.Path == null && l.Elevation.HasValue && double.IsFinite(l.X) && double.IsFinite(l.Y);

    static Dictionary<double, SurveyLabel> Unique(IReadOnlyList<SurveyLabel> rows)
    {
        var valid = rows.Where(IsValidMark).ToArray();
        if (valid.Length == 0) return [];
        double minX = valid.Min(l => l.X), maxX = valid.Max(l => l.X);
        double minY = valid.Min(l => l.Y), maxY = valid.Max(l => l.Y);
        double dupTol = Math.Max(1e-4, double.Hypot(maxX - minX, maxY - minY) * 1e-5);

        var result = new Dictionary<double, SurveyLabel>();
        foreach (var group in valid.GroupBy(l => l.Elevation!.Value))
        {
            SurveyLabel? first = null;
            bool distinct = false;
            foreach (var item in group)
            {
                if (first == null) { first = item; continue; }
                if (double.Hypot(item.X - first.X, item.Y - first.Y) > dupTol)
                {
                    distinct = true;
                    break;
                }
            }
            if (first != null && !distinct)
                result.Add(group.Key, first);
        }
        return result;
    }

    /// <summary>Привязка по общей съёмке. Используются только однозначные совпадения высот на обоих планах.</summary>
    public static (DxfCoordTransform Transform, int Matches, int Total, double Rms)? Match(
        IEnumerable<SurveyLabel> source, SurveyDrawing natural)
    {
        if (natural.Registration is not { } registration) return null;
        var targets = Unique(natural.Labels);
        if (targets.Count < 4) return null;
        var sourceList = source.Where(IsValidMark).ToArray();
        if (sourceList.Length < 4) return null;

        var best = MatchCandidates(sourceList, targets, registration);
        var layers = sourceList.GroupBy(l => l.Layer).ToArray();
        if (layers.Length > 1)
        {
            foreach (var layer in layers)
            {
                if (layer.Count() < 4) continue;
                var candidate = MatchCandidates(layer.ToArray(), targets, registration);
                if (candidate is not { } c) continue;
                if (best is not { } b || c.Matches > b.Matches || (c.Matches == b.Matches && c.Rms < b.Rms))
                    best = c;
            }
        }
        return best;
    }

    static (DxfCoordTransform Transform, int Matches, int Total, double Rms)? MatchCandidates(
        IReadOnlyList<SurveyLabel> source, Dictionary<double, SurveyLabel> targets, DxfCoordTransform registration)
    {
        var points = Unique(source).Where(p => targets.ContainsKey(p.Key)).OrderBy(p => p.Key).Select(p =>
        {
            var t = targets[p.Key];
            return (From: new Point2d(p.Value.X, p.Value.Y), To: registration.ToSite(t.X, t.Y));
        }).ToArray();
        if (points.Length < 4) return null;

        // Ограничиваем число гипотез, проверяя каждую по всему набору. Порог невязки XY в метрах.
        const double tolerance = 0.15;
        int n = Math.Min(48, points.Length);
        double Error(DxfCoordTransform tr, (Point2d From, Point2d To) p)
        {
            var q = tr.ToSite(p.From.X, p.From.Y);
            return double.Hypot(q.X - p.To.X, q.Y - p.To.Y);
        }
        DxfCoordTransform? best = null;
        int max = 0;
        for (int i = 0; i < n; i++)
        for (int j = 0; j < i; j++)
        {
            var a = points[i * (points.Length - 1) / (n - 1)];
            var b = points[j * (points.Length - 1) / (n - 1)];
            var tr = DxfCoordTransform.Align(a.From, b.From, a.To, b.To);
            if (tr == null) continue;
            int votes = points.Count(p => Error(tr, p) <= tolerance);
            if (votes > max) (best, max) = (tr, votes);
        }
        if (best == null || max < 4 || max <= points.Length / 2) return null;
        var inliers = points.Where(p => Error(best, p) <= tolerance).ToArray();
        // МНК для подобия без отражения, после центрирования координат.
        var from = new Point2d(inliers.Average(p => p.From.X), inliers.Average(p => p.From.Y));
        var to = new Point2d(inliers.Average(p => p.To.X), inliers.Average(p => p.To.Y));
        double dot = 0, cross = 0, norm = 0;
        foreach (var p in inliers)
        {
            double x = p.From.X - from.X, y = p.From.Y - from.Y;
            double u = p.To.X - to.X, v = p.To.Y - to.Y;
            dot += x * u + y * v;
            cross += x * v - y * u;
            norm += x * x + y * y;
        }
        var fit = DxfCoordTransform.Align(from, new(from.X + 1, from.Y), to,
            new(to.X + dot / norm, to.Y + cross / norm));
        if (fit == null) return null;
        var errors = points.Select(p => Error(fit, p)).Where(e => e <= tolerance).ToArray();
        if (errors.Length < 4 || errors.Length <= points.Length / 2) return null;
        return (fit, errors.Length, points.Length, Math.Sqrt(errors.Average(e => e * e)));
    }
}
