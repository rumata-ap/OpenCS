using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Utilites;

namespace OpenCS.Views.Helpers;

/// <summary>
/// Эскиз мастера схемы: рисует сцену <see cref="WizardSketch"/> с вписыванием по ширине (без зума). Ось — по середине
/// свободной высоты; нагрузки над осью, опоры и размерные цепочки под ней; высота трапеций — по наибольшей |q| сцены.
/// </summary>
public sealed partial class WizardSketchCanvas : FrameworkElement
{
    /// <summary>Сцена эскиза; null — пусто.</summary>
    public static readonly DependencyProperty SketchProperty = DependencyProperty.Register(nameof(Sketch), typeof(WizardSketch),
        typeof(WizardSketchCanvas), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Сцена эскиза; null — пусто.</summary>
    public WizardSketch? Sketch
    {
        get => (WizardSketch?)GetValue(SketchProperty);
        set => SetValue(SketchProperty, value);
    }

    /// <summary>Показывать номера узлов (<see cref="SketchLabelKind.Node"/>).</summary>
    public static readonly DependencyProperty ShowNodeLabelsProperty = DependencyProperty.Register(nameof(ShowNodeLabels),
        typeof(bool), typeof(WizardSketchCanvas), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Показывать номера узлов.</summary>
    public bool ShowNodeLabels
    {
        get => (bool)GetValue(ShowNodeLabelsProperty);
        set => SetValue(ShowNodeLabelsProperty, value);
    }

    /// <summary>Показывать теги стержней (<see cref="SketchLabelKind.Member"/>).</summary>
    public static readonly DependencyProperty ShowMemberLabelsProperty = DependencyProperty.Register(nameof(ShowMemberLabels),
        typeof(bool), typeof(WizardSketchCanvas), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Показывать теги стержней.</summary>
    public bool ShowMemberLabels
    {
        get => (bool)GetValue(ShowMemberLabelsProperty);
        set => SetValue(ShowMemberLabelsProperty, value);
    }

    const double SideMargin = 40, LoadMaxH = 40, LoadMinH = 8, ArrowStep = 25, PointArrow = 45, SupportH = 14,
        DimGap = 30, DimRow = 25, TextSize = 12, LabelH = 16, MomentR = 12;

    static readonly Brush BeamBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)));
    static readonly Brush LoadBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x15, 0x65, 0xC0)));
    static readonly Brush LoadFill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x15, 0x65, 0xC0)));
    static readonly Brush PointBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)));
    static readonly Brush DimBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)));
    static readonly Brush LabelBack = Frozen(new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)));
    static readonly Pen BeamPen = FrozenPen(BeamBrush, 3);
    static readonly Pen SupportPen = FrozenPen(BeamBrush, 1.2);
    static readonly Pen LoadPen = FrozenPen(LoadBrush, 1);
    static readonly Pen PointPen = FrozenPen(PointBrush, 1.6);
    static readonly Pen DimPen = FrozenPen(DimBrush, 0.8);

    static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    static Pen FrozenPen(Brush b, double w) => Frozen(new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    public WizardSketchCanvas()
    {
        SizeChanged += (_, _) => InvalidateVisual();
        SnapsToDevicePixels = true;
    }

    /// <summary>Часть распределённой нагрузки одного знака: концы, интенсивности, подписывать ли концы (у точки смены
    /// знака подписи нет).</summary>
    sealed record LoadPiece(double U1, double U2, double Q1, double Q2, bool Label1, bool Label2)
    {
        /// <summary>Сторона: над осью (плюс — к оси сверху) или под ней.</summary>
        public bool Up => Q1 + Q2 >= 0;
    }

    /// <summary>Часть нагрузки в ярусе: смещение основания от оси и высоты концов трапеции, px.</summary>
    sealed record PlacedLoad(LoadPiece Piece, double Base, double H1, double H2)
    {
        public double Top => Base + Math.Max(H1, H2) + LabelH;
    }

    /// <summary>Сосредоточенные воздействия в одной точке: уровни (вверх от оси) моментов, сил вдоль оси и кручения.</summary>
    sealed record PointGroup(double U, List<SketchPoint> Items)
    {
        public bool HasMoment => Items.Any(i => i.Kind == SketchPointKind.Moment);
        public bool HasForceU => Items.Any(i => i.Kind == SketchPointKind.ForceU);
        public bool HasTorque => Items.Any(i => i.Kind == SketchPointKind.Torque);
        public double ForceUY => HasMoment ? MomentR + 14 : 10;
        public double TorqueY => HasForceU ? ForceUY + LabelH + 8 : ForceUY;
        /// <summary>Высота занятого места над осью без вертикальной силы.</summary>
        public double SlotsTop => HasTorque ? TorqueY + LabelH + 6 : HasForceU ? ForceUY + LabelH + 4 : HasMoment ? MomentR + LabelH + 2 : 0;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Math.Max(w, 0), Math.Max(h, 0)));
        var s = Sketch;
        if (s == null || w <= 2 * SideMargin || h <= 0 || !(s.UMax > s.UMin)) return;
        if (s.IsPlan)
        {
            RenderPlan(dc, s, w, h);
            return;
        }
        if (s.IsPlane)
        {
            RenderPlane(dc, s, w, h);
            return;
        }

        double k = (w - 2 * SideMargin) / (s.UMax - s.UMin);
        double X(double u) => SideMargin + (u - s.UMin) * k;

        var loads = s.Items.OfType<SketchDistributed>().ToList();
        double qMax = loads.Select(l => Math.Max(Math.Abs(l.Q1), Math.Abs(l.Q2))).DefaultIfEmpty(0).Max();
        var placed = Stack(loads.SelectMany(Split).ToList(), qMax);
        var groups = s.Items.OfType<SketchPoint>().GroupBy(p => Math.Round(p.U, 9))
            .Select(g => new PointGroup(g.Key, g.ToList())).ToList();
        int dimRows = s.Items.OfType<SketchDimension>().Select(d => d.Row).DefaultIfEmpty(-1).Max() + 1;

        double above = placed.Where(p => p.Piece.Up).Select(p => p.Top).DefaultIfEmpty(0).Max();
        double below = placed.Where(p => !p.Piece.Up).Select(p => p.Top).DefaultIfEmpty(0).Max();
        foreach (var g in groups)
        {
            above = Math.Max(above, g.SlotsTop);
            if (g.Items.Any(p => p.Kind == SketchPointKind.ForceV && p.Value > 0)) above = Math.Max(above, ForceVLength(g) + LabelH);
            if (g.Items.Any(p => p.Kind == SketchPointKind.ForceV && p.Value < 0)) below = Math.Max(below, PointArrow + 4);
        }
        below = Math.Max(below, SupportH + 8);
        double total = above + below + DimGap + dimRows * DimRow;
        double axisY = Math.Max(above + 8, (h - total) / 2 + above);
        double dimY0 = axisY + below + DimGap - DimRow / 2;

        var typeface = new Typeface(System.Windows.Documents.TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string t, Brush b) => new(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, TextSize, b, ppd);
        void Label(string t, Brush b, double x, double y, double align)
        {
            var ft = Text(t, b);
            var at = new Point(x - ft.Width * align, y);
            dc.DrawRoundedRectangle(LabelBack, null, new Rect(at.X - 2, at.Y, ft.Width + 4, ft.Height), 2, 2);
            dc.DrawText(ft, at);
        }

        // нагрузки — под осью и опорами
        // подпись равномерной нагрузки — одна на цепочку одинаковых частей («all» по участкам), подальше от
        // сосредоточенных воздействий
        var pointXs = groups.Select(g => X(g.U)).ToList();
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
            DrawDistributed(dc, p, X(p.Piece.U1), X(p.Piece.U2), axisY, Label, labelX);
        }

        foreach (var b in s.Items.OfType<SketchBeam>()) dc.DrawLine(BeamPen, new Point(X(b.U1), axisY), new Point(X(b.U2), axisY));
        foreach (var sup in s.Items.OfType<SketchSupport>())
            DrawSupport(dc, sup.Glyph, X(sup.U), axisY, sup.U - s.UMin <= s.UMax - sup.U);
        foreach (var d in s.Items.OfType<SketchDimension>())
            DrawDimension(dc, X(d.U1), X(d.U2), dimY0 + d.Row * DimRow, axisY, Number(d.Value) + " " + Loc.S("WizardUnitM"), Text, EdgeSide(s, d));
        foreach (var g in groups)
            foreach (var p in g.Items) DrawPoint(dc, g, p, X(p.U), axisY, Label);
    }

    /// <summary>Абсцисса подписи на отрезке [x1, x2]: середина, четверти или у краёв — подальше от сосредоточенных
    /// воздействий (середина, пока выигрыш другого места меньше 30 px).</summary>
    static double FreeLabelX(double x1, double x2, List<double> pointXs)
    {
        double mid = (x1 + x2) / 2;
        if (pointXs.Count == 0) return mid;
        double[] candidates = [mid, x1 + (x2 - x1) / 4, x1 + 3 * (x2 - x1) / 4, x1 + 40, x2 - 40];
        return candidates.Where(c => c >= x1 && c <= x2).DefaultIfEmpty(mid)
            .Select(c => (c, d: pointXs.Min(px => Math.Abs(px - c))))
            .Aggregate((a, b) => b.d > a.d + 30 ? b : a).c;
    }

    /// <summary>Сторона ряда размеров, у края которой стоит размер: +1 — правый край, −1 — левый, 0 — в середине.</summary>
    static int EdgeSide(WizardSketch s, SketchDimension d)
    {
        var row = s.Items.OfType<SketchDimension>().Where(x => x.Row == d.Row).ToList();
        if (d.U2 >= row.Max(x => x.U2) - 1e-9) return 1;
        if (d.U1 <= row.Min(x => x.U1) + 1e-9) return -1;
        return 0;
    }

    static double ForceVLength(PointGroup g) => Math.Max(PointArrow, g.SlotsTop + 6);

    static string Number(double v) => v.ToString("0.###", CultureInfo.CurrentCulture);

    /// <summary>Нагрузка со сменой знака делится в нуле на две части разных сторон.</summary>
    static IEnumerable<LoadPiece> Split(SketchDistributed l)
    {
        if (l.Q1 * l.Q2 >= 0)
        {
            yield return new LoadPiece(l.U1, l.U2, l.Q1, l.Q2, true, true);
            yield break;
        }
        double uc = l.U1 + (l.U2 - l.U1) * l.Q1 / (l.Q1 - l.Q2);
        yield return new LoadPiece(l.U1, uc, l.Q1, 0, true, false);
        yield return new LoadPiece(uc, l.U2, 0, l.Q2, false, true);
    }

    /// <summary>Равномерная нагрузка, продолжающая такую же соседнюю (общая «all» по участкам).</summary>
    static bool SameAsPrevious(LoadPiece prev, LoadPiece cur) =>
