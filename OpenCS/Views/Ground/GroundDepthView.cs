using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CSground.Calculations.Sp22;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS.Views.Ground;

public class GroundDepthView : FrameworkElement
{
    sealed record Series(string Key, StressRow[] Rows, double Hc, GroundVertical? Profile)
    {
        public double[] Total { get; } = GroundResultsVM.Cumulative(Rows);
    }

    readonly List<Series> series = [];
    double? cursor;

    public void Set(StressRow[] data, double depth)
    {
        series.Clear();
        if (data.Length > 0) series.Add(new("", data, depth, null));
        cursor = null;
        InvalidateVisual();
    }

    public void Compare(GroundVertical? a, GroundVertical? b)
    {
        series.Clear();
        if (a != null) series.Add(new("A", a.Rows, a.Hc, a));
        if (b != null) series.Add(new("B", b.Rows, b.Hc, b));
        cursor = null;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        cursor = e.GetPosition(this).Y;
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        cursor = null;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        if (series.Count == 0 || ActualHeight < 94 || ActualWidth < 450) return;
        var rows = series.SelectMany(s => s.Rows);
        double depth = series.Max(s => Math.Max(s.Hc, s.Rows[^1].Z));
        if (depth <= 0) return;
        double bottom = ActualHeight - 8 - 19 * series.Count;
        double y(double z) => 24 + z * (bottom - 24) / depth;
        bool geology = series[0].Profile != null;
        double left = geology ? 72 + 88 * series.Count : 112;
        double w = (ActualWidth - left) / 3;
        void Label(string s, double x, double top, Brush? ink = null) =>
            GroundResultMapView.Text(this, dc, s, new(x, top), Brushes.White, ink);
        Label(Loc.S("GroundCalcZ"), 4, 1);
        Label(Loc.S("GrStress"), left, 1);
        Label(Loc.S("GroundCalcSiMm"), left + w, 1);
        Label(Loc.S("GrTotal"), left + 2 * w, 1);
        var grid = new Pen(Brushes.LightSteelBlue, 1);
        for (int i = 0; i <= 4; i++)
        {
            var z = depth * i / 4;
            dc.DrawLine(grid, new(62, y(z)), new(ActualWidth, y(z)));
            Label(z.ToString("G4"), 4, y(z) - 7);
        }
        var values = new[]
        {
            rows.SelectMany(r => new[] { r.SigmaG, r.SigmaP }),
            rows.Select(r => r.SiMm),
            series.SelectMany(s => s.Total)
        };
        var lo = values.Select(v => Math.Min(0, v.Min())).ToArray();
        var hi = values.Select(v => Math.Max(0, v.Max())).ToArray();
        double Axis(int col, double v) => left + w * (col + .04 + .90 * (v - lo[col]) / Math.Max(1e-8, hi[col] - lo[col]));
        for (int i = 0; i < 3; i++)
            dc.DrawLine(grid, new(Axis(i, 0), y(0)), new(Axis(i, 0), bottom));

        double mark = Math.Clamp(cursor ?? bottom, 24, bottom);
        double selected = depth * (mark - 24) / (bottom - 24);
        for (int j = 0; j < series.Count; j++)
        {
            var s = series[j];
            bool dashed = s.Key == "B";
            Pen Stroke(Brush brush) => new(brush, 1.8) { DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid };
            var gravity = Stroke(Brushes.RoyalBlue);
            var pressure = Stroke(Brushes.DarkOrange);
            var total = Stroke(Brushes.SteelBlue);
            var layer = Stroke(Brushes.Teal);
            if (s.Profile is { } p)
            {
                double x = 68 + 88 * j;
                Label($"{Loc.S("GrProbeSoil")} {s.Key}", x, 1);
                double waterDepth = p.Fl - (p.Bore.Wl ?? double.NaN);
                double? water = waterDepth >= 0 && waterDepth <= depth ? y(waterDepth) : null;
                double waterTop = Math.Clamp((water ?? 0) - 10, 24, bottom - 16);
                foreach (var l in p.Bore.Layers)
                {
                    double top = Math.Max(0, p.Fl - l.AbsTop), end = Math.Min(s.Hc, p.Fl - l.AbsBot);
                    if (end <= top) continue;
                    double first = y(top), last = y(end);
                    dc.DrawRectangle(Brushes.AliceBlue, grid, new Rect(x, first, 81, last - first));
                    if (water.HasValue && waterTop < last && waterTop + 20 > first)
                    {
                        if (waterTop - first > last - waterTop - 20) last = waterTop;
                        else first = waterTop + 20;
                    }
                    if (last - first >= 18)
                        Label(l.Name.Length <= 9 ? l.Name : l.Name[..8] + "…", x + 2, (first + last) / 2 - 9);
                }
                if (water.HasValue)
                {
                    dc.DrawLine(gravity, new(x, water.Value), new(x + 81, water.Value));
                    Label($"{Loc.S("GrWater")} {waterDepth:G3}", x, waterTop, Brushes.RoyalBlue);
                }
            }

            // Одна полилиния на величину сохраняет фазу пунктира B даже у тонких слоёв.
            void Curve(Pen pen, int col, Func<int, double> value, double initial)
            {
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    ctx.BeginFigure(new(Axis(col, initial), y(col == 0 ? s.Rows[0].Z : 0)), false, false);
                    for (int i = 0; i < s.Rows.Length; i++)
                        ctx.LineTo(new(Axis(col, value(i)), y(s.Rows[i].Z)), true, false);
                }
                dc.DrawGeometry(null, pen, path);
            }
            Curve(gravity, 0, i => s.Rows[i].SigmaG, s.Rows[0].SigmaG);
            Curve(pressure, 0, i => s.Rows[i].SigmaP, s.Rows[0].SigmaP);
            Curve(total, 2, i => s.Total[i], 0);
            foreach (var r in s.Rows)
            {
                var bar = new Rect(new Point(Axis(1, 0), y(r.Z - r.H)), new Point(Axis(1, r.SiMm), y(r.Z)));
                dc.DrawRectangle(dashed ? null : Brushes.LightSeaGreen, dashed ? layer : null, bar);
            }
            if (s.Hc > 0) dc.DrawLine(Stroke(Brushes.SlateGray), new(left, y(s.Hc)), new(ActualWidth, y(s.Hc)));
            double line = bottom + 6 + 19 * j;
            Label($"{s.Key}  {Loc.S("GroundCalcHc")} {s.Hc:G4}", 4, line);
            int k = cursor.HasValue ? Array.FindIndex(s.Rows, r => r.Z >= selected - 1e-9) : s.Rows.Length - 1;
            if (k < 0) continue;
            var row = s.Rows[k];
            if (cursor.HasValue && geology) Label($"z = {row.Z:G4}", 110, line);
            Label(row.SigmaG.ToString("G5"), left, line, Brushes.RoyalBlue);
            Label(row.SigmaP.ToString("G5"), left + .46 * w, line, Brushes.DarkOrange);
            Label(row.SiMm.ToString("G5"), left + w, line, Brushes.Teal);
            Label(s.Total[k].ToString("G5"), left + 2 * w, line);
        }
        if (cursor.HasValue)
        {
            dc.DrawLine(new Pen(Brushes.Maroon, 1) { DashStyle = DashStyles.Dash }, new(0, mark), new(ActualWidth, mark));
            Label(selected.ToString("G4"), 4, mark - 9, Brushes.Maroon);
        }
    }
}
