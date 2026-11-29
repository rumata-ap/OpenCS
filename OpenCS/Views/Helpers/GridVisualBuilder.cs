using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using CScore.Grids;
using HelixToolkit.Wpf;

namespace OpenCS.Views.Helpers;

/// <summary>
/// Оси сетки на отметке показа — штрихпунктиром, с маркировочными кружками на концах, и вертикальная шкала со
/// знаками отметок (ГОСТ Р 21.101: кружок обозначения оси, знак отметки — треугольник с полкой). Координаты — те
/// же, что у узлов схемы (без сдвига и масштаба).
/// </summary>
public static class GridVisualBuilder
{
    static readonly Color AxisColor = Color.FromRgb(90, 90, 100);
    static readonly Color OtherLevelColor = Color.FromRgb(185, 185, 195);
    const double CirclePx = 26;          // диаметр кружка на экране
    const double Dpi = 192;              // растр подписей вдвое плотнее экрана — без «мыла»
    static readonly Dictionary<string, Material> s_circles = [];
    static readonly Dictionary<string, (Material Material, double W, double H)> s_levels = [];

    /// <param name="allLevels">
    /// Оси и на остальных отметках, светлее (просмотр самой сетки); кружки — всегда на отметке показа.
    /// </param>
    public static List<Visual3D> Build(IReadOnlyList<CoordinateGrid> grids, bool allLevels = false)
    {
        var visuals = new List<Visual3D>();
        foreach (var grid in grids)
        {
            double z = grid.Levels.FirstOrDefault(l => l.Id == grid.DisplayLevelId)?.Z
                       ?? (grid.Levels.Count > 0 ? grid.Levels.Min(l => l.Z) : 0);
            Point3D At(double x, double y, double h)
            {
                var p = grid.ToOwner(x, y, h);
                return new Point3D(p.X, p.Y, p.Z);
            }

            double extent = Extent(grid);
            var lines = new Point3DCollection();
            var others = new Point3DCollection();
            foreach (var a in grid.Axes) DashDot(lines, At(a.X1, a.Y1, z), At(a.X2, a.Y2, z), extent);
            if (allLevels)
                foreach (double h in grid.Levels.Select(l => l.Z).Where(h => Math.Abs(h - z) > 1e-9))
                    foreach (var a in grid.Axes)
                        DashDot(others, At(a.X1, a.Y1, h), At(a.X2, a.Y2, h), extent);
            foreach (var a in grid.Axes)
            {
                visuals.Add(Circle(At(a.X1, a.Y1, z), a.Name));
                visuals.Add(Circle(At(a.X2, a.Y2, z), a.Name));
            }

            var scale = new Point3DCollection();
            if (grid.Levels.Count > 0)
            {
                // Шкала — за левым нижним углом габарита осей: не ложится на колонны в начале сетки и на кружки
                // концов осей. Зазор — с запасом на подпись: с какой стороны шкалы она окажется на экране, зависит
                // от камеры (при виде с обратной стороны — со стороны сетки), а кружки стоят в 1 м от угла.
                double gap = grid.Axes.Count > 0 ? Math.Max(extent / 6, 3) : 0;
                double x = (grid.Axes.Count > 0 ? grid.Axes.Min(a => Math.Min(a.X1, a.X2)) : 0) - gap;
                double y = (grid.Axes.Count > 0 ? grid.Axes.Min(a => Math.Min(a.Y1, a.Y2)) : 0) - gap;
                double bottom = Math.Min(z, grid.Levels.Min(l => l.Z)), top = Math.Max(z, grid.Levels.Max(l => l.Z));
                if (top > bottom)
                {
                    scale.Add(At(x, y, bottom));
                    scale.Add(At(x, y, top));
                }
                foreach (var level in grid.Levels) visuals.Add(LevelMark(At(x, y, level.Z), level.Name));
            }

            if (lines.Count > 0) visuals.Insert(0, new LinesVisual3D { Points = lines, Color = AxisColor, Thickness = 1 });
            if (others.Count > 0) visuals.Insert(0, new LinesVisual3D { Points = others, Color = OtherLevelColor, Thickness = 1 });
            if (scale.Count > 0) visuals.Insert(0, new LinesVisual3D { Points = scale, Color = AxisColor, Thickness = 1 });
        }
        return visuals;
    }

    static double Extent(CoordinateGrid grid)
    {
        if (grid.Axes.Count == 0) return 10;
        double minX = grid.Axes.Min(a => Math.Min(a.X1, a.X2)), maxX = grid.Axes.Max(a => Math.Max(a.X1, a.X2));
        double minY = grid.Axes.Min(a => Math.Min(a.Y1, a.Y2)), maxY = grid.Axes.Max(a => Math.Max(a.Y1, a.Y2));
        return Math.Max(1, Math.Max(maxX - minX, maxY - minY));
    }

