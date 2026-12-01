using System.Windows;
using System.Windows.Media.Media3D;
using System.Windows.Media;

namespace OpenCS.ViewModels;

/// <summary>Группа подписи 3D-вида — задаёт порядок отбора (меньше — раньше).</summary>
public enum LabelGroup { Punching = 0, Diagram = 1, MosaicFailure = 2, Mosaic = 3 }

/// <summary>Кандидат в подписи 3D-вида до проекции: якорь, текст и что учесть при размещении.</summary>
/// <param name="Anchor">Точка привязки (центр пластины, середина стержня, угол опоры узла).</param>
/// <param name="BarEnd">Второй конец стержня — подпись ставится сбоку от него; null — не стержень.</param>
/// <param name="Avoid">Точки, проекцию габарита которых подпись не перекрывает (контуры узла); null — нет.</param>
public sealed record ValueLabelCandidate(Point3D Anchor, string Text, Color Color, LabelGroup Group, double FontSize = 10,
    double Value = 0, Point3D? BarStart = null, Point3D? BarEnd = null, IReadOnlyList<Point3D>? Avoid = null);

/// <summary>Кандидат после проекции на экран.</summary>
/// <param name="Index">Номер кандидата во входном списке вызывающего.</param>
/// <param name="Depth">Глубина (меньше — ближе к камере).</param>
/// <param name="BarDirection">Экранное направление стержня — подпись сбоку, не пересекает его; null — не стержень.</param>
/// <param name="Avoid">Экранный прямоугольник, который подпись не перекрывает (с выноской); null — подпись в точке.</param>
public sealed record ProjectedLabel(int Index, Point Screen, double Depth, Size Size, LabelGroup Group,
    double Value = 0, Vector? BarDirection = null, Rect? Avoid = null);

/// <summary>Поставленная подпись: прямоугольник на экране; Leader — от якоря нужна выноска.</summary>
public sealed record PlacedLabel(int Index, Rect Box, bool Leader);

/// <summary>
/// Отбор подписей 3D-вида в экранных координатах без наложений: узлы продавливания → эпюры и реакции → отказы мозаики →
/// экстремумы мозаики → равномерно по экрану. У мозаики в ячейке отсечения остаётся только ближний к камере КЭ.
/// </summary>
public static class ScreenLabelPlacer
{
    /// <summary>Ячейка отсечения заслонённых КЭ мозаики, px.</summary>
    public const double OcclusionCell = 6;
    /// <summary>Экстремумов одного знака — не больше.</summary>
    public const int MaxExtremes = 20;
    const double Gap = 3;
    const double Bucket = 64;

    /// <summary>Размер текста с подложкой по самой длинной строке.</summary>
    public static Size TextSize(string text, double fontSize)
    {
        var lines = text.Split('\n');
        double k = fontSize / 10;
        return new Size(6.2 * k * lines.Max(l => l.Length) + 6, 15 * k * lines.Length);
    }

