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
public static class FemWizardAuthoring
{
    /// <summary>Тексты ошибок ядра.</summary>
    public static List<FieldError> Localize(IEnumerable<FemWizardIssue> issues) =>
        issues.Select(i => new FieldError(i.Path, string.Format(CultureInfo.CurrentCulture, Loc.S(i.Key), i.Args))).ToList();

    /// <summary>Полная проверка перед созданием: параметры, имя схемы (пусто — будет свободное), сечение.</summary>
    public static List<FieldError> Validate(DatabaseService db, BeamWizardParams p, string? tag, ISteelSortament? sortament,
        string? catalogDirectory = null)
    {
        var e = Localize(BeamWizardValidator.Validate(p));
        if (!string.IsNullOrWhiteSpace(tag) && FemSchemaAuthoring.TagError(db, tag) is { } te) e.Add(new("tag", te));
        if (!e.Any(x => x.Path.StartsWith("section.", StringComparison.Ordinal)))
            e.AddRange(SectionErrors(db, p.Section, sortament, catalogDirectory));
        return e;
    }

    static IEnumerable<FieldError> SectionErrors(DatabaseService db, FemWizardSectionChoice c, ISteelSortament? sortament, string? dir)
    {
        switch (c.Kind)
        {
            case FemWizardSectionKind.Existing:
                if (FindSection(db, c.Tag!) == null)
                    yield return new("section.tag", string.Format(Loc.S("WizardErrSectionMissing"), c.Tag!.Trim()));
                break;
            case FemWizardSectionKind.RcRectangle:
                if (Concrete(db, c.Concrete, dir) == null)
                    yield return new("section.concrete", string.Format(Loc.S("WizardErrConcreteClass"), c.Concrete));
                if (Rebar(db, c.Rebar, dir) == null)
                    yield return new("section.rebar", string.Format(Loc.S("WizardErrRebarClass"), c.Rebar));
                break;
            case FemWizardSectionKind.SteelCatalog:
                if (sortament == null)
                {
                    yield return new("section.profile", Loc.S("WizardErrSortamentMissing"));
                    break;
                }
                var found = SteelCatalogSearch.Find(sortament, c.Profile!, c.Standard);
                if (found.Ambiguous.Count > 0)
                    yield return new("section.profile",
                        string.Format(Loc.S("WizardErrProfileAmbiguous"), c.Profile, string.Join("; ", found.Ambiguous)));
                else if (found.Entry is not { } entry)
                    yield return new("section.profile", string.Format(Loc.S("WizardErrProfileNotFound"), c.Profile));
                else if (Steel(entry, c.Steel, dir) == null)
                    yield return new("section.steel", string.Format(Loc.S("WizardErrSteelMark"), c.Steel,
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
    public static int ResolveSection(DatabaseService db, FemWizardSectionChoice c, ISteelSortament? sortament,
        string? catalogDirectory, FemWizardCreatedItems created)
    {
        switch (c.Kind)
        {
            case FemWizardSectionKind.Existing:
                return FindSection(db, c.Tag!)!.Id;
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
                        created.ReusedSections.Add(s.Tag);
                        return s.Id;
                    }
                var (definition, reason) = RcSectionBuilder.Build(profile, concrete.Id, rebar.Id, $"{concrete.Tag} {rebar.Tag}");
                if (definition == null) throw new InvalidOperationException(string.Format(Loc.S("WizardErrSectionBuild"), reason));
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
                        created.ReusedSections.Add(s.Tag);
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
        string? tag)
    {
        var schema = FemSchemaAuthoring.CreateNew(db, tag);
        schema.MeshBarStepM = model.MeshBarStepM;
        db.UpdateFemSchemaMeshSteps(schema);
        var session = new FemSchemaEditSession(schema);
        session.Execute(new ApplyWizardModelCommand(model, sectionIdsByRole));
        if (!FemSchemaAuthoring.Save(db, session, out var diagnostics))
        {
            db.DeleteFemSchema(schema);
            throw new InvalidOperationException(string.Join("; ", diagnostics.Where(d => d.IsError).Select(d => d.Message)));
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
    public static async Task<FemWizardResult> CreateBeamAsync(IProjectContext app, BeamWizardParams p, string? tag,
        bool withAnalysis, ISteelSortament? sortament, CancellationToken ct, string? catalogDirectory = null)
    {
        var created = new FemWizardCreatedItems();
        var errors = Validate(app.Db, p, tag, sortament, catalogDirectory);
        if (errors.Count > 0) return new(null, errors, null, null, created);

        var model = BeamWizard.Generate(p);
        int sectionId = ResolveSection(app.Db, p.Section, sortament, catalogDirectory, created);
        var schema = CreateSchema(app.Db, model, new Dictionary<string, int> { [BeamWizard.RoleBeam] = sectionId }, tag);
        app.LogService.Info(string.Format(Loc.S("WizardSchemaCreated"), schema.Tag, model.Nodes.Count, model.Members.Count,
            model.LoadCases.Count));

        var mesh = await new FemSchemaMeshService(app.Db, app.GmshSettings).BuildAndSaveAsync(schema, app.LogService, ct);
        foreach (var d in mesh.Result.Diagnostics)
            if (d.IsError) app.LogService.Error($"{schema.Tag}: {d.Message}"); else app.LogService.Warning($"{schema.Tag}: {d.Message}");
        var analysis = withAnalysis ? CreateLinearAnalysis(app.Db, schema) : null;
        return new(schema, [], mesh, analysis, created);
    }
}
