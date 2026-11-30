using System.Globalization;
using static CScore.Sp63Punching.Plan.PunchingPlanGeometry;

namespace CScore.Sp63Punching.Plan;

/// <summary>Стена плана: осевая линия A→B в координатах чертежа (м) и толщина.</summary>
internal sealed record PlanWall(PlanPoint A, PlanPoint B, double T)
{
    public double Length => (B - A).Length;
    public PlanPoint Dir => (B - A).Normalized();

    /// <summary>Конец стены: 0 — A, 1 — B.</summary>
    public PlanPoint End(int k) => k == 0 ? A : B;

    /// <summary>Направление вдоль стены наружу у конца <paramref name="k"/>.</summary>
    public PlanPoint Out(int k) => k == 0 ? new PlanPoint(-Dir.X, -Dir.Y) : Dir;

    /// <summary>Прямоугольник стены (против часовой стрелки).</summary>
    public List<PlanPoint> Polygon() => Piece(0, Length);

    /// <summary>Часть стены от конца <paramref name="k"/> длиной <paramref name="length"/> (для плана и приписки арматуры).</summary>
    public List<PlanPoint> PieceFrom(int k, double length) =>
        k == 0 ? Piece(0, Math.Min(length, Length)) : Piece(Math.Max(0, Length - length), Length);

    List<PlanPoint> Piece(double s0, double s1)
    {
        var d = Dir;
        var n = new PlanPoint(-d.Y, d.X);
        var p0 = A + s0 * d; var p1 = A + s1 * d;
        return Ccw([p0 - (T / 2) * n, p1 - (T / 2) * n, p1 + (T / 2) * n, p0 + (T / 2) * n]);
    }
}

/// <summary>Узел стены плана: вид, начало, направление оси x узла (в чертеже), стена ядра, участки стен у узла.</summary>
internal sealed record PlanWallJoint(PunchingPlanJointKind Kind, PlanPoint Origin, PlanPoint AxisX, PunchingWall Wall,
    List<List<PlanPoint>> Pieces);

