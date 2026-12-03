namespace CScore.Fem.Wizards;

/// <summary>Сторона контура — цепочка граней между изломами; концы — первая и последняя вершины.</summary>
/// <param name="Index">Номер стороны, с 0.</param>
/// <param name="StartVertex">Вершина начала (излом).</param>
/// <param name="EndVertex">Вершина конца; совпадает с началом у замкнутой стороны (контур без изломов).</param>
/// <param name="Length">Сумма длин граней, м.</param>
public readonly record struct PlateSide(int Index, int StartVertex, int EndVertex, double X1, double Y1, double X2, double Y2, double Length);

/// <summary>
/// Стороны внешнего контура плиты: вершина — излом, если направление граней меняется больше чем на
/// <see cref="BreakAngleDeg"/> (дуга из DXF — одна сторона). Условия сторон хранятся по концам и переносятся при правке
/// вершин.
/// </summary>
public static class PlateContourSides
{
    /// <summary>Порог излома, градусы.</summary>
    public const double BreakAngleDeg = 10;
    /// <summary>Допуск совпадения концов стороны, м.</summary>
    public const double EndTolerance = 1e-6;

    /// <summary>Стороны по изломам; первая начинается с первого излома по порядку вершин. Контур без изломов — одна
    /// замкнутая сторона от вершины 0.</summary>
    public static List<PlateSide> Split(IReadOnlyList<double[]> hull, double breakAngleDeg = BreakAngleDeg)
    {
        int n = hull.Count;
        double cosLimit = Math.Cos(breakAngleDeg * Math.PI / 180);
        var breaks = new List<int>();
        for (int i = 0; i < n; i++)
        {
            var p = hull[(i - 1 + n) % n]; var c = hull[i]; var q = hull[(i + 1) % n];
            double ax = c[0] - p[0], ay = c[1] - p[1], bx = q[0] - c[0], by = q[1] - c[1];
            double cos = (ax * bx + ay * by) / (Math.Sqrt(ax * ax + ay * ay) * Math.Sqrt(bx * bx + by * by));
            if (cos < cosLimit) breaks.Add(i);
        }
        var result = new List<PlateSide>();
        if (breaks.Count == 0)
        {
            result.Add(new PlateSide(0, 0, 0, hull[0][0], hull[0][1], hull[0][0], hull[0][1], Perimeter(hull, 0, 0)));
            return result;
        }
        for (int k = 0; k < breaks.Count; k++)
        {
            int a = breaks[k], b = breaks[(k + 1) % breaks.Count];
            result.Add(new PlateSide(k, a, b, hull[a][0], hull[a][1], hull[b][0], hull[b][1], Perimeter(hull, a, b)));
        }
        return result;
    }

    /// <summary>Длина цепочки граней a → b по кругу (a == b — весь контур).</summary>
    static double Perimeter(IReadOnlyList<double[]> h, int a, int b)
    {
        int n = h.Count; double len = 0; int i = a;
        do
        {
            int j = (i + 1) % n;
            len += Math.Sqrt((h[j][0] - h[i][0]) * (h[j][0] - h[i][0]) + (h[j][1] - h[i][1]) * (h[j][1] - h[i][1]));
            i = j;
        } while (i != b);
        return len;
    }

    static bool Near(double x1, double y1, double x2, double y2) =>
        Math.Abs(x1 - x2) <= EndTolerance && Math.Abs(y1 - y2) <= EndTolerance;

    /// <summary>Та же сторона: концы совпадают в любом порядке (обход контура мог развернуться при нормализации).
    /// У замкнутой стороны концы — одна точка.</summary>
    static bool Same(PlateSideParams p, PlateSide s) =>
        Near(p.X1, p.Y1, s.X1, s.Y1) && Near(p.X2, p.Y2, s.X2, s.Y2) ||
        Near(p.X1, p.Y1, s.X2, s.Y2) && Near(p.X2, p.Y2, s.X1, s.Y1);

    /// <summary>Условие стороны по списку условий; нет записи — свободна.</summary>
    public static PlateEdgeSupport SupportOf(PlateSide s, IReadOnlyList<PlateSideParams> sides) =>
        sides.FirstOrDefault(p => Same(p, s))?.Support ?? PlateEdgeSupport.Free;

    /// <summary>
    /// Одно условие у всех сторон контура <paramref name="hull"/> (кроме «свободна») или null: условия разные, все
    /// свободны, контур не делится на стороны. Сторона без записи в <paramref name="sides"/> — свободна.
    /// </summary>
    public static PlateEdgeSupport? Uniform(IReadOnlyList<double[]> hull, IReadOnlyList<PlateSideParams> sides)
    {
        List<PlateSide> split;
        try { split = hull.Count >= 3 ? Split(hull) : []; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
        return Uniform(split.Select(s => SupportOf(s, sides)));
    }

    /// <summary>Одно условие у всех сторон (кроме «свободна») или null.</summary>
    public static PlateEdgeSupport? Uniform(IEnumerable<PlateEdgeSupport> supports)
    {
        PlateEdgeSupport? u = null;
        foreach (var s in supports)
        {
            if (u is { } v && v != s) return null;
            u = s;
        }
        return u is PlateEdgeSupport.Free ? null : u;
    }

    /// <summary>Условия для новых сторон по концам; <paramref name="lost"/> — индексы старых условий без стороны
    /// (кроме свободных). <paramref name="uniform"/> — одно условие у всех сторон старого контура
    /// (<see cref="Uniform(IReadOnlyList{double[]}, IReadOnlyList{PlateSideParams})"/>): его получают все новые стороны,
    /// потерь нет.</summary>
    public static List<PlateSideParams> Reassign(IReadOnlyList<PlateSideParams> old, IReadOnlyList<PlateSide> sides, out List<int> lost,
        PlateEdgeSupport? uniform = null)
    {
        lost = [];
        if (uniform is { } u and not PlateEdgeSupport.Free)
            return sides.Select(s => new PlateSideParams { X1 = s.X1, Y1 = s.Y1, X2 = s.X2, Y2 = s.Y2, Support = u }).ToList();
        for (int i = 0; i < old.Count; i++)
            if (old[i].Support != PlateEdgeSupport.Free && !sides.Any(s => Same(old[i], s))) lost.Add(i);
        return sides.Select(s => new PlateSideParams { X1 = s.X1, Y1 = s.Y1, X2 = s.X2, Y2 = s.Y2, Support = SupportOf(s, old) }).ToList();
    }

    /// <summary>Условия всех сторон контура одним значением.</summary>
    public static List<PlateSideParams> All(IReadOnlyList<double[]> hull, PlateEdgeSupport support) =>
        Split(hull).Select(s => new PlateSideParams { X1 = s.X1, Y1 = s.Y1, X2 = s.X2, Y2 = s.Y2, Support = support }).ToList();

    /// <summary>Номера граней стороны (грань i — от вершины i к i+1 по кругу).</summary>
    public static IEnumerable<int> Edges(PlateSide s, int vertexCount)
    {
        int i = s.StartVertex;
        do { yield return i; i = (i + 1) % vertexCount; } while (i != s.EndVertex);
    }
}
