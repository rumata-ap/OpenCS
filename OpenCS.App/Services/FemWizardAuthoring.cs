using System.Globalization;
using CScore;
using CScore.Fem;
using CScore.Fem.Editing;
using CScore.Fem.Wizards;
using CScore.Import;
using CScore.ParametricSteel;
using CScore.Sp16;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>Что мастер создал в проекте помимо схемы (для журнала и отчёта CLI).</summary>
public sealed class FemWizardCreatedItems
{
    /// <summary>Новые сечения.</summary>
    public List<string> Sections { get; } = [];
    /// <summary>Равные существующие сечения, взятые повторно.</summary>
    public List<string> ReusedSections { get; } = [];
    /// <summary>Новые материалы.</summary>
    public List<string> Materials { get; } = [];
}

/// <summary>Итог мастера: схема (null — ошибки полей, ничего не создано), сетка, постановка.</summary>
public sealed record FemWizardResult(FemSchema? Schema, IReadOnlyList<FieldError> Errors, FemSchemaMeshSaveOutcome? Mesh,
    FemAnalysis? Analysis, FemWizardCreatedItems Created)
{
    /// <summary>Схема создана без ошибок полей.</summary>
    public bool Ok => Schema != null && Errors.Count == 0;
}

/// <summary>
/// Служба мастеров схем — одна для окна и консоли: проверка (параметры ядра, имя схемы, ссылки на сечение и классы
/// материалов), сечение роли (проекта, равное существующее или новое), новая родная схема одной командой сессии с
/// проверкой записи, сетка тем же путём, что «Построить сетку», линейная постановка CSfea по всем загружениям.
/// </summary>
/// <summary>Имя нового ЖБ-сечения мастера: общее, «Колонна …» или «Балка …».</summary>
public enum FemWizardSectionNaming { Default, Column, Beam }

public static class FemWizardAuthoring
{
    /// <summary>Тексты ошибок ядра.</summary>
    public static List<FieldError> Localize(IEnumerable<FemWizardIssue> issues) =>
        issues.Select(i => new FieldError(i.Path, string.Format(CultureInfo.CurrentCulture, Loc.S(i.Key), i.Args))).ToList();

    /// <summary>Полная проверка перед созданием: параметры, имя схемы (пусто — будет свободное), сечение.</summary>
    public static List<FieldError> Validate(DatabaseService db, BeamWizardParams p, string? tag, ISteelSortament? sortament,
        string? catalogDirectory = null) =>
        Validate(db, BeamWizardValidator.Validate(p), tag, sortament, catalogDirectory, ("section", p.Section));

    /// <summary>Полная проверка рамы: параметры, имя схемы, сечения колонн и ригелей.</summary>
    public static List<FieldError> Validate(DatabaseService db, FrameWizardParams p, string? tag, ISteelSortament? sortament,
        string? catalogDirectory = null) =>
        Validate(db, FrameWizardValidator.Validate(p), tag, sortament, catalogDirectory, ("columns", p.Columns), ("beams", p.Beams));

    /// <summary>Полная проверка фермы: параметры, имя схемы, сечения поясов и решётки.</summary>
    public static List<FieldError> Validate(DatabaseService db, TrussWizardParams p, string? tag, ISteelSortament? sortament,
        string? catalogDirectory = null) =>
        Validate(db, TrussWizardValidator.Validate(p), tag, sortament, catalogDirectory, ("chords", p.Chords), ("web", p.Web));

    /// <summary>Полная проверка плиты: параметры, имя схемы, сечение пластины (проекта или классы материалов нового).</summary>
    public static List<FieldError> Validate(DatabaseService db, PlateWizardParams p, string? tag, ISteelSortament? sortament,
        string? catalogDirectory = null)
    {
        WithGrids(db, p);
        var e = Validate(db, PlateWizardValidator.Validate(p), tag, sortament, catalogDirectory, ColumnSections(p));
        if (!e.Any(x => x.Path.StartsWith("plate.", StringComparison.Ordinal)))
            e.AddRange(PlateErrors(db, p.Plate, catalogDirectory, "plate"));
        for (int i = 0; i < p.Walls.Count; i++)
        {
            string prefix = $"walls[{i}].plate";
            if (p.Walls[i].Kind == PlateWallKind.Plate && !e.Any(x => x.Path.StartsWith(prefix + ".", StringComparison.Ordinal)))
                e.AddRange(PlateErrors(db, p.Walls[i].Plate, catalogDirectory, prefix));
        }
        return e;
    }

