using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CScore.Grids;
using CScore.Sp63Punching;
using OpenCS.Services;
using OpenCS.ViewModels;

namespace OpenCS.Views.Helpers;

/// <summary>
/// План импорта узлов из DXF: оси сетки привязки, фигуры слоёв по ролям, кандидаты (опоры с подписью), выбранный —
/// акцентом. Щелчок выбирает ближайший кандидат (<see cref="SelectedIndex"/>, двусторонняя привязка); колесо —
/// масштаб у курсора, правая кнопка — сдвиг, двойной щелчок правой — показать всё.
/// </summary>
public sealed class PunchingDxfPlanCanvas : FrameworkElement
{
    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(PunchingDxfPlanCanvas),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public int SelectedIndex { get => (int)GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }

    CoordinateGrid? _grid;
    IReadOnlyList<PunchingDxfShape> _shapes = [];
    IReadOnlyList<PunchingDxfRowVM> _rows = [];
    Rect? _extents;
    double _zoom = 1;
    Vector _pan;
    Point? _dragFrom;

    /// <summary>Новые данные плана; <paramref name="fit"/> — сбросить масштаб и сдвиг.</summary>
    public void SetData(CoordinateGrid? grid, IReadOnlyList<PunchingDxfShape> shapes, IReadOnlyList<PunchingDxfRowVM> rows, bool fit)
    {
        _grid = grid;
        _shapes = shapes;
        _rows = rows;
        if (fit || _extents is null) { _extents = Extents(); _zoom = 1; _pan = default; }
        InvalidateVisual();
    }

    Rect? Extents()
    {
        var pts = _shapes.SelectMany(s => s.Points).Select(p => new Point(p.X, p.Y)).ToList();
        foreach (var a in _grid?.Axes ?? [])
        {
            var (x1, y1, _) = _grid!.ToOwner(a.X1, a.Y1);
            var (x2, y2, _) = _grid.ToOwner(a.X2, a.Y2);
            pts.Add(new(x1, y1)); pts.Add(new(x2, y2));
        }
        foreach (var r in _rows) pts.Add(new(r.Row.Plan.Origin.X, r.Row.Plan.Origin.Y));
        if (pts.Count == 0) return null;
        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        return new Rect(minX, minY, Math.Max(maxX - minX, 1e-3), Math.Max(maxY - minY, 1e-3));
    }

    (double Scale, double Dx, double Dy) Transform()
    {
        var e = _extents ?? new Rect(0, 0, 1, 1);
        const double margin = 30;
        double width = Math.Max(1, ActualWidth - 2 * margin), height = Math.Max(1, ActualHeight - 2 * margin);
        // Центрирование — по масштабу «всё видно»; увеличение и сдвиг — относительно него.
        double s0 = Math.Min(width / e.Width, height / e.Height);
        double dx = margin + (width - e.Width * s0) / 2 + _pan.X, dy = margin + (height - e.Height * s0) / 2 + _pan.Y;
        return (s0 * _zoom, dx, dy);
    }

    Point P(double x, double y)
    {
        var e = _extents ?? new Rect(0, 0, 1, 1);
        var (s, dx, dy) = Transform();
        return new Point(dx + (x - e.X) * s, ActualHeight - dy - (y - e.Y) * s);
    }

    Point P(PlanPoint p) => P(p.X, p.Y);

