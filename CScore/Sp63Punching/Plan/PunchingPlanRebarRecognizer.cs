using System.Globalization;
using System.Text.RegularExpressions;

namespace CScore.Sp63Punching.Plan;

/// <summary>
/// Тело опоры для распознавания арматуры в осях узла: отступ точки от грани площади, полугабариты (для крестовой
/// раскладки и полос лучей) и допустимость креста (у стен — только равномерная).
/// </summary>
internal sealed record PunchingPlanRebarBody(Func<PlanPoint, double> Offset, double HalfX, double HalfY, bool AllowCross)
{
    /// <summary>Тело по грузовой площади колонны: прямоугольник — отступ по Чебышёву, круг — по радиусу, иначе — до контура.</summary>
    public static PunchingPlanRebarBody Of(PunchingLoadArea area)
    {
        switch (area)
        {
            case PunchingLoadArea.Rectangle r:
                return new(p => Math.Max(Math.Abs(p.X) - r.Bx / 2, Math.Abs(p.Y) - r.By / 2), r.Bx / 2, r.By / 2, true);
            case PunchingLoadArea.Circle c:
                return new(p => p.Length - c.D / 2, c.D / 2, c.D / 2, true);
            default:
                var poly = PunchingContourBuilder.AreaPolygon(area);
                return new(p => PunchingPlanGeometry.Inside(poly, p) ? -PunchingPlanGeometry.DistanceToBoundary(poly, p)
                    : PunchingPlanGeometry.DistanceToBoundary(poly, p),
                    poly.Max(p => Math.Abs(p.X)), poly.Max(p => Math.Abs(p.Y)), true);
        }
    }

    /// <summary>Тело по участкам стен в осях узла: отступ — до ближайшего участка; только равномерная раскладка.</summary>
    public static PunchingPlanRebarBody OfPieces(IReadOnlyList<IReadOnlyList<PlanPoint>> pieces) =>
        new(p => pieces.Any(q => PunchingPlanGeometry.Inside(q, p)) ? -1
            : pieces.Min(q => PunchingPlanGeometry.DistanceToBoundary(q, p)), 0, 0, false);
}

