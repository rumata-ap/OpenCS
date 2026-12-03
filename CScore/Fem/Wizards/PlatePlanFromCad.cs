using CScore.Import.Cad;
using CScore.Planar;

namespace CScore.Fem.Wizards;

/// <summary>Роль слоя чертежа при построении плана плиты из DXF.</summary>
public enum PlatePlanLayerRole { None, Hull, Holes }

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

    /// <summary>Роль слоя по имени: «плит», «slab», «перекр», «контур» — контур; «отв», «проём», «hole», «opening» — отверстия.</summary>
    public static PlatePlanLayerRole Guess(string layer)
    {
        string l = layer.ToLowerInvariant();
        if (new[] { "плит", "slab", "перекр", "контур" }.Any(l.Contains)) return PlatePlanLayerRole.Hull;
        if (new[] { "отв", "проём", "проем", "hole", "opening" }.Any(l.Contains)) return PlatePlanLayerRole.Holes;
        return PlatePlanLayerRole.None;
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