    public static IReadOnlyList<PlacedLabel> Place(IReadOnlyList<ProjectedLabel> items, Size viewport, bool diverging, int maxLabels = 400)
    {
        var view = new Rect(viewport);
        bool Visible(ProjectedLabel l) => !double.IsNaN(l.Screen.X) && !double.IsNaN(l.Screen.Y) && view.Contains(l.Screen);

        // Мозаика: в ячейке отсечения — ближний к камере.
        var front = new Dictionary<(long, long), ProjectedLabel>();
        var fixedOrder = new List<ProjectedLabel>();
        foreach (var l in items)
        {
            if (!Visible(l)) continue;
            if (l.Group is LabelGroup.Mosaic or LabelGroup.MosaicFailure)
            {
                var key = ((long)Math.Floor(l.Screen.X / OcclusionCell), (long)Math.Floor(l.Screen.Y / OcclusionCell));
                if (!front.TryGetValue(key, out var cur) || l.Depth < cur.Depth) front[key] = l;
            }
            else fixedOrder.Add(l);
        }
        var mosaic = front.Values.ToList();

        var order = new List<ProjectedLabel>(fixedOrder.Count + mosaic.Count);
        order.AddRange(fixedOrder.Where(l => l.Group == LabelGroup.Punching));
        order.AddRange(fixedOrder.Where(l => l.Group == LabelGroup.Diagram));
        order.AddRange(mosaic.Where(l => l.Group == LabelGroup.MosaicFailure).OrderBy(l => l.Depth));
        // Стержни и пластины — разные величины (N кН и Mx кН·м/м у результата): экстремумы у каждых свои; стержней
        // немного — их равномерный отбор раньше пластин, иначе плотная мозаика пластин их вытесняет.
        var bars = mosaic.Where(l => l.Group == LabelGroup.Mosaic && l.BarDirection != null).ToList();
        var plates = mosaic.Where(l => l.Group == LabelGroup.Mosaic && l.BarDirection == null).ToList();
        var used = new HashSet<int>();
        Extremes(bars, withMin: true);
        Extremes(plates, withMin: diverging);
        Uniform(bars);
        Uniform(plates);

        void Extremes(List<ProjectedLabel> values, bool withMin)
        {
            if (values.Count == 0) return;
            double max = values.Max(l => l.Value), min = values.Min(l => l.Value);
            double tol = 1e-9 * Math.Max(1, Math.Max(Math.Abs(max), Math.Abs(min)));
            foreach (var l in values.Where(l => l.Value >= max - tol).Take(MaxExtremes)) { order.Add(l); used.Add(l.Index); }
            if (withMin)
                foreach (var l in values.Where(l => l.Value <= min + tol && !used.Contains(l.Index)).Take(MaxExtremes)) { order.Add(l); used.Add(l.Index); }
        }

        // Равномерно: ячейки размером с типичную подпись, в ячейке — ближайший к её центру.
        void Uniform(List<ProjectedLabel> values)
        {
            if (values.Count == 0) return;
            double cw = values.Max(l => l.Size.Width) + Gap, ch = values.Max(l => l.Size.Height) + Gap;
            var cells = new Dictionary<(long, long), ProjectedLabel>();
            foreach (var l in values)
            {
                if (used.Contains(l.Index)) continue;
                long cx = (long)Math.Floor(l.Screen.X / cw), cy = (long)Math.Floor(l.Screen.Y / ch);
                var center = new Point((cx + 0.5) * cw, (cy + 0.5) * ch);
                if (!cells.TryGetValue((cx, cy), out var cur) || (l.Screen - center).LengthSquared < (cur.Screen - center).LengthSquared)
                    cells[(cx, cy)] = l;
            }
            order.AddRange(cells.OrderBy(kv => kv.Key.Item2).ThenBy(kv => kv.Key.Item1).Select(kv => kv.Value));
        }

        var placed = new List<PlacedLabel>();
        var grid = new Dictionary<(long, long), List<Rect>>();
        IEnumerable<(long, long)> Keys(Rect r)
        {
            for (long x = (long)Math.Floor(r.Left / Bucket); x <= (long)Math.Floor(r.Right / Bucket); x++)
                for (long y = (long)Math.Floor(r.Top / Bucket); y <= (long)Math.Floor(r.Bottom / Bucket); y++)
                    yield return (x, y);
        }
        bool Free(Rect r) => Keys(r).All(k => !grid.TryGetValue(k, out var list) || !list.Any(o => o.IntersectsWith(r)));
        void Take(Rect r)
        {
            foreach (var k in Keys(r)) { if (!grid.TryGetValue(k, out var list)) grid[k] = list = []; list.Add(r); }
        }

        foreach (var l in order)
        {
            if (placed.Count >= maxLabels) break;
            foreach (var (box, leader) in Positions(l))
            {
                if (!Free(box) || l.Avoid is { } a && box.IntersectsWith(a)) continue;
                Take(box);
                placed.Add(new PlacedLabel(l.Index, box, leader));
                break;
            }
        }
        return placed;
    }

    /// <summary>Положения подписи по порядку предпочтения.</summary>
    static IEnumerable<(Rect Box, bool Leader)> Positions(ProjectedLabel l)
    {
        double w = l.Size.Width, h = l.Size.Height;
        Rect At(Point c) => new(c.X - w / 2, c.Y - h / 2, w, h);
        if (l.BarDirection is { } dir && dir.Length > 1e-9)
        {
            dir.Normalize();
            var n = new Vector(dir.Y, -dir.X);              // «левая» нормаль на экране (y вниз)
            double d = Math.Abs(n.X) * w / 2 + Math.Abs(n.Y) * h / 2 + Gap;
            yield return (At(l.Screen + n * d), false);
            yield return (At(l.Screen - n * d), false);
            yield break;
        }
        if (l.Avoid is { } a)
        {
            double g = Gap + 1;
            yield return (new Rect(a.Right + g, a.Top - h - g, w, h), true);
            yield return (new Rect(a.Left - w - g, a.Top - h - g, w, h), true);
            yield return (new Rect(a.Right + g, a.Bottom + g, w, h), true);
            yield return (new Rect(a.Left - w - g, a.Bottom + g, w, h), true);
            yield return (new Rect(a.Right + g, (a.Top + a.Bottom - h) / 2, w, h), true);
            yield return (new Rect(a.Left - w - g, (a.Top + a.Bottom - h) / 2, w, h), true);
            yield return (new Rect((a.Left + a.Right - w) / 2, a.Top - h - g, w, h), true);
            yield return (new Rect((a.Left + a.Right - w) / 2, a.Bottom + g, w, h), true);
            yield break;
        }
        yield return (At(l.Screen), false);
    }
}
