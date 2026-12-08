using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Упрощение ломаных линий излома для показа: внутренние точки, где направление меняется меньше чем на
/// maxTurnDeg, удаляются; концы сохраняются. Зигзаг поперёк узора разбивки (изломы 45°) остаётся ломаной —
/// его выпрямляет только уточнение схемы движением вершин.</summary>
public static class YieldLineSimplifier
{
    public static IReadOnlyList<Pt> Simplify(IReadOnlyList<Pt> points, double maxTurnDeg = 1.0)
    {
        if (points.Count <= 2) return points.ToArray();
        double cosMax = Math.Cos(maxTurnDeg * Math.PI / 180);
        var kept = new List<Pt> { points[0] };
        for (int i = 1; i < points.Count - 1; i++)
        {
            Pt prev = kept[^1], p = points[i], next = points[i + 1];
            Pt a = p - prev, b = next - p;
            double la = a.Length, lb = b.Length;
            if (la == 0) continue; // совпадающие точки
            if (lb == 0) { kept.Add(p); continue; }
            if (Geom2D.Dot(a, b) / (la * lb) < cosMax) kept.Add(p);
        }
        kept.Add(points[^1]);
        return kept;
    }

    /// <summary>Линия с упрощёнными точками; длина, повороты и работа — прежние.</summary>
    public static YieldLine Simplify(YieldLine line, double maxTurnDeg = 1.0) =>
        line with { Points = Simplify(line.Points, maxTurnDeg) };
}
