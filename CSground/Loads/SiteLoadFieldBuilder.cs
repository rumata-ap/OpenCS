using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;

namespace CSground.Loads;

/// <summary>
/// Построитель единого расчётного поля вертикальных контактных давлений по подошве
/// (плитных, столбчатых, ленточных и свайных фундаментов по модели условного фундамента СП 24)
/// для расчёта взаимовлияния внутри сооружения и между сооружениями площадки.
/// </summary>
public static class SiteLoadFieldBuilder
{
    /// <summary>Удельный вес фундамента и грунта на его обрезах по п. 5.6.28 СП 22.13330 (кН/м³).</summary>
    public const double GammaMtKnPerM3 = 20.0;

    /// <summary>Строит единое поле контактных давлений по всей площадке (или её выбранной части).</summary>
    public static SiteLoadField BuildSite(
        GroundSite site,
        IReadOnlyList<GroundStructure> structures,
        IReadOnlyDictionary<int, List<GroundFoundation>> foundationsByStructure,
        IReadOnlyDictionary<int, List<GroundFoundationLoad>> loadsByFoundation,
        IReadOnlyDictionary<int, List<GroundPile>> pilesByFoundation,
        SiteLoadFieldOptions? options = null)
    {
        options ??= new SiteLoadFieldOptions();
        var structureNames = structures.ToDictionary(s => s.Id, s => s.Name);
        var foundations = new List<FoundationLoadField>();
        var allPatches = new List<ContactPressurePatch>();
        var siteDiagnostics = new List<ValidationIssue>();

        foreach (var structure in structures.OrderBy(s => s.Num).ThenBy(s => s.Id))
        {
            if (options.IncludedStructureIds is not null && !options.IncludedStructureIds.Contains(structure.Id))
                continue;
            if (!foundationsByStructure.TryGetValue(structure.Id, out var list))
                continue;

            foreach (var f in list.OrderBy(x => x.Num).ThenBy(x => x.Id))
            {
                if (options.IncludedFoundationIds is not null && !options.IncludedFoundationIds.Contains(f.Id))
                    continue;

                var loads = loadsByFoundation.TryGetValue(f.Id, out var fl) ? fl : [];
                var piles = pilesByFoundation.TryGetValue(f.Id, out var fp) ? fp : [];
                var ff = BuildFoundation(f, structure.Name, loads, piles, options);
                foundations.Add(ff);
                if (!ff.ExcludedFromInteraction)
                    allPatches.AddRange(ff.Patches);
                siteDiagnostics.AddRange(ff.Diagnostics);
            }
        }

        double totalFootprint = foundations
            .Where(f => !f.ExcludedFromInteraction && f.Summary.PatchCount > 0)
            .Sum(f => f.Summary.FootprintArea);
        var summary = LoadFieldSummary.FromPatches(allPatches, totalFootprint);

        return new SiteLoadField(
            SiteId: site.Id,
            SiteName: site.Name,
            Foundations: foundations,
            AllPatches: allPatches,
            Summary: summary,
            Diagnostics: siteDiagnostics);
    }

