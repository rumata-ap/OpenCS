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

    /// <summary>Роли слоёв из строки <c>"ПЛИТА=hull;ОТВ=holes"</c>; ошибка разбора — <see cref="FormatException"/> с текстом.</summary>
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

    /// <summary>Источник для параметров (повтор импорта): файл, единицы, сдвиг итога, роли слоёв кроме «нет».</summary>
    public static PlatePlanSourceParams Source(string path, PlatePlanCadOptions options, PlatePlanCadResult result) => new()
    {
        Dxf = new()
        {
            Path = path, MetersPerUnit = options.MetersPerUnit, ShiftX = result.ShiftX, ShiftY = result.ShiftY,
            Layers = options.Roles.Where(r => r.Value != PlatePlanLayerRole.None)
                .ToDictionary(r => r.Key, r => r.Value == PlatePlanLayerRole.Hull ? "hull" : "holes"),
        },
    };

    /// <summary>Текст замечания разбора.</summary>
    public static string Text(PlatePlanIssue i) => string.Format(Loc.S("PlateDxf_" + i.Key), i.Arg);
}
