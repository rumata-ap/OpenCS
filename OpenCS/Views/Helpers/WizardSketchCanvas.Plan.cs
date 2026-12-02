using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Utilites;

namespace OpenCS.Views.Helpers;

/// <summary>
/// План плиты: одинаковый масштаб по U (X) и V (Y, вверх), контур по центру; сетка КЭ светлыми линиями, равномерная
/// нагрузка — заливкой с подписью, опёртые кромки — штриховкой снаружи (шарнир — редкие засечки, защемление — частая
/// косая), колонны — квадратами (защемление — залитый), силы из плоскости — кружком с крестом; размеры по X снизу, по Y
/// справа.
/// </summary>
public sealed partial class WizardSketchCanvas
{
    const double PlanHatch = 9, ColumnHalf = 5, ForceR = 7;

    static readonly Pen GridPen = FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD))), 0.6);
    static readonly Pen PlateEdgePen = FrozenPen(BeamBrush, 1.4);
    static readonly Pen SupportedEdgePen = FrozenPen(BeamBrush, 3);

    void RenderPlan(DrawingContext dc, WizardSketch s, double w, double h)
    {
        int rows = s.Items.OfType<SketchDimension>().Select(d => d.Row).DefaultIfEmpty(-1).Max() + 1;
        int cols = s.Items.OfType<SketchDimensionV>().Select(d => d.Col).DefaultIfEmpty(-1).Max() + 1;
        double left = SideMargin, right = SideMargin / 2 + PlanHatch + DimGap + cols * DimRow;
        double top = LabelH + PlanHatch + 12, bottom = PlanHatch + DimGap + rows * DimRow;
        double fw = w - left - right, fh = h - top - bottom;
        if (fw <= 10 || fh <= 10) return;
        double du = s.UMax - s.UMin, dv = s.VMax - s.VMin;
        double k = Math.Min(fw / du, fh / dv);
        double x0 = left + (fw - k * du) / 2, y0 = top + (fh - k * dv) / 2 + k * dv;
        double X(double u) => x0 + (u - s.UMin) * k;
        double Y(double v) => y0 - (v - s.VMin) * k;

        var typeface = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string t, Brush b) => new(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, TextSize, b, ppd);
        void Label(string t, Brush b, double x, double y)
        {
            var ft = Text(t, b);
            dc.DrawRoundedRectangle(LabelBack, null, new Rect(x - 2, y, ft.Width + 4, ft.Height), 2, 2);
            dc.DrawText(ft, new Point(x, y));
        }

        var plate = s.Items.OfType<SketchPlate>().FirstOrDefault();
        var rect = plate == null ? Rect.Empty : new Rect(new Point(X(plate.U1), Y(plate.V1)), new Point(X(plate.U2), Y(plate.V2)));

        if (plate != null && s.Items.OfType<SketchAreaLoad>().FirstOrDefault() is { } load)
            dc.DrawRectangle(LoadFill, null, rect);
        if (plate != null && s.Items.OfType<SketchMeshGrid>().FirstOrDefault() is { } grid && grid.Step * k >= 3)
        {
            for (double u = plate.U1 + grid.Step; u < plate.U2 - 1e-9; u += grid.Step)
                dc.DrawLine(GridPen, new Point(X(u), rect.Top), new Point(X(u), rect.Bottom));
            for (double v = plate.V1 + grid.Step; v < plate.V2 - 1e-9; v += grid.Step)
                dc.DrawLine(GridPen, new Point(rect.Left, Y(v)), new Point(rect.Right, Y(v)));
        }
        if (plate != null) dc.DrawRectangle(null, PlateEdgePen, rect);

        foreach (var e in s.Items.OfType<SketchEdgeSupport>())
        {
            var a = new Point(X(e.U1), Y(e.V1));
            var b = new Point(X(e.U2), Y(e.V2));
            dc.DrawLine(SupportedEdgePen, a, b);
            // внешняя нормаль на экране: V вверх → минус по Y
            var n = new Vector(e.NU, -e.NV);
            var t = b - a;
            double len = t.Length;
            if (len < 1) continue;
            t /= len;
            bool fixedEdge = e.Kind == SketchPlanSupport.Fixed;
            double step = fixedEdge ? 5 : 12;
            for (double d = fixedEdge ? 0 : step / 2; d <= len + 1e-6; d += step)
            {
                var p = a + t * d;
                var q = fixedEdge ? p + n * PlanHatch - t * 5 : p + n * (PlanHatch - 2);
                dc.DrawLine(SupportPen, p, q);
            }
        }

        foreach (var c in s.Items.OfType<SketchColumn>())
        {
            var r = new Rect(X(c.U) - ColumnHalf, Y(c.V) - ColumnHalf, 2 * ColumnHalf, 2 * ColumnHalf);
            dc.DrawRectangle(c.Kind == SketchPlanSupport.Fixed ? BeamBrush : Brushes.White, SupportPen, r);
        }

        if (ShowNodeLabels && plate != null)
        {
            var center = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            foreach (var l in s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node))
            {
                // подпись — внутрь плиты от узла
                double x = X(l.U), y = Y(l.V);
                var ft = Text(l.Text, DimBrush);
                double lx = x < center.X - 1 ? x + 6 : x > center.X + 1 ? x - 6 - ft.Width : x + 6;
                double ly = y > center.Y + 1 ? y - 4 - ft.Height : y < center.Y - 1 ? y + 4 : y + 4;
                Label(l.Text, DimBrush, lx, ly);
            }
        }

        foreach (var f in s.Items.OfType<SketchNormalForce>())
        {
            var c = new Point(X(f.U), Y(f.V));
            dc.DrawEllipse(Brushes.White, PointPen, c, ForceR, ForceR);
            double d = ForceR * 0.7;
            if (f.Value > 0)
            {
                // вниз (от зрителя) — крест, вверх — точка
                dc.DrawLine(PointPen, new Point(c.X - d, c.Y - d), new Point(c.X + d, c.Y + d));
                dc.DrawLine(PointPen, new Point(c.X - d, c.Y + d), new Point(c.X + d, c.Y - d));
            }
            else dc.DrawEllipse(PointBrush, null, c, 2, 2);
            Label(Number(Math.Abs(f.Value)) + " " + Loc.S("WizardUnitKn"), PointBrush, c.X + ForceR + 3, c.Y - ForceR - LabelH + 4);
        }

        if (plate != null && s.Items.OfType<SketchAreaLoad>().FirstOrDefault() is { } area)
            Label($"q = {Number(Math.Abs(area.Q))} {Loc.S("WizardUnitKpa")}" + (area.Q < 0 ? " ↑" : ""), LoadBrush,
                rect.Left, rect.Top - PlanHatch - LabelH - 2);

        double baseY = Y(s.VMin);
        foreach (var d in s.Items.OfType<SketchDimension>())
            DrawDimension(dc, X(d.U1), X(d.U2), baseY + PlanHatch + DimGap + d.Row * DimRow, baseY + PlanHatch + 2 - SupportH - 8,
                Number(d.Value) + " " + Loc.S("WizardUnitM"), Text, EdgeSide(s, d));
        double rightX = X(s.UMax);
        foreach (var d in s.Items.OfType<SketchDimensionV>())
            DrawDimensionV(dc, Y(d.V1), Y(d.V2), rightX + PlanHatch + DimGap + d.Col * DimRow, rightX + PlanHatch - 6,
                Number(d.Value) + " " + Loc.S("WizardUnitM"), Text);
    }
}