    /// <summary>Строит расчётное поле контактных давлений одного фундамента без двойного учёта РСН и КЭ.</summary>
    public static FoundationLoadField BuildFoundation(
        GroundFoundation foundation,
        string structureName,
        IReadOnlyList<GroundFoundationLoad> loads,
        IReadOnlyList<GroundPile> piles,
        SiteLoadFieldOptions? options = null)
    {
        options ??= new SiteLoadFieldOptions();
        var fieldParams = foundation.GetLoadFieldParams();
        bool excluded = fieldParams.ExcludeFromInteraction && !options.IgnoreExcludeFlag;
        var diagnostics = new List<ValidationIssue>();

        var sldMesh = SldMesh.Read(foundation);
        bool hasSldMesh = sldMesh is { Elements.Length: > 0 };

        if (excluded)
        {
            var outlineEx = ResolveShallowFootprint(foundation, sldMesh, out _);
            double areaEx = outlineEx.Length >= 3 ? PolygonMoments.Compute(outlineEx).Area : 0.0;
            return new FoundationLoadField(
                foundation.Id, foundation.StructureId, structureName, foundation.Name, foundation.Kind,
                ExcludedFromInteraction: true,
                SourceKind: LoadFieldSourceKind.None,
                SelectionMode: LoadSelectionMode.None,
                SelectedLoadId: null, SelectedLoadName: null,
                Patches: [],
                Summary: LoadFieldSummary.Empty(areaEx, foundation.Fl),
                ConventionalPile: null,
                Diagnostics: diagnostics);
        }

        // 1. Свайный фундамент: модель условного фундамента по п. 7.4.9 СП 24.13330.
        if (foundation.Kind == GroundFoundationKind.Pile)
        {
            if (!options.IncludePilesAsConventional)
            {
                return new FoundationLoadField(
                    foundation.Id, foundation.StructureId, structureName, foundation.Name, foundation.Kind,
                    ExcludedFromInteraction: false,
                    SourceKind: LoadFieldSourceKind.None,
                    SelectionMode: LoadSelectionMode.None,
                    SelectedLoadId: null, SelectedLoadName: null,
                    Patches: [],
                    Summary: LoadFieldSummary.Empty(0.0, foundation.Fl),
                    ConventionalPile: null,
                    Diagnostics: diagnostics);
            }

            return BuildPileFoundationField(foundation, structureName, loads, piles, options, diagnostics);
        }

        // 2. Плитный фундамент из SLD: по умолчанию используем ТОЛЬКО SldMesh.Elements (никогда не суммируем со сводным РСН!).
        bool useSldMesh = hasSldMesh && fieldParams.SourcePreference != LoadFieldSourcePreference.GoverningLoad;
        if (useSldMesh && sldMesh is not null)
        {
            return BuildSldMeshField(foundation, structureName, sldMesh, diagnostics);
        }

        // 3. Столбчатый, ленточный, ручной плитный (или SLD-плита с явным переключением на определяющее РСН).
        return BuildShallowGoverningLoadField(foundation, structureName, loads, sldMesh, options, diagnostics);
    }

