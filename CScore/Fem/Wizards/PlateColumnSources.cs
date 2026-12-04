using System.Globalization;
using CScore.Grids;

namespace CScore.Fem.Wizards;

/// <summary>Колонна группы в плане: номер группы, точка, м, угол стороны b к оси X, град.</summary>
public sealed record PlateColumnAt(int Group, double X, double Y, double AngleDeg);

/// <summary>Колонна, пропущенная генерацией: вне плиты (<c>outside</c>) или в отверстии (<c>hole</c>).</summary>
public sealed record PlateColumnSkip(int Group, double X, double Y, string Reason);

/// <summary>Ошибка источника точек группы: путь поля (от группы), ключ строки и аргументы.</summary>
public sealed record PlateColumnSourceError(string Path, string Key, params object[] Args);

/// <summary>
/// Точки колонн групп мастера плиты: шаги «3×6; 2×7,2», пересечения диапазонов осей сетки проекта (со сдвигом контура
/// из DXF — сетка хранится в координатах чертежа), таблица. Точки вне плиты и в отверстиях пропускаются, на кромке и в
/// углу допустимы.
/// </summary>
public static class PlateColumnSources
{
    /// <summary>Допуск параллельности осей одного семейства, град.</summary>
    public const double FamilyAngleDeg = 1;

