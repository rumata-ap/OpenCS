using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Ошибки контурной модели — понятными сообщениями до расчёта.</summary>
public static class PlateLimitModelValidator
{
    public static List<string> Validate(PlateLimitModel m, double h)
    {
        var err = new List<string>();
        if (!CheckLoop(m.Outer, "Внешний контур", err)) return err;
        var outer = m.Outer.Points;
        double tol = 1e-9 * Diagonal(outer);

        for (int i = 0; i < m.Holes.Count; i++)
        {
            if (!CheckLoop(m.Holes[i], $"Отверстие {i + 1}", err)) continue;
            var hole = m.Holes[i].Points;
            bool inside = hole.All(p => Geom2D.InsidePolygon(p, outer) && Geom2D.DistanceToBoundary(p, outer) > tol)
                && !Geom2D.EdgesTouchOrCross(hole, outer, tol);
            if (!inside)
                err.Add($"Отверстие {i + 1} касается внешнего контура или выходит за него. Вырез у края задайте частью внешнего контура.");
        }
        for (int i = 0; i < m.Holes.Count; i++)
            for (int j = i + 1; j < m.Holes.Count; j++)
            {
                var a = m.Holes[i].Points; var b = m.Holes[j].Points;
                if (a.Count < 3 || b.Count < 3) continue;
                if (Geom2D.EdgesTouchOrCross(a, b, tol) || a.Any(p => Geom2D.InsidePolygon(p, b)) || b.Any(p => Geom2D.InsidePolygon(p, a)))
                    err.Add($"Отверстия {i + 1} и {j + 1} пересекаются или касаются.");
            }
        if (err.Count > 0) return err; // дальше нужна корректная область

        var dom = new PlateDomain(m);
        if (!(h > 0) || h >= dom.Scale)
            err.Add($"Шаг разбивки h = {h:G4} м должен быть больше нуля и меньше размера плиты.");

        for (int k = 0; k < m.Columns.Count; k++)
        {
            var c = m.Columns[k].Polygon;
            if (c.Count < 3 || Math.Abs(Geom2D.SignedArea(c)) <= tol * tol)
            { err.Add($"Колонна {k + 1}: след должен быть многоугольником ненулевой площади."); continue; }
            bool touches = c.Any(dom.ContainsStrict)
                || Enumerable.Range(0, c.Count).Any(i => dom.Clip(c[i], c[(i + 1) % c.Count]).Count > 0)
                || dom.Outer.Any(p => Geom2D.InsidePolygon(p, c));
            if (!touches) err.Add($"Колонна {k + 1}: след вне плиты.");
        }
        for (int k = 0; k < m.Walls.Count; k++)
        {
            var w = m.Walls[k];
            if ((w.B - w.A).Length <= tol) err.Add($"Стена {k + 1}: след нулевой длины.");
            else if (dom.Clip(w.A, w.B).Count == 0) err.Add($"Стена {k + 1}: след вне плиты.");
        }
        for (int k = 0; k < m.PointSupports.Count; k++)
            if (!dom.ContainsClosed(m.PointSupports[k]))
                err.Add($"Точечная опора {k + 1}: вне плиты или в отверстии.");

        CheckMoments(m.Moments, "Армирование плиты", err);
        for (int k = 0; k < m.Zones.Count; k++)
        {
            if (m.Zones[k].Polygon.Count < 3) err.Add($"Зона армирования {k + 1}: меньше трёх вершин.");
            CheckMoments(m.Zones[k].Moments, $"Зона армирования {k + 1}", err);
        }
        if (m.MomentField is { } field)
            for (int k = 0; k < field.Boundaries.Count; k++)
                if (field.Boundaries[k].Count < 3 || field.Boundaries[k].Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                    err.Add($"Граница поля моментов {k + 1}: нужны хотя бы три точки с заданными координатами.");

        for (int k = 0; k < m.AreaLoads.Count; k++)
        {
            var l = m.AreaLoads[k];
            if (!double.IsFinite(l.Q)) err.Add($"Нагрузка {k + 1}: значение не задано.");
            if (l.Polygon is { Count: < 3 }) err.Add($"Нагрузка {k + 1}: многоугольник меньше трёх вершин.");
        }
        for (int k = 0; k < m.PointLoads.Count; k++)
        {
            var f = m.PointLoads[k];
            if (!double.IsFinite(f.P)) { err.Add($"Сила {k + 1}: значение не задано."); continue; }
            int hole = m.Holes.FindIndex(hl => Geom2D.InsidePolygon(f.At, hl.Points) && Geom2D.DistanceToBoundary(f.At, hl.Points) > dom.Tol);
            if (hole >= 0) err.Add($"Сила {k + 1}: в отверстии {hole + 1}.");
            else if (!dom.ContainsClosed(f.At)) err.Add($"Сила {k + 1}: вне плиты.");
        }

        for (int k = 0; k < m.LineLoads.Count; k++)
        {
            var l = m.LineLoads[k];
            if (!double.IsFinite(l.Q)) { err.Add($"Погонная нагрузка {k + 1}: значение не задано."); continue; }
            if (l.Points.Count < 2 || l.Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            { err.Add($"Погонная нагрузка {k + 1}: нужны хотя бы две точки с заданными координатами."); continue; }
            bool inside = Enumerable.Range(0, l.Points.Count - 1).Any(i => dom.ClipClosed(l.Points[i], l.Points[i + 1]).Count > 0);
            if (!inside) err.Add($"Погонная нагрузка {k + 1}: вне плиты.");
        }

        for (int k = 0; k < m.UserYieldLines.Count; k++)
        {
            var l = m.UserYieldLines[k];
            if (l.Points.Count < 2 || l.Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            { err.Add($"Линия излома {k + 1}: нужны хотя бы две точки с заданными координатами."); continue; }
            bool inside = Enumerable.Range(0, l.Points.Count - 1).Any(i => dom.Clip(l.Points[i], l.Points[i + 1]).Count > 0);
            if (!inside) err.Add($"Линия излома {k + 1}: вне плиты или целиком на её контуре.");
        }

        bool supported = dom.LoopEdges.Any(e => e.Support != EdgeSupport.Free)
            || m.Columns.Count > 0 || m.Walls.Count > 0 || m.PointSupports.Count > 0;
        if (!supported)
            err.Add("Плита не закреплена: нет ни опёртых краёв, ни колонн, ни стен, ни точечных опор.");
        if (!m.AreaLoads.Any(l => l.Q != 0) && !m.PointLoads.Any(f => f.P != 0) && !m.LineLoads.Any(l => l.Q != 0))
            err.Add("Нет нагрузки: задайте нагрузку по площади, погонную или сосредоточенную силу.");
        return err;
    }

    static double Diagonal(IReadOnlyList<Pt> p)
    {
        double w = p.Max(q => q.X) - p.Min(q => q.X), h = p.Max(q => q.Y) - p.Min(q => q.Y);
        return Math.Sqrt(w * w + h * h);
    }

    static bool CheckLoop(PlateLoop loop, string name, List<string> err)
    {
        if (loop.Points.Count < 3) { err.Add($"{name}: меньше трёх вершин."); return false; }
        if (loop.Edges.Count != loop.Points.Count)
        { err.Add($"{name}: условий на участках {loop.Edges.Count}, а участков {loop.Points.Count}."); return false; }
        double d = Diagonal(loop.Points);
        // Самопересечение — раньше площади: у «бабочки» ориентированная площадь нулевая.
        if (Geom2D.SelfIntersects(loop.Points, 1e-9 * d)) { err.Add($"{name}: самопересечение."); return false; }
        if (Math.Abs(Geom2D.SignedArea(loop.Points)) <= 1e-12 * d * d) { err.Add($"{name}: нулевая площадь."); return false; }
        return true;
    }

    static void CheckMoments(PlateMoments m, string name, List<string> err)
    {
        double[] v = [m.MxPos, m.MyPos, m.MxNeg, m.MyNeg];
        if (v.Any(x => !double.IsFinite(x) || x < 0)) err.Add($"{name}: предельные моменты должны быть неотрицательными числами.");
        else if (v.All(x => x == 0)) err.Add($"{name}: все предельные моменты равны нулю.");
        if (!double.IsFinite(m.AngleDeg)) err.Add($"{name}: угол осей армирования не задан.");
    }
}