    /// <summary>
    /// Штрихпунктир осевой линии: штрих, промежуток, точка, промежуток. Шаг — от габарита сетки, чтобы на любой
    /// сетке рисунок читался; концы оси — всегда штрихом.
    /// </summary>
    internal static void DashDot(Point3DCollection lines, Point3D from, Point3D to, double extent)
    {
        var d = to - from;
        double length = d.Length;
        if (length <= 0) return;
        d /= length;
        double dash = extent / 30, gap = dash / 5, dot = dash / 12;
        double period = dash + gap + dot + gap;
        int n = Math.Max(1, (int)Math.Round((length - dash) / period));
        double k = (length - dash) / (n * period);          // растяжка, чтобы ось кончалась штрихом
        double t = 0;
        for (int i = 0; i <= n; i++)
        {
            lines.Add(from + d * t);
            lines.Add(from + d * Math.Min(length, t + dash * k));
            if (i == n) break;
            double dotAt = t + (dash + gap) * k;
            lines.Add(from + d * dotAt);
            lines.Add(from + d * (dotAt + dot * k));
            t += period * k;
        }
    }

    /// <summary>Кружок обозначения оси: белый, с тонкой обводкой; длинные обозначения — мельче, круг тот же.</summary>
    static BillboardVisual3D Circle(Point3D position, string text) => new()
    {
        Position = position,
        Width = CirclePx,
        Height = CirclePx,
        DepthOffset = 1e-3,
        Material = CircleMaterial(text),
    };

    static Material CircleMaterial(string text)
    {
        if (s_circles.TryGetValue(text, out var cached)) return cached;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double r = CirclePx / 2;
            dc.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 1.2), new Point(r, r), r - 1, r - 1);
            double size = 13;
            FormattedText ft;
            while (true)
            {
                ft = Text(text, size);
                if (ft.Width <= CirclePx - 7 || size <= 7) break;
                size -= 1;
            }
            dc.DrawText(ft, new Point(r - ft.Width / 2, r - ft.Height / 2));
        }
        return s_circles[text] = Freeze(visual, CirclePx, CirclePx);
    }

    /// <summary>
    /// Знак отметки: треугольник вершиной на уровень, полка влево и подпись над ней. Вершина — у правого нижнего
    /// угла растра, растр выравнивается по ней.
    /// </summary>
    static BillboardVisual3D LevelMark(Point3D position, string text)
    {
        if (!s_levels.TryGetValue(text, out var mark))
        {
            var ft = Text(text, 12);
            double tri = 8, w = Math.Ceiling(tri + 2 + ft.Width + 2), h = Math.Ceiling(ft.Height + tri + 1);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var pen = new Pen(Brushes.Black, 1);
                var tip = new Point(w - tri / 2 - 0.5, h - 0.5);
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(tip, false, true);
                    g.LineTo(new Point(w - 0.5, h - 0.5 - tri), true, false);
                    g.LineTo(new Point(w - tri - 0.5, h - 0.5 - tri), true, false);
                }
                dc.DrawGeometry(null, pen, geometry);
                dc.DrawLine(pen, new Point(w - tri / 2 - 0.5, h - 0.5 - tri), new Point(0.5, h - 0.5 - tri));
                dc.DrawText(ft, new Point(w - tri - 2 - ft.Width, h - tri - 1 - ft.Height));
            }
            mark = s_levels[text] = (Freeze(visual, w, h), w, h);
        }
        return new BillboardVisual3D
        {
            Position = position,
            Width = mark.W,
            Height = mark.H,
            // Вершина треугольника — на высоте отметки: растр влево и вверх от точки (сдвиг вершины по x — 4 px).
            // Подпись — снаружи шкалы, от сетки: кружки концов осей её не закрывают.
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            DepthOffset = 1e-3,
            Material = mark.Material,
        };
    }

    static FormattedText Text(string text, double size)
        => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size,
            Brushes.Black, Dpi / 96);

    /// <summary>
    /// Растр в материал. Освещение сцены красило белое в серый: рассеянный слой даёт прозрачность и чёрный текст,
    /// излучающий того же рисунка доводит белое до белого.
    /// </summary>
    static Material Freeze(DrawingVisual visual, double w, double h)
    {
        double s = Dpi / 96;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * s), (int)Math.Ceiling(h * s), Dpi, Dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap);
        brush.Freeze();
        var material = new MaterialGroup { Children = { new DiffuseMaterial(brush), new EmissiveMaterial(brush) } };
        material.Freeze();
        return material;
    }
}