    /// <summary>Сетки осей проекта — в параметры (для групп колонн «сетка»), если окно их ещё не передало.</summary>
    static void WithGrids(DatabaseService db, PlateWizardParams p)
    {
        if (p.Grids.Count == 0 && p.ColumnGroups.Any(g => g.Source == PlateColumnSource.Grid)) p.Grids = db.GetCoordinateGrids(null);
    }

    /// <summary>Сечения групп колонн-стержней: префикс пути и выбор.</summary>
    static (string Prefix, FemWizardSectionChoice Choice)[] ColumnSections(PlateWizardParams p) =>
        [.. p.ColumnGroups.Select((g, i) => (g, i)).Where(x => x.g.Kind == PlateColumnKind.Bar)
            .Select(x => ($"columnGroups[{x.i}].section", x.g.Section)),
         .. p.Beams.Select((g, i) => ($"beams[{i}].section", g.Section))];

    /// <summary>Нужен сортамент: есть стальные колонны или балки.</summary>
    public static bool NeedsSortament(PlateWizardParams p) =>
        p.ColumnGroups.Any(g => g.Kind == PlateColumnKind.Bar && g.Section.Kind == FemWizardSectionKind.SteelCatalog)
        || p.Beams.Any(g => g.Section.Kind == FemWizardSectionKind.SteelCatalog);

    static IEnumerable<FieldError> PlateErrors(DatabaseService db, FemWizardPlateChoice c, string? dir, string prefix)
    {
        if (c.Kind == FemWizardPlateKind.Existing)
        {
            if (FindPlate(db, c.Tag!) == null)
                yield return new($"{prefix}.tag", string.Format(Loc.S("WizardErrPlateSectionMissing"), c.Tag!.Trim()));
            yield break;
        }
        if (Concrete(db, c.Concrete, dir) == null)
            yield return new($"{prefix}.concrete", string.Format(Loc.S("WizardErrConcreteClass"), c.Concrete));
        if (Rebar(db, c.Rebar, dir) == null)
            yield return new($"{prefix}.rebar", string.Format(Loc.S("WizardErrRebarClass"), c.Rebar));
    }

