using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CSground.Calculations.Sp22;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS.Views.Ground;

public class GroundDepthView : FrameworkElement
{
    StressRow[] rows = [];
    double[] total = [];
    double hc;
    double? cursor;
    public void Set(StressRow[] data, double depth)
    {
        rows = data;
        total = GroundResultsVM.Cumulative(rows);
        hc = depth;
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
        if (rows.Length == 0 || ActualHeight < 72) return;
        double depth = Math.Max(hc, rows.Max(r => r.Z));
        if (depth <= 0) return;
        double y(double z) => 28 + z * (ActualHeight - 57) / depth;
        double w = (ActualWidth - 90) / 3;
        double stress = Math.Max(1, rows.Max(r => Math.Max(Math.Abs(r.SigmaG), Math.Abs(r.SigmaP))));
        double delta = Math.Max(.000001, rows.Max(r => Math.Abs(r.SiMm)));
        double sum = Math.Max(.000001, total.Max(Math.Abs));
        void Label(string s, double x, double top, Brush? ink = null) => GroundResultMapView.Text(this, dc, s, new(x, top), Brushes.White, ink);
        Label(Loc.S("GroundCalcZ"), 4, 2);
        Label(Loc.S("GrStress"), 75, 2);
        Label(Loc.S("GroundCalcSiMm"), 75 + w, 2);
        Label(Loc.S("GrTotal"), 75 + 2 * w, 2);
        var grid = new Pen(Brushes.LightSteelBlue, 1);
        for (int i = 0; i <= 4; i++)
        {
            var z = depth * i / 4;
            dc.DrawLine(grid, new(64, y(z)), new(ActualWidth, y(z)));
            Label(z.ToString("G4"), 4, y(z) - 7);
        }
        double Axis(int col, double v, double max) => 75 + w * col + w * (.16 + .75 * v / max);
        for (int i = 0; i < 3; i++) dc.DrawLine(grid, new(Axis(i, 0, 1), y(0)), new(Axis(i, 0, 1), y(depth)));
        for (int i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            double y1 = y(r.Z - r.H), y2 = y(r.Z);
            dc.DrawRectangle(Brushes.LightSeaGreen, null, new Rect(new Point(Axis(1, 0, delta), y1),
                new Point(Axis(1, r.SiMm, delta), y2)));
            dc.DrawLine(new Pen(Brushes.SteelBlue, 2), new(Axis(2, i == 0 ? 0 : total[i - 1], sum), y1), new(Axis(2, total[i], sum), y2));
            var prev = i == 0 ? r : rows[i - 1];
            dc.DrawLine(new Pen(Brushes.RoyalBlue, 2), new(Axis(0, prev.SigmaG, stress), y1), new(Axis(0, r.SigmaG, stress), y2));
            dc.DrawLine(new Pen(Brushes.DarkOrange, 2), new(Axis(0, prev.SigmaP, stress), y1), new(Axis(0, r.SigmaP, stress), y2));
        }
        if (hc > 0) { dc.DrawLine(grid, new(0, y(hc)), new(ActualWidth, y(hc))); Label($"{Loc.S("GroundCalcHc")}  {hc:G4}", 4, ActualHeight - 21); }
        var k = cursor.HasValue ? Array.FindIndex(rows, r => y(r.Z) >= cursor.Value) : -1;
        if (k < 0) k = rows.Length - 1;
        var row = rows[k];
        double mark = y(row.Z);
        dc.DrawLine(new Pen(Brushes.Maroon, 1) { DashStyle = DashStyles.Dash }, new(0, mark), new(ActualWidth, mark));
        Label(row.Z.ToString("G4"), 4, mark - 10);
        Label(row.SigmaG.ToString("G5"), 80, mark - 10, Brushes.RoyalBlue);
        Label(row.SigmaP.ToString("G5"), 80 + .42 * w, mark - 10, Brushes.DarkOrange);
        Label(row.SiMm.ToString("G5"), 80 + w, mark - 10);
        Label(total[k].ToString("G5"), 80 + 2 * w, mark - 10);
    }
}
