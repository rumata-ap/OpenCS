using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Utilites;

namespace OpenCS.Views.Helpers;

/// <summary>
/// Двумерный эскиз (рама, ферма): одинаковый масштаб по U и V, схема по центру; распределённые нагрузки — над своим
/// уровнем, горизонтальные силы — стрелками к узлу, опоры — под узлами, размеры по X снизу и по Z справа.
/// </summary>
public sealed partial class WizardSketchCanvas
{
    const double PlaneForceU = 40, HingeR = 4, HingeOffset = 7;

    void RenderPlane(DrawingContext dc, WizardSketch s, double w, double h)
    {
        int rows = s.Items.OfType<SketchDimension>().Select(d => d.Row).DefaultIfEmpty(-1).Max() + 1;
        int cols = s.Items.OfType<SketchDimensionV>().Select(d => d.Col).DefaultIfEmpty(-1).Max() + 1;
        double left = SideMargin + PlaneForceU + 10, right = SideMargin + cols * DimRow;
        // номера узлов над верхними узлами: полосы нагрузок поднимаются над ними
        double nodeLift = ShowNodeLabels && s.Items.OfType<SketchLabel>().Any(l => l.Kind == SketchLabelKind.Node && !l.Below) ? LabelH + 2 : 0;
        double top = Math.Max(LoadMaxH + LabelH + 10, PointArrow + LabelH + 6) + nodeLift, bottom = SupportH + 8 + DimGap + rows * DimRow;
        double fw = w - left - right, fh = h - top - bottom;
        if (fw <= 10 || fh <= 10) return;
        double du = s.UMax - s.UMin, dv = s.VMax - s.VMin;
        double k = Math.Min(fw / du, fh / dv);
        double x0 = left + (fw - k * du) / 2, y0 = top + (fh - k * dv) / 2 + k * dv;
        double X(double u) => x0 + (u - s.UMin) * k;
        double Y(double v) => y0 - (v - s.VMin) * k;

        var typeface = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Sized(string t, Brush b, double size) => new(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, b, ppd);
        FormattedText Text(string t, Brush b) => Sized(t, b, TextSize);
        void Label(string t, Brush b, double x, double y, double align) => LabelSized(t, b, x, y, align, TextSize);
        void LabelSized(string t, Brush b, double x, double y, double align, double size)
        {
            var ft = Sized(t, b, size);
            var at = new Point(x - ft.Width * align, y);
            dc.DrawRoundedRectangle(LabelBack, null, new Rect(at.X - 2, at.Y, ft.Width + 4, ft.Height), 2, 2);
            dc.DrawText(ft, at);
        }

        // нагрузки на ригели — по уровням, ярусами как у балки
        var loads = s.Items.OfType<SketchDistributed>().ToList();
        double qMax = loads.Select(l => Math.Max(Math.Abs(l.Q1), Math.Abs(l.Q2))).DefaultIfEmpty(0).Max();
        var points = s.Items.OfType<SketchPoint>().ToList();
        // подписи нагрузок обходят стойки (вертикальные стержни) так же, как сосредоточенные воздействия
        var columnXs = s.Items.OfType<SketchMember>().Where(m => Math.Abs(m.U1 - m.U2) < 1e-9).Select(m => X(m.U1)).Distinct().ToList();
        // нагрузка с подписью не должна доставать до ригеля этажом выше: высота — по наименьшему шагу уровней
        // горизонтальных стержней (у наклонного пояса фермы уровни узлов отличаются на сантиметры)
        var levels = s.Items.OfType<SketchMember>().Where(m => Math.Abs(m.V1 - m.V2) < 1e-9 && Math.Abs(m.U1 - m.U2) > 1e-9)
            .Select(m => Math.Round(m.V1, 9)).Append(Math.Round(s.VMin, 9)).Distinct().Order().ToList();
        double gapPx = levels.Zip(levels.Skip(1), (a, b) => (b - a) * k).DefaultIfEmpty(double.MaxValue).Min();
        double loadH = Math.Clamp(gapPx - LabelH - 10, 2 * LoadMinH, LoadMaxH);
        foreach (var level in loads.GroupBy(l => Math.Round(l.V, 9)))
        {
            var placed = Stack(level.SelectMany(Split).ToList(), qMax, loadH);
            var pointXs = points.Where(p => Math.Abs(p.V - level.Key) < 1e-9).Select(p => X(p.U)).Concat(columnXs).ToList();
            for (int i = 0; i < placed.Count; i++)
            {
                var p = placed[i];
                double? labelX = null;
                if (i == 0 || !SameAsPrevious(placed[i - 1].Piece, p.Piece))
                {
                    int j = i;
                    while (j + 1 < placed.Count && SameAsPrevious(placed[j].Piece, placed[j + 1].Piece)) j++;
                    labelX = FreeLabelX(X(p.Piece.U1), X(placed[j].Piece.U2), pointXs);
                }
                DrawDistributed(dc, p, X(p.Piece.U1), X(p.Piece.U2), Y(level.Key) - nodeLift, Label, labelX);
            }
        }

        foreach (var m in s.Items.OfType<SketchMember>())
            dc.DrawLine(BeamPen, new Point(X(m.U1), Y(m.V1)), new Point(X(m.U2), Y(m.V2)));
        foreach (var sup in s.Items.OfType<SketchSupport>())
            DrawBaseSupport(dc, sup.Glyph, X(sup.U), Y(sup.V));
        foreach (var hg in s.Items.OfType<SketchHinge>())
        {
            var c = new Point(X(hg.U) + HingeOffset * hg.DU, Y(hg.V) - HingeOffset * hg.DV);
            dc.DrawEllipse(Brushes.White, SupportPen, c, HingeR, HingeR);
        }

        // подписи: теги стержней в середине, поверх — номера узлов (над узлом или под ним; у опоры снизу — правее)
        var labels = s.Items.OfType<SketchLabel>().ToList();
        if (ShowMemberLabels)
            foreach (var l in labels.Where(l => l.Kind == SketchLabelKind.Member))
                LabelSized(l.Text, LoadBrush, X(l.U), Y(l.V) - (LabelH - 1) / 2, 0.5, TextSize - 1);
        if (ShowNodeLabels)
        {
            var supports = s.Items.OfType<SketchSupport>().ToList();
            foreach (var l in labels.Where(l => l.Kind == SketchLabelKind.Node))
            {
                double x = X(l.U), y = Y(l.V);
                if (!l.Below) Label(l.Text, DimBrush, x + 4, y - LabelH - 1, 0);
                else if (supports.Any(sp => Math.Abs(sp.U - l.U) < 1e-9 && Math.Abs(sp.V - l.V) < 1e-9))
                    Label(l.Text, DimBrush, x + 6 + 10, y + 4, 0);
                else Label(l.Text, DimBrush, x, y + 4, 0.5);
            }
        }

        double baseY = Y(s.VMin);
        foreach (var d in s.Items.OfType<SketchDimension>())
            DrawDimension(dc, X(d.U1), X(d.U2), baseY + SupportH + DimGap + d.Row * DimRow, baseY, Number(d.Value) + " " + Loc.S("WizardUnitM"), Text,
                EdgeSide(s, d));
        double rightX = X(s.UMax);
        foreach (var d in s.Items.OfType<SketchDimensionV>())
            DrawDimensionV(dc, Y(d.V1), Y(d.V2), rightX + DimGap + d.Col * DimRow, rightX, Number(d.Value) + " " + Loc.S("WizardUnitM"), Text);

        foreach (var p in points)
        {
            double x = X(p.U), y = Y(p.V);
            string v = Number(Math.Abs(p.Value));
            if (p.Kind == SketchPointKind.ForceU)
            {
                // стрелка к узлу со стороны, откуда действует сила; подпись над хвостом
                double len = PlaneForceU * Math.Sign(p.Value);
                Arrow(dc, PointPen, PointBrush, new Point(x - len, y), new Point(x - 2 * Math.Sign(p.Value), y), 8);
                Label(v + " " + Loc.S("WizardUnitKn"), PointBrush, x - len, y - LabelH - 2, p.Value > 0 ? 0 : 1);
            }
            else DrawPoint(dc, new PointGroup(p.U, [p]), p, x, y, Label);
        }
    }