    static FoundationLoadField BuildSldMeshField(
        GroundFoundation foundation,
        string structureName,
        SldMesh sldMesh,
        List<ValidationIssue> diagnostics)
    {
        double baseZ = foundation.Fl ?? 0.0;
        if (!foundation.Fl.HasValue)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_MISSING_BASE_Z",
                "GroundLoadWarnMissingBaseZ",
                foundation.Name,
                foundation.Name));
        }

        var patches = new List<ContactPressurePatch>(sldMesh.Elements.Length);
        int idx = 1;
        foreach (var e in sldMesh.Elements)
        {
            if (e.Nodes.Length < 3 || e.Area <= 1e-12) continue;
            patches.Add(new ContactPressurePatch(
                FoundationId: foundation.Id,
                StructureId: foundation.StructureId,
                FoundationName: foundation.Name,
                FoundationKind: foundation.Kind,
                PatchIndex: idx++,
                OuterRing: e.Nodes,
                Holes: [],
                BaseElevationZ: baseZ,
                CentroidX: e.X,
                CentroidY: e.Y,
                Area: e.Area,
                PressureAvg: e.Q,
                PressureMin: e.Q,
                PressureMax: e.Q,
                GradientX: 0.0,
                GradientY: 0.0,
                ForceN: e.N,
                HasPartialLiftOff: false));
        }

        var outerPts = FoundationCentroid.ParseContour(foundation.ContourJson);
        double footprintArea = outerPts.Count >= 3
            ? PolygonMoments.Compute(outerPts, sldMesh.Holes).Area
            : patches.Sum(p => p.Area);
        var summary = LoadFieldSummary.FromPatches(patches, footprintArea, baseZ);

        return new FoundationLoadField(
            FoundationId: foundation.Id,
            StructureId: foundation.StructureId,
            StructureName: structureName,
            FoundationName: foundation.Name,
            Kind: foundation.Kind,
            ExcludedFromInteraction: false,
            SourceKind: LoadFieldSourceKind.SldMeshElements,
            SelectionMode: LoadSelectionMode.MeshDirect,
            SelectedLoadId: null,
            SelectedLoadName: null,
            Patches: patches,
            Summary: summary,
            ConventionalPile: null,
            Diagnostics: diagnostics);
    }

    static FoundationLoadField BuildShallowGoverningLoadField(
        GroundFoundation foundation,
        string structureName,
        IReadOnlyList<GroundFoundationLoad> loads,
        SldMesh? sldMesh,
        SiteLoadFieldOptions options,
        List<ValidationIssue> diagnostics)
    {
        var outer = ResolveShallowFootprint(foundation, sldMesh, out var holes);
        var props = PolygonMoments.Compute(outer, holes);
        double baseZ = foundation.Fl ?? 0.0;

        if (props.Area <= 1e-9)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Error,
                "LOAD_INVALID_FOOTPRINT",
                "GroundLoadErrInvalidFootprint",
                foundation.Name,
                foundation.Name));
            return new FoundationLoadField(
                foundation.Id, foundation.StructureId, structureName, foundation.Name, foundation.Kind,
                false, LoadFieldSourceKind.None, LoadSelectionMode.None, null, null,
                [], LoadFieldSummary.Empty(0.0, baseZ), null, diagnostics);
        }

        if (!foundation.Fl.HasValue)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_MISSING_BASE_Z",
                "GroundLoadWarnMissingBaseZ",
                foundation.Name,
                foundation.Name));
        }

        var (selected, selectionMode) = SelectGoverningLoad(foundation, loads, props.Area, options, diagnostics);
        if (selected is null)
        {
            return new FoundationLoadField(
                foundation.Id, foundation.StructureId, structureName, foundation.Name, foundation.Kind,
                false, LoadFieldSourceKind.None, LoadSelectionMode.None, null, null,
                [], LoadFieldSummary.Empty(props.Area, baseZ), null, diagnostics);
        }

        ResolveFootForces(
            foundation, selected, props.Area,
            allowSelfWeight: options.IncludeFoundationSelfWeightWhenNotInFoot && !selected.InFoot,
            out double nFoot, out double mxFoot, out double myFoot);

        // При InFoot инженер уже подтвердил усилия на нижнем контакте.
        // Для обреза продолжаем перенос с FL до контакта до решения задачи об отрыве.
        if (!selected.InFoot && (selected.Qx != 0 || selected.Qy != 0) &&
            options.PreparationDepths?.TryGetValue(foundation.Id, out double pad) == true)
        {
            if (!(foundation.H is > 0 && double.IsFinite(foundation.H.Value)))
                diagnostics.Add(new ValidationIssue(ValidationSeverity.Error, "LOAD_TRANSFER_HEIGHT",
                    "GeoTransferHeight", foundation.Name, foundation.Name));
            mxFoot += selected.Qy * pad;
            myFoot += selected.Qx * pad;
        }

        var sol = PolygonMoments.SolveContactPlane(outer, holes, nFoot, mxFoot, myFoot);
        if (sol.IsOverturning)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Error,
                "LOAD_OVERTURNING",
                "GroundLoadErrOverturning",
                foundation.Name,
                foundation.Name,
                selected.Name));
        }
        else if (sol.HasPartialLiftOff)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_PARTIAL_LIFTOFF",
                "GroundLoadWarnPartialLiftOff",
                foundation.Name,
                foundation.Name,
                selected.Name,
                sol.ActiveArea,
                props.Area));
        }

        var patch = new ContactPressurePatch(
            FoundationId: foundation.Id,
            StructureId: foundation.StructureId,
            FoundationName: foundation.Name,
            FoundationKind: foundation.Kind,
            PatchIndex: 1,
            OuterRing: sol.ActiveOuterRing,
            Holes: sol.ActiveHoles,
            BaseElevationZ: baseZ,
            CentroidX: sol.ActiveCentroidX,
            CentroidY: sol.ActiveCentroidY,
            Area: sol.ActiveArea,
            PressureAvg: sol.PressureAvg,
            PressureMin: sol.PressureMin,
            PressureMax: sol.PressureMax,
            GradientX: sol.GradientX,
            GradientY: sol.GradientY,
            ForceN: sol.PressureAvg * sol.ActiveArea,
            HasPartialLiftOff: sol.HasPartialLiftOff);

        // Сводка участвует в проверках пределов и вычислении крена.
        // Округление равнодействующей здесь создавало фиктивный эксцентриситет.
        var summary = new LoadFieldSummary(
            PatchCount: 1,
            FootprintArea: props.Area,
            ActiveArea: sol.ActiveArea,
            TotalForceN: patch.ForceN,
            AvgPressureQ: props.Area > 1e-9 ? patch.ForceN / props.Area : 0.0,
            MinPressureQ: sol.PressureMin,
            MaxPressureQ: sol.PressureMax,
            ResultantX: sol.ResultantX,
            ResultantY: sol.ResultantY,
            BaseElevationZ: baseZ,
            HasPartialLiftOff: sol.HasPartialLiftOff);

        return new FoundationLoadField(
            FoundationId: foundation.Id,
            StructureId: foundation.StructureId,
            StructureName: structureName,
            FoundationName: foundation.Name,
            Kind: foundation.Kind,
            ExcludedFromInteraction: false,
            SourceKind: LoadFieldSourceKind.GoverningLoad,
            SelectionMode: selectionMode,
            SelectedLoadId: selected.Id,
            SelectedLoadName: selected.Name,
            Patches: [patch],
            Summary: summary,
            ConventionalPile: null,
            Diagnostics: diagnostics);
    }

    static FoundationLoadField BuildPileFoundationField(
        GroundFoundation foundation,
        string structureName,
        IReadOnlyList<GroundFoundationLoad> loads,
        IReadOnlyList<GroundPile> piles,
        SiteLoadFieldOptions options,
        List<ValidationIssue> diagnostics)
    {
        var conv = ConventionalPileFootprintBuilder.Build(foundation, piles, diagnostics);
        if (conv is null || conv.Outline.Length < 3 || conv.FootprintAreaM2 <= 1e-9)
        {
            return new FoundationLoadField(
                foundation.Id, foundation.StructureId, structureName, foundation.Name, foundation.Kind,
                false, LoadFieldSourceKind.None, LoadSelectionMode.None, null, null,
                [], LoadFieldSummary.Empty(0.0, foundation.Fl), conv, diagnostics);
        }

        var (selected, selectionMode) = SelectGoverningLoad(foundation, loads, conv.FootprintAreaM2, options, diagnostics);
        if (selected is null)
        {
            return new FoundationLoadField(
                foundation.Id, foundation.StructureId, structureName, foundation.Name, foundation.Kind,
                false, LoadFieldSourceKind.None, LoadSelectionMode.None, null, null,
                [], LoadFieldSummary.Empty(conv.FootprintAreaM2, conv.TipElevationZ), conv, diagnostics);
        }

        // П. 7.4.9 СП 24.13330: вертикальные напряжения σ_zp определяются ТОЛЬКО от нагрузки,
        // приложенной к свайному фундаменту (вес грунта в пределах условного фундамента НЕ учитывается!).
        ResolveFootForces(
            foundation, selected, conv.FootprintAreaM2,
            allowSelfWeight: false,
            out double nApplied, out double mxFoot, out double myFoot);

        var sol = PolygonMoments.SolveContactPlane(conv.Outline, [], nApplied, mxFoot, myFoot);
        if (sol.IsOverturning)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Error,
                "LOAD_OVERTURNING",
                "GroundLoadErrOverturning",
                foundation.Name,
                foundation.Name,
                selected.Name));
        }
        else if (sol.HasPartialLiftOff)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_PARTIAL_LIFTOFF",
                "GroundLoadWarnPartialLiftOff",
                foundation.Name,
                foundation.Name,
                selected.Name,
                sol.ActiveArea,
                conv.FootprintAreaM2));
        }

        var patch = new ContactPressurePatch(
            FoundationId: foundation.Id,
            StructureId: foundation.StructureId,
            FoundationName: foundation.Name,
            FoundationKind: foundation.Kind,
            PatchIndex: 1,
            OuterRing: sol.ActiveOuterRing,
            Holes: sol.ActiveHoles,
            BaseElevationZ: conv.TipElevationZ,
            CentroidX: sol.ActiveCentroidX,
            CentroidY: sol.ActiveCentroidY,
            Area: sol.ActiveArea,
            PressureAvg: sol.PressureAvg,
            PressureMin: sol.PressureMin,
            PressureMax: sol.PressureMax,
            GradientX: sol.GradientX,
            GradientY: sol.GradientY,
            ForceN: sol.PressureAvg * sol.ActiveArea,
            HasPartialLiftOff: sol.HasPartialLiftOff);

        var summary = new LoadFieldSummary(
            PatchCount: 1,
            FootprintArea: Math.Round(conv.FootprintAreaM2, 6),
            ActiveArea: Math.Round(sol.ActiveArea, 6),
            TotalForceN: Math.Round(patch.ForceN, 4),
            AvgPressureQ: Math.Round(conv.FootprintAreaM2 > 1e-9 ? patch.ForceN / conv.FootprintAreaM2 : 0.0, 4),
            MinPressureQ: Math.Round(sol.PressureMin, 4),
            MaxPressureQ: Math.Round(sol.PressureMax, 4),
            ResultantX: Math.Round(sol.ResultantX, 4),
            ResultantY: Math.Round(sol.ResultantY, 4),
            BaseElevationZ: Math.Round(conv.TipElevationZ, 4),
            HasPartialLiftOff: sol.HasPartialLiftOff);

        return new FoundationLoadField(
            FoundationId: foundation.Id,
            StructureId: foundation.StructureId,
            StructureName: structureName,
            FoundationName: foundation.Name,
            Kind: foundation.Kind,
            ExcludedFromInteraction: false,
            SourceKind: LoadFieldSourceKind.ConventionalPileFootprint,
            SelectionMode: selectionMode,
            SelectedLoadId: selected.Id,
            SelectedLoadName: selected.Name,
            Patches: [patch],
            Summary: summary,
            ConventionalPile: conv,
            Diagnostics: diagnostics);
    }

    public static Point2d[] ResolveShallowFootprint(GroundFoundation foundation, SldMesh? sldMesh, out Point2d[][] holes)
    {
        holes = sldMesh?.Holes ?? [];
        var pts = FoundationCentroid.ParseContour(foundation.ContourJson);
        if (pts.Count >= 3)
            return pts.ToArray();

        if (foundation.B is > 0 && foundation.L is > 0)
        {
            // Контур формата SLD округляется до float. Для расчёта сохраняем точность исходных размеров.
            double x = foundation.X ?? 0, y = foundation.Y ?? 0;
            double angle = (foundation.AlfaDeg ?? 0) * Math.PI / 180;
            double c = Math.Cos(angle), s = Math.Sin(angle);
            double u = foundation.B.Value / 2, v = foundation.L.Value / 2;
            Point2d Point(double a, double b) => new(x + (a * c - b * s), y + (a * s + b * c));
            return [Point(-u, -v), Point(u, -v), Point(u, v), Point(-u, v)];
        }

        return [];
    }

    static (GroundFoundationLoad? Load, LoadSelectionMode Mode) SelectGoverningLoad(
        GroundFoundation foundation,
        IReadOnlyList<GroundFoundationLoad> loads,
        double area,
        SiteLoadFieldOptions options,
        List<ValidationIssue> diagnostics)
    {
        if (loads.Count == 0)
            return (null, LoadSelectionMode.None);

        // 1. Явное переопределение расчётом.
        if (options.LoadIdOverrides is not null && options.LoadIdOverrides.TryGetValue(foundation.Id, out int overrideId))
        {
            var found = loads.FirstOrDefault(l => l.Id == overrideId);
            if (found is not null)
                return (found, LoadSelectionMode.ExplicitOverride);
        }

        // 2. Явно отмеченное пользователем определяющее сочетание (IsGoverning = true).
        var governing = loads.Where(l => l.IsGoverning).OrderBy(l => l.Num).ThenBy(l => l.Id).ToList();
        if (governing.Count == 1)
            return (governing[0], LoadSelectionMode.ExplicitGoverning);

        if (governing.Count > 1)
        {
            diagnostics.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_MULTIPLE_GOVERNING",
                "GroundLoadWarnMultipleGoverning",
                foundation.Name,
                foundation.Name,
                governing.Count,
                governing[0].Name));
            return (governing[0], LoadSelectionMode.ExplicitGoverning);
        }

        // 3. Автовыбор: единственная строка или максимум эффективной вертикальной нагрузки.
        if (loads.Count == 1)
            return (loads[0], LoadSelectionMode.AutoSelected);

        var best = loads
            .OrderByDescending(l => EffectiveVerticalMagnitude(l, area))
            .ThenBy(l => l.Num)
            .ThenBy(l => l.Id)
            .First();

        diagnostics.Add(new ValidationIssue(
            ValidationSeverity.Warning,
            "LOAD_GOVERNING_AUTO",
            "GroundLoadWarnAutoGoverning",
            foundation.Name,
            foundation.Name,
            loads.Count,
            best.Name));
        return (best, LoadSelectionMode.AutoSelected);
    }

    static double EffectiveVerticalMagnitude(GroundFoundationLoad load, double area)
    {
        if (Math.Abs(load.N) <= 1e-9)
            return Math.Abs(load.Q * area);
        if (Math.Abs(load.Q) <= 1e-9)
            return Math.Abs(load.N);
        double qFromN = area > 1e-9 ? load.N / area : 0.0;
        if (Math.Abs(load.Q - qFromN) <= 1e-3 * Math.Max(1.0, Math.Abs(load.Q)))
            return Math.Abs(load.N);
        return Math.Abs(load.N + load.Q * area);
    }

    static void ResolveFootForces(
        GroundFoundation foundation,
        GroundFoundationLoad load,
        double area,
        bool allowSelfWeight,
        out double nFoot,
        out double mxFoot,
        out double myFoot)
    {
        // Защита от двойного учёта N и производного q = N / A (например, в сводных строках или после импорта).
        double nExternal;
        if (Math.Abs(load.N) <= 1e-9 && Math.Abs(load.Q) > 1e-9)
        {
            nExternal = load.Q * area;
        }
        else if (Math.Abs(load.N) > 1e-9 && Math.Abs(load.Q) > 1e-9)
        {
            double qFromN = area > 1e-9 ? load.N / area : 0.0;
            bool qDuplicatesN = Math.Abs(load.Q - qFromN) <= 1e-3 * Math.Max(1.0, Math.Abs(load.Q));
            nExternal = qDuplicatesN ? load.N : load.N + load.Q * area;
        }
        else
        {
            nExternal = load.N;
        }

        double selfWeight = 0.0;
        if (allowSelfWeight)
        {
            double depth = foundation.D1 ?? foundation.H ?? 0.0;
            if (depth > 0.0)
                selfWeight = GammaMtKnPerM3 * depth * area;
        }

        nFoot = nExternal + selfWeight;

        // Перенос поперечных сил Qx, Qy с обреза на подошву при InFoot = false.
        double hTransfer = !load.InFoot ? (foundation.H ?? 0.0) : 0.0;
        mxFoot = load.Mx + load.Qy * hTransfer;
        myFoot = load.My + load.Qx * hTransfer;
    }
}
