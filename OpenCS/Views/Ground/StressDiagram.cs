using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CSground.Calculations.Sp22;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Эпюры по расчётной вертикали. Указатель привязывается к границе подслоя.</summary>
public sealed class StressDiagram : FrameworkElement
{
    readonly record struct Sample(double Z, double G, double P, double Y, StressRow? Row);
    Sample[] samples = [];
    double? elevation;
    int selected, hover = -1;
    Action<StressRow?>? pick;
    const double Top = 32;
    double Bottom => ActualHeight - 52;
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(37, 55, 75));
    static readonly Brush Gravity = new SolidColorBrush(Color.FromRgb(30, 99, 182));
    static readonly Brush Pressure = new SolidColorBrush(Color.FromRgb(201, 82, 12));
    static readonly Brush Unload = new SolidColorBrush(Color.FromRgb(0, 124, 109));

    public StressDiagram()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        ClipToBounds = true;
    }

    public void Set(GroundReport report, double? fl, Action<StressRow?> select)
    {
        elevation = fl;
        pick = select;
        var points = new List<Sample>();
        if (report.AtBase is { } b) points.Add(new(0, b.SigmaG, b.SigmaP, b.SigmaY, null));
        points.AddRange(report.Layers.Select(r => new Sample(r.Z, r.SigmaG, r.SigmaP, r.SigmaY, r)));
        samples = points.ToArray();
        selected = samples.Length - 1;
        hover = -1;
        InvalidateVisual();
    }

    public void Select(StressRow? row)
    {
        int i = Array.FindIndex(samples, s => s.Row == row);
        selected = i < 0 ? samples.Length - 1 : i;
        InvalidateVisual();
    }

    int Nearest(double y)
    {
        if (samples.Length == 0 || Bottom <= Top || y < Top - 8 || y > Bottom + 8) return -1;
        double z = (y - Top) * samples[^1].Z / (Bottom - Top);
        int lo = 0, hi = samples.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (z > (samples[mid].Z + samples[mid + 1].Z) / 2) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    void Hover(int index)
    {
        if (hover == index) return;
        hover = index;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e) => Hover(Nearest(e.GetPosition(this).Y));
    protected override void OnMouseLeave(MouseEventArgs e) => Hover(-1);

    void Pin(int index)
    {
        if (index < 0 || index >= samples.Length) return;
        selected = index;
        hover = -1;
        pick?.Invoke(samples[index].Row);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        Pin(Nearest(e.GetPosition(this).Y));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int index = e.Key switch
        {
            Key.Up => selected - 1, Key.Down => selected + 1,
            Key.Home => 0, Key.End => samples.Length - 1, _ => -1
        };
        if (index < 0 || index >= samples.Length) return;
        Pin(index);
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        var culture = CultureInfo.CurrentCulture;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string text, double x, double y, Brush brush, double align = 0, bool bold = false)
        {
            var label = new FormattedText(text, culture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
                    bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), 12, brush, dpi);
            dc.DrawText(label, new(x - align * label.Width, y - label.Height / 2));
        }
        if (samples.Length == 0 || samples[^1].Z <= 0) return;
        if (h < 120 || w < 300)
        {
            Text(Loc.S("GroundStressOpen"), w / 2, h / 2, Ink, .5);
            return;
        }
        double left = elevation.HasValue ? 118 : 58, right = w - 36;
        double depth = samples[^1].Z;
        double low = Math.Min(0, samples.Min(s => Math.Min(s.G, Math.Min(s.P, s.Y))));
        double high = Math.Max(0, samples.Max(s => Math.Max(s.G, Math.Max(s.P, s.Y))));
        double raw = Math.Max(1e-8, high - low) / Math.Clamp((int)((right - left) / 55), 2, 10);
        static double NiceStep(double size)
        {
            double unit = Math.Pow(10, Math.Floor(Math.Log10(size)));
            double ratio = size / unit;
            return unit * (ratio <= 1 ? 1 : ratio <= 2 ? 2 : ratio <= 2.5 ? 2.5 : ratio <= 5 ? 5 : 10);
        }
        double step = NiceStep(raw);
        double min = Math.Floor(low / step) * step;
        int n = Math.Max(1, (int)Math.Ceiling((high - min) / step));
        double X(double v) => left + (v - min) * (right - left) / (n * step);
        double Y(double z) => Top + z * (Bottom - Top) / depth;
        var grid = new Pen(Brushes.Gainsboro, 1);
        var edge = new Pen(Brushes.LightSlateGray, 1);
        if (elevation.HasValue) Text(Loc.S("GroundStressLevel"), 59, 12, Ink, 1, true);
        Text(Loc.S("GroundCalcZ"), left - 12, 12, Ink, 1, true);
        for (int i = 0; i <= n; i++)
        {
            double v = min + i * step;
            dc.DrawLine(v == 0 ? edge : grid, new(X(v), Top), new(X(v), Bottom));
            Text(v.ToString("G4"), X(v), 12, Ink, .5);
        }
        double dz = NiceStep(depth * 22 / (Bottom - Top));
        int count = Math.Max(1, (int)Math.Floor((depth - 18 * depth / (Bottom - Top)) / dz) + 1);
        for (int i = 0; i <= count; i++)
        {
            double z = i == count ? depth : dz * i, y = Y(z);
            bool boundary = i == 0 || i == count;
            dc.DrawLine(boundary ? edge : grid, new(left, y), new(right, y));
            if (elevation is double fl) Text((fl - z).ToString("F3"), 59, y, Ink, 1, boundary);
            Text(z.ToString("F3"), left - 12, y, Ink, 1, boundary);
        }
        Text(Loc.S("GroundStressFL"), right + 7, Top, Ink, 0, true);
        Text(Loc.S("GroundStressHc"), right + 7, Bottom, Ink, 0, true);

        int active = hover >= 0 ? hover : selected;
        var s = samples[active];
        dc.DrawLine(new Pen(Ink, 1) { DashStyle = DashStyles.Dash }, new(left, Y(s.Z)), new(right, Y(s.Z)));
        void Curve(Func<Sample,double> value, Brush color, bool dashed = false)
        {
            var pen = new Pen(color, 2) { DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid };
            Point PointAt(Sample p) => new(X(value(p)), Y(p.Z));
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(PointAt(samples[0]), false, false);
                for (int i = 1; i < samples.Length; i++) ctx.LineTo(PointAt(samples[i]), true, false);
            }
            dc.DrawGeometry(null, pen, path);
            double last = double.NegativeInfinity;
            foreach (var p in samples)
            {
                if (Y(p.Z) - last < 10 && p != samples[^1]) continue;
                dc.DrawEllipse(Brushes.White, new Pen(color, 1.4), PointAt(p), 2.4, 2.4);
                last = Y(p.Z);
            }
            dc.DrawEllipse(color, new Pen(Brushes.White, 1.3), PointAt(s), 4.5, 4.5);
        }
        Curve(p => p.G, Gravity);
        Curve(p => p.P, Pressure);
        Curve(p => p.Y, Unload, true);
        string level = elevation is double datum ? string.Format(Loc.S("GroundStressAt"), datum - s.Z) : "";
        string key = s.Z == 0 ? "GroundStressBase" : active == samples.Length - 1 ? "GroundStressLimit" : "GroundStressDepth";
        Text(string.Format(Loc.S(key), s.Z) + level, 6, h - 31, Ink, 0, true);
        Text(string.Format(Loc.S("GroundStressG"), s.G), 6, h - 12, Gravity, 0, true);
        Text(string.Format(Loc.S("GroundStressP"), s.P), w / 2, h - 12, Pressure, .5, true);
        Text(string.Format(Loc.S("GroundStressY"), s.Y), w - 6, h - 12, Unload, 1, true);
    }
}
