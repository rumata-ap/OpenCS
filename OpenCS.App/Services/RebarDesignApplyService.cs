using CScore;
using CScore.Design;
using CScore.ParametricRc;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>
/// Применяет рекомендацию подбора продольной арматуры к параметрическому сечению: переписывает
/// верхний и нижний ряды (одноосный режим) или контурную раскладку (двухосный), после чего
/// пересобирает сечение генератором через <see cref="ParametricRcSectionProjectService.GenerateAndSave"/>.
/// </summary>
public static class RebarDesignApplyService
{
    /// <summary>
    /// Применяет результат к сечению; при отказе (сечение не параметрическое, нет зон, генератор
    /// вернул диагностику) бросает <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="section">Параметрическое сечение задачи.</param>
    /// <param name="result">Результат подбора с рекомендацией по зонам.</param>
    /// <param name="service">Служба параметрического сечения — читает и сохраняет определение.</param>
    public static void Apply(CrossSection section, RebarDesignResult result,
        ParametricRcSectionProjectService service)
    {
        if (!TryApply(section, result, service, out var error))
            throw new InvalidOperationException(error ?? Loc.S("RebarDesignApplyNoZones"));
    }

    /// <summary>
    /// Пробует применить результат; false — причина отказа в <paramref name="error"/>.
    /// Сечение при отказе не изменяется.
    /// </summary>
    /// <param name="section">Параметрическое сечение задачи.</param>
    /// <param name="result">Результат подбора с рекомендацией по зонам.</param>
    /// <param name="service">Служба параметрического сечения.</param>
    /// <param name="error">Причина отказа или null при успехе.</param>
    public static bool TryApply(CrossSection section, RebarDesignResult result,
        ParametricRcSectionProjectService service, out string? error)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(service);

        if (!service.TryGetDefinition(section, out var definition))
        {
            error = Loc.S("RebarDesignApplyNotParametric");
            return false;
        }

        var zones = result.Zones.ToDictionary(zone => zone.Kind);
        double coverM = ResolveCover(definition, result);
        var updated = result.IsBiaxial
            ? BuildBiaxial(definition, zones, coverM, out error)
            : BuildUniaxial(definition, zones, coverM, out error);
        if (updated is null) return false;

