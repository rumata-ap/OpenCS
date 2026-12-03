using CScore.Planar;

namespace CScore.Fem.Wizards;

/// <summary>
/// Мастер прямоугольной плиты: геометрия опор (колонны, точки опирания, неизменяемость) и маски связей. Модель —
/// <see cref="Generate"/>.
/// </summary>
public static partial class PlateWizard
{
    /// <summary>Роль сечения пластины.</summary>
    public const string RolePlate = "plate";

    /// <summary>Тег пластинчатого КонЭ и его области.</summary>
    public const string MemberTag = "P1";

    /// <summary>Предел оценки числа КЭ a·b/шаг² — мельче мастер не строит.</summary>
    public const double ElementEstimateLimit = 100_000;

    /// <summary>Допуск попадания точки в плиту, м.</summary>
    public const double Tolerance = 1e-9;

    const int Z = 1 << 2, UX = 1 << 3, UY = 1 << 4;

    /// <summary>Маска линейной связи кромки (общие оси): шарнир — Z (+ поворот вдоль кромки флагом), защемление — Z, UX, UY.</summary>
    public static int EdgeMask(PlateEdgeSupport s) => s switch
    {
        PlateEdgeSupport.Pinned => Z,
        PlateEdgeSupport.Fixed => Z | UX | UY,
        _ => 0,
    };

    /// <summary>Маска узла колонны: шарнир — Z, защемление — Z, UX, UY.</summary>
    public static int ColumnMask(PlateColumnSupport s) => s == PlateColumnSupport.Fixed ? Z | UX | UY : Z;

    /// <summary>Точки колонн по рядам: сначала y, затем x; без колонн — пусто.</summary>
    public static List<(double X, double Y)> ColumnPoints(PlateWizardParams p)
    {
        var result = new List<(double, double)>();
        if (p.Columns is not { } c) return result;
        for (int j = 0; j < c.CountY; j++)
            for (int i = 0; i < c.CountX; i++)
                result.Add((c.X0 + i * c.StepX, c.Y0 + j * c.StepY));
        return result;
    }

    /// <summary>Переходное (до многоугольной генерации): габарит контура от начала координат, a × b.</summary>
    public static (double A, double B) Size(PlateWizardParams p) =>
        p.Contour.Hull.Count == 0 ? (0, 0) : (p.Contour.Hull.Max(v => v[0]), p.Contour.Hull.Max(v => v[1]));

    /// <summary>Переходное: опирание четырёх сторон прямоугольника габарита (низ, право, верх, лево) по концам сторон.</summary>
    public static PlateEdgeSupport[] RectSupports(PlateWizardParams p)
    {
        var (a, b) = Size(p);
        return PlateContourPresets.RectSides(a, b, 0, 0, 0, 0).Select(r => p.Sides.FirstOrDefault(s =>
            Near(s.X1, s.Y1, r.X1, r.Y1) && Near(s.X2, s.Y2, r.X2, r.Y2) ||
            Near(s.X1, s.Y1, r.X2, r.Y2) && Near(s.X2, s.Y2, r.X1, r.Y1))?.Support ?? PlateEdgeSupport.Free).ToArray();
        static bool Near(double x1, double y1, double x2, double y2) => Math.Abs(x1 - x2) <= 1e-6 && Math.Abs(y1 - y2) <= 1e-6;
    }

    /// <summary>Внешний контур в обходе против часовой (как у области: по нему нумеруются грани линейных связей).</summary>
    public static List<double[]> PlanHull(PlateWizardParams p)
    {
        var (x, y) = PlanarRegionTopologyValidator.NormalizeWinding(
            p.Contour.Hull.Select(v => v[0]).ToList(), p.Contour.Hull.Select(v => v[1]).ToList(), ccw: true);
        return x.Select((xi, i) => new[] { xi, y[i] }).ToList();
    }

    /// <summary>Опорные узлы A и B плиты в её плоскости (<see cref="PlateContourGeometry.Anchors"/>) с масками UX/UY.</summary>
    public static (double X, double Y, int Mask)[] AnchorPoints(PlateWizardParams p)
    {
        var hull = PlanHull(p);
        var (a, b, ma, mb) = PlateContourGeometry.Anchors(hull);
        return [(hull[a][0], hull[a][1], ma), (hull[b][0], hull[b][1], mb)];
    }

    /// <summary>Точка внутри плиты (не в отверстии) или на её границе.</summary>
    public static bool Inside(PlateWizardParams p, double x, double y) => PlateContourGeometry.Inside(p.Contour, x, y, Tolerance);

    /// <summary>Переходное (до многоугольной генерации): углы габарита против часовой: (0,0), (a,0), (a,b), (0,b).</summary>
    public static (double X, double Y)[] Corners(PlateWizardParams p) { var (a, b) = Size(p); return [(0, 0), (a, 0), (a, b), (0, b)]; }

    /// <summary>
    /// Плита неизменяема из плоскости (контур проверен): есть защемлённая сторона или колонна либо три неколлинеарные
    /// точки шарнирного опирания (вершины шарнирных сторон, шарнирные колонны).
    /// </summary>
    public static bool IsStable(PlateWizardParams p)
    {
        var hull = p.Contour.Hull;
        var sides = PlateContourSides.Split(hull);
        var supports = sides.Select(s => PlateContourSides.SupportOf(s, p.Sides)).ToList();
        if (supports.Contains(PlateEdgeSupport.Fixed)) return true;
        var columns = ColumnPoints(p);
        if (columns.Count > 0 && p.Columns!.Support == PlateColumnSupport.Fixed) return true;
        var points = new List<(double X, double Y)>(columns);
        for (int k = 0; k < sides.Count; k++)
        {
            if (supports[k] != PlateEdgeSupport.Pinned) continue;
            foreach (int i in PlateContourSides.Edges(sides[k], hull.Count))
            {
                points.Add((hull[i][0], hull[i][1]));
                var q = hull[(i + 1) % hull.Count];
                points.Add((q[0], q[1]));
            }
        }
        if (points.Count < 3) return false;
        double eps = 1e-9 * PlateContourGeometry.Area(p.Contour);
        var a = points[0];
        // самая дальняя от первой точка задаёт прямую; неколлинеарность — хоть одна точка вне её
        var b = points.MaxBy(q => (q.X - a.X) * (q.X - a.X) + (q.Y - a.Y) * (q.Y - a.Y));
        foreach (var c in points)
            if (Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) > eps) return true;
        return false;
    }
}
