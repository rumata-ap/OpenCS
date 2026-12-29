using CSground.Domain;
using CSground.Geometry;

namespace CSground.Loads;

/// <summary>Фактический источник расчётного поля контактных давлений фундамента.</summary>
public enum LoadFieldSourceKind
{
    /// <summary>Нет активного источника (нагрузки отсутствуют или фундамент исключён).</summary>
    None = 0,

    /// <summary>Определяющее сочетание нагрузок (РСН) из таблицы ground_foundation_loads.</summary>
    GoverningLoad = 1,

    /// <summary>Расчётные КЭ сетки плиты из импортированного SLD (только SldMesh.Elements).</summary>
    SldMeshElements = 2,

    /// <summary>Условный фундамент свайного фундамента по п. 7.4.9 СП 24.13330.</summary>
    ConventionalPileFootprint = 3,

    /// <summary>Контактные отпоры из расчёта МКЭ-плиты (задел Этапа 4).</summary>
    FemReactions = 4
}

/// <summary>Предпочтительный источник поля давлений в настройках фундамента.</summary>
public enum LoadFieldSourcePreference
{
    /// <summary>Автоматически: SldMeshElements для импортированной SLD-плиты, иначе GoverningLoad / ConventionalPileFootprint.</summary>
    Auto = 0,

    /// <summary>Принудительно использовать определяющее сочетание нагрузок (игнорируя давления SLD-сетки).</summary>
    GoverningLoad = 1,

    /// <summary>Использовать расчётные КЭ из SldMesh (если сетка присутствует).</summary>
    SldMeshElements = 2
}

/// <summary>Способ выбора определяющего сочетания нагрузок.</summary>
public enum LoadSelectionMode
{
    /// <summary>Нагрузки не выбраны.</summary>
    None = 0,

    /// <summary>Выбрано пользователем (флаг IsGoverning = true).</summary>
    ExplicitGoverning = 1,

    /// <summary>Переопределено явным параметром расчёта (LoadIdOverrides).</summary>
    ExplicitOverride = 2,

    /// <summary>Выбрано автоматически (единственная строка или максимум вертикальной нагрузки).</summary>
    AutoSelected = 3,

    /// <summary>Давления взяты напрямую из расчётных КЭ SldMesh.Elements.</summary>
    MeshDirect = 4
}

/// <summary>Сохраняемые настройки участия фундамента в расчётном поле контактных давлений (params_json.loadField).</summary>
public sealed class GroundFoundationFieldParams
{
    /// <summary>Исключить фундамент из общего поля взаимовлияния площадки.</summary>
    public bool ExcludeFromInteraction { get; set; }

    /// <summary>Предпочтительный источник расчётного поля давлений.</summary>
    public LoadFieldSourcePreference SourcePreference { get; set; } = LoadFieldSourcePreference.Auto;
}

/// <summary>Атомарный полигональный участок поля вертикального контактного давления по подошве (единицы СИ: м, кПа, кН).</summary>
public sealed record ContactPressurePatch(
    int FoundationId,
    int StructureId,
    string FoundationName,
    GroundFoundationKind FoundationKind,
    int PatchIndex,
    Point2d[] OuterRing,
    Point2d[][] Holes,
    double BaseElevationZ,
    double CentroidX,
    double CentroidY,
    double Area,
    double PressureAvg,
    double PressureMin,
    double PressureMax,
    double GradientX,
    double GradientY,
    double ForceN,
    bool HasPartialLiftOff)
{
    /// <summary>Вычисляет контактное давление в точке (x, y) по линейному закону (кПа).</summary>
    public double EvaluatePressureAt(double x, double y)
    {
        var p = PressureAvg + GradientX * (x - CentroidX) + GradientY * (y - CentroidY);
        return HasPartialLiftOff && p < 0.0 ? 0.0 : p;
    }
}

/// <summary>Параметры условного фундамента свайного фундамента по п. 7.4.9 СП 24.13330.</summary>
public sealed record ConventionalPileMeta(
    int PileCount,
    double CharacteristicSpacingM,
    double CharacteristicSizeM,
    double MarginM,
    double TipElevationZ,
    double FootprintAreaM2,
    Point2d[] Outline);