        var generated = service.GenerateAndSave(section, updated);
        if (generated.Diagnostics.Count > 0)
        {
            error = string.Join("; ", generated.Diagnostics);
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Одноосный режим: верхний ряд из зоны EdgeTop, нижний — из EdgeBottom.</summary>
    static ParametricRcSectionDefinition? BuildUniaxial(ParametricRcSectionDefinition definition,
        IReadOnlyDictionary<RebarDesignZoneKind, RebarDesignZoneResult> zones, double coverM,
        out string? error)
    {
        var upper = Layer(zones, RebarDesignZoneKind.EdgeTop, definition.HeightM, coverM);
        var lower = Layer(zones, RebarDesignZoneKind.EdgeBottom, definition.HeightM, coverM);
        if (upper is null && lower is null)
        {
            error = Loc.S("RebarDesignApplyNoZones");
            return null;
        }

        error = null;
        return definition with
        {
            UpperRebar = upper,
            LowerRebar = lower,
            // Режимы не смешиваются: контурная раскладка и отдельные стержни заменяются рядами.
            PerimeterRebar = null,
            ExtraBars = [],
        };
    }

    /// <summary>Двухосный режим: угловые стержни и промежуточные по четырём граням.</summary>
    static ParametricRcSectionDefinition? BuildBiaxial(ParametricRcSectionDefinition definition,
        IReadOnlyDictionary<RebarDesignZoneKind, RebarDesignZoneResult> zones, double coverM,
        out string? error)
    {
        if (!zones.TryGetValue(RebarDesignZoneKind.Corner, out var corner) || corner.DiameterMm <= 0)
        {
            error = Loc.S("RebarDesignApplyNoCorner");
            return null;
        }

        var current = definition.PerimeterRebar;
        int topCount = Count(zones, RebarDesignZoneKind.EdgeTop);
        int bottomCount = Count(zones, RebarDesignZoneKind.EdgeBottom);
        int leftCount = Count(zones, RebarDesignZoneKind.EdgeLeft);
        int rightCount = Count(zones, RebarDesignZoneKind.EdgeRight);
        double? topDiameter = Diameter(zones, RebarDesignZoneKind.EdgeTop);
        double? bottomDiameter = Diameter(zones, RebarDesignZoneKind.EdgeBottom);
        double? leftDiameter = Diameter(zones, RebarDesignZoneKind.EdgeLeft);
        double? rightDiameter = Diameter(zones, RebarDesignZoneKind.EdgeRight);

        // Общий диаметр/число старого контракта — по нижней грани (самой нагруженной), чтобы
        // отчёты и старые потребители читали разумные значения, а не нули.
        double intermediateDiameterM = bottomDiameter ?? topDiameter ?? leftDiameter ?? rightDiameter
            ?? current?.IntermediateDiameterM ?? corner.DiameterMm / 1000.0;
        var perimeter = new ParametricPerimeterRebar(
            corner.DiameterMm / 1000.0, intermediateDiameterM, coverM, bottomCount, leftCount)
        {
            TopIntermediateDiameterM = topDiameter,
            BottomIntermediateDiameterM = bottomDiameter,
            LeftIntermediateDiameterM = leftDiameter,
            RightIntermediateDiameterM = rightDiameter,
            TopCount = topCount,
            BottomCount = bottomCount,
            LeftCount = leftCount,
            RightCount = rightCount,
        };

        error = null;
        return definition with
        {
            UpperRebar = null,
            LowerRebar = null,
            PerimeterRebar = perimeter,
            ExtraBars = [],
        };
    }

    /// <summary>Ряд физических стержней по зоне; null — зоны нет или она пуста.</summary>
    static ParametricLongitudinalLayer? Layer(
        IReadOnlyDictionary<RebarDesignZoneKind, RebarDesignZoneResult> zones,
        RebarDesignZoneKind kind, double heightM, double fallbackCoverM)
    {
        if (!zones.TryGetValue(kind, out var zone) || zone.Count <= 0 || zone.DiameterMm <= 0)
            return null;
        double coordinate = zone.CenterCoordinateM ?? (kind == RebarDesignZoneKind.EdgeTop
            ? heightM / 2 - fallbackCoverM
            : -heightM / 2 + fallbackCoverM);
        return ParametricLongitudinalLayer.Physical(zone.Count, zone.DiameterMm / 1000.0, coordinate);
    }

    /// <summary>Число стержней зоны; 0 — зоны нет.</summary>
    static int Count(IReadOnlyDictionary<RebarDesignZoneKind, RebarDesignZoneResult> zones,
        RebarDesignZoneKind kind) =>
        zones.TryGetValue(kind, out var zone) && zone.Count > 0 ? zone.Count : 0;

    /// <summary>Диаметр стержней зоны, м; null — зоны нет.</summary>
    static double? Diameter(IReadOnlyDictionary<RebarDesignZoneKind, RebarDesignZoneResult> zones,
        RebarDesignZoneKind kind) =>
        zones.TryGetValue(kind, out var zone) && zone.DiameterMm > 0 ? zone.DiameterMm / 1000.0 : null;

    /// <summary>Защитный слой: из результата, затем из определения, затем 40 мм.</summary>
    static double ResolveCover(ParametricRcSectionDefinition definition, RebarDesignResult result)
    {
        if (result.CoverM > 0) return result.CoverM;
        if (definition.PerimeterRebar is { CoverM: > 0 } perimeter) return perimeter.CoverM;
        if (definition.LowerRebar is { Enabled: true } lower)
            return definition.HeightM / 2 - Math.Abs(lower.CoordinateM);
        if (definition.UpperRebar is { Enabled: true } upper)
            return definition.HeightM / 2 - Math.Abs(upper.CoordinateM);
        return 0.04;
    }
}
