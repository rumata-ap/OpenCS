using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CScore;

namespace OpenCS.Views.Helpers;

/// <summary>
/// Зона армирования на эскизе результата подбора: подпись «число×диаметр», диаметр и центры
/// стержней в координатах сечения, м.
/// </summary>
/// <param name="Label">Подпись зоны, например «3⌀20».</param>
/// <param name="DiameterM">Диаметр стержней, м.</param>
/// <param name="Positions">Координаты центров стержней, м.</param>
public sealed record RebarDesignSketchZone(
    string Label, double DiameterM, IReadOnlyList<(double X, double Y)> Positions);

/// <summary>
/// Схематический эскиз результата подбора продольной арматуры: контур бетона, стержни по зонам
/// и подпись «число×диаметр» у каждой зоны. Ось Y направлена вверх, масштаб — по габариту.
/// </summary>
public sealed class RebarDesignSketch : Canvas
{
    static readonly Brush ConcreteBrush = Freeze(new SolidColorBrush(Color.FromArgb(80, 154, 190, 207)));
    static readonly Pen OutlinePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(78, 105, 116)), 1.5));
    static readonly Brush RebarBrush = Freeze(new SolidColorBrush(Color.FromRgb(190, 28, 28)));
    static readonly Brush LabelBrush = Brushes.DimGray;
    static readonly Brush LabelBackground = Brushes.White;

    List<IReadOnlyList<(double X, double Y)>> _contours = [];
    List<RebarDesignSketchZone> _zones = [];

    /// <summary>Создаёт пустой холст эскиза.</summary>
    public RebarDesignSketch()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Задаёт контуры бетона и зоны стержней; null-контуры и пустые зоны пропускаются.</summary>
    /// <param name="contours">Контуры бетона (например, <c>MaterialArea.Hull</c>).</param>
    /// <param name="zones">Зоны с подписями и координатами стержней.</param>
    public void SetData(IEnumerable<Contour> contours, IEnumerable<RebarDesignSketchZone> zones)
    {
        _contours = contours
            .Select(contour => (IReadOnlyList<(double X, double Y)>)contour.X
                .Zip(contour.Y, (x, y) => (x, y)).ToList())
            .Where(points => points.Count >= 3)
            .ToList();
        _zones = zones.Where(zone => zone.Positions.Count > 0).ToList();
        InvalidateVisual();
    }

    /// <summary>Очищает эскиз.</summary>
    public void Clear()
    {
        _contours = [];
        _zones = [];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 40 || ActualHeight < 40) return;

        var points = _contours.SelectMany(contour => contour)
            .Concat(_zones.SelectMany(zone => zone.Positions))
            .ToList();
        if (points.Count == 0) return;

        double minX = points.Min(point => point.X), maxX = points.Max(point => point.X);
        double minY = points.Min(point => point.Y), maxY = points.Max(point => point.Y);
        double width = Math.Max(maxX - minX, 1e-6), height = Math.Max(maxY - minY, 1e-6);
        const double pad = 36;
        double scale = Math.Min((ActualWidth - 2 * pad) / width, (ActualHeight - 2 * pad) / height);
        if (!double.IsFinite(scale) || scale <= 0) return;

        double left = (ActualWidth - width * scale) / 2, top = (ActualHeight - height * scale) / 2;
        Point Map((double X, double Y) point) =>
            new(left + (point.X - minX) * scale, top + (maxY - point.Y) * scale);

        foreach (var contour in _contours)
            dc.DrawGeometry(ConcreteBrush, OutlinePen, Polygon([.. contour.Select(Map)]));

        var center = Map(((minX + maxX) / 2, (minY + maxY) / 2));
        foreach (var zone in _zones)
        {
            double radius = Math.Max(2.5, zone.DiameterM * scale / 2);
            foreach (var position in zone.Positions)
                dc.DrawEllipse(RebarBrush, OutlinePen, Map(position), radius, radius);

            if (!string.IsNullOrWhiteSpace(zone.Label))
                DrawLabel(dc, Map(Centroid(zone.Positions)), center, Formatted(zone.Label));
        }
    }

    /// <summary>Подпись зоны сдвигается от центра сечения наружу, чтобы не перекрыть стержни.</summary>
    static void DrawLabel(DrawingContext dc, Point anchor, Point center, FormattedText text)
    {
        Vector direction = anchor - center;
        if (direction.Length < 1e-6) direction = new Vector(0, -1);
        direction.Normalize();
        Point origin = anchor + direction * (12 + Math.Max(text.Width, text.Height) / 2)
            - new Vector(text.Width / 2, text.Height / 2);
        var background = new Rect(origin.X - 2, origin.Y - 1, text.Width + 4, text.Height + 2);
        dc.DrawRectangle(LabelBackground, null, background);
        dc.DrawText(text, origin);
    }

    static (double X, double Y) Centroid(IReadOnlyList<(double X, double Y)> points) =>
        (points.Average(point => point.X), points.Average(point => point.Y));

    static FormattedText Formatted(string text) => new(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), 11, LabelBrush, 1.0);

    static Geometry Polygon(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled: true, isClosed: true);
            for (int i = 1; i < points.Count; i++)
                context.LineTo(points[i], isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }

    static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
