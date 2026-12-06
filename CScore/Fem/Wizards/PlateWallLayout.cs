namespace CScore.Fem.Wizards;

/// <summary>Где лежит кусок стены: внутри плиты или на стороне её контура/отверстия.</summary>
public enum PlateWallPlace { Inner, Boundary }

/// <summary>
/// Прямой кусок стены в плите: группа, ломаная, отрезок ломаной, концы, м; место; контур кромки (−1 — внешний, k —
/// отверстие k; у внутренних — −1).
/// </summary>
public sealed record PlateWallPiece(int Group, int Line, int Segment, double X1, double Y1, double X2, double Y2,
    PlateWallPlace Place, int Loop)
{
    public double Length => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
}

/// <summary>Пропущенная часть стены: середина пропуска, причина — "outside" (вне плиты) или "hole" (в отверстии).</summary>
public sealed record PlateWallSkip(int Group, int Line, double X, double Y, string Reason);

/// <summary>
/// Раскладка осей стен по плите: отрезок ломаной делится точками пересечения со сторонами контура и отверстий; часть,
/// лежащая на стороне, — кусок «по кромке» (опора кромки), строго внутри — «внутри» (вшитая линия), остальное —
/// пропуск с замечанием. Чистая геометрия плана.
/// </summary>
public static class PlateWallLayout
{
    /// <summary>Кусок короче — отбрасывается, м.</summary>
    public const double MinPieceM = 1e-3;

    /// <summary>Допуск попадания на сторону, м.</summary>
    public const double Tolerance = PlateContourSides.EndTolerance;

    /// <summary>Куски и пропуски всех групп стен (ломаные с ошибками — меньше двух вершин, не числа — пропускаются молча:
    /// их ловит проверка).</summary>
    public static (List<PlateWallPiece> Pieces, List<PlateWallSkip> Skipped) Pieces(PlateContourParams contour,
        IReadOnlyList<PlateWallGroupParams> walls)
    {
        var pieces = new List<PlateWallPiece>();
        var skipped = new List<PlateWallSkip>();
        var loops = Loops(contour);
        for (int g = 0; g < walls.Count; g++)
            for (int l = 0; l < walls[g].Lines.Count; l++)
            {
                var pts = walls[g].Lines[l].Points;
                if (pts.Count < 2 || pts.Any(v => v is not { Length: 2 } || !double.IsFinite(v[0]) || !double.IsFinite(v[1]))) continue;
                for (int s = 0; s + 1 < pts.Count; s++)
                    Split(contour, loops, g, l, s, pts[s][0], pts[s][1], pts[s + 1][0], pts[s + 1][1], pieces, skipped);
            }
        return (pieces, skipped);
    }

    /// <summary>Петли контура: внешний (−1) и отверстия (k).</summary>
    static List<(int Loop, IReadOnlyList<double[]> Points)> Loops(PlateContourParams c) =>
        [(-1, c.Hull), .. c.Holes.Select((h, k) => (k, (IReadOnlyList<double[]>)h))];

    static void Split(PlateContourParams contour, List<(int Loop, IReadOnlyList<double[]> Points)> loops, int g, int l, int s,
        double ax, double ay, double bx, double by, List<PlateWallPiece> pieces, List<PlateWallSkip> skipped)
    {
        double dx = bx - ax, dy = by - ay, len = Math.Sqrt(dx * dx + dy * dy);
        if (len < MinPieceM) return;
        double tolT = Tolerance / len;
        var ts = new List<double> { 0, 1 };
        foreach (var (_, loop) in loops)
            for (int i = 0; i < loop.Count; i++)
            {
                var c = loop[i]; var d = loop[(i + 1) % loop.Count];
                AddParameters(ax, ay, dx, dy, c[0], c[1], d[0], d[1], tolT, ts);
            }
        ts.Sort();
        var parts = new List<(double T0, double T1, PlateWallPlace? Place, int Loop, string Reason)>();
        for (int i = 0; i + 1 < ts.Count; i++)
        {
            double t0 = ts[i], t1 = ts[i + 1];
            if ((t1 - t0) * len < MinPieceM) continue;
            double mx = ax + dx * (t0 + t1) / 2, my = ay + dy * (t0 + t1) / 2;
            int onLoop = loops.Where(q => OnLoop(q.Points, mx, my)).Select(q => q.Loop).DefaultIfEmpty(int.MinValue).First();
            (PlateWallPlace? Place, int Loop, string Reason) kind =
                onLoop != int.MinValue ? (PlateWallPlace.Boundary, onLoop, "")
                : PlateContourGeometry.Inside(contour, mx, my) ? (PlateWallPlace.Inner, -1, "")
                : (null, -1, PlateContourGeometry.InsideLoop(contour.Hull, mx, my) ? "hole" : "outside");
            if (parts.Count > 0 && parts[^1].Place == kind.Place && parts[^1].Loop == kind.Loop && parts[^1].Reason == kind.Reason
                && Math.Abs(parts[^1].T1 - t0) < 1e-12)
                parts[^1] = (parts[^1].T0, t1, kind.Place, kind.Loop, kind.Reason);
            else parts.Add((t0, t1, kind.Place, kind.Loop, kind.Reason));
        }
        foreach (var (t0, t1, place, loopNo, reason) in parts)
        {
            double x1 = ax + dx * t0, y1 = ay + dy * t0, x2 = ax + dx * t1, y2 = ay + dy * t1;
            if (place is { } p) pieces.Add(new(g, l, s, Round(x1), Round(y1), Round(x2), Round(y2), p, loopNo));
            else skipped.Add(new(g, l, (x1 + x2) / 2, (y1 + y2) / 2, reason));
        }
    }

