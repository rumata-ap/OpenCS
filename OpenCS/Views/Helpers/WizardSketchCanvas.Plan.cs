using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Utilites;

namespace OpenCS.Views.Helpers;

/// <summary>
/// План плиты: одинаковый масштаб по U (X) и V (Y, вверх), габарит контура по центру; многоугольник с отверстиями
/// (отверстия прозрачны и заштрихованы), сетка КЭ светлыми линиями внутри контура, равномерная нагрузка — заливкой с
/// подписью, опёртые стороны — штриховкой снаружи (шарнир — редкие засечки, защемление — частая косая), номера всех
/// сторон — в кружках снаружи, колонны — квадратами (защемление — залитый), силы из плоскости — кружком с крестом, номера
/// узлов поверх (разведённые — с выноской); размеры габарита по X снизу, по Y справа.
/// </summary>
public sealed partial class WizardSketchCanvas
{
    const double PlanHatch = 9, ColumnHalf = 5, ForceR = 7;
    /// <summary>Полоса снаружи контура под штриховку опирания и номера сторон, пкс.</summary>
    const double PlanOut = PlanHatch + 26;

    /// <summary>Номер выбранной стороны плана (0 — нет): подсвечена; щелчок по стороне выбирает её.</summary>
    public static readonly DependencyProperty SelectedSideNumberProperty = DependencyProperty.Register(nameof(SelectedSideNumber),
        typeof(int), typeof(WizardSketchCanvas),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>Номер выбранной стороны плана (0 — нет).</summary>
    public int SelectedSideNumber
    {
        get => (int)GetValue(SelectedSideNumberProperty);
        set => SetValue(SelectedSideNumberProperty, value);
    }

    /// <summary>Стороны последнего рисунка плана в пикселях — для щелчка.</summary>
    readonly List<(int Number, List<Point> Points)> _planSides = [];

    static readonly Pen SelectedSidePen = FrozenPen(Frozen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0x98, 0x00))), 9);

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Sketch is not { IsPlan: true } || _planSides.Count == 0) return;
        var at = e.GetPosition(this);
        int best = 0;
        double bestD = 7;   // пкс
        foreach (var (n, pts) in _planSides)
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                double d = DistanceToSegment(at, pts[i], pts[i + 1]);
                if (d < bestD) (bestD, best) = (d, n);
            }
        SelectedSideNumber = best;
    }

    static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        double len2 = ab.LengthSquared;
        double t = len2 > 0 ? Math.Clamp(Vector.Multiply(p - a, ab) / len2, 0, 1) : 0;
        return (p - (a + ab * t)).Length;
    }

    static readonly Pen GridPen = FrozenPen(Frozen(new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD))), 0.6);
    static readonly Pen GridAxisPen = CreateGridAxisPen();
    static readonly Brush TraceFill = Frozen(new SolidColorBrush(Color.FromArgb(0x80, 0x9E, 0x9E, 0x9E)));

    static Pen CreateGridAxisPen()
    {
        var p = new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90))), 0.8) { DashStyle = DashStyles.DashDot };
        p.Freeze();
        return p;
    }
    static readonly Pen PlateEdgePen = FrozenPen(BeamBrush, 1.4);
    static readonly Pen BeamDashPen = CreateBeamDashPen();

    static Pen CreateBeamDashPen()
    {
        var p = new Pen(BeamBrush, 1.2) { DashStyle = DashStyles.Dash };
        p.Freeze();
        return p;
    }
    static readonly Pen SupportedEdgePen = FrozenPen(BeamBrush, 3);
    static readonly Pen ZoneLoadedPen = CreateDashPen(LoadBrush, 1.4);
    static readonly Pen ZoneIdlePen = CreateDashPen(Frozen(new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E))), 1);
    static readonly Pen LoadLinePen = FrozenPen(LoadBrush, 2.4);
    static readonly Brush DisplacementBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x6A, 0x1B, 0x9A)));
    static readonly Brush DisplacementFill = Frozen(new SolidColorBrush(Color.FromArgb(0x60, 0x6A, 0x1B, 0x9A)));
    static readonly Pen DisplacementPen = FrozenPen(DisplacementBrush, 1.2);

    static Pen CreateDashPen(Brush brush, double width)
    {
        var p = new Pen(brush, width) { DashStyle = DashStyles.Dash };
        p.Freeze();
        return p;
    }

    void RenderPlan(DrawingContext dc, WizardSketch s, double w, double h)
    {
        int rows = s.Items.OfType<SketchDimension>().Select(d => d.Row).DefaultIfEmpty(-1).Max() + 1;
        int cols = s.Items.OfType<SketchDimensionV>().Select(d => d.Col).DefaultIfEmpty(-1).Max() + 1;
        double left = Math.Max(SideMargin, PlanOut + 6), right = SideMargin / 2 + PlanOut + DimGap + cols * DimRow;
        double top = LabelH + PlanOut + 12, bottom = PlanOut + DimGap + rows * DimRow;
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
        var rect = new Rect(new Point(X(s.UMin), Y(s.VMin)), new Point(X(s.UMax), Y(s.VMax)));
        // контур с отверстиями: чётно-нечётная заливка — отверстия прозрачны
        Geometry? shape = null, holes = null;
        if (plate != null)
        {
            StreamGeometry Loops(IEnumerable<IReadOnlyList<(double U, double V)>> loops)
            {
                var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var ctx = g.Open())
                    foreach (var loop in loops.Where(l => l.Count >= 3))
                    {
                        ctx.BeginFigure(new Point(X(loop[0].U), Y(loop[0].V)), true, true);
                        ctx.PolyLineTo(loop.Skip(1).Select(p => new Point(X(p.U), Y(p.V))).ToList(), true, false);
                    }
                g.Freeze();
                return g;
            }
            shape = Loops(plate.Holes.Prepend(plate.Hull));
            holes = Loops(plate.Holes);
        }

        // оси сетки — штрихпунктир под плитой, имя в кружке у начала оси
        foreach (var a in s.Items.OfType<SketchGridAxis>())
        {
            var p1 = new Point(X(a.U1), Y(a.V1));
            var p2 = new Point(X(a.U2), Y(a.V2));
            dc.DrawLine(GridAxisPen, p1, p2);
            var ft = Text(a.Name, DimBrush);
            var dir = p1 - p2;
            if (dir.Length > 1) dir /= dir.Length;
            double r = Math.Max(ft.Width, ft.Height) / 2 + 2;
            var at = p1 + dir * r;
            dc.DrawEllipse(Brushes.White, DimPen, at, r, r);
            dc.DrawText(ft, new Point(at.X - ft.Width / 2, at.Y - ft.Height / 2));
        }

        if (shape != null && s.Items.OfType<SketchAreaLoad>().FirstOrDefault() is { } load)
            dc.DrawGeometry(LoadFill, null, shape);
        if (shape != null && s.Items.OfType<SketchMeshGrid>().FirstOrDefault() is { } grid && grid.Step * k >= 3)
        {
            dc.PushClip(shape);
            for (double u = s.UMin + grid.Step; u < s.UMax - 1e-9; u += grid.Step)
                dc.DrawLine(GridPen, new Point(X(u), rect.Top), new Point(X(u), rect.Bottom));
            for (double v = s.VMin + grid.Step; v < s.VMax - 1e-9; v += grid.Step)
                dc.DrawLine(GridPen, new Point(rect.Left, Y(v)), new Point(rect.Right, Y(v)));
            dc.Pop();
        }
        if (holes != null && !holes.Bounds.IsEmpty)
        {
            // штриховка отверстий тонкими линиями 45°
            dc.PushClip(holes);
            var hb = holes.Bounds;
            for (double t = -hb.Height; t < hb.Width; t += 6)
                dc.DrawLine(GridPen, new Point(hb.Left + t, hb.Bottom), new Point(hb.Left + t + hb.Height, hb.Top));
            dc.Pop();
        }
        // зоны нагрузок: нагруженная в загружении — заливка (по плите) и контур, иначе — серый штрих; линии — толстая
        // линия с засечками-стрелками, ненагруженная — серый штрих
        var zoneLabels = new List<(string Text, Brush Brush, Point At)>();
        foreach (var z in s.Items.OfType<SketchZone>())
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(X(z.Points[0].U), Y(z.Points[0].V)), true, true);
                ctx.PolyLineTo(z.Points.Skip(1).Select(p => new Point(X(p.U), Y(p.V))).ToList(), true, false);
            }
            g.Freeze();
            bool loaded = z.Q != 0;
            if (loaded && shape != null)
            {
                dc.PushClip(shape);
                dc.DrawGeometry(LoadFill, null, g);
                dc.Pop();
            }
            dc.DrawGeometry(null, loaded ? ZoneLoadedPen : ZoneIdlePen, g);
            var c = new Point(z.Points.Average(p => X(p.U)), z.Points.Average(p => Y(p.V)));
            zoneLabels.Add((loaded ? $"{z.Name}: {Number(Math.Abs(z.Q))} {Loc.S("WizardUnitKpa")}" + (z.Q < 0 ? " ↑" : "") : z.Name,
                loaded ? LoadBrush : DimBrush, c));
        }
        foreach (var l in s.Items.OfType<SketchLoadLine>())
        {
            bool loaded = l.Q != 0;
            var pts = l.Points.Select(p => new Point(X(p.U), Y(p.V))).ToList();
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                dc.DrawLine(loaded ? LoadLinePen : ZoneIdlePen, pts[i], pts[i + 1]);
                if (!loaded) continue;
                var t = pts[i + 1] - pts[i];
                double len = t.Length;
                if (len < 1) continue;
                t /= len;
                var n = new Vector(-t.Y, t.X);
                for (double d = 4; d <= len - 2; d += 10)
                {
                    // засечка со стрелкой к линии (нагрузка из плоскости — условно)
                    var p = pts[i] + t * d;
                    dc.DrawLine(LoadPen, p + n * 7, p);
                    dc.DrawLine(LoadPen, p, p + n * 3 + t * 2);
                    dc.DrawLine(LoadPen, p, p + n * 3 - t * 2);
                }
            }
            if (pts.Count >= 2)
                zoneLabels.Add((loaded ? $"{l.Name}: {Number(Math.Abs(l.Q))} {Loc.S("WizardUnitKnM")}" + (l.Q < 0 ? " ↑" : "") : l.Name,
                    loaded ? LoadBrush : DimBrush, new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2 - LabelH)));
        }
        if (shape != null) dc.DrawGeometry(null, PlateEdgePen, shape);

        _planSides.Clear();
        foreach (var e in s.Items.OfType<SketchEdgeSupport>())
        {
            var pts = e.Points.Select(p => new Point(X(p.U), Y(p.V))).ToList();
            if (int.TryParse(e.Label, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            {
                _planSides.Add((number, pts));
                if (number == SelectedSideNumber)
                    for (int i = 0; i + 1 < pts.Count; i++) dc.DrawLine(SelectedSidePen, pts[i], pts[i + 1]);
            }
            if (e.Kind != SketchPlanSupport.Free)
            {
                bool fixedEdge = e.Kind == SketchPlanSupport.Fixed;
                double step = fixedEdge ? 5 : 12;
                for (int i = 0; i + 1 < pts.Count && i < e.Normals.Count; i++)
                {
                    var a = pts[i];
                    var b = pts[i + 1];
                    dc.DrawLine(SupportedEdgePen, a, b);
                    // внешняя нормаль на экране: V вверх → минус по Y
                    var n = new Vector(e.Normals[i].NU, -e.Normals[i].NV);
                    var t = b - a;
                    double len = t.Length;
                    if (len < 1) continue;
                    t /= len;
                    for (double d = fixedEdge ? 0 : step / 2; d <= len + 1e-6; d += step)
                    {
                        var p = a + t * d;
                        var q = fixedEdge ? p + n * PlanHatch - t * 5 : p + n * (PlanHatch - 2);
                        dc.DrawLine(SupportPen, p, q);
                    }
                }
            }
            // номер стороны — снаружи контура по нормали в середине длины
            var sideText = Text(e.Label, BeamBrush);
            var at = new Point(X(e.LabelU), Y(e.LabelV)) + new Vector(e.LabelNU, -e.LabelNV) * (PlanHatch + 4 + sideText.Height / 2);
            double r = Math.Max(sideText.Width, sideText.Height) / 2 + 2;
            dc.DrawEllipse(Brushes.White, SupportPen, at, r, r);
            dc.DrawText(sideText, new Point(at.X - sideText.Width / 2, at.Y - sideText.Height / 2));
        }

        // стены и балки: стена-линия — толстая с короткой штриховкой (защемлённая — с двух сторон), стена-пластина — полоса
        // толщины с заливкой, балка — две штриховые линии на ширину b; уже 3 пкс — одна линия
        foreach (var l in s.Items.OfType<SketchPlanLine>())
        {
            var a = new Point(X(l.U1), Y(l.V1));
            var b = new Point(X(l.U2), Y(l.V2));
            var t = b - a;
            double len = t.Length;
            if (len < 1) continue;
            t /= len;
            var n = new Vector(-t.Y, t.X);
            double half = l.Width * k / 2;
            switch (l.Kind)
            {
                case SketchPlanLineKind.WallLine:
                    dc.DrawLine(SupportedEdgePen, a, b);
                    for (double d = 3; d <= len; d += 8)
                    {
                        var p = a + t * d;
                        dc.DrawLine(SupportPen, p, p + n * 5 - t * 3);
                        if (l.Support == SketchPlanSupport.Fixed) dc.DrawLine(SupportPen, p, p - n * 5 - t * 3);
                    }
                    break;
                case SketchPlanLineKind.WallPlate when half >= 1.5:
                {
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                    {
                        ctx.BeginFigure(a + n * half, true, true);
                        ctx.PolyLineTo([b + n * half, b - n * half, a - n * half], true, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(TraceFill, SupportPen, g);
                    break;
                }
                case SketchPlanLineKind.WallPlate:
                    dc.DrawLine(SupportedEdgePen, a, b);
                    break;
                case SketchPlanLineKind.Beam when half >= 1.5:
                    dc.DrawLine(BeamDashPen, a + n * half, b + n * half);
                    dc.DrawLine(BeamDashPen, a - n * half, b - n * half);
                    break;
                default:
                    dc.DrawLine(BeamDashPen, a, b);
                    break;
            }
        }

        foreach (var c in s.Items.OfType<SketchColumn>())
        {
            // след сечения стержня — в масштабе с поворотом; значок опоры — только если след почти не виден (иначе
            // квадрат защемления закрывал бы круглый след на мелком масштабе)
            if (c.Outline is { Count: >= 3 } o)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(X(o[0].U), Y(o[0].V)), true, true);
                    ctx.PolyLineTo(o.Skip(1).Select(p => new Point(X(p.U), Y(p.V))).ToList(), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(TraceFill, SupportPen, g);
                if (g.Bounds.Width >= 3) continue;
            }
            var r = new Rect(X(c.U) - ColumnHalf, Y(c.V) - ColumnHalf, 2 * ColumnHalf, 2 * ColumnHalf);
            dc.DrawRectangle(c.Kind == SketchPlanSupport.Fixed ? BeamBrush : Brushes.White, SupportPen, r);
        }
        foreach (var (text, brush, at) in zoneLabels)
        {
            var ft = Text(text, brush);
            Label(text, brush, at.X - ft.Width / 2, at.Y - ft.Height / 2);
        }
        foreach (var l in s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Member))
            Label(l.Text, BeamBrush, X(l.U) + ColumnHalf + 3, Y(l.V) + ColumnHalf + 2);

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

        // смещения опор выбранного загружения — ромб с подписью компонент (мм, мрад)
        foreach (var d in s.Items.OfType<SketchDisplacement>())
        {
            var c = new Point(X(d.U), Y(d.V));
            double r = ForceR;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), true, true);
                ctx.PolyLineTo([new Point(c.X + r, c.Y), new Point(c.X, c.Y + r), new Point(c.X - r, c.Y)], true, false);
            }
            g.Freeze();
            dc.DrawGeometry(DisplacementFill, DisplacementPen, g);
            Label(d.Text, DisplacementBrush, c.X + r + 3, c.Y + 2);
        }

        if (ShowNodeLabels && plate != null)
        {
            var center = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
            foreach (var l in s.Items.OfType<SketchLabel>().Where(l => l.Kind == SketchLabelKind.Node))
            {
                // подпись — внутрь плиты от узла; разведённая с соседними — у своего места с выноской к узлу
                double x = X(l.U), y = Y(l.V);
                var ft = Text(l.Text, DimBrush);
                if (l.AtU is { } au && l.AtV is { } av)
                {
                    var to = new Point(X(au), Y(av));
                    dc.DrawLine(DimPen, new Point(x, y), to);
                    Label(l.Text, DimBrush, to.X - ft.Width / 2, to.Y - ft.Height / 2);
                    continue;
                }
                double lx = x < center.X - 1 ? x + 6 : x > center.X + 1 ? x - 6 - ft.Width : x + 6;
                double ly = y > center.Y + 1 ? y - 4 - ft.Height : y < center.Y - 1 ? y + 4 : y + 4;
                Label(l.Text, DimBrush, lx, ly);
            }
        }

        if (plate != null && s.Items.OfType<SketchAreaLoad>().FirstOrDefault() is { } area)
            Label($"q = {Number(Math.Abs(area.Q))} {Loc.S("WizardUnitKpa")}" + (area.Q < 0 ? " ↑" : ""), LoadBrush,
                rect.Left, rect.Top - PlanOut - LabelH - 2);

        double baseY = Y(s.VMin);
        foreach (var d in s.Items.OfType<SketchDimension>())
            DrawDimension(dc, X(d.U1), X(d.U2), baseY + PlanOut + DimGap + d.Row * DimRow, baseY + PlanHatch + 2 - SupportH - 8,
                Number(d.Value) + " " + Loc.S("WizardUnitM"), Text, EdgeSide(s, d));
        double rightX = X(s.UMax);
        foreach (var d in s.Items.OfType<SketchDimensionV>())
            DrawDimensionV(dc, Y(d.V1), Y(d.V2), rightX + PlanOut + DimGap + d.Col * DimRow, rightX + PlanHatch - 6,
                Number(d.Value) + " " + Loc.S("WizardUnitM"), Text);
    }
}
