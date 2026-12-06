using System.IO;
using CScore.Fem.Wizards;
using CScore.Import.Cad;
using OpenCS.Services.Cad;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>
/// Контур мастера плиты из DXF — общий для консоли и окна: чтение чертежа (дуги с отклонением 0,1 мм, сшивка 0,01 мм,
/// как у импорта сечений), роли слоёв, единицы, сдвиг в начало; условия сторон переносятся по концам, без условий —
/// все стороны шарнирные.
/// </summary>
public static class PlateWizardDxf
{
    /// <summary>Снимок чертежа и метров в единице по <c>$INSUNITS</c> (null — не мм/см/м). Ошибки формата —
    /// <see cref="DxfFileException"/>.</summary>
    public static (CadSnapshot Snapshot, double? MetersPerUnit) Read(string path)
    {
        var doc = DxfFile.Load(path);
        double? mpu = DxfFile.FileUnitMeters(doc);
        double m = mpu ?? 0.001;
        var snap = DxfSnapshotReader.Read(doc, CadArcDiscretization.ByDeviation(1e-4 / m), 1e-5 / m, Path.GetFileName(path));
        return (snap, mpu);
    }

    /// <summary>Роли слоёв из строки <c>"ПЛИТА=hull;ОТВ=holes;КОЛОННЫ=columns"</c>; ошибка разбора — <see cref="FormatException"/> с текстом.</summary>
    public static Dictionary<string, PlatePlanLayerRole> ParseRoles(string text)
    {
        var roles = new Dictionary<string, PlatePlanLayerRole>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.LastIndexOf('=');
            string layer = eq > 0 ? part[..eq].Trim() : "";
            string role = eq > 0 ? part[(eq + 1)..].Trim().ToLowerInvariant() : "";
            roles[layer] = layer.Length == 0 ? throw new FormatException(string.Format(Loc.S("PlateDxfErrRole"), part)) : role switch
            {
                "hull" => PlatePlanLayerRole.Hull,
                "holes" => PlatePlanLayerRole.Holes,
                "columns" => PlatePlanLayerRole.Columns,
                "walls" => PlatePlanLayerRole.Walls,
                "beams" => PlatePlanLayerRole.Beams,
                "zones" => PlatePlanLayerRole.Zones,
                _ => throw new FormatException(string.Format(Loc.S("PlateDxfErrRole"), part)),
            };
        }
        return roles;
    }

    /// <summary>
    /// Заменяет контур параметров контуром чертежа. Условия сторон: одно у всех сторон прежнего контура — на все
    /// стороны чертежа; разные — переносятся по концам (потерянные — замечание); не было — все шарнирные. Внешнего контура нет — параметры не меняются, итог с <c>Contour == null</c>.
    /// </summary>
    public static PlatePlanCadResult Apply(PlateWizardParams p, CadSnapshot snapshot, PlatePlanCadOptions options,
        out List<string> messages)
    {
        var r = PlatePlanFromCad.Contour(snapshot, options);
        messages = r.Issues.Select(Text).ToList();
        if (r.Contour is not { } c) return r;
        // колонны — со сдвигом контура; группы прошлого импорта заменяются, ручные остаются
        string concrete = p.Plate.Kind == FemWizardPlateKind.New && !string.IsNullOrWhiteSpace(p.Plate.Concrete) ? p.Plate.Concrete : "B25";
        if (ColumnGroups(snapshot, options, r, concrete, messages) is { } groups)
            p.ColumnGroups = [.. p.ColumnGroups.Where(g => !g.FromDxf), .. groups];
        if (WallGroups(snapshot, options, r, concrete, messages) is { } walls)
            p.Walls = [.. p.Walls.Where(g => !g.FromDxf), .. walls];
        if (BeamGroups(snapshot, options, r, concrete, messages) is { } beams)
            p.Beams = [.. p.Beams.Where(g => !g.FromDxf), .. beams];
        if (Zones(snapshot, options, r, messages) is { } zones)
            p.Zones = [.. p.Zones.Where(z => !z.FromDxf), .. zones];
        c.Z = p.Contour.Z;
        var uniform = PlateContourSides.Uniform(p.Contour.Hull, p.Sides);   // по сторонам прежнего контура
        p.Contour = c;
        if (p.Sides.Count == 0)
            p.Sides = PlateContourSides.All(c.Hull, PlateEdgeSupport.Pinned);
        else
        {
            p.Sides = PlateContourSides.Reassign(p.Sides, PlateContourSides.Split(c.Hull), out var lost, uniform);
            if (lost.Count > 0) messages.Add(string.Format(Loc.S("PlateDxf_SidesLost"), lost.Count));
        }
        return r;
    }

    /// <summary>
    /// Группы колонн слоёв роли «Колонны» по размерам (со сдвигом контура); колонны вне плиты и в отверстиях в группы не
    /// попадают (группа без колонн была бы ошибкой) — замечания в <paramref name="messages"/>, как и о прочих фигурах
    /// слоя. Null — роли «Колонны» нет или нет контура.
    /// </summary>
    public static List<PlateColumnGroupParams>? ColumnGroups(CadSnapshot snapshot, PlatePlanCadOptions options, PlatePlanCadResult r,
        string concrete, List<string> messages)
    {
        if (r.Contour is not { } c || !options.Roles.Values.Contains(PlatePlanLayerRole.Columns)) return null;
        var (cols, issues) = PlatePlanFromCad.Columns(snapshot, options, r.ShiftX, r.ShiftY);
        messages.AddRange(issues.Select(Text));
        var hullOnly = new PlateContourParams { Hull = c.Hull };
        var inside = new List<PlateCadColumn>();
        foreach (var col in cols)
        {
            if (PlateContourGeometry.Inside(c, col.X, col.Y, PlateWizard.Tolerance)) { inside.Add(col); continue; }
            bool hole = PlateContourGeometry.Inside(hullOnly, col.X, col.Y, PlateWizard.Tolerance);
            messages.Add(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Loc.S(hole ? "WizardNotePlateColumnInHole" : "WizardNotePlateColumnOutside"), Loc.S("PlateDxfRoleColumns"), col.X, col.Y));
        }
        return PlatePlanFromCad.Groups(inside, concrete);
    }

    /// <summary>
    /// Группы стен слоёв роли «Стены» по толщине (со сдвигом контура); замечания о прочих фигурах — в
    /// <paramref name="messages"/> (стены вне плиты отмечает мастер при проверке). Null — роли нет или нет контура.
    /// </summary>
    public static List<PlateWallGroupParams>? WallGroups(CadSnapshot snapshot, PlatePlanCadOptions options, PlatePlanCadResult r,
        string concrete, List<string> messages)
    {
        if (r.Contour == null || !options.Roles.Values.Contains(PlatePlanLayerRole.Walls)) return null;
        var (lines, issues) = PlatePlanFromCad.Lines(snapshot, options, PlatePlanLayerRole.Walls, r.ShiftX, r.ShiftY);
        messages.AddRange(issues.Select(Text));
        return PlatePlanFromCad.WallGroups(lines, concrete);
    }

    /// <summary>Группы балок слоёв роли «Балки» по ширине (со сдвигом контура); null — роли нет или нет контура.</summary>
    public static List<PlateBeamGroupParams>? BeamGroups(CadSnapshot snapshot, PlatePlanCadOptions options, PlatePlanCadResult r,
        string concrete, List<string> messages)
    {
        if (r.Contour == null || !options.Roles.Values.Contains(PlatePlanLayerRole.Beams)) return null;
        var (lines, issues) = PlatePlanFromCad.Lines(snapshot, options, PlatePlanLayerRole.Beams, r.ShiftX, r.ShiftY);
        messages.AddRange(issues.Select(Text));
        return PlatePlanFromCad.BeamGroups(lines, concrete);
    }

    /// <summary>Зоны и линии нагрузок слоёв роли «Зоны» (со сдвигом контура); null — роли нет или нет контура.</summary>
    public static List<PlateZoneParams>? Zones(CadSnapshot snapshot, PlatePlanCadOptions options, PlatePlanCadResult r, List<string> messages)
    {
        if (r.Contour == null || !options.Roles.Values.Contains(PlatePlanLayerRole.Zones)) return null;
        var (zones, issues) = PlatePlanFromCad.Zones(snapshot, options, r.ShiftX, r.ShiftY);
        messages.AddRange(issues.Select(Text));
        return zones;
    }

    /// <summary>Источник для параметров (повтор импорта): файл, единицы, сдвиг итога, роли слоёв кроме «нет».</summary>
    public static PlatePlanSourceParams Source(string path, PlatePlanCadOptions options, PlatePlanCadResult result) => new()
    {
        Dxf = new()
        {
            Path = path, MetersPerUnit = options.MetersPerUnit, ShiftX = result.ShiftX, ShiftY = result.ShiftY,
            Layers = options.Roles.Where(r => r.Value != PlatePlanLayerRole.None)
                .ToDictionary(r => r.Key, r => r.Value switch
                {
                    PlatePlanLayerRole.Hull => "hull",
                    PlatePlanLayerRole.Columns => "columns",
                    PlatePlanLayerRole.Walls => "walls",
                    PlatePlanLayerRole.Beams => "beams",
                    PlatePlanLayerRole.Zones => "zones",
                    _ => "holes",
                }),
        },
    };

    /// <summary>Текст замечания разбора.</summary>
    public static string Text(PlatePlanIssue i) => string.Format(Loc.S("PlateDxf_" + i.Key), i.Arg);
}
