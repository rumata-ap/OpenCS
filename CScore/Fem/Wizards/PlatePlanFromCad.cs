using CScore.Import.Cad;
using CScore.Planar;

namespace CScore.Fem.Wizards;

/// <summary>Роль слоя чертежа при построении плана плиты из DXF.</summary>
public enum PlatePlanLayerRole { None, Hull, Holes, Columns, Walls, Beams, Zones }

/// <summary>Ось стены или балки из чертежа, м (после единиц и сдвига): вершины ломаной; ширина — короткая сторона узкого
/// прямоугольника, null — ось линией.</summary>
public sealed record PlateCadLine(IReadOnlyList<(double X, double Y)> Points, double? Width);

/// <summary>Колонна из чертежа в осях плиты (после единиц и сдвига), м: центр, угол стороны B к оси X, град; круг — B = H = Ø.</summary>
public sealed record PlateCadColumn(double X, double Y, double AngleDeg, bool Circle, double B, double H);

/// <summary>
/// Параметры разбора чертежа: роли слоёв (имя без учёта регистра), метров в единице чертежа, сдвиг левого нижнего угла
/// габарита внешнего контура в начало координат.
/// </summary>
public sealed record PlatePlanCadOptions(IReadOnlyDictionary<string, PlatePlanLayerRole> Roles, double MetersPerUnit, bool ShiftToOrigin);

/// <summary>Замечание разбора: ключ строки — <c>PlateDxf_</c> + <see cref="Key"/>, <see cref="Arg"/> — аргумент {0}.</summary>
public sealed record PlatePlanIssue(string Key, string Arg = "");

/// <summary>Итог разбора: контур (null — внешнего контура нет или он невалиден), применённый сдвиг, м, и замечания.</summary>
public sealed record PlatePlanCadResult(PlateContourParams? Contour, double ShiftX, double ShiftY, IReadOnlyList<PlatePlanIssue> Issues);

/// <summary>
/// Контур плиты из снимка чертежа: внешний — наибольший замкнутый контур слоёв роли «Контур», прочие контуры этих слоёв
/// и все контуры слоёв роли «Отверстия» — кандидаты отверстий (вне плиты, на её кромке, невалидные и пересекающие
/// принятые — пропуск с замечанием; контур слоя плиты вне внешнего — «вторая плита», замечание <c>HullExtra</c>).
/// </summary>
public static class PlatePlanFromCad
{
    public static PlatePlanCadResult Contour(CadSnapshot s, PlatePlanCadOptions o)
    {
        var issues = new List<PlatePlanIssue>();
        var roles = new Dictionary<string, PlatePlanLayerRole>(o.Roles, StringComparer.OrdinalIgnoreCase);
        PlatePlanLayerRole Role(string layer) => roles.TryGetValue(layer, out var r) ? r : PlatePlanLayerRole.None;

        var outlines = Outlines(s, o.MetersPerUnit);
        var hulls = outlines.Where(p => Role(p.Layer) == PlatePlanLayerRole.Hull).ToList();
        if (hulls.Count == 0)
            return new(null, 0, 0, [new PlatePlanIssue("NoHull")]);

        var outer = hulls.MaxBy(p => Math.Abs(p.Area))!;
        double k = o.MetersPerUnit;
        double sx = 0, sy = 0;
        if (o.ShiftToOrigin)
        {
            sx = -outer.Bounds.MinX * k;
            sy = -outer.Bounds.MinY * k;
        }
        List<double[]> Loop(CadPolygon p) => [.. p.Points.Select(q => new[] { q.X * k + sx, q.Y * k + sy })];

        var hull = Loop(outer);
        string? err = Invalid(hull, "Hull");
        if (err != null)
            return new(null, sx, sy, [new PlatePlanIssue("HullInvalid", err)]);

        var shell = new PlateContourParams { Hull = hull };
        var holes = new List<List<double[]>>();
        var candidates = hulls.Where(p => !ReferenceEquals(p, outer))
            .Concat(outlines.Where(p => Role(p.Layer) == PlatePlanLayerRole.Holes));
        foreach (var p in candidates)
        {
            var h = Loop(p);
            if (Invalid(h, "Hole") is { } e) { issues.Add(new("HoleInvalid", e)); continue; }
            if (PlateContourGeometry.LoopsTouch(hull, h) || !h.All(v => PlateContourGeometry.Inside(shell, v[0], v[1], 0)))
            {
                // Контур слоя плиты, целиком лежащий вне внешнего, — отдельная плита, а не отверстие: мастер строит одну.
                bool extraSlab = Role(p.Layer) == PlatePlanLayerRole.Hull
                                 && !h.Any(v => PlateContourGeometry.Inside(shell, v[0], v[1], 0));
                issues.Add(new(extraSlab ? "HullExtra" : "HoleOutside"));
                continue;
            }
            if (holes.Any(a => PlateContourGeometry.LoopsTouch(a, h)
                               || PlateContourGeometry.InsideLoop(a, h[0][0], h[0][1])
                               || PlateContourGeometry.InsideLoop(h, a[0][0], a[0][1])))
            {
                issues.Add(new("HoleOverlap"));
                continue;
            }
            holes.Add(h);
        }
        return new(new PlateContourParams { Hull = hull, Holes = holes }, sx, sy, issues);
    }