    /// <summary>Опора под узлом колонны: защемление — штрихованная «земля», шарнир — треугольник с землёй.</summary>
    static void DrawBaseSupport(DrawingContext dc, SketchSupportGlyph glyph, double x, double y)
    {
        if (glyph != SketchSupportGlyph.Fixed)
        {
            DrawSupport(dc, glyph, x, y, true);
            return;
        }
        const double half = 12;
        dc.DrawLine(SupportPen, new Point(x - half, y), new Point(x + half, y));
        for (double hx = x - half; hx < x + half; hx += 4)
            dc.DrawLine(SupportPen, new Point(hx + 4, y), new Point(hx, y + 6));
    }

    /// <summary>Вертикальный размер справа от схемы: выносные линии от края схемы, засечки, подпись вдоль линии.</summary>
    static void DrawDimensionV(DrawingContext dc, double y1, double y2, double x, double edgeX, string text,
        Func<string, Brush, FormattedText> make)
    {
        dc.DrawLine(DimPen, new Point(x, y1), new Point(x, y2));
        foreach (double y in new[] { y1, y2 })
        {
            dc.DrawLine(DimPen, new Point(edgeX + 8, y), new Point(x + 4, y));
            dc.DrawLine(DimPen, new Point(x - 3, y + 3), new Point(x + 3, y - 3));
        }
        var ft = make(text, DimBrush);
        if (ft.Width + 4 > Math.Abs(y1 - y2) && Math.Abs(y1 - y2) < 30) return;
        double cy = (y1 + y2) / 2;
        dc.PushTransform(new RotateTransform(-90, x, cy));
        dc.DrawText(ft, new Point(x - ft.Width / 2, cy - ft.Height - 1));
        dc.Pop();
    }
}