    /// <summary>
    /// Пролёты из текста: элементы через «;», пробел или табуляцию; элемент — «пролёт» или «n×пролёт» (× x х *);
    /// десятичная точка или запятая. Пусто — пустой список; ошибка (не число, n &lt; 1, пролёт ≤ 0) — null.
    /// </summary>
    public static List<double>? ParseSteps(string? text)
    {
        var spans = new List<double>();
        if (string.IsNullOrWhiteSpace(text)) return spans;
        foreach (var raw in text.Split([';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split(['×', 'x', 'X', 'х', 'Х', '*']);
            if (parts.Length > 2) return null;
            int count = 1;
            if (parts.Length == 2 && (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 1))
                return null;
            if (!TryNumber(parts[^1], out double span) || !(span > 0)) return null;
            for (int i = 0; i < count; i++) spans.Add(span);
        }
        return spans;
    }

    static bool TryNumber(string s, out double v) =>
        double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    /// <summary>Координаты колонн по оси: начало и накопленные концы пролётов.</summary>
    public static List<double> Coordinates(double x0, IReadOnlyList<double> spans)
    {
        var r = new List<double> { x0 };
        double x = x0;
        foreach (double s in spans) r.Add(x += s);
        return r;
    }

    /// <summary>
    /// Семейства осей сетки: оси одного направления (± <see cref="FamilyAngleDeg"/>, без учёта знака), по убыванию числа
    /// осей, при равенстве — по порядку первой оси; внутри — по положению вдоль нормали семейства.
    /// </summary>
    public static List<List<GridAxis>> Families(CoordinateGrid grid)
    {
        var families = new List<(double Angle, List<GridAxis> Axes)>();
        foreach (var a in grid.Axes)
        {
            double ang = Math.Atan2(a.Y2 - a.Y1, a.X2 - a.X1) * 180 / Math.PI;
            ang = ((ang % 180) + 180) % 180;
            int k = families.FindIndex(f => Math.Min(Math.Abs(f.Angle - ang), 180 - Math.Abs(f.Angle - ang)) <= FamilyAngleDeg);
            if (k < 0) families.Add((ang, [a]));
            else families[k].Axes.Add(a);
        }
        return families
            .Select((f, i) => (f, i))
            .OrderByDescending(x => x.f.Axes.Count).ThenBy(x => x.i)
            .Select(x =>
            {
                double t = x.f.Angle * Math.PI / 180, nx = -Math.Sin(t), ny = Math.Cos(t);
                return x.f.Axes.OrderBy(a => a.X1 * nx + a.Y1 * ny).ToList();
            }).ToList();
    }

    /// <summary>
    /// Оси диапазона: элементы через «,» или «;» — имя или «имя–имя» (дефис или тире; порядок — по положению в
    /// семействе); все — одного семейства. Пусто — всё семейство <paramref name="familyIfEmpty"/>. Ошибка — ключ строки.
    /// </summary>
    public static (List<GridAxis>? Axes, int Family, PlateColumnSourceError? Error) SelectAxes(
        List<List<GridAxis>> families, string? range, int familyIfEmpty, string path)
    {
        if (string.IsNullOrWhiteSpace(range))
            return familyIfEmpty < families.Count
                ? (families[familyIfEmpty], familyIfEmpty, null)
                : (null, -1, new(path, "WizardErrPlateAxesNone"));
        (int F, int I)? Find(string name)
        {
            name = name.Trim();
            for (int f = 0; f < families.Count; f++)
            {
                int i = families[f].FindIndex(a => string.Equals(a.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase));
                if (i >= 0) return (f, i);
            }
            return null;
        }
        var result = new List<GridAxis>();
        int family = -1;
        foreach (var item in range.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // «1–7»: имя целиком сначала (ось может называться «1-1»), иначе — диапазон по первому тире
            (int F, int I) from, to;
            if (Find(item) is { } whole) from = to = whole;
            else
            {
                int dash = item.IndexOfAny(['–', '—', '-']);
                if (dash <= 0 || dash == item.Length - 1) return (null, -1, new(path, "WizardErrPlateAxisUnknown", item));
                if (Find(item[..dash]) is not { } a) return (null, -1, new(path, "WizardErrPlateAxisUnknown", item[..dash].Trim()));
                if (Find(item[(dash + 1)..]) is not { } b) return (null, -1, new(path, "WizardErrPlateAxisUnknown", item[(dash + 1)..].Trim()));
                (from, to) = (a, b);
            }
            if (from.F != to.F || family >= 0 && family != from.F) return (null, -1, new(path, "WizardErrPlateAxesFamily", range.Trim()));
            family = from.F;
            for (int i = Math.Min(from.I, to.I); i <= Math.Max(from.I, to.I); i++)
                if (!result.Contains(families[family][i])) result.Add(families[family][i]);
        }
        return result.Count == 0 ? (null, -1, new(path, "WizardErrPlateAxesNone")) : (result, family, null);
    }

    /// <summary>Сдвиг контура из DXF (сетки — в координатах чертежа).</summary>
    public static (double X, double Y) DxfShift(PlateWizardParams p) =>
        p.Source?.Dxf is { } d ? (d.ShiftX, d.ShiftY) : (0, 0);

    /// <summary>Сетка проекта по имени (без учёта регистра); null — нет.</summary>
    public static CoordinateGrid? FindGrid(PlateWizardParams p, string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
            : p.Grids.FirstOrDefault(g => string.Equals(g.Name.Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Точки группы в общих осях без проверки плиты; ошибка источника — <see cref="PlateColumnSourceError"/> (путь от группы).</summary>
    public static (List<PlateColumnAt> Points, PlateColumnSourceError? Error) Raw(PlateWizardParams p, int group)
    {
        var g = p.ColumnGroups[group];
        var pts = new List<PlateColumnAt>();
        switch (g.Source)
        {
            case PlateColumnSource.Steps:
            {
                var s = g.Steps ?? new PlateColumnStepsParams();
                if (!double.IsFinite(s.X0)) return (pts, new("steps.x0", "WizardErrNumber"));
                if (!double.IsFinite(s.Y0)) return (pts, new("steps.y0", "WizardErrNumber"));
                if (ParseSteps(s.StepsX) is not { } sx) return (pts, new("steps.stepsX", "WizardErrPlateSteps"));
                if (ParseSteps(s.StepsY) is not { } sy) return (pts, new("steps.stepsY", "WizardErrPlateSteps"));
                foreach (double y in Coordinates(s.Y0, sy))
                    foreach (double x in Coordinates(s.X0, sx))
                        pts.Add(new(group, x, y, g.Angle));
                return (pts, null);
            }
            case PlateColumnSource.Table:
            {
                if (g.Points.Count == 0) return (pts, new("points", "WizardErrPlateColumnsEmpty"));
                for (int j = 0; j < g.Points.Count; j++)
                {
                    var q = g.Points[j];
                    if (!double.IsFinite(q.X)) return (pts, new($"points[{j}].x", "WizardErrNumber"));
                    if (!double.IsFinite(q.Y)) return (pts, new($"points[{j}].y", "WizardErrNumber"));
                    if (!double.IsFinite(q.Angle)) return (pts, new($"points[{j}].angle", "WizardErrNumber"));
                    pts.Add(new(group, q.X, q.Y, q.Angle));
                }
                return (pts, null);
            }
            default:
            {
                var gp = g.Grid ?? new PlateColumnGridParams();
                if (string.IsNullOrWhiteSpace(gp.Name)) return (pts, new("grid.name", "WizardErrRequired"));
                if (FindGrid(p, gp.Name) is not { } grid) return (pts, new("grid.name", "WizardErrPlateGridMissing", gp.Name.Trim()));
                var families = Families(grid);
                var (a1, f1, e1) = SelectAxes(families, gp.Axes1, 0, "grid.axes1");
                if (e1 != null) return (pts, e1);
                var (a2, f2, e2) = SelectAxes(families, gp.Axes2, f1 == 1 ? 0 : 1, "grid.axes2");
                if (e2 != null) return (pts, e2);
                if (f1 == f2) return (pts, new("grid.axes2", "WizardErrPlateAxesParallel"));
                var (dx, dy) = DxfShift(p);
                foreach (var b in a2!)
                    foreach (var a in a1!)
                    {
                        if (CoordinateGrid.Intersect(a, b) is not var (lx, ly)) continue;
                        var (x, y, _) = grid.ToOwner(lx, ly);
                        pts.Add(new(group, x + dx, y + dy, grid.RotationDeg + g.Angle));
                    }
                return (pts, null);
            }
        }
    }

    /// <summary>
    /// Колонны всех групп с верным источником: в плите (на кромке и в углу — да); вне плиты и в отверстиях — пропуски.
    /// Группы с ошибкой источника пропускаются целиком (ошибку даёт проверка).
    /// </summary>
    public static (List<PlateColumnAt> Columns, List<PlateColumnSkip> Skipped) Resolve(PlateWizardParams p)
    {
        var columns = new List<PlateColumnAt>();
        var skipped = new List<PlateColumnSkip>();
        var hullOnly = new PlateContourParams { Hull = p.Contour.Hull };
        for (int g = 0; g < p.ColumnGroups.Count; g++)
        {
            var (pts, err) = Raw(p, g);
            if (err != null) continue;
            foreach (var c in pts)
            {
                if (PlateWizard.Inside(p, c.X, c.Y)) columns.Add(c);
                else skipped.Add(new(g, c.X, c.Y,
                    PlateContourGeometry.Inside(hullOnly, c.X, c.Y, PlateWizard.Tolerance) ? "hole" : "outside"));
            }
        }
        return (columns, skipped);
    }
}