    /// <summary>Отклонение хорды от окружности чертежа (CIRCLE), м.</summary>
    public const double CircleDeviationM = 1e-3;

    /// <summary>
    /// Замкнутые контуры чертежа: полилинии и окружности (CIRCLE — круглая плита или круглое отверстие под трубу).
    /// Окружность — правильный многоугольник с отклонением хорды <see cref="CircleDeviationM"/>, от 16 до 72 сторон.
    /// </summary>
    public static List<CadPolygon> Outlines(CadSnapshot s, double metersPerUnit)
    {
        var list = new List<CadPolygon>(s.Polygons);
        foreach (var c in s.Circles)
        {
            double rM = c.R * metersPerUnit;
            double cos = 1 - CircleDeviationM / rM;
            int n = cos <= -1 ? 16 : (int)Math.Ceiling(Math.PI / Math.Acos(Math.Max(-1, cos)));
            n = Math.Clamp(n, 16, 72);
            list.Add(new CadPolygon(c.Layer, [.. Enumerable.Range(0, n).Select(i =>
                new CadPoint(c.X + c.R * Math.Cos(2 * Math.PI * i / n), c.Y + c.R * Math.Sin(2 * Math.PI * i / n)))]));
        }
        return list;
    }

    /// <summary>Роль слоя по имени: «колон», «column» — колонны; «зон», «zone», «нагруз», «load» — зоны нагрузок; «стен», «wall» — стены; «балк», «ригел», «beam» — балки;
    /// «плит», «slab», «перекр», «контур» — контур; «отв», «проём», «hole», «opening» — отверстия.</summary>
    public static PlatePlanLayerRole Guess(string layer)
    {
        string l = layer.ToLowerInvariant();
        if (new[] { "колон", "column" }.Any(l.Contains)) return PlatePlanLayerRole.Columns;
        if (new[] { "зон", "zone", "нагруз", "load" }.Any(l.Contains)) return PlatePlanLayerRole.Zones;
        if (new[] { "стен", "wall" }.Any(l.Contains)) return PlatePlanLayerRole.Walls;
        if (new[] { "балк", "ригел", "beam" }.Any(l.Contains)) return PlatePlanLayerRole.Beams;
        if (new[] { "плит", "slab", "перекр", "контур" }.Any(l.Contains)) return PlatePlanLayerRole.Hull;
        if (new[] { "отв", "проём", "проем", "hole", "opening" }.Any(l.Contains)) return PlatePlanLayerRole.Holes;
        return PlatePlanLayerRole.None;
    }

    /// <summary>Допуск прямого угла прямоугольника колонны, град.</summary>
    public const double ColumnRightAngleDeg = 1;

    /// <summary>Допуск равенства противоположных сторон прямоугольника колонны, м.</summary>
    public const double ColumnSideToleranceM = 1e-3;

