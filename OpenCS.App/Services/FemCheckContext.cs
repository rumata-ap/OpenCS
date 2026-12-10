using System.IO;
using System.Text;
using CScore;
using CScore.Design;
using CScore.Fem;
using CScore.Fem.Fragment;
using CScore.Import;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Данные FEM-схемы для проверки по КЭ: конструктивные элементы, сетка, файлы армирования ЛИРЫ и SCAD.</summary>
public sealed class FemCheckSchemaData
{
    /// <summary>Идентификатор схемы.</summary>
    public int SchemaId { get; init; }
    /// <summary>Конструктивные элементы схемы.</summary>
    public IReadOnlyList<FemMember> Members { get; init; } = [];
    /// <summary>КЭ сетки схемы.</summary>
    public IReadOnlyList<FemElement> Mesh { get; init; } = [];
    /// <summary>Узлы сетки схемы.</summary>
    public IReadOnlyList<FemMeshNode> MeshNodes { get; init; } = [];
    /// <summary>Плоские регионы конструктивных элементов схемы (зоны армирования, локальные оси).</summary>
    public IReadOnlyList<CScore.Planar.PlanarRegion> Regions { get; init; } = [];
    /// <summary>Типы заданного армирования (RBT); null — файл не приложен или не читается.</summary>
    public LiraRbtFile? Rbt { get; init; }
    /// <summary>Подобранная арматура (ASP); null — файл не приложен или не читается.</summary>
    public LiraAspFile? Asp { get; init; }
    /// <summary>Программа-источник схемы (lira, scad, internal …).</summary>
    public string? SourceType { get; init; }
    /// <summary>Схема импортирована из SCAD.</summary>
    public bool IsScad => SourceType == "scad";
    /// <summary>Подобранная арматура SCAD (выгрузка плагина); null — не загружена или не читается.</summary>
    public ScadSelectedRebarFile? ScadSelected { get; init; }
    /// <summary>ЖБ-группы SCAD схемы; null — не прочитаны.</summary>
    public ScadConcreteGroupIndex? ScadConcreteGroups { get; init; }
    /// <summary>Заданное армирование SCAD схемы; null — не прочитано из .SPR.</summary>
    public ScadAssignedRebarFile? ScadAssigned { get; init; }
    /// <summary>Стальные профили жёсткостей схемы (STZ SCAD, вид 1018 ЛИРЫ); null — не прочитаны (нет вложения).</summary>
    public SteelProfileIndex? SteelProfiles { get; init; }
    /// <summary>Стальные группы SCAD схемы; null — не прочитаны (нет вложения).</summary>
    public ScadSteelGroupIndex? ScadSteelGroups { get; init; }
    /// <summary>Жёсткости схемы-источника по номеру (размеры сечений стержней); пусто — схема их не хранит.</summary>
    public IReadOnlyDictionary<int, LiraStiffnessRecord> Stiffnesses { get; init; } = new Dictionary<int, LiraStiffnessRecord>();
    /// <summary>Ошибки чтения файлов армирования.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
    /// <summary>
    /// Фрагмент этажа: КЭ сетки → КЭ родителя по опорной сетке; файлы армирования (<see cref="Rbt"/>, <see cref="Asp"/>,
    /// SCAD) — по номерам КЭ родителя, источники над ними оборачиваются (<see cref="ParentMappedPlateSectionSource"/>).
    /// Null — схема не фрагмент.
    /// </summary>
    public FragmentParentMap? ParentMap { get; init; }

    /// <summary>Программа фрагмента, собранного до v93 (программа родителя не сохранена), — по видам копий вложений.</summary>
    static string GuessParentSourceType(IEnumerable<string> kinds) =>
        kinds.Any(k => k.StartsWith("scad_", StringComparison.Ordinal)) ? "scad" : "lira";

    /// <summary>Сопоставление сетки фрагмента с опорной сеткой родителя; нет сетки — пустое.</summary>
    static FragmentParentMap ParentMapOf(DatabaseService db, int schemaId, IReadOnlyList<FemElement> mesh, IReadOnlyList<FemMeshNode> nodes)
    {
        var byTag = new Dictionary<string, FemMeshNode>(StringComparer.Ordinal);
        foreach (var n in nodes) byTag.TryAdd(n.NodeTag, n);
        List<FragmentRefElement> refs = mesh.Count == 0 ? [] : db.GetFragmentRefElements(schemaId);
        return FragmentParentMap.Build(mesh, byTag, new ParentMeshMapper(refs));
    }

