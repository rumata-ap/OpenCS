using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CScore.Fem;
using OpenCS.Services.Limit;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.FemResult;

/// <summary>Штрих схемы излома: отрезки парами точек, цвет по знаку, толщина по повороту; Tip — подсказка у курсора.</summary>
public sealed record LimitLineStroke(Color Color, double Thickness, Point3DCollection Points, bool Dashed, string Tip,
    IReadOnlyList<(Point3D A, Point3D B)> Segments);

/// <summary>
/// Слой «Схема излома» результата МПР плит в 3D-виде схемы: линии излома (пролётные — красные, опорные — синие,
/// толщина 1,5–6 пикс. по среднему повороту, линии с долей работы меньше 0,1 % скрыты), линии схемы пользователя —
/// штрихом своими цветами (пролётные фиолетовые, опорные зелёные), поверхность механизма с анимацией прогиба
/// (<see cref="Stroke"/>), итог и пояснения в плашке.
/// </summary>
public sealed class LimitPlateResultLayer : ViewModelBase
{
    public static readonly Color BottomColor = Color.FromRgb(211, 47, 47);
    public static readonly Color TopColor = Color.FromRgb(21, 101, 192);
    /// <summary>Линии схемы пользователя — свои цвета, чтобы не путать с автопоиском: пролётные фиолетовые, опорные зелёные.</summary>
    public static readonly Color UserBottomColor = Color.FromRgb(142, 36, 170);
    public static readonly Color UserTopColor = Color.FromRgb(46, 125, 50);
    public const double MinThickness = 1.5, MaxThickness = 6;
    /// <summary>Порог доли работы, ниже которого линия не рисуется.</summary>
    public const double MinorShare = 0.001;
    /// <summary>Наибольший показанный прогиб механизма — доля габарита плиты.</summary>
    public const double DeformShare = 0.05;
    /// <summary>Цикл анимации: нарастание 2 с, выдержка до 2,5 с.</summary>
    public const double RiseSeconds = 2, CycleSeconds = 2.5;

    readonly List<(FemLimitMechanism M, double Amp)> _mechanisms = [];
    bool _animate = true;
    double _deformScalePercent = 100;

    public LimitPlateResultLayer(FemAnalysis analysis, FemPlateLimitSummary summary)
    {
        Analysis = analysis;
        ResultId = analysis.ResultId;
        Summary = summary;
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        Headline = $"{analysis.Tag}: " + (summary.Headline() ?? Loc.S("LimitResultNoMechanism"));
        var strokes = new List<LimitLineStroke>();
        foreach (var p in summary.Plates.Where(p => p.Ok))
        {
            double maxRot = p.Lines.Where(l => l.WorkShare >= MinorShare).Select(l => l.MeanRotation).DefaultIfEmpty(0).Max();
            foreach (var l in p.Lines.Where(l => l.WorkShare >= MinorShare && l.Points.Count >= 2))
            {
                double k = maxRot > 0 ? Math.Clamp(l.MeanRotation / maxRot, 0, 1) : 1;
                string tip = string.Format(ru, Loc.S("LimitLineTip"), p.Tag,
                    Loc.S(l.Sign > 0 ? "LimitLineBottom" : "LimitLineTop"), l.Length, l.MeanRotation, l.MaxRotation, l.WorkShare * 100);
                strokes.Add(Make(l, MinThickness + (MaxThickness - MinThickness) * k, user: false, tip));
            }
            foreach (var l in p.UserLines.Where(l => l.Points.Count >= 2))
                strokes.Add(Make(l, 2.5, user: true, string.Format(ru, Loc.S("LimitUserLineTip"), p.Tag,
                    Loc.S(l.Sign > 0 ? "LimitLineBottom" : "LimitLineTop"), l.Length)));
            if (p.Mechanism is { Points.Count: > 0 } m) _mechanisms.Add((m, DeformShare * m.Span));
        }
        Strokes = strokes;
        var details = new List<string> { Loc.S("LimitResultLegend") };
        details.AddRange(summary.Describe().Where(s => s != summary.Headline()));
        Details = string.Join(Environment.NewLine, details);
    }

