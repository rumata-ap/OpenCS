using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CScore;
using OpenCS.Utilites;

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

    double zoom = 1;
    Vector offset;
    Point? drag;

    /// <summary>Колесо прокручивает страницу, масштаб меняется только с Ctrl.</summary>
    public RebarDesignSketch()
    {
        ClipToBounds = true;
        MouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            double next = Math.Clamp(zoom*Math.Pow(1.15,e.Delta/120.0),1,12);
            var cursor = e.GetPosition(this) - new Point(ActualWidth/2, ActualHeight/2);
            offset = next == 1 ? default : cursor - (cursor-offset)*(next/zoom);
            zoom = next;
            InvalidateVisual();
            e.Handled = true;
        };
        MouseLeftButtonDown += (_,e) =>
        {
            if (e.ClickCount == 2) { zoom = 1; offset = default; InvalidateVisual(); }
            else if (zoom > 1) { drag = e.GetPosition(this); CaptureMouse(); }
        };
        MouseMove += (_,e) =>
        {
            if (drag is not Point start || !IsMouseCaptured) return;
            Point end = e.GetPosition(this);
            offset += end-start;
            drag = end;
            InvalidateVisual();
        };
        MouseLeftButtonUp += (_,_) => { drag = null; ReleaseMouseCapture(); };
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
        const double side = 52, vertical = 34;
        double scale = zoom * Math.Min((ActualWidth - 2 * side) / width, (ActualHeight - 2 * vertical) / height);
        if (!double.IsFinite(scale) || scale <= 0) return;

        double left = (ActualWidth - width * scale) / 2, top = (ActualHeight - height * scale) / 2;
        Point Map((double X, double Y) point) =>
            new(left + (point.X - minX) * scale + offset.X, top + (maxY - point.Y) * scale + offset.Y);

        void Dimension(Point a, Point b, double value)
        {
            var tick = a.X == b.X ? new Vector(4,0) : new Vector(0,4);
            dc.DrawLine(OutlinePen,a,b);
            dc.DrawLine(OutlinePen,a-tick,a+tick);
            dc.DrawLine(OutlinePen,b-tick,b+tick);
            var text = Formatted($"{value*1000:0.#}");
            Point origin = a + (b-a)*.5 - new Vector(text.Width/2,text.Height/2);
            dc.DrawRectangle(LabelBackground,null,new Rect(origin,new Size(text.Width,text.Height)));
            dc.DrawText(text,origin);
        }
        var corner = Map((minX,minY));
        Dimension(corner+new Vector(0,21),Map((maxX,minY))+new Vector(0,21),width);
        Dimension(corner-new Vector(20,0),Map((minX,maxY))-new Vector(20,0),height);

        var concrete = new GeometryGroup { FillRule = FillRule.EvenOdd };
        foreach (var contour in _contours) concrete.Children.Add(Polygon([.. contour.Select(Map)]));
        dc.DrawGeometry(ConcreteBrush,OutlinePen,concrete);

        if (_zones.Count > 0 && _contours.Count > 0)
        {
            double cover = _zones.Min(z => z.Positions.Min(p =>
                _contours.Min(contour => DistanceToContour(contour,p))) - z.DiameterM/2);
            var label = Formatted(string.Format(Loc.S("RebarDesignCoverDimension"),cover*1000));
            label.MaxTextWidth = ActualWidth - 4;
            label.TextAlignment = TextAlignment.Center;
            dc.DrawText(label,new Point(2,1));
        }

        var labels = new List<(Point Anchor, FormattedText Text)>();
        foreach (var zone in _zones)
        {
            double radius = Math.Max(2.5, zone.DiameterM * scale / 2);
            foreach (var position in zone.Positions)
                dc.DrawEllipse(RebarBrush, OutlinePen, Map(position), radius, radius);

            if (string.IsNullOrWhiteSpace(zone.Label)) continue;
            var end = zone.Positions.MaxBy(p => p.X);
            labels.Add((Map(end), Formatted(zone.Label)));
        }
        DrawLabels(dc, labels, Map((maxX,maxY)).X + 10);
    }

    /// <summary>Разносит выноски рядов по высоте за контуром, отдельно от размеров и защитного слоя.</summary>
    void DrawLabels(DrawingContext dc, List<(Point Anchor, FormattedText Text)> labels, double x)
    {
        labels.Sort((a,b) => a.Anchor.Y.CompareTo(b.Anchor.Y));
        double next = 22;
        double remaining = labels.Sum(item => item.Text.Height + 2);
        foreach (var (anchor, text) in labels)
        {
            double y = Math.Max(next, Math.Min(anchor.Y - text.Height / 2, ActualHeight - remaining));
            dc.DrawLine(DimensionLeader, anchor, new Point(x - 2, y + text.Height / 2));
            dc.DrawText(text, new Point(x, y));
            next = y + text.Height + 2;
            remaining -= text.Height + 2;
        }
    }

    static readonly Pen DimensionLeader = Freeze(new Pen(Brushes.SlateGray, .75));

    static double DistanceToContour(IReadOnlyList<(double X,double Y)> contour, (double X,double Y) point)
    {
        double radius = Math.Sqrt(contour[0].X*contour[0].X + contour[0].Y*contour[0].Y);
        if (contour.Count >= 30 && contour.All(p => Math.Abs(p.X*p.X+p.Y*p.Y-radius*radius) < 1e-10))
            return Math.Abs(radius - Math.Sqrt(point.X*point.X + point.Y*point.Y));
        double min = double.MaxValue;
        for (int i = 0; i < contour.Count; i++)
        {
            var a = contour[i];
            var b = contour[(i+1)%contour.Count];
            var edge = new Vector(b.X-a.X,b.Y-a.Y);
            if (edge.LengthSquared < 1e-20) continue;
            var q = new Vector(point.X-a.X,point.Y-a.Y);
            min = Math.Min(min,(q - edge*Math.Clamp(q*edge/edge.LengthSquared,0,1)).Length);
        }
        return min;
    }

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
