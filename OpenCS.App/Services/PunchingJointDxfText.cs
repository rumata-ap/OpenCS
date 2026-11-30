using System.Globalization;
using CScore.Grids;
using CScore.Sp63Punching.Plan;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Подписи строки импорта узлов из DXF — общие для окна и консоли (размеры в мм, расстояния в м).</summary>
public static class PunchingJointDxfText
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    static string Mm(double m) => (m * 1000).ToString("0", Ru);
    static string M(double m) => m.ToString("0.000", Ru);

    /// <summary>Подпись положения («А/1, +7,200») или имя узла без привязки.</summary>
    public static string Title(PunchingJointDxfRow r, CoordinateGrid? grid)
    {
        if (!string.IsNullOrWhiteSpace(r.Joint.Name)) return r.Joint.Name;
        string pos = PunchingJointLabel.Position(r.Joint, grid);
        return pos.Length > 0 ? pos : string.Format(Ru, "({0}; {1})", r.Plan.Origin.X.ToString("0.###", Ru), r.Plan.Origin.Y.ToString("0.###", Ru));
    }

    /// <summary>«колонна 400×400», «колонна D500», «торец стены a = 200», «угол стен 200/200».</summary>
    public static string Kind(PunchingJointDxfRow r)
    {
        var g = r.Joint.Geometry;
        return r.Plan.Kind switch
        {
            PunchingPlanJointKind.WallEnd => string.Format(Loc.S("PjDxf_KindEnd", "торец стены a = {0}"), Mm(g.Wall.A1)),
            PunchingPlanJointKind.WallCorner => string.Format(Loc.S("PjDxf_KindCorner", "угол стен {0}/{1}"), Mm(g.Wall.A1), Mm(g.Wall.A2)),
            _ => g.Area.Shape switch
            {
                "rectangle" => string.Format(Loc.S("PjDxf_KindRect", "колонна {0}×{1}"), Mm(g.Area.Bx), Mm(g.Area.By)),
                "circle" => string.Format(Loc.S("PjDxf_KindCircle", "колонна D{0}"), Mm(g.Area.D)),
                _ => Loc.S("PjDxf_KindPolygon", "колонна-многоугольник"),
            },
        };
    }

    /// <summary>«30°»; пусто — без поворота.</summary>
    public static string Rotation(PunchingJointDxfRow r) =>
        Math.Abs(r.Joint.RotationDeg) < 1e-6 ? "" : r.Joint.RotationDeg.ToString("0.#", Ru) + "°";

    /// <summary>«−x 0,300; +x 0,490 α15°».</summary>
    public static string Edges(PunchingJointDxfRow r) => string.Join("; ", r.Joint.Geometry.Edges.Select(e =>
        e.Side.Replace('-', '−') + " " + M(e.C) + (Math.Abs(e.AngleDeg) > 1e-6 ? " α" + Angle(e.AngleDeg) + "°" : "")));

    /// <summary>Угол скоса со знаком, как в окне узла: «15», «−30».</summary>
    static string Angle(double deg) => (deg < 0 ? "−" : "") + Math.Abs(deg).ToString("0.#", Ru);

    /// <summary>Число отверстий; пусто — нет.</summary>
    public static string Holes(PunchingJointDxfRow r) =>
        r.Joint.Geometry.Holes.Count == 0 ? "" : r.Joint.Geometry.Holes.Count.ToString(Ru);

    /// <summary>«1200×1200», «D1200»; пусто — нет.</summary>
    public static string Capital(PunchingJointDxfRow r)
    {
        var c = r.Joint.Geometry.Capital;
        if (!c.Enabled) return "";
        return r.Joint.Geometry.Area.Shape == "circle" ? "D" + Mm(c.D) : Mm(c.Bx) + "×" + Mm(c.By);
    }

    /// <summary>«равномерно: 3 ряда, s1 = 50, sd = 60, sw = 60» / «крест: …»; пусто — нет.</summary>
    public static string Rebar(PunchingJointDxfRow r)
    {
        var a = r.Joint.Geometry.Reinforcement;
        if (!a.Enabled || a.FirstRow is not { } s1) return "";
        return a.IsCross
            ? string.Format(Loc.S("PjDxf_RebarCross", "крест: рядов {0}, s1 = {1}, sd = {2}, линий {3}/{4}"),
                a.RowCount, Mm(s1), Mm(a.RowStep), a.CrossX.Positive || a.CrossX.Negative ? a.CrossX.Lines : 0,
                a.CrossY.Positive || a.CrossY.Negative ? a.CrossY.Lines : 0)
            : string.Format(Loc.S("PjDxf_RebarUniform", "равномерно: рядов {0}, s1 = {1}, sd = {2}, sw = {3}"),
                a.RowCount, Mm(s1), Mm(a.RowStep), Mm(a.Step));
    }

    /// <summary>Предупреждения строки через перевод строки.</summary>
    public static string Warnings(PunchingJointDxfRow r) => string.Join(Environment.NewLine, r.Warnings.Select(w => w.Text));
}