    /// <summary>
    /// Прочитать данные схемы из БД (в UI-потоке: соединение SQLite одно). У фрагмента этажа файлы армирования — копии
    /// вложений родителя (<c>fem_fragment_rebar_sources</c>), программа — родителя, а КЭ сопоставлены с КЭ родителя
    /// (<see cref="ParentMap"/>).
    /// </summary>
    public static FemCheckSchemaData Load(DatabaseService db, int schemaId)
    {
        var errors = new List<string>();
        var (isFragment, parentSourceType) = db.GetFemSchemaFragmentSource(schemaId);
        List<(string Kind, string FileName, byte[] Data)> copies = isFragment ? db.GetFragmentRebarSources(schemaId) : [];
        (string FileName, byte[] Data)? Copy(string kind) =>
            copies.FirstOrDefault(c => c.Kind == kind) is { Data: not null } c ? (c.FileName, c.Data) : null;
        (string FileName, byte[] Data)? Source(string kind) => isFragment ? Copy(kind)
            : db.GetFemSchemaSourceFile(schemaId, kind) is { } f ? (f.FileName, f.Data) : null;

        LiraRbtFile? rbt = null;
        LiraAspFile? asp = null;
        if ((isFragment ? Copy(DatabaseService.FragmentRebarSourceLiraRbt) : db.GetFemSchemaReinforcementFile(schemaId)) is { } rbtFile)
            try { rbt = LiraRbtReader.Read(rbtFile.Data); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            { errors.Add($"{rbtFile.FileName}: {ex.Message}"); }
        if ((isFragment ? Copy(DatabaseService.FragmentRebarSourceLiraAsp) : db.GetFemSchemaSelectedReinforcementFile(schemaId)) is { } aspFile)
            try { asp = LiraAspReader.Read(aspFile.Data); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            { errors.Add($"{aspFile.FileName}: {ex.Message}"); }

        ScadSelectedRebarFile? scadSelected = null;
        ScadConcreteGroupIndex? scadGroups = null;
        if (Source(FemSchemaSourceFileKind.ScadSelectedRebar) is { } scadFile)
            try { scadSelected = ScadRebarExportReader.Read(scadFile.Data); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            { errors.Add($"{scadFile.FileName}: {ex.Message}"); }
        if (Source(FemSchemaSourceFileKind.ScadConcreteGroups) is { } groupsFile)
            try { scadGroups = ScadConcreteGroupIndex.FromJson(Encoding.UTF8.GetString(groupsFile.Data)); }
            catch (InvalidDataException ex) { errors.Add(ex.Message); }
        ScadAssignedRebarFile? scadAssigned = null;
        if (Source(FemSchemaSourceFileKind.ScadAssignedRebar) is { } assignedFile)
            try { scadAssigned = ScadAssignedRebarFile.FromJson(Encoding.UTF8.GetString(assignedFile.Data)); }
            catch (InvalidDataException ex) { errors.Add(ex.Message); }
        SteelProfileIndex? steelProfiles = null;
        if ((Source(FemSchemaSourceFileKind.ScadSteelProfiles) ?? Source(FemSchemaSourceFileKind.LiraSteelProfiles)) is { } steelFile)
            try { steelProfiles = SteelProfileIndex.FromJson(Encoding.UTF8.GetString(steelFile.Data)); }
            catch (InvalidDataException ex) { errors.Add(ex.Message); }
        ScadSteelGroupIndex? scadSteelGroups = null;
        if (Source(FemSchemaSourceFileKind.ScadSteelGroups) is { } steelGroupsFile)
            try { scadSteelGroups = ScadSteelGroupIndex.FromJson(Encoding.UTF8.GetString(steelGroupsFile.Data)); }
            catch (InvalidDataException ex) { errors.Add(ex.Message); }

        var members = db.GetFemMembers(schemaId);
        // Регионы нужны раскладке OpenCS; узлы — ей же, длинам КЭ стальных групп и длинам между раскреплениями
        // при учёте продольного изгиба (настройка проверки, а не схемы) — читаются всегда.
        bool planar = members.Any(m => m.PlanarRegionId != null);
        // C1 — с учётом полей из таблиц и ручных правок.
        var mesh = FemFieldService.Effective(db, schemaId).Elements;
        var meshNodes = db.GetFemMeshNodes(schemaId);
        return new FemCheckSchemaData
        {
            SchemaId = schemaId,
            Members = members,
            Mesh = mesh,
            MeshNodes = meshNodes,
            Regions = planar ? db.GetPlanarRegions(schemaId) : [],
            Rbt = rbt,
            Asp = asp,
            SourceType = isFragment ? parentSourceType ?? GuessParentSourceType(copies.Select(c => c.Kind))
                : db.GetFemSchemaSourceType(schemaId),
            ParentMap = isFragment ? ParentMapOf(db, schemaId, mesh, meshNodes) : null,
            ScadSelected = scadSelected,
            ScadConcreteGroups = scadGroups,
            ScadAssigned = scadAssigned,
            SteelProfiles = steelProfiles,
            ScadSteelGroups = scadSteelGroups,
            Stiffnesses = db.GetFemSchemaStiffnesses(schemaId),
            Errors = errors,
        };
    }

    /// <summary>Состав цели проверки: её КЭ сетки.</summary>
    public FemCheckScope Scope(IFemCheckable target) => target switch
    {
        FemMemberGroup group => FemCheckScope.ForGroup(group, Members, Mesh),
        FemMember member     => FemCheckScope.ForMember(member, Mesh),
        _                    => new FemCheckScope([], [], RefersToMeshElements: false),
    };

    /// <summary>Раскладка армирования OpenCS на КЭ схемы (фон + зоны регионов).</summary>
    /// <param name="sections">Пластинчатые сечения проекта.</param>
    /// <param name="fallbackSection">Сечение-фон для элементов без своего сечения.</param>
    public PlateLayoutResolver LayoutResolver(IEnumerable<PlateSection> sections, PlateSection? fallbackSection = null)
    {
        var byId = new Dictionary<int, PlateSection>();
        foreach (var s in sections) byId.TryAdd(s.Id, s);
        return new PlateLayoutResolver(Members, Regions, byId.GetValueOrDefault, Mesh, MeshNodes, fallbackSection);
    }
}

/// <summary>Подготовка проверки по КЭ: наборы усилий цели, сечения, источники армирования, готовность.</summary>
public static class FemCheckContext
{
    /// <summary>Проверка пластин (иначе — стержней).</summary>
    public static bool IsPlate(FemCheck check) => check.NormCode == "rc_plate_check";

    /// <summary>
    /// Проверка читает источники армирования (<see cref="FemCheckRebarSource"/>) — ЖБ стержни и пластины.
    /// У подбора арматуры по НДМ армирование задаётся конструктивно и подбирается, а не берётся из источников.
    /// </summary>
    public static bool UsesRebarSources(FemCheck check) =>
        check.NormCode is FemCheckAuthoring.RcBar or FemCheckAuthoring.RcPlate;

    /// <summary>Параметры подбора продольной арматуры проверки <c>rebar_design</c>; null — проверка другого вида.</summary>
    public static RebarDesignParams? DesignParams(FemCheck check) =>
        check.NormCode == FemCheckAuthoring.RebarDesign ? RebarDesignParams.Parse(check.ParamsJson) : null;

    /// <summary>
    /// Наборы усилий цели: привязанные к ней самой и наборы той же схемы, в которых есть строки по её КЭ
    /// (набор может быть шире цели — импорт на группу, проверка по элементу из того же кБ).
    /// </summary>
    /// <returns>Набор и число его строк, относящихся к цели.</returns>
    public static List<(ForceSet Set, int Rows)> TargetForceSets(
        IEnumerable<ForceSet> all, IFemCheckable target, int schemaId, FemCheckScope scope, bool isPlate)
    {
        var numbers = scope.Elements
            .Where(e => (e.Element.ElemType == "shell") == isPlate && e.ElemNum.HasValue)
            .Select(e => e.ElemNum!.Value).ToHashSet();

        var result = new List<(ForceSet, int)>();
        foreach (var fs in all)
        {
            bool bound = target switch
            {
                FemMember element    => fs.SourceElementId == element.Id,
                FemMemberGroup group => fs.SourceMemberId == group.Id,
                _ => false,
            };
            if (!bound && fs.SourceSchemaId != schemaId) continue;

            // Статистика по номерам КЭ — без загрузки строк набора.
            var stats = fs.ElementStats(isPlate);
            int rows = stats.ByElement.Where(p => numbers.Contains(p.Key)).Sum(p => p.Value);
            int withoutNumber = stats.WithoutElement;
            // Строки без номера КЭ относятся к цели, только если набор привязан к ней самой.
            if (bound) result.Add((fs, rows + withoutNumber));
            else if (rows > 0) result.Add((fs, rows));
        }
        return result;
    }

    /// <summary>Сечения и источники армирования проверки. Вызывать в UI-потоке: читает коллекции проекта.</summary>
    /// <param name="steelAutoLef">
    /// Расчётные длины стали по расчёту устойчивости (режим «Авто (МКЭ)», считаются при запуске — <see cref="FemSteelBuckling"/>);
    /// null — без них (оценка готовности в диалоге или режим выключен).
    /// </param>
    public static FemPerElementInputs BuildInputs(
        IProjectContext app, FemCheck check, IFemCheckable target, FemCheckSchemaData data, FemCheckScope scope,
        IReadOnlyList<ForceSet> lookupForceSets, IReadOnlyDictionary<string, FemSteelAutoLef>? steelAutoLef = null)
    {
        if (IsPlate(check))
        {
            var schemaGroups = app.FemSchemas.FirstOrDefault(s => s.Id == data.SchemaId)?.MemberGroups;
            int? plateId = TargetPlateSectionId(target, scope, schemaGroups ?? [], out _);
            var template = app.PlateSections.FirstOrDefault(s => s.Id == plateId);
            var sources = new List<IPlateElementSectionSource>();
            if (template != null)
                foreach (string key in PlateCheckParams.Parse(check.ParamsJson).GetRebarSources())
                    if (PlateSource(key, template, data, app.PlateSections) is { } source) sources.Add(source);

            // Продольный изгиб стен из плоскости: вертикальные полосы КЭ стен по сетке схемы.
            FemBracedLength? walls = PlateCheckParams.Parse(check.ParamsJson).Eta is { Enabled: true }
                ? new FemBracedLength(data.Mesh, data.MeshNodes) : null;
            var plateWarnings = new List<string>();
            if (walls != null)
            {
                int notWalls = scope.Elements.Count(e => e.Element.ElemType == "shell" && walls.WallStrip(e.Element) == null);
                if (notWalls > 0) plateWarnings.Add(string.Format(Loc.S("FemCheckEtaNotWalls"), notWalls));
            }
            return new FemPerElementInputs
            {
                WallStrip = walls == null ? null : e => walls.WallStrip(e.Element),
                Warnings = plateWarnings,
                PlateTemplate = template,
                PlateSources = sources,
                ConcreteMat = template == null ? null : app.Materials.FirstOrDefault(m => m.Id == template.ConcreteMaterialId),
                RebarMat = template == null ? null : app.Materials.FirstOrDefault(m => m.Id == template.RebarMaterialId),
                LookupForceSets = lookupForceSets,
            };
        }

        // Сечение цели: у элемента — его собственное; у группы — первое назначенное у её элементов
        // (у групп импортированных схем — у КЭ сетки).
        int? targetSectionId = target switch
        {
            FemMember element => element.CrossSectionId,
            _ => scope.RefersToMeshElements
                ? scope.Elements.Select(e => e.Element.CrossSectionId).FirstOrDefault(id => id != null)
                : scope.Members.Select(m => m.CrossSectionId).FirstOrDefault(id => id != null),
        };
        var sections = new Dictionary<int, CrossSection>();
        foreach (var s in app.CrossSections) sections.TryAdd(s.Id, s);
        var targetSection = targetSectionId is int id ? sections.GetValueOrDefault(id) : null;
        var (elementParams, paramWarnings) = check.NormCode == "steel_check"
            ? SteelElementParams(data, scope, FemCheckRunner.BuildCalcTask(check, target).ParamsJson, steelAutoLef)
            : (null, []);
        var barParams = check.NormCode == FemCheckAuthoring.RcBar ? BarCheckParams.Parse(check.ParamsJson) : null;
        // У подбора арматуры η — из его параметров (RebarDesignParams.Eta), длина — по сетке, как у rc_check.
        var designEta = DesignParams(check)?.Eta;
        FemBracedLength? braced = barParams is { EtaEnabled: true } && barParams.Eta is { HasManualLength: false }
            || designEta is { Enabled: true, HasManualLength: false }
            ? new FemBracedLength(data.Mesh, data.MeshNodes) : null;
        if (braced != null)
        {
            int noLength = scope.Elements.Count(e => e.Element.ElemType != "shell" && braced.BarLength(e.Element) == null);
            if (noLength > 0)
                paramWarnings = [.. paramWarnings, string.Format(Loc.S("FemCheckEtaNoLength"), noLength)];
        }
        return new FemPerElementInputs
        {
            BarElementParams = elementParams,
            BarBracedLength = braced == null ? null : e => braced.BarLength(e.Element),
            Warnings = paramWarnings,
            TargetBarSection = targetSection,
            BarSectionById = sid => sections.GetValueOrDefault(sid),
            // Подбор арматуры армирование подбирает, а не проверяет: источники не требуются — сечение проекта.
            BarSources = UsesRebarSources(check)
                ? BarSources(app.Materials, BarCheckParams.Parse(check.ParamsJson).RebarSources, data,
                    sections.GetValueOrDefault, targetSection, lookupForceSets)
                : [],
            // rc_check и подбор арматуры меняют состояние сечения — считаем на клонах; стальная проверка сечение только
            // читает и опирается на привязку параметрического профиля, которую клон не несёт, — на общем сечении.
            ParallelBars = check.NormCode is FemCheckAuthoring.RcBar or FemCheckAuthoring.Steel or FemCheckAuthoring.RebarDesign,
            SharedBarSection = check.NormCode == FemCheckAuthoring.Steel,
            BarSelectedAsCm2 = BarSelectedAsCm2(data),
        };
    }

    /// <summary>
    /// Источник армирования пластинчатых КЭ по ключу (<see cref="FemCheckRebarSource"/>) на сечение-шаблон: заданное и
    /// подобранное — SCAD или ЛИРЫ по программе-источнику схемы; нет файла — источник с причиной; неизвестный ключ — null.
    /// </summary>
    /// <param name="sections">Пластинчатые сечения проекта (для раскладки OpenCS).</param>
    /// <remarks>У фрагмента этажа заданное и подобранное берутся у КЭ родителя (<see cref="FemCheckSchemaData.ParentMap"/>).</remarks>
    public static IPlateElementSectionSource? PlateSource(
        string key, PlateSection template, FemCheckSchemaData data, IEnumerable<PlateSection> sections)
    {
        var source = PlateSourceCore(key, template, data, sections);
        return data.ParentMap is { } map && key is FemCheckRebarSource.Assigned or FemCheckRebarSource.Selected
               && source is not null and not UnavailablePlateSectionSource
            ? new ParentMappedPlateSectionSource(source, map)
            : source;
    }

    static IPlateElementSectionSource? PlateSourceCore(
        string key, PlateSection template, FemCheckSchemaData data, IEnumerable<PlateSection> sections) => key switch
    {
        FemCheckRebarSource.Section => new TemplatePlateSectionSource(template),
        FemCheckRebarSource.Assigned when data.IsScad => data.ScadAssigned is { Plates.Count: > 0 }
            ? new ScadAssignedPlateSectionSource(template, data.ScadAssigned, data.ScadConcreteGroups)
            : new UnavailablePlateSectionSource(key, Loc.S("FemCheckNoScadAssigned")),
        FemCheckRebarSource.Selected when data.IsScad => data.ScadSelected != null
            ? new ScadSelectedPlateSectionSource(template, data.ScadSelected, data.ScadConcreteGroups)
            : new UnavailablePlateSectionSource(key, Loc.S("FemCheckNoScadSelected")),
        FemCheckRebarSource.Assigned => data.Rbt != null
            ? new LiraAssignedPlateSectionSource(template, data.Rbt, data.Asp)
            : new UnavailablePlateSectionSource(key, Loc.S("FemCheckNoRbt")),
        FemCheckRebarSource.Selected => data.Asp != null
            ? new LiraSelectedPlateSectionSource(template, data.Asp)
            : new UnavailablePlateSectionSource(key, Loc.S("FemCheckNoAsp")),
        FemCheckRebarSource.Layout => new LayoutPlateSectionSource(template, data.LayoutResolver(sections, template)),
        _ => null,
    };

    /// <summary>
    /// Параметры СП 16 стальных КЭ проверки по КЭ. Приоритет: стальная группа SCAD (<see cref="SteelGroupParams"/>);
    /// затем расчётные длины по расчёту устойчивости схемы (<paramref name="auto"/>, режим «Авто (МКЭ)» —
    /// <see cref="SteelFemCheckParams.AutoLef"/>) по осям, где μ назначен; иначе при режиме «lef = μ·l по сетке»
    /// (<see cref="CScore.Sp16.SteelDesignParams.MeshLef"/> задания — из параметров проверки, <see cref="SteelFemCheckParams"/>)
    /// — длины по длине стержня между узлами примыкания (<see cref="FemBracedLength.BarLength"/>);
    /// КЭ без длины — параметры проверки и предупреждение в сводке.
    /// </summary>
    /// <param name="auto">Расчётные длины по тегам КЭ (<see cref="FemSteelBuckling.ElementLengths"/>); null — режима нет.</param>
    public static (Func<FemCheckScopeElement, string, string?>? Params, List<string> Warnings) SteelElementParams(
        FemCheckSchemaData data, FemCheckScope scope, string? baseParamsJson,
        IReadOnlyDictionary<string, FemSteelAutoLef>? auto = null)
    {
        var (groupParams, warnings) = SteelGroupParams(data, scope);
        bool meshMode = CScore.Sp16.SteelDesignParams.Parse(baseParamsJson).MeshLef != null;
        if (!meshMode && auto == null) return (groupParams, warnings);

        var braced = meshMode ? new FemBracedLength(data.Mesh, data.MeshNodes) : null;
        var groups = data.ScadSteelGroups;
        bool InGroup(FemCheckScopeElement e) => e.ElemNum is int num && groups?.Find(num) != null;
        int byAuto = 0, autoPartial = 0, byMesh = 0, noLength = 0;
        foreach (var e in scope.Elements)
        {
            if (e.Element.ElemType == "shell" || InGroup(e)) continue;
            var a = auto?.GetValueOrDefault(e.Element.ElemTag);
            if (a is { MuX: not null, MuY: not null }) { byAuto++; continue; }
            if (a is { MuX: not null } or { MuY: not null }) autoPartial++;
            if (braced == null) continue;
            if (braced.BarLength(e.Element) is > 0) byMesh++;
            else noLength++;
        }
        if (byAuto > 0) warnings.Add(string.Format(Loc.S("FemCheckSteelAutoLef"), byAuto));
        if (autoPartial > 0) warnings.Add(string.Format(Loc.S("FemCheckSteelAutoLefPartial"), autoPartial));
        if (byMesh > 0) warnings.Add(string.Format(Loc.S("FemCheckSteelMeshLef"), byMesh));
        if (noLength > 0) warnings.Add(string.Format(Loc.S("FemCheckSteelMeshLefNoLength"), noLength));

        return ((e, baseJson) =>
        {
            if (groupParams?.Invoke(e, baseJson) is { } own) return own;
            var p = CScore.Sp16.SteelDesignParams.Parse(baseJson);
            double? meshLength = braced?.BarLength(e.Element) is > 0 and double l ? l : null;
            if (meshLength is double ml) p = p.WithMeshLength(ml);
            if (auto?.GetValueOrDefault(e.Element.ElemTag) is not { } a) return meshLength != null ? p.ToJson() : null;
            return (p with
            {
                LefX = a.MuX is double mx ? mx * a.Length : p.LefX,
                LefY = a.MuY is double my ? my * a.Length : p.LefY,
                MeshLef = null,
                LefNotes = a.Notes,
            }).ToJson();
        }, warnings);
    }

    /// <summary>
    /// Параметры СП 16 стальных КЭ из стальных групп SCAD (только для проверки по КЭ): γc, расчётные длины,
    /// раскрепления, предельные гибкости поверх параметров проверки. КЭ вне групп и КЭ без длины — параметры
    /// проверки. Нет стальных групп — (null, []).
    /// </summary>
    public static (Func<FemCheckScopeElement, string, string?>? Params, List<string> Warnings) SteelGroupParams(
        FemCheckSchemaData data, FemCheckScope scope)
    {
        if (data.ScadSteelGroups is not { Groups.Count: > 0 } groups) return (null, []);
        // Стальные группы — по номерам и длинам КЭ родителя; КЭ фрагмента — части КЭ родителя: не применяются.
        if (data.ParentMap != null) return (null, [Loc.S("FemCheckFragmentSteelGroups")]);

        var nodes = new Dictionary<string, FemMeshNode>(StringComparer.Ordinal);
        foreach (var n in data.MeshNodes) nodes.TryAdd(n.NodeTag, n);
        var bars = new Dictionary<int, FemElement>();
        foreach (var e in data.Mesh)
            if (e.ElemType != "shell" && int.TryParse(e.ElemTag, out int num)) bars.TryAdd(num, e);
        double? LengthOf(int num)
        {
            if (!bars.TryGetValue(num, out var e) || FemMeshTopology.ReadNodeTags(e) is not { Count: 2 } tags
                || !nodes.TryGetValue(tags[0], out var a) || !nodes.TryGetValue(tags[1], out var b)) return null;
            double l = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
            return l > 0 ? l : null;
        }
        double? LengthIn(ScadSteelGroup g, int num) => ImportedSteelDesign.Length(g, num, LengthOf);

        // Сводка — по КЭ цели.
        int withParams = 0, noLength = 0;
        var gammaN = new SortedDictionary<int, ScadSteelGroup>();
        foreach (var e in scope.Elements)
        {
            if (e.Element.ElemType == "shell" || e.ElemNum is not int num || groups.Find(num) is not { } g) continue;
            if (LengthIn(g, num) == null) { noLength++; continue; }
            withParams++;
            if (Math.Abs(g.GammaN - 1) > 1e-9 && g.GammaN > 0) gammaN.TryAdd(g.Num, g);
        }
        var warnings = new List<string>();
        if (withParams > 0) warnings.Add(string.Format(Loc.S("FemCheckSteelGroupParams"), withParams));
        if (noLength > 0) warnings.Add(string.Format(Loc.S("FemCheckSteelGroupNoLength"), noLength));
        foreach (var g in gammaN.Values)
            warnings.Add(string.Format(Loc.S("FemCheckSteelGroupGammaN"), ScadSteelGroupIndex.Label(g), g.GammaN));

        return ((e, baseJson) =>
        {
            if (e.ElemNum is not int num || groups.Find(num) is not { } g || LengthIn(g, num) is not double l) return null;
            return ImportedSteelDesign.Apply(CScore.Sp16.SteelDesignParams.Parse(baseJson), g, l).ToJson();
        }, warnings);
    }

    /// <summary>
    /// Источники сечения стержневых КЭ по ключам проверки; пустой список ключей — источники не выбирались
    /// (сечение проекта, как до появления источников у стержней).
    /// </summary>
    public static List<IBarElementSectionSource> BarSources(
        IEnumerable<Material> materials, IReadOnlyList<string> keys, FemCheckSchemaData data,
        Func<int, CrossSection?> sectionById, CrossSection? targetSection, IEnumerable<ForceSet>? forceSets = null)
    {
        var sources = new List<IBarElementSectionSource>(keys.Count);
        if (keys.Count == 0) return sources;

        var project = new ProjectBarSectionSource(FemCheckRebarSource.Section, sectionById, targetSection);
        var byClass = materials.ToList();
        var context = new LiraBarSectionContext(data.Stiffnesses, data.Asp,
            c => MaterialCatalog.FindByClass(byClass, c, concrete: true),
            c => MaterialCatalog.FindByClass(byClass, c, concrete: false), project.Find);

        var scadContext = data.IsScad
            ? new ScadBarSectionContext(data.Stiffnesses, data.ScadSelected, data.ScadConcreteGroups,
                c => MaterialCatalog.FindByClass(byClass, c, concrete: true),
                c => MaterialCatalog.FindByClass(byClass, c, concrete: false), project.Find)
            : null;

        foreach (string key in keys)
            switch (key)
            {
                case FemCheckRebarSource.Section:
                    sources.Add(project);
                    break;
                case FemCheckRebarSource.Assigned when scadContext != null:
                    sources.Add(data.ScadAssigned is { Rods.Count: > 0 }
                        ? new ScadAssignedBarSectionSource(scadContext, data.ScadAssigned,
                            ScadAssignedBarRebarSource.SectionCounts(data.ScadSelected, forceSets))
                        : new UnavailableBarSectionSource(key, Loc.S("FemCheckNoScadAssigned")));
                    break;
                case FemCheckRebarSource.Selected when scadContext != null:
                    sources.Add(data.ScadSelected != null
                        ? new ScadSelectedBarSectionSource(scadContext)
                        : new UnavailableBarSectionSource(key, Loc.S("FemCheckNoScadSelected")));
                    break;
                case FemCheckRebarSource.Assigned:
                    sources.Add(data.Rbt != null
                        ? new LiraAssignedBarSectionSource(context, data.Rbt)
                        : new UnavailableBarSectionSource(key, Loc.S("FemCheckNoRbt")));
                    break;
                case FemCheckRebarSource.Selected:
                    sources.Add(data.Asp != null
                        ? new LiraSelectedBarSectionSource(context)
                        : new UnavailableBarSectionSource(key, Loc.S("FemCheckNoAsp")));
                    break;
            }
        // Фрагмент этажа: данные ЛИРЫ/SCAD — по КЭ родителя.
        if (data.ParentMap is { } map)
            for (int i = 0; i < sources.Count; i++)
                if (sources[i] is not ProjectBarSectionSource and not UnavailableBarSectionSource)
                    sources[i] = new ParentMappedBarSectionSource(sources[i], map);
        return sources;
    }

    /// <summary>
    /// Подобранная продольная арматура стержней, см², по номеру КЭ; у фрагмента этажа — по номерам КЭ фрагмента из
    /// значений их КЭ родителя.
    /// </summary>
    static IReadOnlyDictionary<int, double> BarSelectedAsCm2(FemCheckSchemaData data)
    {
        var byNum = data.IsScad
            ? data.ScadSelected?.Bars.Where(b => b.Value.Envelope?.LongitudinalSum != null)
                  .ToDictionary(b => b.Key, b => b.Value.Envelope!.LongitudinalSum!.Value)
              ?? new Dictionary<int, double>()
            : data.Asp?.Bars.ToDictionary(b => b.Key, b => b.Value.Envelope.LongitudinalSum)
              ?? new Dictionary<int, double>();
        if (data.ParentMap is not { } map || byNum.Count == 0) return byNum;
        var result = new Dictionary<int, double>();
        foreach (var (tag, r) in map.ByTag)
            if (int.TryParse(tag, out int num) && int.TryParse(r.Tag, out int parent) && byNum.TryGetValue(parent, out double v))
                result[num] = v;
        return result;
    }

    /// <summary>
    /// Пластинчатое сечение цели. Если у самой цели оно не задано, берётся у «родственной» цели с теми же КЭ:
    /// у элемента из кБ — сечение группы, в которую входят его КЭ (усилия и сечение обычно заданы на группе
    /// кБ), у группы — сечение конструктивного элемента, которому принадлежат её КЭ.
    /// </summary>
    /// <param name="inheritedFrom">Имя цели, у которой взято сечение; null — сечение собственное или его нет.</param>
    public static int? TargetPlateSectionId(
        IFemCheckable target, FemCheckScope scope, IEnumerable<FemMemberGroup> schemaGroups, out string? inheritedFrom)
    {
        inheritedFrom = null;
        switch (target)
        {
            case FemMember { PlateSectionId: int own }:
                return own;
            case FemMemberGroup { PlateSectionId: int own }:
                return own;

            case FemMember member:
            {
                // Группа с сечением, покрывающая больше всего КЭ элемента: группа КЭ — общими номерами,
                // группа КонЭ, в которую входит сам элемент, — всеми его КЭ.
                var tags = scope.Elements.Select(e => e.Element.ElemTag).ToHashSet(StringComparer.Ordinal);
                var best = schemaGroups
                    .Where(g => g.PlateSectionId != null)
                    .Select(g => (Group: g, Common: g.IsMeshGroup
                        ? FemCheckScope.GroupTags(g).Count(tags.Contains)
                        : g.Tags.Contains(member.ElemTag) ? tags.Count : 0))
                    .Where(x => x.Common > 0)
                    .OrderByDescending(x => x.Common)
                    .FirstOrDefault();
                inheritedFrom = best.Group?.Tag;
                return best.Group?.PlateSectionId;
            }

            case FemMemberGroup:
            {
                var owner = scope.Elements
                    .Where(e => e.Member?.PlateSectionId != null)
                    .GroupBy(e => e.Member!)
                    .OrderByDescending(g => g.Count())
                    .FirstOrDefault()?.Key;
                inheritedFrom = owner?.ElemTag;
                return owner?.PlateSectionId;
            }
        }
        return null;
    }

    /// <summary>Отображаемое имя источника армирования.</summary>
    public static string SourceName(string key) => key switch
    {
        FemCheckRebarSource.Section  => Loc.S("FemCheckSourceSection"),
        FemCheckRebarSource.Assigned => Loc.S("FemCheckSourceAssigned"),
        FemCheckRebarSource.Selected => Loc.S("FemCheckSourceSelected"),
        FemCheckRebarSource.Layout   => Loc.S("FemCheckSourceLayout"),
        _ => key,
    };

    /// <summary>Строка состояния диалога: «Усилия: 412 из 480 КЭ · армирование (заданное): 480 из 480».</summary>
    public static string ReadinessLine(FemCheckReadiness r, bool isPlate)
    {
        var parts = new List<string> { string.Format(Loc.S("FemCheckReadyForces"), r.ElementsWithForces, r.ElementsTotal) };
        foreach (var s in r.Sources)
            parts.Add(isPlate
                ? string.Format(Loc.S("FemCheckReadyRebar"), SourceName(s.Source), s.Ready, r.ElementsTotal)
                : s.Source.Length > 0
                    ? string.Format(Loc.S("FemCheckReadySectionsSource"), SourceName(s.Source), s.Ready, r.ElementsTotal)
                    : string.Format(Loc.S("FemCheckReadySections"), s.Ready, r.ElementsTotal));
        string line = string.Join(" · ", parts);
        return r.BlockingReason == null ? line : line + "\n" + string.Format(Loc.S("FemCheckReadyBlocked"), r.BlockingReason);
    }

    /// <summary>Подробности неполного покрытия для окна подтверждения запуска.</summary>
    public static string ReadinessDetails(FemCheckReadiness r, bool isPlate)
    {
        var sb = new StringBuilder();
        if (r.ElementsWithoutForces.Count > 0)
            sb.AppendLine(string.Format(Loc.S("FemCheckIncompleteNoForces"), r.ElementsWithoutForces.Count,
                FemCheckReadiness.FormatRanges(r.ElementsWithoutForces)));
        foreach (var s in r.Sources.Where(s => s.Ready < r.ElementsTotal))
        {
            string ranges = FemCheckReadiness.FormatRanges(s.NotReady);
            sb.AppendLine(isPlate
                ? string.Format(Loc.S("FemCheckIncompleteNoRebar"), SourceName(s.Source), r.ElementsTotal - s.Ready, ranges)
                : s.Source.Length > 0
                    ? string.Format(Loc.S("FemCheckIncompleteNoSectionSource"), SourceName(s.Source), r.ElementsTotal - s.Ready, ranges)
                    : string.Format(Loc.S("FemCheckIncompleteNoSection"), r.ElementsTotal - s.Ready, ranges));
            foreach (var (reason, count) in s.Reasons)
                sb.AppendLine(string.Format(Loc.S("FemCheckIncompleteReason"), reason, count));
        }
        if (r.RowsOutsideTarget > 0)
            sb.AppendLine(string.Format(Loc.S("FemCheckIncompleteOutside"), r.RowsOutsideTarget));
        return sb.ToString().TrimEnd();
    }
}
