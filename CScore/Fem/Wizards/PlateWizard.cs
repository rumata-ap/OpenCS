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

    /// <summary>Маска узла колонны-точки: шарнир — Z, защемление — Z, UX, UY.</summary>
    public static int ColumnMask(PlateColumnSupport s) => s == PlateColumnSupport.Fixed ? Z | UX | UY : Z;

    /// <summary>Маска дальнего конца колонны-стержня: шарнир — X, Y, Z; защемление — все шесть.</summary>
    public static int ColumnEndMask(PlateColumnSupport s) => s == PlateColumnSupport.Fixed ? 63 : 7;

    /// <summary>Роль сечения колонн группы <paramref name="group"/> (с нуля): «column1»…</summary>
    public static string ColumnRole(int group) => "column" + (group + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Роль сечения пластины стен группы <paramref name="group"/> (с нуля): «wall1»…</summary>
    public static string WallRole(int group) => "wall" + (group + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Роль сечения балок группы <paramref name="group"/> (с нуля): «beam1»…</summary>
    public static string BeamRole(int group) => "beam" + (group + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Подпись группы стен: имя или «Стены N».</summary>
    public static string WallName(PlateWizardParams p, int group) =>
        string.IsNullOrWhiteSpace(p.Walls[group].Name) ? $"Стены {group + 1}" : p.Walls[group].Name.Trim();

    /// <summary>Подпись группы балок: имя или «Балки N».</summary>
    public static string BeamName(PlateWizardParams p, int group) =>
        string.IsNullOrWhiteSpace(p.Beams[group].Name) ? $"Балки {group + 1}" : p.Beams[group].Name.Trim();

    /// <summary>Маска линейной опоры стены: шарнир — Z (+ поворот вдоль линии флагом), защемление — Z, UX, UY.</summary>
    public static int WallLineMask(PlateWallSupport s) => s == PlateWallSupport.Fixed ? Z | UX | UY : Z;

    /// <summary>Маска низа стены-пластины: шарнир — X, Y, Z; защемление — все шесть.</summary>
    public static int WallBottomMask(PlateWallSupport s) => s == PlateWallSupport.Fixed ? 63 : 7;

    /// <summary>Маска свободного конца балки: нет — 0, шарнир — Z, защемление — Z, UX, UY.</summary>
    public static int BeamEndMask(PlateBeamEndSupport s) => s switch
    {
        PlateBeamEndSupport.Pinned => Z,
        PlateBeamEndSupport.Fixed => Z | UX | UY,
        _ => 0,
    };

    /// <summary>Подпись группы: имя или «Колонны N».</summary>
    public static string GroupName(PlateWizardParams p, int group) =>
        string.IsNullOrWhiteSpace(p.ColumnGroups[group].Name) ? $"Колонны {group + 1}" : p.ColumnGroups[group].Name.Trim();

    /// <summary>Колонны в плите по группам (<see cref="PlateColumnSources.Resolve"/>).</summary>
    public static List<PlateColumnAt> Columns(PlateWizardParams p) => PlateColumnSources.Resolve(p).Columns;

    /// <summary>Точки колонн в плите: группы по порядку, внутри — по рядам (сначала y, затем x) или как в таблице.</summary>
    public static List<(double X, double Y)> ColumnPoints(PlateWizardParams p) => [.. Columns(p).Select(c => (c.X, c.Y))];

    /// <summary>Замечания о пропущенных колоннах (вне плиты, в отверстии): путь группы, ключ, аргументы (группа, x, y).</summary>
    public static List<FemWizardIssue> ColumnNotes(PlateWizardParams p) =>
        [.. PlateColumnSources.Resolve(p).Skipped.Select(s => new FemWizardIssue($"columnGroups[{s.Group}]",
            s.Reason == "hole" ? "WizardNotePlateColumnInHole" : "WizardNotePlateColumnOutside",
            GroupName(p, s.Group), s.X, s.Y))];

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
    /// точки шарнирного опирания (вершины шарнирных сторон, шарнирные колонны-точки и колонны-стержни с шарниром на конце).
    /// </summary>
    public static bool IsStable(PlateWizardParams p)
    {
        var hull = p.Contour.Hull;
        var sides = PlateContourSides.Split(hull);
        var supports = sides.Select(s => PlateContourSides.SupportOf(s, p.Sides)).ToList();
        if (supports.Contains(PlateEdgeSupport.Fixed)) return true;
        // колонна-точка или стержень с защемлённым дальним концом держит повороты плиты; шарнирные — точки опирания
        var columns = Columns(p);
        if (columns.Any(c => p.ColumnGroups[c.Group].Support == PlateColumnSupport.Fixed)) return true;
        var points = columns.Select(c => (c.X, c.Y)).ToList();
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