    /// <summary>Параметры t отрезка a + t·d в точках пересечения со стороной cd; коллинеарный участок — его концы на отрезке.</summary>
    static void AddParameters(double ax, double ay, double dx, double dy, double cx, double cy, double ex, double ey,
        double tolT, List<double> ts)
    {
        double sx = ex - cx, sy = ey - cy;
        double den = dx * sy - dy * sx;
        double qx = cx - ax, qy = cy - ay;
        double dd = dx * dx + dy * dy;
        double ss = sx * sx + sy * sy;
        if (Math.Abs(den) <= 1e-12 * Math.Sqrt(dd * ss))
        {
            // параллельны: коллинеарны, если c на прямой отрезка
            if (Math.Abs(qx * dy - qy * dx) / Math.Sqrt(dd) > Tolerance) return;
            foreach (double t in new[] { (qx * dx + qy * dy) / dd, ((ex - ax) * dx + (ey - ay) * dy) / dd })
                if (t > tolT && t < 1 - tolT) ts.Add(t);
            return;
        }
        double tt = (qx * sy - qy * sx) / den;
        double u = (qx * dy - qy * dx) / den;
        double tolU = Tolerance / Math.Sqrt(ss);
        if (tt > tolT && tt < 1 - tolT && u >= -tolU && u <= 1 + tolU) ts.Add(tt);
    }

    /// <summary>Точка на стороне петли (± допуск).</summary>
    static bool OnLoop(IReadOnlyList<double[]> loop, double x, double y)
    {
        for (int i = 0; i < loop.Count; i++)
        {
            var p = loop[i]; var q = loop[(i + 1) % loop.Count];
            if (Distance(p[0], p[1], q[0], q[1], x, y) <= Tolerance) return true;
        }
        return false;
    }

    static double Distance(double ax, double ay, double bx, double by, double px, double py)
    {
        double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
        double t = len2 > 0 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1) : 0;
        double ex = ax + t * dx - px, ey = ay + t * dy - py;
        return Math.Sqrt(ex * ex + ey * ey);
    }

    /// <summary>Координата до нанометра: суммы с плавающей точкой дают хвосты.</summary>
    static double Round(double v) => Math.Round(v, 9) + 0.0;

    /// <summary>
    /// Контур с точками разрыва: точка на стороне петли (не в её вершине, ± <see cref="Tolerance"/>) вставляется вершиной
    /// этой петли; точки не на сторонах — без изменений. Возвращает копию; исходный контур не меняется.
    /// </summary>
    public static PlateContourParams WithBreaks(PlateContourParams contour, IEnumerable<(double X, double Y)> points)
    {
        List<double[]> Copy(IReadOnlyList<double[]> loop) => [.. loop.Select(v => new[] { v[0], v[1] })];
        var hull = Copy(contour.Hull);
        var holes = contour.Holes.Select(Copy).ToList();
        foreach (var (x, y) in points)
        {
            if (Insert(hull, x, y)) continue;
            foreach (var h in holes)
                if (Insert(h, x, y)) break;
        }
        return new PlateContourParams { Hull = hull, Holes = holes, Z = contour.Z, Preset = contour.Preset };
    }

    /// <summary>Вставляет точку в сторону петли; true — точка на петле (вставлена или уже вершина).</summary>
    static bool Insert(List<double[]> loop, double x, double y)
    {
        for (int i = 0; i < loop.Count; i++)
        {
            var p = loop[i]; var q = loop[(i + 1) % loop.Count];
            if (Math.Abs(p[0] - x) <= Tolerance && Math.Abs(p[1] - y) <= Tolerance) return true;
            if (Math.Abs(q[0] - x) <= Tolerance && Math.Abs(q[1] - y) <= Tolerance) return true;
        }
        for (int i = 0; i < loop.Count; i++)
        {
            var p = loop[i]; var q = loop[(i + 1) % loop.Count];
            if (Distance(p[0], p[1], q[0], q[1], x, y) > Tolerance) continue;
            loop.Insert(i + 1, [x, y]);
            return true;
        }
        return false;
    }
}
