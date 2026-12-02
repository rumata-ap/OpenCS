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

    /// <summary>Точка внутри плиты или на её контуре.</summary>
    public static bool Inside(PlateWizardParams p, double x, double y) =>
        x >= -Tolerance && x <= p.A + Tolerance && y >= -Tolerance && y <= p.B + Tolerance;

    /// <summary>Углы плиты против часовой: (0,0), (a,0), (a,b), (0,b).</summary>
    public static (double X, double Y)[] Corners(PlateWizardParams p) => [(0, 0), (p.A, 0), (p.A, p.B), (0, p.B)];

    /// <summary>
    /// Плита неизменяема из плоскости: есть защемлённая кромка или колонна либо три неколлинеарные точки шарнирного
    /// опирания (концы шарнирных кромок, шарнирные колонны).
    /// </summary>
    public static bool IsStable(PlateWizardParams p)
    {
        var edges = p.Edges.InContourOrder();
        if (edges.Contains(PlateEdgeSupport.Fixed)) return true;
        var columns = ColumnPoints(p);
        if (columns.Count > 0 && p.Columns!.Support == PlateColumnSupport.Fixed) return true;
        var points = new List<(double X, double Y)>(columns);
        var corners = Corners(p);
        for (int i = 0; i < 4; i++)
            if (edges[i] == PlateEdgeSupport.Pinned)
            {
                points.Add(corners[i]);
                points.Add(corners[(i + 1) % 4]);
            }
        if (points.Count < 3) return false;
        double eps = 1e-9 * p.A * p.B;
        var a = points[0];
        // самая дальняя от первой точка задаёт прямую; неколлинеарность — хоть одна точка вне её
        var b = points.MaxBy(q => (q.X - a.X) * (q.X - a.X) + (q.Y - a.Y) * (q.Y - a.Y));
        foreach (var c in points)
            if (Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) > eps) return true;
        return false;
    }
}