    static Brush Freeze(Brush b) { b.Freeze(); return b; }
    static readonly Brush ColumnFill = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x47, 0x55, 0x69)));
    static readonly Brush CapitalFill = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x47, 0x55, 0x69)));
    static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8)));
    static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)));
    static readonly Brush Warn = Freeze(new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09)));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        if (_extents is null) return;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Оси сетки.
        var axisPen = new Pen(Brushes.DimGray, 0.8) { DashStyle = new DashStyle([10, 3, 2, 3], 0) };
        foreach (var a in _grid?.Axes ?? [])
        {
            var (x1, y1, _) = _grid!.ToOwner(a.X1, a.Y1);
            var (x2, y2, _) = _grid.ToOwner(a.X2, a.Y2);
            var p1 = P(x1, y1);
            dc.DrawLine(axisPen, p1, P(x2, y2));
            var t = new FormattedText(a.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Brushes.Black, dip);
            var along = p1 - P(x2, y2);
            if (along.Length > 0) along.Normalize();
            double r = Math.Max(9, t.Width / 2 + 3);
            var c = p1 + along * r;
            dc.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 0.8), c, r, r);
            dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
        }

        // Фигуры слоёв.
        foreach (var s in _shapes)
        {
            if (s.Points.Count < 2) continue;
            var (fill, pen) = s.Role switch
            {
                PunchingDxfRoles.Columns => (ColumnFill, new Pen(Brushes.Black, 1)),
                PunchingDxfRoles.Walls => (ColumnFill, new Pen(Brushes.Black, 1)),
                PunchingDxfRoles.Capitals => (CapitalFill, new Pen(Brushes.DimGray, 0.8) { DashStyle = DashStyles.Dash }),
                PunchingDxfRoles.Holes => ((Brush?)null, new Pen(Brushes.DimGray, 1)),
                PunchingDxfRoles.Rebar => (null, new Pen(Brushes.SeaGreen, 0.8)),
                _ => (null, new Pen(Brushes.Gray, 1.2)),
            };
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(P(s.Points[0]), fill is not null && s.Closed, s.Closed);
                ctx.PolyLineTo([.. s.Points.Skip(1).Select(P)], true, false);
            }
            g.Freeze();
            dc.DrawGeometry(s.Closed ? fill : null, pen, g);
        }

        // Кандидаты: значок в начале осей узла, подпись; выбранный — акцентом, снятые — бледно.
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            bool sel = i == SelectedIndex;
            var brush = sel ? Accent : !row.Include ? Muted : row.HasWarnings ? Warn : Brushes.Black;
            var c = P(row.Row.Plan.Origin);
            foreach (var o in row.Row.Plan.Outlines.Where(_ => sel))
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(P(o[0]), false, true);
                    ctx.PolyLineTo([.. o.Skip(1).Select(P)], true, false);
                }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(Accent, 2.5), g);
            }
            dc.DrawEllipse(Brushes.White, new Pen(brush, sel ? 2.5 : 1.5), c, 4, 4);
        }

        // Подписи — поверх значков: без отметки (она у всех строк одна), у снятых строк — только у выбранной;
        // белая подложка, чтобы подпись читалась поверх осей и соседних контуров. Выбранная — последней, сверху.
        foreach (int i in Enumerable.Range(0, _rows.Count).OrderBy(i => i == SelectedIndex))
        {
            var row = _rows[i];
            bool sel = i == SelectedIndex;
            if (!row.Include && !sel) continue;
            var brush = sel ? Accent : row.HasWarnings ? Warn : Brushes.Black;
            var c = P(row.Row.Plan.Origin);
            var t = new FormattedText(PlanLabel(row.Title), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, sel ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                10.5, brush, dip);
            var at = new Point(c.X + 6, c.Y - t.Height - 3);
            dc.DrawRectangle(LabelBack, null, new Rect(at.X - 1, at.Y, t.Width + 2, t.Height));
            dc.DrawText(t, at);
        }
    }

    static readonly Brush LabelBack = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)));

    /// <summary>Подпись на плане: положение без отметки («Б/3 (+0,200; −0,150)» из «Б/3 (+0,200; −0,150), +7,200»).</summary>
    static string PlanLabel(string title)
    {
        int k = title.LastIndexOf(", ", StringComparison.Ordinal);
        return k > 0 && title.IndexOf(')', k) < 0 ? title[..k] : title;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        int best = -1;
        double bd = 20;
        for (int i = 0; i < _rows.Count; i++)
        {
            double d = (P(_rows[i].Row.Plan.Origin) - p).Length;
            if (d < bd) { bd = d; best = i; }
        }
        if (best >= 0) SelectedIndex = best;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var at = e.GetPosition(this);
        double k = e.Delta > 0 ? 1.25 : 0.8;
        double z = Math.Clamp(_zoom * k, 0.2, 200);
        k = z / _zoom;
        // Точка под курсором остаётся на месте: начало отсчёта плана сдвигается к курсору на (1 − k).
        var (_, dx, dy) = Transform();
        var origin = new Point(dx, ActualHeight - dy);
        var v = at - origin;
        _pan += new Vector(v.X * (1 - k), -v.Y * (1 - k));
        _zoom = z;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (e.ClickCount == 2) { _zoom = 1; _pan = default; InvalidateVisual(); return; }
        _dragFrom = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragFrom is not { } from || e.RightButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        var d = p - from;
        _pan += new Vector(d.X, -d.Y);
        _dragFrom = p;
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        _dragFrom = null;
        ReleaseMouseCapture();
        e.Handled = true;
    }
}