    public FemAnalysis Analysis { get; }
    /// <summary>Результат постановки на момент показа: другой (сброшен, пересчитан) — слой устарел.</summary>
    public int? ResultId { get; }
    public FemPlateLimitSummary Summary { get; }
    public string Headline { get; }
    /// <summary>Пояснения: легенда цветов, плиты, λ пользователя, ошибки и предупреждения.</summary>
    public string Details { get; }
    public IReadOnlyList<LimitLineStroke> Strokes { get; }
    public bool HasMechanism => _mechanisms.Count > 0;

    /// <summary>Анимация механизма включена (выключена — показан наибольший прогиб).</summary>
    public bool Animate { get => _animate; set { if (_animate == value) return; _animate = value; OnPropertyChanged(); } }

    /// <summary>Масштаб деформации поверхности механизма, % от базовой амплитуды (5 % габарита механизма);
    /// действует и в статике (выключенная анимация), и в анимации; 0 — недеформированная поверхность.</summary>
    public double DeformScalePercent
    {
        get => _deformScalePercent;
        set
        {
            value = Math.Clamp(value, 0, 400);
            if (_deformScalePercent == value) return;
            _deformScalePercent = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Доля прогиба 0…1 в момент <paramref name="seconds"/> цикла: (1 − cos(πt/2))/2 за 2 с, затем выдержка до 2,5 с.</summary>
    public static double Stroke(double seconds)
    {
        double t = seconds % CycleSeconds;
        if (t < 0) t += CycleSeconds;
        return t >= RiseSeconds ? 1 : (1 - Math.Cos(Math.PI * t / 2)) / 2;
    }

    /// <summary>Треугольники механизмов всех плит (общий список вершин).</summary>
    public Int32Collection MechanismIndices()
    {
        var idx = new Int32Collection();
        int offset = 0;
        foreach (var (m, _) in _mechanisms)
        {
            foreach (var t in m.Triangles)
            {
                idx.Add(offset + t[0]); idx.Add(offset + t[1]); idx.Add(offset + t[2]);
            }
            offset += m.Points.Count;
        }
        return idx;
    }

    /// <summary>Вершины механизмов при доле прогиба <paramref name="stroke"/>: точка + Down · w · 5 % габарита · stroke.</summary>
    public Point3DCollection MechanismPositions(double stroke)
    {
        var pts = new Point3DCollection();
        foreach (var (m, amp) in _mechanisms)
        {
            var down = new Vector3D(m.Down[0], m.Down[1], m.Down[2]);
            for (int i = 0; i < m.Points.Count; i++)
            {
                var q = m.Points[i];
                double w = i < m.W.Count ? m.W[i] : 0;
                pts.Add(new Point3D(q[0], q[1], q[2]) + down * (w * amp * stroke * (_deformScalePercent / 100)));
            }
        }
        return pts;
    }

    /// <summary>Штрих линии: автопоиск — сплошной красный/синий; схема пользователя — штрихом, фиолетовый/зелёный.</summary>
    static LimitLineStroke Make(FemLimitLineSummary l, double thickness, bool user, string tip)
    {
        bool dashed = user;
        var color = user ? (l.Sign > 0 ? UserBottomColor : UserTopColor) : (l.Sign > 0 ? BottomColor : TopColor);
        var segments = new List<(Point3D, Point3D)>();
        for (int i = 0; i + 1 < l.Points.Count; i++)
        {
            var a = P(l.Points[i]);
            var b = P(l.Points[i + 1]);
            if (!dashed) { segments.Add((a, b)); continue; }
            // Штрих: 0,25 м черта, 0,15 м пробел (не меньше 3 черт на звено).
            double len = (b - a).Length;
            int n = Math.Max(3, (int)Math.Round(len / 0.4));
            for (int j = 0; j < n; j++)
            {
                double t0 = (double)j / n, t1 = t0 + 0.6 / n;
                segments.Add((a + (b - a) * t0, a + (b - a) * t1));
            }
        }
        var pts = new Point3DCollection(segments.Count * 2);
        foreach (var (a, b) in segments) { pts.Add(a); pts.Add(b); }
        pts.Freeze();
        return new LimitLineStroke(color, thickness, pts, dashed, tip, segments);
    }

    static Point3D P(double[] q) => new(q[0], q[1], q.Length > 2 ? q[2] : 0);
}
