namespace CScore.Fem.Wizards;

/// <summary>Положение зоны или линии нагрузок относительно плиты.</summary>
public enum PlateZonePlacement
{
    /// <summary>Целиком на плите (зона может накрывать отверстия — там нагрузки нет).</summary>
    Inside,
    /// <summary>Часть вне плиты или в отверстии — нагружается только часть на плите.</summary>
    Partial,
    /// <summary>Вне плиты (или целиком в отверстии) — нагрузка не создаётся.</summary>
    Outside,
}

/// <summary>Зоны и линии нагрузок мастера плиты против контура: положение, площадь зоны на плите.</summary>
public static class PlateZoneLayout
{
    /// <summary>
    /// Положение зоны (линии): граница зоны (ломаная линии) делится пересечениями с контуром и отверстиями, середины
    /// кусков проверяются на плиту. Зона вне плиты — ни одного куска границы на плите и ни одной вершины внешнего
    /// контура внутри зоны (иначе зона накрывает плиту).
    /// </summary>
    public static PlateZonePlacement Placement(PlateContourParams c, PlateZoneParams z)
    {
        bool closed = z.Kind == PlateZoneKind.Area;
        var (inside, total) = LengthOnPlate(c, z.Points, closed);
        if (inside <= 1e-9)
        {
            if (closed && c.Hull.Any(v => PlateContourGeometry.InsideLoop(z.Points, v[0], v[1]))) return PlateZonePlacement.Partial;
            return PlateZonePlacement.Outside;
        }
        return inside < total - 1e-9 ? PlateZonePlacement.Partial : PlateZonePlacement.Inside;
    }

    /// <summary>Длина ломаной (замкнутой — контура зоны) на плите и полная, м.</summary>
    public static (double Inside, double Total) LengthOnPlate(PlateContourParams c, IReadOnlyList<double[]> pts, bool closed)
    {
        var loops = new List<List<double[]>> { c.Hull };
        loops.AddRange(c.Holes);
        double inside = 0, total = 0;
        int n = closed ? pts.Count : pts.Count - 1;
        for (int s = 0; s < n; s++)
        {
            var p = pts[s];
            var q = pts[(s + 1) % pts.Count];
            double dx = q[0] - p[0], dy = q[1] - p[1], len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12) continue;
            total += len;
            var ts = new List<double> { 0, 1 };
            foreach (var loop in loops)
                for (int i = 0; i < loop.Count; i++)
                {
                    var a = loop[i];
                    var b = loop[(i + 1) % loop.Count];
                    double sx = b[0] - a[0], sy = b[1] - a[1], ax = a[0] - p[0], ay = a[1] - p[1];
                    double den = dx * sy - dy * sx;
                    if (Math.Abs(den) < 1e-15) continue;
                    double t = (ax * sy - ay * sx) / den, u = (ax * dy - ay * dx) / den;
                    if (t > 0 && t < 1 && u >= 0 && u <= 1) ts.Add(t);
                }
            ts.Sort();
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                double tm = (ts[k] + ts[k + 1]) / 2;
                if (PlateContourGeometry.Inside(c, p[0] + tm * dx, p[1] + tm * dy, PlateWizard.Tolerance))
                    inside += (ts[k + 1] - ts[k]) * len;
            }
        }
        return (inside, total);
    }
}