Math.Abs(prev.U2 - cur.U1) < 1e-9 && prev.Q1 == prev.Q2 && cur.Q1 == cur.Q2 && prev.Q1 == cur.Q1;

    /// <summary>Ярусы: часть той же стороны, перекрывающая уже размещённую, ставится дальше от оси (над её подписью).</summary>
    static List<PlacedLoad> Stack(List<LoadPiece> pieces, double qMax, double maxH = LoadMaxH)
    {
        double H(double q) => q == 0 || qMax <= 0 ? 0 : Math.Max(LoadMinH, maxH * Math.Abs(q) / qMax);
        var placed = new List<PlacedLoad>();
        foreach (var l in pieces)
        {
            double baseY = placed
                .Where(p => p.Piece.Up == l.Up && p.Piece.U1 < l.U2 - 1e-9 && l.U1 < p.Piece.U2 - 1e-9)
                .Select(p => p.Top + 2).DefaultIfEmpty(0).Max();
            placed.Add(new PlacedLoad(l, baseY, H(l.Q1), H(l.Q2)));
        }
        return placed;
    }

    static void DrawDistributed(DrawingContext dc, PlacedLoad p, double x1, double x2, double axisY,
        Action<string, Brush, double, double, double> label, double? uniformLabelX)
    {
        // над осью — плюс (к оси сверху), под осью — минус; стрелки всегда от края трапеции к основанию
        double dir = p.Piece.Up ? -1 : 1;
        double y0 = axisY + dir * (p.Base + 2);
        double y1 = y0 + dir * p.H1, y2 = y0 + dir * p.H2;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(x1, y0), true, true);
            g.LineTo(new Point(x1, y1), true, false);
            g.LineTo(new Point(x2, y2), true, false);
            g.LineTo(new Point(x2, y0), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(LoadFill, LoadPen, geo);

        int n = Math.Max(1, (int)Math.Round((x2 - x1) / ArrowStep));
        for (int i = 0; i <= n; i++)
        {
            double x = x1 + (x2 - x1) * i / n;
            double yt = y1 + (y2 - y1) * i / n;
            if (Math.Abs(yt - y0) >= 6) Arrow(dc, LoadPen, LoadBrush, new Point(x, yt), new Point(x, y0), 5);
        }
        string unit = " " + Loc.S("WizardUnitKnM");
        double Ly(double yEdge) => p.Piece.Up ? yEdge - LabelH : yEdge + 1;
        if (p.Piece.Q1 == p.Piece.Q2)
        {
            if (uniformLabelX is double lx) label(Number(Math.Abs(p.Piece.Q1)) + unit, LoadBrush, lx, Ly(y1), 0.5);
        }
        else
        {
            if (p.Piece.Label1) label(Number(Math.Abs(p.Piece.Q1)) + unit, LoadBrush, x1 + 2, Ly(y1), 0);
            if (p.Piece.Label2) label(Number(Math.Abs(p.Piece.Q2)) + unit, LoadBrush, x2 - 2, Ly(y2), 1);
        }
    }
    static void DrawSupport(DrawingContext dc, SketchSupportGlyph glyph, double x, double axisY, bool leftHalf)
    {
        if (glyph == SketchSupportGlyph.Fixed)
        {
            // стенка поперёк оси со штриховкой наружу (у левой половины — влево)
            double side = leftHalf ? -1 : 1;
            dc.DrawLine(SupportPen, new Point(x, axisY - SupportH), new Point(x, axisY + SupportH));
            for (double y = axisY - SupportH; y < axisY + SupportH; y += 5)
                dc.DrawLine(SupportPen, new Point(x, y + 5), new Point(x + side * 6, y));
            return;
        }
        const double half = 8;
        var tri = new StreamGeometry();
        using (var g = tri.Open())
        {
            g.BeginFigure(new Point(x, axisY + 2), true, true);
            g.LineTo(new Point(x - half, axisY + SupportH), true, false);
            g.LineTo(new Point(x + half, axisY + SupportH), true, false);
        }
        tri.Freeze();
        dc.DrawGeometry(Brushes.White, SupportPen, tri);
        double baseY = axisY + SupportH + (glyph == SketchSupportGlyph.Roller ? 4 : 0);
        dc.DrawLine(SupportPen, new Point(x - half - 4, baseY), new Point(x + half + 4, baseY));
        for (double hx = x - half - 4; hx < x + half + 4; hx += 4)
            dc.DrawLine(SupportPen, new Point(hx + 4, baseY), new Point(hx, baseY + 5));
    }

    /// <param name="outside">Узкий размер у края ряда: +1 — подпись справа от него, −1 — слева, 0 — без подписи.</param>
    static void DrawDimension(DrawingContext dc, double x1, double x2, double y, double axisY, string text,
        Func<string, Brush, FormattedText> make, int outside = 0)
    {
        dc.DrawLine(DimPen, new Point(x1, y), new Point(x2, y));
        foreach (double x in new[] { x1, x2 })
        {
            dc.DrawLine(DimPen, new Point(x, axisY + SupportH + 8), new Point(x, y + 4));
            dc.DrawLine(DimPen, new Point(x - 3, y + 3), new Point(x + 3, y - 3));
        }
        var ft = make(text, DimBrush);
        if (ft.Width + 4 > x2 - x1 && x2 - x1 < 30)
        {
            // слишком тесно: у края ряда — подпись снаружи, иначе без подписи
            if (outside > 0) dc.DrawText(ft, new Point(x2 + 4, y - ft.Height - 1));
            else if (outside < 0) dc.DrawText(ft, new Point(x1 - 4 - ft.Width, y - ft.Height - 1));
            return;
        }
        dc.DrawText(ft, new Point((x1 + x2) / 2 - ft.Width / 2, y - ft.Height - 1));
    }

    static void DrawPoint(DrawingContext dc, PointGroup grp, SketchPoint p, double x, double axisY,
        Action<string, Brush, double, double, double> label)
    {
        string v = Number(Math.Abs(p.Value));
        switch (p.Kind)
        {
            case SketchPointKind.ForceV:
            {
                double dir = p.Value > 0 ? -1 : 1;
                // сверху — выше уровней моментов и сил вдоль оси той же точки
                double tail = axisY + dir * (dir < 0 ? ForceVLength(grp) : PointArrow);
                Arrow(dc, PointPen, PointBrush, new Point(x, tail), new Point(x, axisY + dir * 2), 8);
                label(v + " " + Loc.S("WizardUnitKn"), PointBrush, x + 4, dir < 0 ? tail - 2 : tail - LabelH + 2, 0);
                break;
            }
            case SketchPointKind.ForceU:
            {
                // стрелка к точке приложения, подпись — за хвостом
                double y = axisY - grp.ForceUY, len = 34 * Math.Sign(p.Value);
                Arrow(dc, PointPen, PointBrush, new Point(x - len, y), new Point(x, y), 7);
                label(v + " " + Loc.S("WizardUnitKn"), PointBrush, x - len - 3 * Math.Sign(p.Value), y - LabelH / 2 - 1, p.Value > 0 ? 1 : 0);
                break;
            }
            case SketchPointKind.Moment:
            {
                // дуга 270° вокруг точки: плюс — против часовой на экране; разрыв дуги — снизу
                bool ccw = p.Value > 0;
                const int n = 24;
                var pts = new Point[n + 1];
                for (int i = 0; i <= n; i++)
                {
                    double a0 = -45 * Math.PI / 180, sweep = 270 * Math.PI / 180;
                    double a = ccw ? a0 + sweep * i / n : Math.PI - a0 - sweep * i / n;
                    pts[i] = new Point(x + MomentR * Math.Cos(a), axisY - MomentR * Math.Sin(a));
                }
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(pts[0], false, false);
                    g.PolyLineTo(pts.Skip(1).ToList(), true, true);
                }
                geo.Freeze();
                dc.DrawGeometry(null, PointPen, geo);
                ArrowHead(dc, PointBrush, pts[n - 2], pts[n], 7);
                label(v + " " + Loc.S("WizardUnitKnm"), PointBrush, x - MomentR - 2, axisY - MomentR - LabelH + 2, 1);
                break;
            }
            case SketchPointKind.Torque:
            {
                // двойная стрелка вдоль оси (правило правой руки), подпись справа
                double y = axisY - grp.TorqueY, s = Math.Sign(p.Value);
                Arrow(dc, PointPen, PointBrush, new Point(x - 18 * s, y), new Point(x + 10 * s, y), 7);
                ArrowHead(dc, PointBrush, new Point(x, y), new Point(x + 18 * s, y), 7);
                label(v + " " + Loc.S("WizardUnitKnm"), PointBrush, x + 22, y - LabelH / 2 - 1, 0);
                break;
            }
        }
    }

    static void Arrow(DrawingContext dc, Pen pen, Brush head, Point from, Point to, double headLen)
    {
        var d = to - from;
        if (d.Length < 1e-6) return;
        d.Normalize();
        dc.DrawLine(pen, from, to - d * headLen * 0.6);
        ArrowHead(dc, head, from, to, headLen);
    }

    static void ArrowHead(DrawingContext dc, Brush brush, Point from, Point to, double len)
    {
        var d = to - from;
        if (d.Length < 1e-6) return;
        d.Normalize();
        var n = new Vector(-d.Y, d.X);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(to, true, true);
            g.LineTo(to - d * len + n * len * 0.4, true, false);
            g.LineTo(to - d * len - n * len * 0.4, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(brush, null, geo);
    }
}
