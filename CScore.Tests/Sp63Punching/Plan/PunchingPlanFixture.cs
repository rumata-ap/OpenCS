using CScore.Import.Cad;
using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;

namespace CScore.Tests.Sp63Punching.Plan;

/// <summary>
/// Тестовый план перекрытия (как `2026-11-30-punching-joints-dxf-plan.dxf`, мм): сетка 1–4 × А–В с шагом 6 м,
/// плита со скошенным на 15° правым краем, колонны, пилон, капитель, отверстия, торец стены у 2/А, Г-угол стен у 4/А.
/// </summary>
public static class PunchingPlanFixture
{
    public const double Tg15 = 0.2679491924311227;

    public static readonly PunchingPlanLayers Layers = new(
        new HashSet<string> { "КР_Колонны" }, new HashSet<string> { "КР_Стены" }, new HashSet<string> { "КР_Плита" },
        new HashSet<string> { "КР_Отверстия" }, new HashSet<string> { "КР_Капители" }, new HashSet<string> { "КР_Арматура" });

    /// <summary>Разбор в мм: h, h0 = h − 0,04 (ax = 35, ay = 45 мм), hc = 0,15, шаги арматуры 60 мм, без сетки.</summary>
    public static PunchingPlanOptions Options(double h = 0.2) =>
        new(0.001, h, h - 0.04, 0.15, 0.06, 0.06, PunchingPlanFrame.Identity);

    public static CadSnapshotBuilder Builder() => new(CadArcDiscretization.ByDeviation(0.1), 0.01);

    public static void Rect(CadSnapshotBuilder b, string layer, double cx, double cy, double w, double hgt, double rotDeg = 0)
    {
        double a = rotDeg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        var v = new[] { (-w / 2, -hgt / 2), (w / 2, -hgt / 2), (w / 2, hgt / 2), (-w / 2, hgt / 2) }
            .Select(p => new CadVertex(cx + p.Item1 * c - p.Item2 * s, cy + p.Item1 * s + p.Item2 * c)).ToList();
        b.AddPolyline(layer, v, closed: true);
    }

    public static void Box(CadSnapshotBuilder b, string layer, double x0, double y0, double x1, double y1) =>
        b.AddPolyline(layer, [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)], closed: true);

    public static CadSnapshot TestPlan()
    {
        var b = Builder();
        b.AddPolyline("КР_Плита", [new(-500, -500), new(18500, -500), new(18500 + 14700 * Tg15, 14200), new(-500, 14200)], closed: true);
        Rect(b, "КР_Отверстия", 900, 6000, 600, 800);
        b.AddCircle("КР_Отверстия", 12000, 12800, 200);
        foreach (var (x, y) in new[] { (0.0, 0.0), (0, 6000), (0, 12000), (12000, 0), (18000, 6000), (12000, 12000), (6000, 6000) })
            Rect(b, "КР_Колонны", x, y, 400, 400);
        b.AddCircle("КР_Колонны", 6000, 12000, 250);
        Rect(b, "КР_Колонны", 12000, 6000, 400, 1400);
        Rect(b, "КР_Колонны", 18000, 12000, 400, 600, 30);
        Rect(b, "КР_Капители", 6000, 6000, 1200, 1200);
        Box(b, "КР_Стены", 3000, -100, 6000, 100);
        b.AddPolyline("КР_Стены", [new(15000, -100), new(18100, -100), new(18100, 3000), new(17900, 3000), new(17900, 100), new(15000, 100)], closed: true);
        return b.Snapshot;
    }

    /// <summary>Кандидат с началом в точке (x, y), м.</summary>
    public static PunchingPlanJoint At(PunchingPlanResult r, double x, double y) =>
        r.Joints.Single(j => Math.Abs(j.Origin.X - x) < 0.002 && Math.Abs(j.Origin.Y - y) < 0.002);
}

/// <summary>Край узла как в параметрах задачи: сторона, c — от грани площади, угол скоса (формула PunchingFemService.EdgeParams).</summary>
public sealed record PunchingPlanEdgeView(string Side, double C, double AngleDeg)
{
    public static List<PunchingPlanEdgeView> Of(PunchingPlanJoint j) => j.Edges.Select(e =>
    {
        var n = e.InwardNormal.Normalized();
        var s = PunchingPlanEdges.SideOf(n);
        var o = new PlanPoint(-n.X, -n.Y);
        double angle = Math.Atan2(s.Cross(o), s.Dot(o)) * 180 / Math.PI;
        double hmin = j.Area is PunchingLoadArea.Circle c ? -c.D / 2 : PunchingContourBuilder.AreaPolygon(j.Area).Min(p => p.Dot(n));
        string side = s.X > 0.5 ? "+x" : s.X < -0.5 ? "-x" : s.Y > 0.5 ? "+y" : "-y";
        return new PunchingPlanEdgeView(side, Math.Max(0, hmin - n.Dot(e.PointOnEdge)), angle);
    }).ToList();

    public static PunchingPlanEdgeView On(PunchingPlanJoint j, string side) => Of(j).Single(e => e.Side == side);
}