/// <summary>Поперечная арматура узла по объектам слоя арматуры в осях узла: стержни точками или линиями, марки Ø и шагов.</summary>
internal static partial class PunchingPlanRebarRecognizer
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    const double Group = 0.010;
    const double Tol = PunchingPlanAnalyzer.Tol;
    static readonly double SinAxis = Math.Sin(2 * Math.PI / 180);

    [GeneratedRegex(@"(?:Ø|⌀|%%[cC]|\b[dD])\s*(\d+(?:[.,]\d+)?)")]
    private static partial Regex DiameterRx();
    [GeneratedRegex(@"\bsd\s*=\s*(\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex RowStepRx();
    [GeneratedRegex(@"(?:шаг\s*|\bsw?\s*=\s*)(\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex StepRx();

    static string F(double v) => (v * 1000).ToString("0", Ru);

    /// <summary>Марки узла: Ø, шаг вдоль контура sw, шаг рядов sd (м); null — нет в марках.</summary>
    public static (double? D, double? Sw, double? Sd) ParseMarks(IEnumerable<string> marks)
    {
        double? d = null, sw = null, sd = null;
        static double Mm(Match m) => double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) / 1000;
        foreach (var t in marks)
        {
            if (d is null && DiameterRx().Match(t) is { Success: true } md) d = Mm(md);
            var ms = RowStepRx().Match(t);
            if (sd is null && ms.Success) sd = Mm(ms);
            var rest = ms.Success ? t.Remove(ms.Index, ms.Length) : t;
            if (sw is null && StepRx().Match(rest) is { Success: true } mw) sw = Mm(mw);
        }
        return (d, sw, sd);
    }

    /// <summary>Группы значений с разрывом больше 10 мм: средние по возрастанию и члены.</summary>
    internal static List<(double Mean, List<int> Members)> Cluster(IReadOnlyList<double> values)
    {
        var order = Enumerable.Range(0, values.Count).OrderBy(i => values[i]).ToList();
        var groups = new List<(double Mean, List<int> Members)>();
        List<int>? cur = null;
        double last = double.NegativeInfinity;
        foreach (int i in order)
        {
            if (cur is null || values[i] - last > Group) { cur = []; groups.Add((0, cur)); }
            cur.Add(i);
            last = values[i];
        }
        return groups.Select(g => (g.Members.Average(i => values[i]), g.Members)).ToList();
    }

    /// <summary>Ряды: s1, sd (наибольший разрыв соседних; один ряд — по умолчанию), число; разброс sd — предупреждение.</summary>
    static (double S1, double Sd, int N) Rows(IReadOnlyList<double> offsets, double defaultSd, List<PunchingWarning> warnings, string where)
    {
        var rows = Cluster(offsets);
        var diffs = rows.Zip(rows.Skip(1), (a, b) => b.Mean - a.Mean).ToList();
        double sd = diffs.Count > 0 ? diffs.Max() : defaultSd;
        if (diffs.Count > 1 && diffs.Max() - diffs.Min() > Group)
            warnings.Add(Irregular($"шаг рядов {where} от {F(diffs.Min())} до {F(diffs.Max())} мм — принят {F(sd)} мм", F(sd)));
        return (rows[0].Mean, sd, rows.Count);
    }

    static PunchingWarning Irregular(string text, string value) =>
        new("plan_rebar_irregular", $"Неравномерная поперечная арматура: {text} (в запас).", [value]);

    /// <summary>Арматура одного узла; null — объектов нет или раскладка не распознана (с предупреждением).</summary>
    public static PunchingPlanRebar? Recognize(PunchingPlanRebarBody body, IReadOnlyList<PlanPoint> bars,
        IReadOnlyList<IReadOnlyList<PlanPoint>> lines, IReadOnlyList<bool> closed, IReadOnlyList<string> marks,
        double defaultStep, double defaultRowStep, List<PunchingWarning> warnings)
    {
        var (dMark, swMark, sdMark) = ParseMarks(marks);
        var inside = bars.Where(p => body.Offset(p) <= Tol).ToList();
        if (inside.Count > 0)
            warnings.Add(new("plan_rebar_inside", string.Create(Ru, $"Стержней внутри опоры: {inside.Count} — не учтены."), [inside.Count.ToString(Ru)]));
        var pts = bars.Where(p => body.Offset(p) > Tol).ToList();
        if (pts.Count > 0 && lines.Count > 0)
            warnings.Add(new("plan_rebar_mixed", "Поперечная арматура нарисована и точками, и линиями — приняты точки.", []));
        if (pts.Count > 0) return FromPoints(body, pts, dMark, swMark, defaultStep, defaultRowStep, warnings);
        if (lines.Count > 0) return FromLines(body, lines, closed, dMark, swMark, sdMark, defaultStep, defaultRowStep, warnings);
        return null;
    }

    static PunchingPlanRebar? FromPoints(PunchingPlanRebarBody body, List<PlanPoint> pts, double? dMark, double? swMark,
        double defaultStep, double defaultRowStep, List<PunchingWarning> warnings)
    {
        bool corner = pts.Any(p => Math.Abs(p.X) > body.HalfX + Group && Math.Abs(p.Y) > body.HalfY + Group);
        if (!body.AllowCross || corner)
        {
            var d = pts.Select(body.Offset).ToList();
            var (s1, sd, n) = Rows(d, defaultRowStep, warnings, "");
            double sw = RowSpacing(pts, d, defaultStep, warnings);
            if (swMark is { } m && Math.Abs(m - sw) > Group)
                warnings.Add(new("plan_rebar_mark_differs", $"Шаг в марке {F(m)} мм отличается от чертежа {F(sw)} мм — принят чертёж.", [F(m), F(sw)]));
            return new PunchingPlanRebar("uniform", dMark, s1, sd, n, sw, null, null, false);
        }

        // Крест: лучи вдоль x (за гранями ±x) и вдоль y (за гранями ±y).
        var armX = pts.Where(p => Math.Abs(p.X) > body.HalfX + Tol).ToList();
        var armY = pts.Where(p => Math.Abs(p.Y) > body.HalfY + Tol && Math.Abs(p.X) <= body.HalfX + Tol).ToList();
        PunchingPlanCrossArm? cx = null, cy = null;
        var rows = new List<(double S1, double Sd, int N)>();
        if (armX.Count > 0)
        {
            if (Arm(armX.Select(p => p.Y).ToList(), defaultStep, warnings) is not { } a) return null;
            cx = new PunchingPlanCrossArm(a.Lines, a.Step, armX.Any(p => p.X > 0), armX.Any(p => p.X < 0));
            rows.Add(Rows(armX.Select(p => Math.Abs(p.X) - body.HalfX).ToList(), defaultRowStep, warnings, "луча x"));
        }
        if (armY.Count > 0)
        {
            if (Arm(armY.Select(p => p.X).ToList(), defaultStep, warnings) is not { } a) return null;
            cy = new PunchingPlanCrossArm(a.Lines, a.Step, armY.Any(p => p.Y > 0), armY.Any(p => p.Y < 0));
            rows.Add(Rows(armY.Select(p => Math.Abs(p.Y) - body.HalfY).ToList(), defaultRowStep, warnings, "луча y"));
        }
        var row = ChooseRows(rows, warnings);
        return new PunchingPlanRebar("cross", dMark, row.S1, row.Sd, row.N, (cx ?? cy)!.Step,
            cx ?? new PunchingPlanCrossArm(2, defaultStep, false, false), cy ?? new PunchingPlanCrossArm(2, defaultStep, false, false), false);
    }

    /// <summary>Линии луча по поперечной координате: число и шаг; одна линия — не крест (предупреждение).</summary>
    static (int Lines, double Step)? Arm(IReadOnlyList<double> transverse, double defaultStep, List<PunchingWarning> warnings)
    {
        var g = Cluster(transverse);
        if (g.Count < 2)
        {
            warnings.Add(new("plan_rebar_single_line", "В луче креста одна линия стержней — раскладка не задана, укажите её в окне узла.", []));
            return null;
        }
        var diffs = g.Zip(g.Skip(1), (a, b) => b.Mean - a.Mean).ToList();
        double step = diffs.Max();
        if (diffs.Max() - diffs.Min() > Group)
            warnings.Add(Irregular($"шаг линий луча от {F(diffs.Min())} до {F(diffs.Max())} мм — принят {F(step)} мм", F(step)));
        return (g.Count, step);
    }

    /// <summary>Общие ряды лучей: при различии — с наибольшим sd, при равенстве — с наименьшим числом (в запас).</summary>
    static (double S1, double Sd, int N) ChooseRows(List<(double S1, double Sd, int N)> rows, List<PunchingWarning> warnings)
    {
        if (rows.Count > 1 && (Math.Abs(rows[0].S1 - rows[1].S1) > Group || Math.Abs(rows[0].Sd - rows[1].Sd) > Group || rows[0].N != rows[1].N))
            warnings.Add(new("plan_rebar_arms_differ", "Ряды лучей креста вдоль x и y различаются — приняты ряды луча с наибольшим шагом (в запас).", []));
        return rows.OrderByDescending(r => Math.Round(r.Sd, 4)).ThenBy(r => r.N).First();
    }

    /// <summary>Шаг вдоль контура: наибольшее из расстояний до ближайшего стержня того же ряда.</summary>
    static double RowSpacing(List<PlanPoint> pts, List<double> offsets, double defaultStep, List<PunchingWarning> warnings)
    {
        var near = new List<double>();
        foreach (var (_, members) in Cluster(offsets))
            if (members.Count >= 2)
                foreach (int i in members)
                    near.Add(members.Where(j => j != i).Min(j => (pts[j] - pts[i]).Length));
        if (near.Count == 0) return defaultStep;
        near.Sort();
        double max = near[^1], median = near[near.Count / 2];
        if (max - median > Group)
            warnings.Add(Irregular($"шаг вдоль контура от {F(median)} до {F(max)} мм — принят {F(max)} мм", F(max)));
        return max;
    }

    static PunchingPlanRebar? FromLines(PunchingPlanRebarBody body, IReadOnlyList<IReadOnlyList<PlanPoint>> lines, IReadOnlyList<bool> closed,
        double? dMark, double? swMark, double? sdMark, double defaultStep, double defaultRowStep, List<PunchingWarning> warnings)
    {
        var rowOffsets = new List<double>();
        var radial = new List<(bool AlongX, int Sign, double Transverse, double Near, double Far)>();
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (closed[i])
            {
                if (PunchingPlanGeometry.Inside(l, default)) rowOffsets.Add(l.Average(body.Offset));
                continue;
            }
            var u = (l[^1] - l[0]).Normalized();
            bool alongX = Math.Abs(u.Y) < SinAxis, alongY = Math.Abs(u.X) < SinAxis;
            if (body.AllowCross && alongX && l.All(p => Math.Abs(p.Y) <= body.HalfY + Tol && Math.Abs(p.X) > body.HalfX - Tol))
            {
                var o = l.Select(p => Math.Abs(p.X) - body.HalfX).ToList();
                radial.Add((true, Math.Sign(l[0].X), l.Average(p => p.Y), o.Min(), o.Max()));
            }
            else if (body.AllowCross && alongY && l.All(p => Math.Abs(p.X) <= body.HalfX + Tol && Math.Abs(p.Y) > body.HalfY - Tol))
            {
                var o = l.Select(p => Math.Abs(p.Y) - body.HalfY).ToList();
                radial.Add((false, Math.Sign(l[0].Y), l.Average(p => p.X), o.Min(), o.Max()));
            }
            else
                rowOffsets.Add(body.Offset(new PlanPoint((l[0].X + l[^1].X) / 2, (l[0].Y + l[^1].Y) / 2)));
        }

        if (rowOffsets.Count > 0)
        {
            if (radial.Count > 0)
                warnings.Add(new("plan_rebar_mixed", "Ряды и радиальные линии у одного узла — приняты ряды (равномерная раскладка).", []));
            var (s1, sd, n) = Rows(rowOffsets, sdMark ?? defaultRowStep, warnings, "");
            return new PunchingPlanRebar("uniform", dMark, s1, sd, n, swMark ?? defaultStep, null, null, true);
        }
        if (radial.Count == 0) return null;

        double rowStep = sdMark ?? defaultRowStep;
        PunchingPlanCrossArm? cx = null, cy = null;
        foreach (bool alongX in new[] { true, false })
        {
            var arm = radial.Where(r => r.AlongX == alongX).ToList();
            if (arm.Count == 0) continue;
            if (Arm(arm.Select(r => r.Transverse).Distinct().ToList(), defaultStep, warnings) is not { } a) return null;
            var c = new PunchingPlanCrossArm(a.Lines, a.Step, arm.Any(r => r.Sign > 0), arm.Any(r => r.Sign < 0));
            if (alongX) cx = c; else cy = c;
        }
        double first = radial.Min(r => r.Near);
        int count = (int)Math.Floor((radial.Max(r => r.Far) - first) / rowStep + 1e-6) + 1;
        return new PunchingPlanRebar("cross", dMark, first, rowStep, count, (cx ?? cy)!.Step,
            cx ?? new PunchingPlanCrossArm(2, defaultStep, false, false), cy ?? new PunchingPlanCrossArm(2, defaultStep, false, false), true);
    }
}