/// <summary>Стены плана: прямоугольники и Г-контуры → осевые линии; торцы и углы 90° по п. 6.3.8 СП 430.</summary>
internal static class PunchingPlanWalls
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    const double Tol = PunchingPlanAnalyzer.Tol;
    static readonly double SinTol = Math.Sin(0.5 * Math.PI / 180);

    static string F(double v) => v.ToString("0.###", Ru);

    /// <summary>Прямоугольники и Г-шестиугольники → осевые линии стен; прочие контуры — предупреждение plan_wall_shape.</summary>
    public static List<PlanWall> FromPolygons(IEnumerable<IReadOnlyList<PlanPoint>> polys, List<PunchingWarning> warnings)
    {
        var walls = new List<PlanWall>();
        foreach (var raw in polys)
        {
            var p = Ccw(Simplify(raw));
            if (TryRectangle(p, out _, out _, out _, out _)) { walls.Add(FromRectangle(p)); continue; }
            if (TryL(p, out var w1, out var w2)) { walls.Add(w1); walls.Add(w2); continue; }
            var c = Centroid(p);
            warnings.Add(new("plan_wall_shape", string.Create(Ru,
                $"Стена у точки ({F(c.X)}; {F(c.Y)}) не прямоугольник и не Г-контур — пропущена."), [F(c.X), F(c.Y)]));
        }
        return walls;
    }

    /// <summary>Прямоугольник (4 вершины) → осевая линия по длинной стороне через середины коротких.</summary>
    static PlanWall FromRectangle(IReadOnlyList<PlanPoint> p)
    {
        double a = (p[1] - p[0]).Length, b = (p[2] - p[1]).Length;
        PlanPoint Mid(int i) => new((p[i].X + p[(i + 1) % 4].X) / 2, (p[i].Y + p[(i + 1) % 4].Y) / 2);
        // Короткие стороны: 1→2 и 3→0, если длинная — 0→1.
        return a >= b ? new PlanWall(Mid(3), Mid(1), b) : new PlanWall(Mid(0), Mid(2), a);
    }

    /// <summary>
    /// Г-шестиугольник с прямыми углами (один вогнутый) → две стены, продлённые до наружных граней: полка вдоль наружного
    /// угла по одной оси и полка по другой (перекрываются в углу).
    /// </summary>
    static bool TryL(IReadOnlyList<PlanPoint> p, out PlanWall w1, out PlanWall w2)
    {
        w1 = w2 = null!;
        if (p.Count != 6) return false;
        int reflex = -1;
        for (int i = 0; i < 6; i++)
        {
            var u = (p[i] - p[(i + 5) % 6]).Normalized();
            var v = (p[(i + 1) % 6] - p[i]).Normalized();
            if (Math.Abs(u.Dot(v)) > SinTol) return false;
            if (u.Cross(v) < 0) { if (reflex >= 0) return false; reflex = i; }
        }
        if (reflex < 0) return false;
        // Наружный угол — вершина, противоположная вогнутой (через три).
        var r = p[reflex];
        var o = p[(reflex + 3) % 6];
        var a = p[(reflex + 1) % 6];   // конец одной полки
        var b = p[(reflex + 5) % 6];   // конец другой полки
        // Полка через o и a: от o вдоль направления к соседней с a вершине на наружной грани.
        var oa = p[(reflex + 2) % 6];  // вершина между a и o
        var ob = p[(reflex + 4) % 6];  // вершина между o и b
        w1 = Shelf(o, oa, a, r);
        w2 = Shelf(o, ob, b, r);
        return true;
    }

    /// <summary>Полка Г-контура: наружная грань o→e, торец e→end, внутренняя грань до вогнутой вершины r.</summary>
    static PlanWall Shelf(PlanPoint o, PlanPoint e, PlanPoint end, PlanPoint r)
    {
        var d = (e - o).Normalized();
        var n = new PlanPoint(-d.Y, d.X);
        double t = Math.Abs((end - e).Dot(n));
        double side = Math.Sign((r - o).Dot(n));
        var shift = (side * t / 2) * n;
        return new PlanWall(o + shift, e + shift, t);
    }

    /// <summary>
    /// Торцы и углы стен; Т-примыкания и стыки не под 90° — предупреждения, узлов не дают. Конец, касающийся другой стены
    /// или колонны, — не торец.
    /// </summary>
    public static List<PlanWallJoint> Joints(IReadOnlyList<PlanWall> walls, IReadOnlyList<IReadOnlyList<PlanPoint>> columns,
        List<PunchingWarning> warnings)
    {
        var joints = new List<PlanWallJoint>();
        var busy = new HashSet<(int, int)>();
        var polys = walls.Select(w => w.Polygon()).ToList();
        for (int i = 0; i < walls.Count; i++)
        for (int j = i + 1; j < walls.Count; j++)
        {
            if (PolygonsDistance(polys[i], polys[j]) > Tol) continue;
            var A = walls[i]; var B = walls[j];
            double dot = Math.Abs(A.Dir.Dot(B.Dir));
            if (dot > SinTol)
            {
                if (Math.Abs(A.Dir.Cross(B.Dir)) > SinTol)
                {
                    var c = (A.A + B.A + A.B + B.B);
                    var m = 0.25 * c;
                    warnings.Add(new("plan_wall_angle", string.Create(Ru,
                        $"Стены у точки ({F(m.X)}; {F(m.Y)}) сходятся не под прямым углом — узел не создан."), [F(m.X), F(m.Y)]));
                }
                continue; // параллельные стены (продолжение) — концы заняты проверкой касания ниже
            }
            var P = Intersect(A, B);
            var (ka, ea, insideA) = EndNear(A, P, B.T);
            var (kb, eb, insideB) = EndNear(B, P, A.T);
            // Конец у P: внахлёст (до +T/2 другой стены), по оси другой стены (0) или встык к её грани (−T/2).
            bool atA = Math.Abs(ea) <= B.T / 2 + Tol, atB = Math.Abs(eb) <= A.T / 2 + Tol;
            if (atA && atB)
            {
                busy.Add((i, ka)); busy.Add((j, kb));
                joints.Add(Corner(A, ka, B, kb, P));
            }
            else if (atA && insideB || atB && insideA)
            {
                if (atA) busy.Add((i, ka)); else busy.Add((j, kb));
                warnings.Add(new("plan_wall_tee", string.Create(Ru,
                    $"Т-образное примыкание стен у точки ({F(P.X)}; {F(P.Y)}) — узел не создан."), [F(P.X), F(P.Y)]));
            }
        }

        for (int i = 0; i < walls.Count; i++)
        for (int k = 0; k < 2; k++)
        {
            if (busy.Contains((i, k))) continue;
            var w = walls[i];
            var face = w.PieceFrom(k, Tol);
            bool touches = polys.Where((_, j) => j != i).Any(q => PolygonsDistance(face, q) <= Tol)
                || columns.Any(c => PolygonsDistance(face, c) <= Tol);
            if (touches) continue;
            joints.Add(new PlanWallJoint(PunchingPlanJointKind.WallEnd, w.End(k), w.Out(k),
                new PunchingWall(PunchingWallKind.End, w.T), [w.PieceFrom(k, Math.Min(w.Length / 2, 2))]));
        }
        return joints;
    }

    static PlanPoint Intersect(PlanWall a, PlanWall b)
    {
        var d = a.Dir; var e = b.Dir;
        double den = d.Cross(e);
        double t = (b.A - a.A).Cross(e) / den;
        return a.A + t * d;
    }

    /// <summary>
    /// Ближайший к P конец стены, вынос конца за P наружу и признак «P внутри стены вдали от концов»
    /// (дальше половины толщины другой стены от обоих концов).
    /// </summary>
    static (int K, double E, bool Inside) EndNear(PlanWall w, PlanPoint p, double otherT)
    {
        int k = (w.A - p).Length <= (w.B - p).Length ? 0 : 1;
        double e = (w.End(k) - p).Dot(w.Out(k));
        double s = (p - w.A).Dot(w.Dir);
        bool inside = s > otherT / 2 + Tol && s < w.Length - otherT / 2 - Tol;
        return (k, e, inside);
    }

    /// <summary>Угол: начало — наружный угол; оси x, y — вдоль стен от угла, правая тройка; a1 — толщина стены вдоль x.</summary>
    static PlanWallJoint Corner(PlanWall a, int ka, PlanWall b, int kb, PlanPoint p)
    {
        var outA = a.Out(ka); var outB = b.Out(kb);
        var o = p + (b.T / 2) * outA + (a.T / 2) * outB;
        var x = new PlanPoint(-outA.X, -outA.Y);
        var y = new PlanPoint(-outB.X, -outB.Y);
        double a1 = a.T, a2 = b.T;
        if (x.Cross(y) < 0) { (x, y) = (y, x); (a1, a2) = (a2, a1); }
        var pieces = new List<List<PlanPoint>>
        {
            a.PieceFrom(ka, Math.Min(a.Length / 2, 2)),
            b.PieceFrom(kb, Math.Min(b.Length / 2, 2)),
        };
        return new PlanWallJoint(PunchingPlanJointKind.WallCorner, o, x, new PunchingWall(PunchingWallKind.Corner, a1, a2), pieces);
    }
}