/// <summary>Производная сводка поля контактных давлений (вычисляется из патчей, не является входным слагаемым).</summary>
public sealed record LoadFieldSummary(
    int PatchCount,
    double FootprintArea,
    double ActiveArea,
    double TotalForceN,
    double AvgPressureQ,
    double MinPressureQ,
    double MaxPressureQ,
    double ResultantX,
    double ResultantY,
    double? BaseElevationZ,
    bool HasPartialLiftOff)
{
    /// <summary>Пустая сводка для фундамента или площадки без активных патчей.</summary>
    public static LoadFieldSummary Empty(double footprintArea = 0.0, double? baseZ = null) =>
        new(0, footprintArea, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, baseZ, false);

    /// <summary>Вычисляет сводку по набору патчей контактного давления.</summary>
    public static LoadFieldSummary FromPatches(
        IReadOnlyList<ContactPressurePatch> patches,
        double footprintArea,
        double? fallbackZ = null)
    {
        if (patches.Count == 0)
            return Empty(footprintArea, fallbackZ);

        double activeArea = 0.0;
        double totalN = 0.0;
        double sumNx = 0.0;
        double sumNy = 0.0;
        double minP = double.PositiveInfinity;
        double maxP = double.NegativeInfinity;
        bool liftOff = false;
        double firstZ = patches[0].BaseElevationZ;
        bool sameZ = true;

        foreach (var p in patches)
        {
            activeArea += p.Area;
            totalN += p.ForceN;
            // Точка приложения равнодействующей на линейно нагруженном патче совпадает с центром тяжести только при g=0;
            // для малых/равномерных КЭ это точно (CentroidX, CentroidY), а для монолитного патча с g!=0 уточняется при построении.
            sumNx += p.ForceN * p.CentroidX;
            sumNy += p.ForceN * p.CentroidY;
            if (p.PressureMin < minP) minP = p.PressureMin;
            if (p.PressureMax > maxP) maxP = p.PressureMax;
            if (p.HasPartialLiftOff) liftOff = true;
            if (Math.Abs(p.BaseElevationZ - firstZ) > 1e-4) sameZ = false;
        }

        var denomArea = footprintArea > 1e-9 ? footprintArea : activeArea;
        var avgP = denomArea > 1e-9 ? totalN / denomArea : 0.0;
        var rx = Math.Abs(totalN) > 1e-9 ? sumNx / totalN : patches.Average(p => p.CentroidX);
        var ry = Math.Abs(totalN) > 1e-9 ? sumNy / totalN : patches.Average(p => p.CentroidY);

        return new LoadFieldSummary(
            PatchCount: patches.Count,
            FootprintArea: Math.Round(denomArea, 6),
            ActiveArea: Math.Round(activeArea, 6),
            TotalForceN: Math.Round(totalN, 4),
            AvgPressureQ: Math.Round(avgP, 4),
            MinPressureQ: Math.Round(minP, 4),
            MaxPressureQ: Math.Round(maxP, 4),
            ResultantX: Math.Round(rx, 4),
            ResultantY: Math.Round(ry, 4),
            BaseElevationZ: sameZ ? Math.Round(firstZ, 4) : null,
            HasPartialLiftOff: liftOff);
    }
}

/// <summary>Расчётное поле контактных давлений одного фундамента.</summary>
public sealed record FoundationLoadField(
    int FoundationId,
    int StructureId,
    string StructureName,
    string FoundationName,
    GroundFoundationKind Kind,
    bool ExcludedFromInteraction,
    LoadFieldSourceKind SourceKind,
    LoadSelectionMode SelectionMode,
    int? SelectedLoadId,
    string? SelectedLoadName,
    IReadOnlyList<ContactPressurePatch> Patches,
    LoadFieldSummary Summary,
    ConventionalPileMeta? ConventionalPile,
    IReadOnlyList<ValidationIssue> Diagnostics);

/// <summary>Единое поле вертикальных контактных давлений площадки (по всем активным сооружениям и фундаментам).</summary>
public sealed record SiteLoadField(
    int SiteId,
    string SiteName,
    IReadOnlyList<FoundationLoadField> Foundations,
    IReadOnlyList<ContactPressurePatch> AllPatches,
    LoadFieldSummary Summary,
    IReadOnlyList<ValidationIssue> Diagnostics);

/// <summary>Параметры построения поля контактных давлений площадки.</summary>
public sealed class SiteLoadFieldOptions
{
    /// <summary>Фильтр по идентификаторам сооружений (null — все сооружения площадки).</summary>
    public IReadOnlySet<int>? IncludedStructureIds { get; set; }

    /// <summary>Фильтр по идентификаторам фундаментов (null — все фундаменты выбранных сооружений).</summary>
    public IReadOnlySet<int>? IncludedFoundationIds { get; set; }

    /// <summary>Явные переопределения определяющего сочетания (FoundationId → LoadId).</summary>
    public IReadOnlyDictionary<int, int>? LoadIdOverrides { get; set; }

    /// <summary>Дополнительное плечо поперечных сил от подошвы до низа подготовки по опорам, м.</summary>
    public IReadOnlyDictionary<int, double>? PreparationDepths { get; set; }

    /// <summary>Учитывать собственный вес фундамента и грунта на обрезах (γ_mt·d, γ_mt = 20 кН/м³ по п. 5.6.28 СП 22) при InFoot = false.</summary>
    public bool IncludeFoundationSelfWeightWhenNotInFoot { get; set; } = true;

    /// <summary>Включать свайные фундаменты по модели условного фундамента (п. 7.4.9 СП 24.13330).</summary>
    public bool IncludePilesAsConventional { get; set; } = true;

    /// <summary>Включать фундаменты, помеченные ExcludeFromInteraction (например, для индивидуального просмотра карточки).</summary>
    public bool IgnoreExcludeFlag { get; set; }
}