    /// <summary>
    /// Колонны слоёв роли «Колонны»: замкнутый прямоугольник (коллинеарные вершины убираются; углы 90° ± 1°,
    /// противоположные стороны равны ± 1 мм) — центр, B — длинная сторона, угол её направления в (−90°; 90°], у квадрата —
    /// сторона, ближайшая к оси X, (−45°; 45°]; окружность — круг Ø. Прочие замкнутые контуры — замечание
    /// <c>ColumnShape</c>, незамкнутые линии — <c>ColumnOpen</c> (аргумент — число). Точки — в метрах со сдвигом.
    /// </summary>
    public static (List<PlateCadColumn> Columns, List<PlatePlanIssue> Issues) Columns(CadSnapshot s, PlatePlanCadOptions o,
        double shiftX, double shiftY)
    {
        var roles = new HashSet<string>(o.Roles.Where(r => r.Value == PlatePlanLayerRole.Columns).Select(r => r.Key),
            StringComparer.OrdinalIgnoreCase);
        var cols = new List<PlateCadColumn>();
        var issues = new List<PlatePlanIssue>();
        if (roles.Count == 0) return (cols, issues);
        double k = o.MetersPerUnit;
        int bad = 0;
        foreach (var poly in s.Polygons.Where(q => roles.Contains(q.Layer)))
        {
            if (Rectangle(poly.Points.Select(q => (q.X * k + shiftX, q.Y * k + shiftY)).ToList()) is { } c)
                cols.Add(c with { X = Round(c.X), Y = Round(c.Y) });
            else bad++;
        }
        foreach (var c in s.Circles.Where(q => roles.Contains(q.Layer)))
            cols.Add(new(Round(c.X * k + shiftX), Round(c.Y * k + shiftY), 0, true, Round(2 * c.R * k), Round(2 * c.R * k)));
        int open = s.Paths.Count(q => !q.Closed && roles.Contains(q.Layer));
        if (bad > 0) issues.Add(new("ColumnShape", bad.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        if (open > 0) issues.Add(new("ColumnOpen", open.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        return (cols, issues);
    }

    /// <summary>Координата колонны, м, до микрометра: единицы и сдвиг чертежа дают хвосты вида 1,5000000000000036.</summary>
    static double Round(double m) => Math.Round(m, 6) + 0.0;

    static PlateCadColumn? Rectangle(List<(double X, double Y)> pts)
    {
        // коллинеарные и совпадающие вершины — прочь
        var v = new List<(double X, double Y)>(pts);
        for (bool changed = true; changed && v.Count > 3;)
        {
            changed = false;
            for (int i = 0; i < v.Count; i++)
            {
                var (a, b, c) = (v[(i + v.Count - 1) % v.Count], v[i], v[(i + 1) % v.Count]);
                double cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
                double la = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                double lc = Math.Sqrt((c.X - b.X) * (c.X - b.X) + (c.Y - b.Y) * (c.Y - b.Y));
                if (la < 1e-9 || lc < 1e-9 || Math.Abs(cross) <= 1e-9 * la * lc)
                {
                    v.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        if (v.Count != 4) return null;
        var e = Enumerable.Range(0, 4).Select(i => (X: v[(i + 1) % 4].X - v[i].X, Y: v[(i + 1) % 4].Y - v[i].Y)).ToArray();
        var len = e.Select(d => Math.Sqrt(d.X * d.X + d.Y * d.Y)).ToArray();
        double sinTol = Math.Sin(ColumnRightAngleDeg * Math.PI / 180);
        for (int i = 0; i < 4; i++)
            if (Math.Abs(e[i].X * e[(i + 1) % 4].X + e[i].Y * e[(i + 1) % 4].Y) > sinTol * len[i] * len[(i + 1) % 4]) return null;
        if (Math.Abs(len[0] - len[2]) > ColumnSideToleranceM || Math.Abs(len[1] - len[3]) > ColumnSideToleranceM) return null;
        double cx = v.Average(q => q.X), cy = v.Average(q => q.Y);
        double longSide = Math.Max(len[0], len[1]), shortSide = Math.Min(len[0], len[1]);
        int side = len[0] >= len[1] ? 0 : 1;
        if (Math.Abs(len[0] - len[1]) <= ColumnSideToleranceM)
            side = Math.Abs(e[0].X) / len[0] >= Math.Abs(e[1].X) / len[1] ? 0 : 1;   // квадрат: сторона ближе к X
        // направление стороны без знака: период 180°, у квадрата — 90°; итог в (−период/2; период/2]
        double period = Math.Abs(len[0] - len[1]) <= ColumnSideToleranceM ? 90 : 180;
        double ang = Math.Atan2(e[side].Y, e[side].X) * 180 / Math.PI;
        ang -= period * Math.Floor((ang + period / 2 - 1e-9) / period);
        return new(cx, cy, Math.Abs(ang) < 1e-9 ? 0 : Math.Round(ang, 6), false, Math.Round(longSide, 6), Math.Round(shortSide, 6));
    }

    /// <summary>
    /// Группы колонн по размерам (мм, до 1 мм): «Колонна 400×400» / «Колонна Ø400», таблица точек с углами, стержень,
    /// сечение ЖБ прямоугольник b × h или круг с бетоном <paramref name="concrete"/>, <see cref="PlateColumnGroupParams.FromDxf"/>.
    /// </summary>
    public static List<PlateColumnGroupParams> Groups(IReadOnlyList<PlateCadColumn> cols, string concrete)
    {
        static long Mm(double m) => (long)Math.Round(m * 1000);
        return cols.GroupBy(c => (c.Circle, B: Mm(c.B), H: Mm(c.H)))
            .Select(g => new PlateColumnGroupParams
            {
                Name = g.Key.Circle ? $"Колонна Ø{g.Key.B}" : $"Колонна {g.Key.B}×{g.Key.H}",
                Source = PlateColumnSource.Table, Kind = PlateColumnKind.Bar, FromDxf = true,
                Points = [.. g.Select(c => new PlateColumnPoint { X = c.X, Y = c.Y, Angle = c.AngleDeg })],
                Section = g.Key.Circle
                    ? new() { Kind = FemWizardSectionKind.RcCircle, D = g.Key.B / 1000.0, Concrete = concrete }
                    : new() { Kind = FemWizardSectionKind.RcRectangle, B = g.Key.B / 1000.0, H = g.Key.H / 1000.0, Concrete = concrete },
            }).ToList();
    }

    /// <summary>Наименьшее отношение длинной стороны к короткой у прямоугольника стены или балки.</summary>
    public const double LineRectangleAspect = 2;

    /// <summary>
    /// Оси слоёв роли <paramref name="role"/> (стены или балки): открытые полилинии — ломаные (ширины нет); замкнутый
    /// узкий прямоугольник (длинная сторона ≥ 2 коротких) — ось по длинной стороне через центр, ширина — короткая
    /// сторона; прочие замкнутые контуры и окружности — замечание <c>WallShape</c>/<c>BeamShape</c> (число). Точки — в
    /// метрах со сдвигом, до микрометра.
    /// </summary>
    public static (List<PlateCadLine> Lines, List<PlatePlanIssue> Issues) Lines(CadSnapshot s, PlatePlanCadOptions o,
        PlatePlanLayerRole role, double shiftX, double shiftY)
    {
        var layers = new HashSet<string>(o.Roles.Where(r => r.Value == role).Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
        var lines = new List<PlateCadLine>();
        var issues = new List<PlatePlanIssue>();
        if (layers.Count == 0) return (lines, issues);
        double k = o.MetersPerUnit;
        foreach (var path in s.Paths.Where(q => !q.Closed && layers.Contains(q.Layer)))
            lines.Add(new([.. path.Points.Select(q => (Round(q.X * k + shiftX), Round(q.Y * k + shiftY)))], null));
        int bad = s.Circles.Count(c => layers.Contains(c.Layer));
        foreach (var poly in s.Polygons.Where(q => layers.Contains(q.Layer)))
        {
            if (Rectangle(poly.Points.Select(q => (q.X * k + shiftX, q.Y * k + shiftY)).ToList()) is { Circle: false } r
                && r.B >= LineRectangleAspect * r.H - ColumnSideToleranceM)
            {
                double a = r.AngleDeg * Math.PI / 180, dx = r.B / 2 * Math.Cos(a), dy = r.B / 2 * Math.Sin(a);
                lines.Add(new([(Round(r.X - dx), Round(r.Y - dy)), (Round(r.X + dx), Round(r.Y + dy))], r.H));
            }
            else bad++;
        }
        if (bad > 0)
            issues.Add(new(role == PlatePlanLayerRole.Walls ? "WallShape" : "BeamShape", bad.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        return (lines, issues);
    }

    /// <summary>Группы стен по толщине (мм, до 1 мм): «Стены 200» — стена-линия с толщиной сечения пластины, оси без
    /// толщины — «Стены»; <see cref="PlateWallGroupParams.FromDxf"/>.</summary>
    public static List<PlateWallGroupParams> WallGroups(IReadOnlyList<PlateCadLine> lines, string concrete) =>
        [.. lines.GroupBy(l => l.Width is { } w ? (long)Math.Round(w * 1000) : 0L).OrderBy(g => g.Key).Select(g => new PlateWallGroupParams
        {
            Name = g.Key > 0 ? $"Стены {g.Key}" : "Стены", Kind = PlateWallKind.Line, FromDxf = true,
            Plate = new() { H = g.Key > 0 ? g.Key / 1000.0 : 0.2, Concrete = concrete },
            Lines = [.. g.Select(l => new PlateLineParams { Points = [.. l.Points.Select(p => new[] { p.X, p.Y })] })],
        })];

    /// <summary>Высота сечения балки из DXF по умолчанию, м (в плане её нет).</summary>
    public const double BeamDefaultHeightM = 0.6;

    /// <summary>Ширина балки из оси без ширины, м.</summary>
    public const double BeamDefaultWidthM = 0.3;

    /// <summary>Группы балок по ширине (мм, до 1 мм): «Балки 300×600» — ЖБ b × 0,6 м с бетоном <paramref name="concrete"/>,
    /// оси без ширины — b = 0,3 м; <see cref="PlateBeamGroupParams.FromDxf"/>.</summary>
    public static List<PlateBeamGroupParams> BeamGroups(IReadOnlyList<PlateCadLine> lines, string concrete) =>
        [.. lines.GroupBy(l => (long)Math.Round((l.Width ?? BeamDefaultWidthM) * 1000)).OrderBy(g => g.Key).Select(g => new PlateBeamGroupParams
        {
            Name = $"Балки {g.Key}×{BeamDefaultHeightM * 1000:0}", FromDxf = true,
            Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = g.Key / 1000.0, H = BeamDefaultHeightM, Concrete = concrete },
            Lines = [.. g.Select(l => new PlateLineParams { Points = [.. l.Points.Select(p => new[] { p.X, p.Y })] })],
        })];

    /// <summary>
    /// Зоны и линии нагрузок слоёв роли «Зоны»: замкнутые контуры (и окружности) — зоны, открытые полилинии — линии; имя —
    /// «слой-N» по порядку в слое. Самопересекающиеся контуры — замечание <c>ZoneInvalid</c> (число). Точки — в метрах со
    /// сдвигом, до микрометра; <see cref="PlateZoneParams.FromDxf"/>.
    /// </summary>
    public static (List<PlateZoneParams> Zones, List<PlatePlanIssue> Issues) Zones(CadSnapshot s, PlatePlanCadOptions o,
        double shiftX, double shiftY)
    {
        var layers = new HashSet<string>(o.Roles.Where(r => r.Value == PlatePlanLayerRole.Zones).Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
        var zones = new List<PlateZoneParams>();
        var issues = new List<PlatePlanIssue>();
        if (layers.Count == 0) return (zones, issues);
        double k = o.MetersPerUnit;
        var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string Name(string layer) => $"{layer}-{(count[layer] = count.GetValueOrDefault(layer) + 1)}";
        int bad = 0;
        foreach (var poly in Outlines(s, k).Where(q => layers.Contains(q.Layer)))
        {
            var loop = poly.Points.Select(q => new[] { Round(q.X * k + shiftX), Round(q.Y * k + shiftY) }).ToList();
            if (Invalid(loop, "Zone") != null) { bad++; continue; }
            zones.Add(new() { Name = Name(poly.Layer), Kind = PlateZoneKind.Area, Points = loop, FromDxf = true });
        }
        foreach (var path in s.Paths.Where(q => !q.Closed && layers.Contains(q.Layer)))
            zones.Add(new()
            {
                Name = Name(path.Layer), Kind = PlateZoneKind.Line, FromDxf = true,
                Points = [.. path.Points.Select(q => new[] { Round(q.X * k + shiftX), Round(q.Y * k + shiftY) })],
            });
        if (bad > 0) issues.Add(new("ZoneInvalid", bad.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        return (zones, issues);
    }

    /// <summary>Текст ошибки топологии петли или null.</summary>
    static string? Invalid(List<double[]> loop, string name)
    {
        try
        {
            PlanarRegionTopologyValidator.ValidateLoop(loop.Select(v => v[0]).ToList(), loop.Select(v => v[1]).ToList(), name);
            return null;
        }
        catch (InvalidOperationException e)
        {
            // Валидатор начинает текст с «имя: » — имя петли даёт строка замечания.
            return e.Message.StartsWith(name + ": ", StringComparison.Ordinal) ? e.Message[(name.Length + 2)..] : e.Message;
        }
    }
}
