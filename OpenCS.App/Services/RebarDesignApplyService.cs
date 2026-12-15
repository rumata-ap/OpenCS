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
    /// <summary>Отпечаток геометрии, параметров и исходных сочетаний до округления.</summary>
    public static string Source(CrossSection section, ParametricRcSectionDefinition definition,
        CalcTask task, IReadOnlyList<LoadItem> loads)
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            section.Id, definition, task.Kind, task.CalcType, task.ParamsJson, task.ForceSetId,
            Geometry = ParametricRcSectionFingerprint.Compute(section, ParametricRcSectionProjectService.GeneratorVersion),
            Loads = FemSource(section,loads)
        });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    /// <summary>Контроль сечения и усилий огибающей МКЭ без загрузки полного набора.</summary>
    public static string FemSource(CrossSection section, IEnumerable<LoadItem> loads)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(Convert.FromHexString(ParametricRcSectionFingerprint.Compute(section,
            ParametricRcSectionProjectService.GeneratorVersion)));
        foreach (var material in section.Areas.Select(a => a.Material).OfType<Material>().DistinctBy(m => m.Id).OrderBy(m => m.Id))
            hash.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                material.Id, material.Type, material.E,
                Chars = material.MaterialChars.OrderBy(c => c.TypeCalc).Select(c => new
                    { c.TypeCalc, c.E, c.Fc, c.Ft, c.Ec0, c.Ec1, c.Ec2, c.Ec1Red, c.Et0, c.Et1, c.Et2, c.Et1Red })
            }));
        foreach (var l in loads)
        {
            hash.AppendData(BitConverter.GetBytes(l.SourceElementNum ?? -1));
            hash.AppendData(BitConverter.GetBytes(l.N));
            hash.AppendData(BitConverter.GetBytes(l.Mx));
            hash.AppendData(BitConverter.GetBytes(l.My));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Проверяет актуальность перед записью результата одиночной или пакетной задачи.</summary>
    public static bool Current(DatabaseService db, CrossSection section, CalcTask task, string? source)
    {
        var service = new ParametricRcSectionProjectService(db);
        if (source == null || !service.TryGetDefinition(section,out var definition)) return false;
        var current = db.CalcTasks.FirstOrDefault(t => t.Id == task.Id) ?? task;
        if (current.SectionId != section.Id) return false;
        var parameters = RebarDesignParams.Parse(current.ParamsJson);
        if (current.Kind == "rebar_design_batch") parameters.UseManualForces = false;
        try
        {
            var loads = Tasks.RebarDesignHandler.ResolveLoads(parameters,current,db);
            return Source(section,definition,current,loads) == source;
        }
        catch (InvalidOperationException) { return false; }
    }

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
        ParametricRcSectionProjectService service, out string? error, string? copyTag = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(service);

        if (result.Status != RebarDesignStatus.Ok || result.Combinations.Any(c => !c.Passed))
        {
            error = Loc.S("RebarDesignReviewOnly");
            return false;
        }

        if (!service.TryGetDefinition(section, out var definition))
        {
            error = Loc.S("RebarDesignApplyNotParametric");
            return false;
        }

        if (result.Zones.Count == 0 || service.GetState(section).IsStale)
        {
            error = Loc.S("RebarDesignStale");
            return false;
        }
        ParametricRcSectionDefinition? updated;
        if (definition.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus)
        {
            if (result.Zones.Count != 1 || result.Zones[0].CenterCoordinateM is not double radius)
            {
                error = Loc.S("RebarDesignApplyNoZones");
                return false;
            }
            var ring = result.Zones[0];
            updated = definition with { PolarRebar = new(ring.Count,ring.DiameterMm*.001,radius) };
        }
        else if (result.ExplicitPositions || result.Zones.GroupBy(z => z.Kind).Any(g => g.Count() > 1))
        {
            if (result.Zones.Any(z => z.Count < 1 || z.Count != z.Positions.Count || z.DiameterMm <= 0))
            {
                error = Loc.S("RebarDesignApplyNoZones");
                return false;
            }
            updated = definition with
            {
                UpperRebar = null, LowerRebar = null, PerimeterRebar = null,
                ExtraBars = result.Zones.SelectMany(z => z.Positions.Select(p =>
                    new ParametricRebarPoint(p.X,p.Y,Math.PI*Math.Pow(z.DiameterMm*.0005,2),z.DiameterMm*.001))).ToArray()
            };
        }
        else
        {
            var zones = result.Zones.ToDictionary(zone => zone.Kind);
            double coverM = ResolveCover(definition, result);
            updated = result.IsBiaxial
                ? BuildBiaxial(definition, zones, coverM, out error)
                : BuildUniaxial(definition, zones, coverM, out error);
            if (updated is null) return false;
        }
        if (copyTag != null) updated = updated with { Tag = copyTag };
        var generated = service.GenerateAndSave(copyTag == null ? section : new CrossSection(), updated);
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
