using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CScore.Grids;

namespace OpenCS.Views.Helpers;

/// <summary>План сетки осей: подгонка по габариту, штрихпунктир, кружки с обозначениями в начале оси.</summary>
public sealed class GridPlanCanvas : FrameworkElement
{
    public static readonly DependencyProperty AxesProperty = DependencyProperty.Register(
        nameof(Axes), typeof(IReadOnlyList<GridAxis>), typeof(GridPlanCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<GridAxis>? Axes
    {
        get => (IReadOnlyList<GridAxis>?)GetValue(AxesProperty);
        set => SetValue(AxesProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        var axes = Axes?.Where(a => double.IsFinite(a.X1 + a.Y1 + a.X2 + a.Y2)).ToList();
        if (axes is not { Count: > 0 }) return;

        double minX = axes.Min(a => Math.Min(a.X1, a.X2)), maxX = axes.Max(a => Math.Max(a.X1, a.X2));
        double minY = axes.Min(a => Math.Min(a.Y1, a.Y2)), maxY = axes.Max(a => Math.Max(a.Y1, a.Y2));
        const double margin = 30;
        double width = Math.Max(1, ActualWidth - 2 * margin), height = Math.Max(1, ActualHeight - 2 * margin);
        double scale = Math.Min(width / Math.Max(maxX - minX, 1e-6), height / Math.Max(maxY - minY, 1e-6));
        double dx = margin + (width - (maxX - minX) * scale) / 2, dy = margin + (height - (maxY - minY) * scale) / 2;
        Point P(double x, double y) => new(dx + (x - minX) * scale, ActualHeight - dy - (y - minY) * scale);

        var line = new Pen(Brushes.DimGray, 1) { DashStyle = new DashStyle([10, 3, 2, 3], 0) };
        var circle = new Pen(Brushes.Black, 1);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var a in axes) dc.DrawLine(line, P(a.X1, a.Y1), P(a.X2, a.Y2));
        foreach (var a in axes)
        {
            var text = new FormattedText(a.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11, Brushes.Black, dip);
            var start = P(a.X1, a.Y1);
            var along = start - P(a.X2, a.Y2);
            if (along.Length > 0) along.Normalize();
            double r = Math.Max(10, text.Width / 2 + 3);
            var center = start + along * r;
            dc.DrawEllipse(Brushes.White, circle, center, r, r);
            dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        }
    }
}