    static PlateSection? FindPlate(DatabaseService db, string tag) =>
        db.PlateSections.FirstOrDefault(s => string.Equals(s.Tag.Trim(), tag.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// Id сечения пластины (параметры проверены <see cref="Validate(DatabaseService, PlateWizardParams, string?, ISteelSortament?, string?)"/>):
    /// проекта по имени; новое — равное существующее (толщина, бетон, арматура, без слоёв, не «своё» для области) или новое
    /// «Плита 200 B25» (толщина в мм и бетон; дерево само добавляет «h=…») без слоёв армирования (упругая плита; армирование — потом в свойствах плиты).
    /// </summary>
    /// <param name="tagKey">Ключ строки имени нового сечения: «Плита 200 B25» или для стен — «Стена 200 B25».</param>
    public static int ResolvePlateSection(DatabaseService db, FemWizardPlateChoice c, string? catalogDirectory,
        FemWizardCreatedItems created, string tagKey = "WizardPlateSectionTag")
    {
        if (c.Kind == FemWizardPlateKind.Existing) return FindPlate(db, c.Tag!)!.Id;
        var concrete = Ensure(db, Concrete(db, c.Concrete, catalogDirectory)!, created);
        var rebar = Ensure(db, Rebar(db, c.Rebar, catalogDirectory)!, created);
        // стены и плиты сечений не делят (армирование у них разное): стена берёт только «Стена …», плита — не «Стена …»
        string wallPrefix = WallPrefix();
        bool wall = tagKey == "WizardWallSectionTag";
        foreach (var s in db.PlateSections)
            if (Math.Abs(s.H - c.H) < 1e-9 && s.ConcreteMaterialId == concrete.Id && s.RebarMaterialId == rebar.Id
                && s.RebarLayers.Count == 0 && s.GeneratedForRegionId == null
                && s.Tag.TrimStart().StartsWith(wallPrefix, StringComparison.CurrentCultureIgnoreCase) == wall)
            {
                if (!created.Sections.Contains(s.Tag)) created.ReusedSections.Add(s.Tag);
                return s.Id;
            }
        string tag = string.Format(CultureInfo.CurrentCulture, Loc.S(tagKey),
            (c.H * 1000).ToString("0.#", CultureInfo.CurrentCulture), concrete.Tag);
        var section = new PlateSection
        {
            Num = db.PlateSections.Select(s => s.Num).DefaultIfEmpty(0).Max() + 1, Tag = FreePlateTag(db, tag), H = c.H,
            ConcreteMaterialId = concrete.Id, RebarMaterialId = rebar.Id,
        };
        db.SavePlateSection(section);
        created.Sections.Add(section.Tag);
        return section.Id;
    }

    /// <summary>Начало имени сечения стены мастера («Стена »): текст строки до первого аргумента.</summary>
    static string WallPrefix()
    {
        string s = Loc.S("WizardWallSectionTag");
        int i = s.IndexOf('{');
        return i > 0 ? s[..i] : s;
    }

    static string FreePlateTag(DatabaseService db, string tag)
    {
        bool Taken(string t) => db.PlateSections.Any(s => string.Equals(s.Tag.Trim(), t, StringComparison.CurrentCultureIgnoreCase));
        if (!Taken(tag)) return tag;
        for (int n = 2; ; n++)
            if (!Taken($"{tag} ({n})")) return $"{tag} ({n})";
    }

    /// <summary>Ошибки ядра + имя схемы + ссылки сечений ролей (сечение роли с ошибками ядра в проекте не ищется).</summary>
    static List<FieldError> Validate(DatabaseService db, IEnumerable<FemWizardIssue> issues, string? tag, ISteelSortament? sortament,
        string? dir, params (string Prefix, FemWizardSectionChoice Choice)[] sections)
    {
        var e = Localize(issues);
        if (!string.IsNullOrWhiteSpace(tag) && FemSchemaAuthoring.TagError(db, tag) is { } te) e.Add(new("tag", te));
        foreach (var (prefix, choice) in sections)
            if (!e.Any(x => x.Path.StartsWith(prefix + ".", StringComparison.Ordinal)))
                e.AddRange(SectionErrors(db, choice, prefix, sortament, dir));
        return e;
    }

    static IEnumerable<FieldError> SectionErrors(DatabaseService db, FemWizardSectionChoice c, string prefix, ISteelSortament? sortament,
        string? dir)
    {
        switch (c.Kind)
        {
            case FemWizardSectionKind.Existing:
                if (FindSection(db, c.Tag!) == null)
                    yield return new($"{prefix}.tag", string.Format(Loc.S("WizardErrSectionMissing"), c.Tag!.Trim()));
                break;
            case FemWizardSectionKind.RcRectangle or FemWizardSectionKind.RcCircle:
                if (Concrete(db, c.Concrete, dir) == null)
                    yield return new($"{prefix}.concrete", string.Format(Loc.S("WizardErrConcreteClass"), c.Concrete));
                if (Rebar(db, c.Rebar, dir) == null)
                    yield return new($"{prefix}.rebar", string.Format(Loc.S("WizardErrRebarClass"), c.Rebar));
                break;
            case FemWizardSectionKind.SteelCatalog:
                if (sortament == null)
                {
                    yield return new($"{prefix}.profile", Loc.S("WizardErrSortamentMissing"));
                    break;
                }
                var found = SteelCatalogSearch.Find(sortament, c.Profile!, c.Standard);
                if (found.Ambiguous.Count > 0)
                    yield return new($"{prefix}.profile",
                        string.Format(Loc.S("WizardErrProfileAmbiguous"), c.Profile, string.Join("; ", found.Ambiguous)));
                else if (found.Entry is not { } entry)
                    yield return new($"{prefix}.profile", string.Format(Loc.S("WizardErrProfileNotFound"), c.Profile));
                else if (Steel(entry, c.Steel, dir) == null)
                    yield return new($"{prefix}.steel", string.Format(Loc.S("WizardErrSteelMark"), c.Steel,
                        (Math.Max(entry.Tf, entry.Tw) * 1000).ToString("0.#", CultureInfo.CurrentCulture)));
                break;
        }
    }

    static CrossSection? FindSection(DatabaseService db, string tag) =>
        db.CrossSections.FirstOrDefault(s => string.Equals(s.Tag.Trim(), tag.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Бетон проекта по классу либо новый из справочника (ещё не записан); null — класса нет.</summary>
    static Material? Concrete(DatabaseService db, string cls, string? dir) =>
        MaterialCatalog.FindByClass(db.Materials, cls, concrete: true) ?? MaterialCatalog.CreateHeavyConcrete(cls, dir);

    static Material? Rebar(DatabaseService db, string cls, string? dir) =>
        MaterialCatalog.FindByClass(db.Materials, cls, concrete: false) ?? MaterialCatalog.CreateRebar(cls, dir);

    static Material? Steel(SteelCatalogEntry entry, string mark, string? dir) =>
        MaterialCatalog.CreateStructuralSteel(mark, Math.Max(entry.Tf, entry.Tw), entry.Fabrication == SteelFabrication.Rolled, dir);

    /// <summary>Материал в проекте: новый (Id = 0) записывается и отмечается в <paramref name="created"/>.</summary>
    static Material Ensure(DatabaseService db, Material m, FemWizardCreatedItems created)
    {
        if (m.Id != 0) return m;
        db.AddMaterial(m);
        created.Materials.Add(m.Tag);
        return m;
    }

    /// <summary>Id сечения роли (параметры уже проверены <see cref="Validate"/>).</summary>
    /// <param name="naming">Имя нового ЖБ-сечения: колонна — «Колонна 400×400 B25» / «Колонна Ø400 B25», балка — «Балка 300×600 B25».</param>
    public static int ResolveSection(DatabaseService db, FemWizardSectionChoice c, ISteelSortament? sortament,
        string? catalogDirectory, FemWizardCreatedItems created, FemWizardSectionNaming naming = FemWizardSectionNaming.Default)
    {
        bool column = naming == FemWizardSectionNaming.Column;
        switch (c.Kind)
        {
            case FemWizardSectionKind.Existing:
                return FindSection(db, c.Tag!)!.Id;
            case FemWizardSectionKind.RcCircle:
            {
                var concrete = Ensure(db, Concrete(db, c.Concrete, catalogDirectory)!, created);
                var rebar = Ensure(db, Rebar(db, c.Rebar, catalogDirectory)!, created);
                double dMm = Math.Round(c.D * 1000, 1);
                var rc = new ParametricRcSectionProjectService(db);
                foreach (var s in db.CrossSections)
                    if (rc.TryGetDefinition(s, out var d) && d.Shape == CScore.ParametricRc.ParametricRcShape.Circle
                        && Math.Round(d.WidthM * 1000, 1) == dMm && d.ConcreteMaterialId == concrete.Id && d.LongitudinalMaterialId == rebar.Id
                        && d.UpperRebar is not { Enabled: true } && d.LowerRebar is not { Enabled: true }
                        && d.PolarRebar == CircleBars(dMm / 1000) && d.ExtraBars.Count == 0 && d.StirrupCuts.Count == 0)
                    {
                        if (!created.Sections.Contains(s.Tag)) created.ReusedSections.Add(s.Tag);
                        return s.Id;
                    }
                string mm = dMm.ToString("0.#", CultureInfo.CurrentCulture);
                string tag = column ? string.Format(CultureInfo.CurrentCulture, Loc.S("WizardColumnSectionTagCircle"), mm, concrete.Tag)
                    : string.Format(CultureInfo.CurrentCulture, Loc.S("WizardRcCircleSectionTag"), mm, concrete.Tag);
                var definition = CScore.ParametricRc.ParametricRcSectionDefinition.Circle(dMm / 1000) with
                {
                    Tag = FreeSectionTag(db, tag), ConcreteMaterialId = concrete.Id, LongitudinalMaterialId = rebar.Id,
                    PolarRebar = CircleBars(dMm / 1000),
                };
                var section = new CrossSection { Num = NextNum(db), Tag = definition.Tag };
                var result = rc.GenerateAndSave(section, definition);
                if (result.Diagnostics.Count != 0)
                    throw new InvalidOperationException(string.Format(Loc.S("WizardErrSectionBuild"), string.Join("; ", result.Diagnostics)));
                created.Sections.Add(section.Tag);
                return section.Id;
            }
            case FemWizardSectionKind.RcRectangle:
            {
                var concrete = Ensure(db, Concrete(db, c.Concrete, catalogDirectory)!, created);
                var rebar = Ensure(db, Rebar(db, c.Rebar, catalogDirectory)!, created);
                var profile = new ImportedBarProfile(0, ImportedBarMaterial.Concrete, ImportedBarShape.Rectangle, c.B, c.H, "");
                var key = RcSectionBuilder.Key(profile, concrete.Id, rebar.Id);
                var rc = new ParametricRcSectionProjectService(db);
                foreach (var s in db.CrossSections)
                    if (rc.TryGetDefinition(s, out var d) && RcSectionBuilder.Matches(d, key))
                    {
                        if (!created.Sections.Contains(s.Tag)) created.ReusedSections.Add(s.Tag);
                        return s.Id;
                    }
                var (definition, reason) = RcSectionBuilder.Build(profile, concrete.Id, rebar.Id, $"{concrete.Tag} {rebar.Tag}");
                if (definition == null) throw new InvalidOperationException(string.Format(Loc.S("WizardErrSectionBuild"), reason));
                if (naming != FemWizardSectionNaming.Default)
                    definition = definition with
                    {
                        Tag = string.Format(CultureInfo.CurrentCulture, Loc.S(column ? "WizardColumnSectionTag" : "WizardBeamSectionTag"),
                            key.WidthMm.ToString("0.#", CultureInfo.CurrentCulture), key.HeightMm.ToString("0.#", CultureInfo.CurrentCulture), concrete.Tag),
                    };
                definition = definition with { Tag = FreeSectionTag(db, definition.Tag) };
                var section = new CrossSection { Num = NextNum(db), Tag = definition.Tag };
                var result = rc.GenerateAndSave(section, definition);
                if (result.Diagnostics.Count != 0)
                    throw new InvalidOperationException(string.Format(Loc.S("WizardErrSectionBuild"), string.Join("; ", result.Diagnostics)));
                created.Sections.Add(section.Tag);
                return section.Id;
            }
            default:
            {
                var entry = SteelCatalogSearch.Find(sortament!, c.Profile!, c.Standard).Entry!;
                var candidate = Steel(entry, c.Steel, catalogDirectory)!;
                var steel = MaterialCatalog.FindSameSteel(db.Materials, candidate) ?? Ensure(db, candidate, created);
                var steelService = new ParametricSteelSectionProjectService(db);
                foreach (var s in db.CrossSections)
                    if (steelService.TryGetDefinition(s, out var d) && d.MaterialId == steel.Id
                        && d.Catalog is { } cat && cat.Name == entry.Name && cat.Standard == entry.Standard)
                    {
                        if (!created.Sections.Contains(s.Tag)) created.ReusedSections.Add(s.Tag);
                        return s.Id;
                    }
                var section = new CrossSection { Num = NextNum(db) };
                var result = steelService.GenerateAndSave(section,
                    entry.ToDefinition() with { MaterialId = steel.Id, Tag = FreeSectionTag(db, entry.Name) });
                if (result.Diagnostics.Count != 0)
                    throw new InvalidOperationException(string.Format(Loc.S("WizardErrSectionBuild"), string.Join("; ", result.Diagnostics)));
                created.Sections.Add(section.Tag);
                return section.Id;
            }
        }
    }

    /// <summary>Круглое сечение без арматуры генератор не строит: конструктивные 8Ø16, ось в 50 мм от грани.</summary>
    static CScore.ParametricRc.ParametricPolarRebar CircleBars(double d) => new(8, 0.016, d / 2 - 0.05);

    static int NextNum(DatabaseService db) => db.CrossSections.Select(s => s.Num).DefaultIfEmpty(0).Max() + 1;

    static string FreeSectionTag(DatabaseService db, string tag)
    {
        bool Taken(string t) => db.CrossSections.Any(s => string.Equals(s.Tag.Trim(), t, StringComparison.CurrentCultureIgnoreCase));
        if (!Taken(tag)) return tag;
        for (int n = 2; ; n++)
            if (!Taken($"{tag} ({n})")) return $"{tag} ({n})";
    }

    /// <summary>
    /// Новая родная схема с составом модели (одна команда сессии, проверка записи как у редактора) и шагом сетки
    /// стержней модели. Отказ проверки — схема удаляется, <see cref="InvalidOperationException"/> с текстом.
    /// </summary>
    public static FemSchema CreateSchema(DatabaseService db, FemWizardModel model, IReadOnlyDictionary<string, int> sectionIdsByRole,
        string? tag, IReadOnlyDictionary<string, int>? plateSectionIdsByRole = null)
    {
        var schema = FemSchemaAuthoring.CreateNew(db, tag);
        schema.MeshBarStepM = model.MeshBarStepM;
        schema.MeshPlateStepM = model.MeshPlateStepM;
        db.UpdateFemSchemaMeshSteps(schema);
        // Областей нет в сессии: пишутся сразу (удаление схемы при отказе убирает их вместе с ней).
        var regionIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var region in model.Regions) regionIds[region.Tag] = db.AddPlanarRegion(region, schema.Id);
        var session = new FemSchemaEditSession(schema);
        session.Execute(new ApplyWizardModelCommand(model, sectionIdsByRole, plateSectionIdsByRole, regionIds));
        if (!FemSchemaAuthoring.Save(db, session, out var diagnostics))
        {
            db.DeleteFemSchema(schema);
            throw new InvalidOperationException(string.Join("; ", diagnostics.Where(d => d.IsError).Select(d => d.Message)));
        }
        if (model.Fields.Count > 0)
        {
            // загружение поля: Id модели → Id БД по имени (порядок и имена загружений модели сохраняются)
            var byTag = db.GetFemLoadCases(schema.Id).GroupBy(c => c.Tag, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
            var tagOf = model.LoadCases.ToDictionary(c => c.Id, c => c.Tag);
            foreach (var f in model.Fields)
            {
                f.Id = 0;
                f.SchemaId = schema.Id;
                f.Definition.LoadCaseId = f.Definition.LoadCaseId is int id && tagOf.TryGetValue(id, out var t)
                    && byTag.TryGetValue(t, out int dbId) ? dbId : null;
                db.SaveFemField(f);
            }
        }
        return schema;
    }

    /// <summary>Линейная постановка CSfea по всем загружениям схемы (кроме несовершенств), имя — свободное «Линейный».</summary>
    public static FemAnalysis CreateLinearAnalysis(DatabaseService db, FemSchema schema)
    {
        var cases = db.GetFemLoadCases(schema.Id).Where(lc => !FemSp20Types.IsImperfection(lc)).ToList();
        var p = new FemAnalysisParams
        {
            CalcType = CalcType.N,
            Stages = cases.Select(lc => new FemAnalysisStage
            {
                Tag = lc.Tag, LoadExpressionJson = FemAnalysisAuthoring.SingleCase(lc.Id), LoadFactorStep = 1.0, MaxLoadFactor = 1.0,
            }).ToList(),
        };
        var a = new FemAnalysis
        {
            SchemaId = schema.Id, Tag = FemAnalysisAuthoring.FreeTag(schema, Loc.S("WizardAnalysisTag")),
            Kind = FemCsfeaRunner.LinearAnalysisKind, ParamsJson = p.ToJson(),
            LoadExpressionJson = p.Stages.Count > 0 ? p.Stages[0].LoadExpressionJson : "{}",
        };
        var errors = FemAnalysisAuthoring.Validate(schema, a);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors.Select(e => e.Message)));
        db.SaveFemAnalysis(a);
        return a;
    }

    /// <summary>
    /// Мастер балки целиком: проверка → сечение → модель → схема → сетка → (по флажку) постановка. Ошибки полей —
    /// ничего не создаётся. Сбой сетки не отменяет схему (диагностика — в <see cref="FemWizardResult.Mesh"/> и журнале).
    /// </summary>
    public static Task<FemWizardResult> CreateBeamAsync(IProjectContext app, BeamWizardParams p, string? tag,
        bool withAnalysis, ISteelSortament? sortament, CancellationToken ct, string? catalogDirectory = null) =>
        CreateCoreAsync(app, Validate(app.Db, p, tag, sortament, catalogDirectory), () => BeamWizard.Generate(p),
            [(BeamWizard.RoleBeam, p.Section)], tag, withAnalysis, sortament, catalogDirectory, ct, ("beam", FemWizardJson.Write(p)));

    /// <summary>Мастер рамы целиком — как <see cref="CreateBeamAsync"/>; сечения колонн и ригелей (одинаковый выбор —
    /// одно сечение).</summary>
    public static Task<FemWizardResult> CreateFrameAsync(IProjectContext app, FrameWizardParams p, string? tag,
        bool withAnalysis, ISteelSortament? sortament, CancellationToken ct, string? catalogDirectory = null) =>
        CreateCoreAsync(app, Validate(app.Db, p, tag, sortament, catalogDirectory), () => FrameWizard.Generate(p),
            [(FrameWizard.RoleColumn, p.Columns), (FrameWizard.RoleBeam, p.Beams)], tag, withAnalysis, sortament, catalogDirectory, ct,
            ("frame", FemWizardJson.Write(p)));

    /// <summary>Мастер фермы целиком — как <see cref="CreateBeamAsync"/>; сечения поясов и решётки (одинаковый выбор —
    /// одно сечение).</summary>
    public static Task<FemWizardResult> CreateTrussAsync(IProjectContext app, TrussWizardParams p, string? tag,
        bool withAnalysis, ISteelSortament? sortament, CancellationToken ct, string? catalogDirectory = null) =>
        CreateCoreAsync(app, Validate(app.Db, p, tag, sortament, catalogDirectory), () => TrussWizard.Generate(p),
            [(TrussWizard.RoleChord, p.Chords), (TrussWizard.RoleWeb, p.Web)], tag, withAnalysis, sortament, catalogDirectory, ct,
            ("truss", FemWizardJson.Write(p)));

    /// <summary>Мастер плиты целиком — как <see cref="CreateBeamAsync"/>; сечение пластины проекта или новое; сетка —
    /// Gmsh по настройкам проекта.</summary>
    public static Task<FemWizardResult> CreatePlateAsync(IProjectContext app, PlateWizardParams p, string? tag,
        bool withAnalysis, ISteelSortament? sortament, CancellationToken ct, string? catalogDirectory = null) =>
        CreateCoreAsync(app, Validate(app.Db, p, tag, sortament, catalogDirectory), () =>
            {
                foreach (var note in Localize(PlateWizard.Notes(p))) app.LogService.Warning(note.Message);
                return PlateWizard.Generate(p);
            },
            [.. p.ColumnGroups.Select((g, i) => (g, i)).Where(x => x.g.Kind == PlateColumnKind.Bar)
                .Select(x => (PlateWizard.ColumnRole(x.i), x.g.Section)),
             .. p.Beams.Select((g, i) => (PlateWizard.BeamRole(i), g.Section))],
            tag, withAnalysis, sortament, catalogDirectory, ct, ("plate", FemWizardJson.Write(p)),
            [(PlateWizard.RolePlate, p.Plate),
             .. p.Walls.Select((g, i) => (g, i)).Where(x => x.g.Kind == PlateWallKind.Plate).Select(x => (PlateWizard.WallRole(x.i), x.g.Plate))],
            naming: role => role.StartsWith("column", StringComparison.Ordinal) ? FemWizardSectionNaming.Column
                : role.StartsWith("beam", StringComparison.Ordinal) ? FemWizardSectionNaming.Beam : FemWizardSectionNaming.Default,
            plateTagKey: role => role.StartsWith("wall", StringComparison.Ordinal) ? "WizardWallSectionTag" : "WizardPlateSectionTag");

    /// <summary>
    /// «Пересоздать схему»: новая схема по параметрам под временным свободным именем; при успехе старая удаляется (с сеткой,
    /// расчётами и результатами), новая получает её имя. Ошибки полей или отказ удаления (субмодели) — старая не трогается
    /// (во втором случае новая удаляется, текст отказа — в ошибках итога).
    /// </summary>
    public static async Task<FemWizardResult> RecreateAsync(IProjectContext app, FemSchema old, Func<string?, Task<FemWizardResult>> create)
    {
        string oldTag = old.Tag;
        var impact = FemSchemaAuthoring.DeleteImpact(app.Db, old);
        if (impact.Blocked)
            return new(null, [new FieldError("tag", FemSchemaAuthoring.BlockedText(old, impact))], null, null, new());
        var r = await create(FemSchemaAuthoring.FreeTag(app.Db, string.Format(Loc.S("WizardRecreateTempTag"), oldTag)));
        if (!r.Ok) return r;
        app.Db.DeleteFemSchema(old);
        if (FemSchemaAuthoring.Rename(app.Db, r.Schema!, oldTag) is { } err) app.LogService.Warning(err);
        app.LogService.Info(string.Format(Loc.S("WizardSchemaRecreated"), oldTag));
        return r;
    }

    /// <summary>Общий конвейер мастеров: ошибки полей — ничего не создаётся; иначе сечения ролей по порядку → модель →
    /// схема → сетка → (по флажку) постановка.</summary>
    static async Task<FemWizardResult> CreateCoreAsync(IProjectContext app, List<FieldError> errors, Func<FemWizardModel> generate,
        IReadOnlyList<(string Role, FemWizardSectionChoice Choice)> roles, string? tag, bool withAnalysis, ISteelSortament? sortament,
        string? catalogDirectory, CancellationToken ct, (string Kind, string Json) wizard,
        IReadOnlyList<(string Role, FemWizardPlateChoice Choice)>? plateRoles = null, Func<string, FemWizardSectionNaming>? naming = null,
        Func<string, string>? plateTagKey = null)
    {
        var created = new FemWizardCreatedItems();
        if (errors.Count > 0) return new(null, errors, null, null, created);

        var model = generate();
        var sectionIds = new Dictionary<string, int>();
        foreach (var (role, choice) in roles)
            sectionIds[role] = ResolveSection(app.Db, choice, sortament, catalogDirectory, created,
                naming?.Invoke(role) ?? FemWizardSectionNaming.Default);
        var plateIds = new Dictionary<string, int>();
        foreach (var (role, choice) in plateRoles ?? [])
            plateIds[role] = ResolvePlateSection(app.Db, choice, catalogDirectory, created, plateTagKey?.Invoke(role) ?? "WizardPlateSectionTag");
        var schema = CreateSchema(app.Db, model, sectionIds, tag, plateIds);
        schema.WizardKind = wizard.Kind;
        schema.WizardParamsJson = wizard.Json;
        app.Db.UpdateFemSchemaWizard(schema);
        app.LogService.Info(string.Format(Loc.S("WizardSchemaCreated"), schema.Tag, model.Nodes.Count, model.Members.Count,
            model.LoadCases.Count));

        var mesh = await new FemSchemaMeshService(app.Db, app.GmshSettings).BuildAndSaveAsync(schema, app.LogService, ct);
        foreach (var d in mesh.Result.Diagnostics)
            if (d.IsError) app.LogService.Error($"{schema.Tag}: {d.Message}"); else app.LogService.Warning($"{schema.Tag}: {d.Message}");
        var analysis = withAnalysis ? CreateLinearAnalysis(app.Db, schema) : null;
        return new(schema, [], mesh, analysis, created);
    }
}
