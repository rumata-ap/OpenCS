using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CScore.Grids;
using HelixToolkit.Wpf;

namespace OpenCS.Views.Helpers;

/// <summary>
/// Оси сетки на отметке показа с обозначениями на концах и вертикальная шкала отметок. Координаты — те же, что у
/// узлов схемы (без сдвига и масштаба).
/// </summary>
public static class GridVisualBuilder
{
    static readonly Color AxisColor = Color.FromRgb(120, 120, 130);

    public static List<Visual3D> Build(IReadOnlyList<CoordinateGrid> grids)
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

            var lines = new Point3DCollection();
            foreach (var a in grid.Axes)
            {
                var from = At(a.X1, a.Y1, z);
                var to = At(a.X2, a.Y2, z);
                lines.Add(from);
                lines.Add(to);
                visuals.Add(Label(from, a.Name));
                visuals.Add(Label(to, a.Name));
            }

            if (grid.Levels.Count > 0)
            {
                // Шкала — у левого нижнего угла габарита осей, чтобы не лечь на колонны в начале сетки.
                double x = grid.Axes.Count > 0 ? grid.Axes.Min(a => Math.Min(a.X1, a.X2)) : 0;
                double y = grid.Axes.Count > 0 ? grid.Axes.Min(a => Math.Min(a.Y1, a.Y2)) : 0;
                double bottom = Math.Min(z, grid.Levels.Min(l => l.Z)), top = Math.Max(z, grid.Levels.Max(l => l.Z));
                if (top > bottom)
                {
                    lines.Add(At(x, y, bottom));
                    lines.Add(At(x, y, top));
                }
                foreach (var level in grid.Levels) visuals.Add(Label(At(x, y, level.Z), level.Name));
            }

            if (lines.Count > 0) visuals.Add(new LinesVisual3D { Points = lines, Color = AxisColor, Thickness = 1 });
        }
        return visuals;
    }

    static BillboardTextVisual3D Label(Point3D position, string text) => new()
    {
        Position = position,
        Text = text,
        FontSize = 12,
        Foreground = Brushes.Black,
        Background = Brushes.White,
        BorderBrush = Brushes.Gray,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(4, 1, 4, 1),
    };
}
