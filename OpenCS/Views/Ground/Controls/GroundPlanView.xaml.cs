using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Interpolation;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS.Views.Ground.Controls;

/// <summary>Интерактивный 2D-план площадки: скважины, контуры фундаментов, линии разрезов, зум/пан и клик-интерполяция.</summary>
public partial class GroundPlanView : UserControl
{
    public static readonly DependencyProperty SiteBundleProperty =
        DependencyProperty.Register(nameof(SiteBundle), typeof(GroundSiteBundle), typeof(GroundPlanView),
            new PropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty HighlightedBoreIdProperty =
        DependencyProperty.Register(nameof(HighlightedBoreId), typeof(int?), typeof(GroundPlanView),
            new PropertyMetadata(null, (_, _) => { }));

    public static readonly DependencyProperty HighlightedFoundationIdProperty =
        DependencyProperty.Register(nameof(HighlightedFoundationId), typeof(int?), typeof(GroundPlanView),
            new PropertyMetadata(null, (_, _) => { }));

    public static readonly DependencyProperty IsClickInterpolateEnabledProperty =
        DependencyProperty.Register(nameof(IsClickInterpolateEnabled), typeof(bool), typeof(GroundPlanView),
            new PropertyMetadata(false));

    public GroundSiteBundle? SiteBundle
    {
        get => (GroundSiteBundle?)GetValue(SiteBundleProperty);
        set => SetValue(SiteBundleProperty, value);
    }

    public int? HighlightedBoreId
    {
        get => (int?)GetValue(HighlightedBoreIdProperty);
        set { SetValue(HighlightedBoreIdProperty, value); Redraw(); }
    }

    public int? HighlightedFoundationId
    {
        get => (int?)GetValue(HighlightedFoundationIdProperty);
        set { SetValue(HighlightedFoundationIdProperty, value); Redraw(); }
    }

    public bool IsClickInterpolateEnabled
    {
        get => (bool)GetValue(IsClickInterpolateEnabledProperty);
        set => SetValue(IsClickInterpolateEnabledProperty, value);
    }

    public event Action<double, double>? PointClicked;

    double _scale = 10.0;
    double _offsetX;
    double _offsetY;
    bool _isPanning;
    bool _moved;
    Point _lastMouse;
    Point _downMouse;
    (double X, double Y)? _marker;

    public GroundPlanView()
    {
        InitializeComponent();
    }

    static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GroundPlanView v)
        {
            v.FitToView();
            v.Redraw();
        }
    }

    public void SetMarker(double x, double y)
    {
        _marker = (x, y);
        Redraw();
    }

    public void FitToView()
    {
        var b = SiteBundle;
        double w = PlotCanvas.ActualWidth;
        double h = PlotCanvas.ActualHeight;
        if (b is null || w < 20 || h < 20)
            return;

        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        void Add(double x, double y)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        foreach (var bore in b.Bores) Add(bore.X, bore.Y);
        foreach (var f in b.AllFoundations)
        {
            var pts = FoundationCentroid.ParseContour(f.ContourJson);
            if (pts.Count >= 3)
                foreach (var p in pts) Add(p.X, p.Y);
            else if (f.X is double fx && f.Y is double fy)
            {
                Add(fx - (f.B ?? 1) * 0.5, fy - (f.L ?? 1) * 0.5);
                Add(fx + (f.B ?? 1) * 0.5, fy + (f.L ?? 1) * 0.5);
            }
        }
        foreach (var sec in b.Sections)
            foreach (var p in GroundInterpolationService.ParsePoints(sec.PointsJson))
                Add(p.X, p.Y);

        if (minX > maxX)
        {
            minX = -10; maxX = 10; minY = -10; maxY = 10;
        }

        double spanX = Math.Max(4.0, maxX - minX);
        double spanY = Math.Max(4.0, maxY - minY);
        double padL = 44;
        double padR = Math.Min(110, w * 0.22);
        double padT = 36;
        double padB = 38;
        double usableW = Math.Max(40, w - padL - padR);
        double usableH = Math.Max(40, h - padT - padB);
        _scale = Math.Min(usableW / spanX, usableH / spanY);
        if (_scale <= 0 || double.IsNaN(_scale)) _scale = 10.0;

        double cx = (minX + maxX) * 0.5;
        double cy = (minY + maxY) * 0.5;
        _offsetX = padL + usableW * 0.5 - cx * _scale;
        _offsetY = padT + usableH * 0.5 + cy * _scale;
        Redraw();
    }

    Point ToScreen(double x, double y) => new(x * _scale + _offsetX, -y * _scale + _offsetY);
    (double X, double Y) ToWorld(Point p) => ((p.X - _offsetX) / _scale, -(p.Y - _offsetY) / _scale);

    void Redraw()
    {
        PlotCanvas.Children.Clear();
        double w = PlotCanvas.ActualWidth;
        double h = PlotCanvas.ActualHeight;
        var b = SiteBundle;
        if (b is null || w < 20 || h < 20)
            return;

        DrawGrid(w, h);

        // Фундаменты
        foreach (var f in b.AllFoundations)
        {
            var contour = FoundationCentroid.ParseContour(f.ContourJson)
                .Select(p => new ContourPoint((float)p.X, (float)p.Y)).ToList();
            if (contour.Count < 3)
                contour = SldSiteMapper.BuildRectangleContour(f.X ?? 0, f.Y ?? 0, f.B ?? 1, f.L ?? 1, f.AlfaDeg ?? 0).ToList();

            var isHi = HighlightedFoundationId == f.Id;
            var hex = GroundFoundationTreeNode.KindColor(f.Kind);
            var stroke = (Brush)new BrushConverter().ConvertFromString(hex)!;
            var fillColor = ((SolidColorBrush)stroke).Color;
            var poly = new Polygon
            {
                Stroke = isHi ? Brushes.Black : stroke,
                StrokeThickness = isHi ? 2.5 : 1.4,
                Fill = new SolidColorBrush(Color.FromArgb(isHi ? (byte)95 : (byte)45, fillColor.R, fillColor.G, fillColor.B))
            };
            foreach (var pt in contour)
                poly.Points.Add(ToScreen(pt.X, pt.Y));
            PlotCanvas.Children.Add(poly);

            var c = FoundationCentroid.Get(f);
            var cs = ToScreen(c.X, c.Y);
            AddPointLabel(f.Name, cs.X, cs.Y, 2, -8, isHi ? Brushes.Black : stroke, 10, isHi, w, h);
        }

        // Линии разрезов
        foreach (var sec in b.Sections)
        {
            var pts = GroundInterpolationService.ParsePoints(sec.PointsJson);
            if (pts.Count < 2) continue;
            var pl = new Polyline
            {
                Stroke = Brushes.Crimson,
                StrokeThickness = 1.6,
                StrokeDashArray = [6, 3]
            };
            foreach (var p in pts)
                pl.Points.Add(ToScreen(p.X, p.Y));
            PlotCanvas.Children.Add(pl);

            var p0 = ToScreen(pts[0].X, pts[0].Y);
            AddPointLabel(sec.Name, p0.X, p0.Y, 4, -14, Brushes.Crimson, 10, true, w, h);
        }

        // Скважины
        foreach (var bore in b.Bores)
        {
            var sp = ToScreen(bore.X, bore.Y);
            var isHi = HighlightedBoreId == bore.Id;
            double r = isHi ? 7 : 5;
            var ell = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Fill = isHi ? Brushes.OrangeRed : Brushes.RoyalBlue,
                Stroke = Brushes.White,
                StrokeThickness = 1.4
            };
            Canvas.SetLeft(ell, sp.X - r);
            Canvas.SetTop(ell, sp.Y - r);
            PlotCanvas.Children.Add(ell);
            AddPointLabel($"{bore.Name} ({bore.ZTop:F2})", sp.X, sp.Y, r + 3, -7, isHi ? Brushes.OrangeRed : Brushes.Black, 10.5, isHi, w, h);
        }

        // Маркер клик-интерполяции
        if (_marker is var (mx, my))
        {
            var mp = ToScreen(mx, my);
            PlotCanvas.Children.Add(new Line { X1 = mp.X - 8, Y1 = mp.Y, X2 = mp.X + 8, Y2 = mp.Y, Stroke = Brushes.DarkMagenta, StrokeThickness = 1.8 });
            PlotCanvas.Children.Add(new Line { X1 = mp.X, Y1 = mp.Y - 8, X2 = mp.X, Y2 = mp.Y + 8, Stroke = Brushes.DarkMagenta, StrokeThickness = 1.8 });
        }

        if (b.Bores.Count == 0 && b.AllFoundations.Count == 0 && b.Sections.Count == 0)
            AddLabel(Loc.S("GroundLblNoDataToPlot"), 18, 18, Brushes.Gray, 12, false);
    }

    void DrawGrid(double w, double h)
    {
        var (x0, yMax) = ToWorld(new Point(0, 0));
        var (xMax, y0) = ToWorld(new Point(w, h));
        double rawStep = 80.0 / Math.Max(0.01, _scale);
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, rawStep))));
        double step = rawStep / mag switch { < 2 => mag, < 5 => 2 * mag, _ => 5 * mag };

        var pen = new SolidColorBrush(Color.FromRgb(232, 236, 242));
        for (double x = Math.Floor(x0 / step) * step; x <= xMax; x += step)
        {
            var sx = ToScreen(x, 0).X;
            PlotCanvas.Children.Add(new Line { X1 = sx, Y1 = 0, X2 = sx, Y2 = h, Stroke = pen, StrokeThickness = 1 });
            AddLabel($"{x:0.#}", sx + 2, h - 16, Brushes.Gray, 9, false);
        }
        for (double y = Math.Floor(y0 / step) * step; y <= yMax; y += step)
        {
            var sy = ToScreen(0, y).Y;
            PlotCanvas.Children.Add(new Line { X1 = 0, Y1 = sy, X2 = w, Y2 = sy, Stroke = pen, StrokeThickness = 1 });
            AddLabel($"{y:0.#}", 3, sy + 1, Brushes.Gray, 9, false);
        }
    }

    void AddPointLabel(string text, double anchorX, double anchorY, double offsetX, double offsetY, Brush brush, double fontSize, bool bold, double w, double h)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontSize = fontSize,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double tw = tb.DesiredSize.Width;
        double th = tb.DesiredSize.Height;

        double left = anchorX + offsetX;
        if (left + tw > w - 6)
            left = anchorX - offsetX - tw;
        left = Math.Clamp(left, 4, Math.Max(4, w - tw - 4));
        double top = Math.Clamp(anchorY + offsetY, 2, Math.Max(2, h - th - 2));

        Canvas.SetLeft(tb, left);
        Canvas.SetTop(tb, top);
        PlotCanvas.Children.Add(tb);
    }

    void AddLabel(string text, double left, double top, Brush brush, double fontSize, bool bold)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontSize = fontSize,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
        Canvas.SetLeft(tb, left);
        Canvas.SetTop(tb, top);
        PlotCanvas.Children.Add(tb);
    }

    void PlotCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Width < 10 && SiteBundle != null) FitToView();
        else Redraw();
    }

    void PlotCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = e.GetPosition(PlotCanvas);
        var (wx, wy) = ToWorld(pos);
        var factor = e.Delta > 0 ? 1.18 : 1.0 / 1.18;
        _scale = Math.Clamp(_scale * factor, 0.2, 500.0);
        _offsetX = pos.X - wx * _scale;
        _offsetY = pos.Y + wy * _scale;
        Redraw();
    }

    void PlotCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _downMouse = _lastMouse = e.GetPosition(PlotCanvas);
        _moved = false;
        if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Left)
        {
            _isPanning = true;
            PlotCanvas.CaptureMouse();
        }
    }

    void PlotCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        var pos = e.GetPosition(PlotCanvas);
        if ((pos - _downMouse).Length > 4) _moved = true;
        _offsetX += pos.X - _lastMouse.X;
        _offsetY += pos.Y - _lastMouse.Y;
        _lastMouse = pos;
        Redraw();
    }

    void PlotCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        PlotCanvas.ReleaseMouseCapture();

        if (!_moved && e.ChangedButton == MouseButton.Left && IsClickInterpolateEnabled)
        {
            var (wx, wy) = ToWorld(e.GetPosition(PlotCanvas));
            _marker = (wx, wy);
            Redraw();
            PointClicked?.Invoke(Math.Round(wx, 3), Math.Round(wy, 3));
        }
    }
}
