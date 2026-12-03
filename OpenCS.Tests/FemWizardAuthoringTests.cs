using CScore.Fem;
using CScore.Fem.Wizards;
using CScore.ParametricSteel;
using CScore.Sp16;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Служба мастеров схем (срез 1а): схема, сечения проекта, сетка и линейная постановка; ошибки — по полям.</summary>
[Collection("Loc language")]
public sealed class FemWizardAuthoringTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"opencs_wizard_{Guid.NewGuid():N}.db");

    public FemWizardAuthoringTests() => Loc.SetLanguage("ru-RU");
    public void Dispose()
    {
        Loc.SetLanguage(null);
        TestProjectDb.Delete(_path);
    }

    HeadlessProjectContext Open()
    {
        TestProjectDb.Create(_path);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return HeadlessProjectContext.Open(_path, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
    }

    sealed class OneProfile : ISteelSortament
    {
        static readonly SteelCatalogSubtype S = new(18, "Двутавры", "Двутавр по ГОСТ Р 57837-2017");
        public static readonly SteelCatalogEntry Entry = new("Двутавры", S.Name, 18, 7, "30Б1", SteelProfileKind.IBeam,
            SteelFabrication.Rolled, 0.296, 0.14, 0.0058, 0.0085, 0.015, 0, 0, 41.92, 6328, 390);
        public IReadOnlyList<SteelCatalogSubtype> GetSteelCatalogSubtypes(SteelProfileKind kind, SteelFabrication fabrication) =>
            kind == SteelProfileKind.IBeam && fabrication == SteelFabrication.Rolled ? [S] : [];
        public IReadOnlyList<SteelCatalogProfileItem> GetSteelCatalogProfiles(int subtypeId) =>
            subtypeId == S.Id ? [new(Entry.Id, Entry.Name)] : [];
        public SteelCatalogEntry? GetSteelCatalogEntry(int subtypeId, int profileId) =>
            subtypeId == S.Id && profileId == Entry.Id ? Entry : null;
    }

    static string Text(FemWizardResult r) => string.Join("; ", r.Errors.Select(e => $"{e.Path}: {e.Message}"));

    [Fact]
    public async Task Defaults_CreateSchemaMeshAndLinearAnalysis_ThatRuns()
    {
        using var ctx = Open();
        var r = await FemWizardAuthoring.CreateBeamAsync(ctx, FemWizardDefaults.Beam(), "Балка", withAnalysis: true,
            sortament: null, CancellationToken.None);

        Assert.True(r.Ok, Text(r));
        var schema = r.Schema!;
        Assert.Equal("Балка", schema.Tag);
        Assert.Equal(2, ctx.Db.GetFemNodes(schema.Id).Count);
        var member = Assert.Single(ctx.Db.GetFemMembers(schema.Id));
        var section = ctx.Db.CrossSections.Single(s => s.Id == member.CrossSectionId);
        Assert.Contains("300×600", section.Tag);
        Assert.Equal(2, ctx.Db.GetFemLoadCases(schema.Id).Count);
        Assert.Single(ctx.Db.GetFemMemberLoads(schema.Id));
        Assert.True(ctx.Db.GetFemMeshElements(schema.Id).Count >= 12); // 6 м / 0,5 м
        Assert.Equal(0.5, ctx.Db.GetFemSchemaMeshSteps(schema.Id).Bar);

        var a = r.Analysis!;
        Assert.Equal(FemCsfeaRunner.LinearAnalysisKind, a.Kind);
        Assert.Equal(2, FemAnalysisParams.Parse(a.ParamsJson).Stages.Count);
        var done = await FemAnalysisExecutor.RunAndSaveAsync(ctx, a);
        Assert.NotNull(done);
        Assert.Equal("ok", done!.Status);
    }

    [Fact]
    public async Task SecondCreate_ReusesEqualRcSection_AndFreeTag()
    {
        using var ctx = Open();
        var p = FemWizardDefaults.Beam();
        var r1 = await FemWizardAuthoring.CreateBeamAsync(ctx, p, null, false, null, CancellationToken.None);
        int sections = ctx.Db.CrossSections.Count;
        var r2 = await FemWizardAuthoring.CreateBeamAsync(ctx, p, null, false, null, CancellationToken.None);
        Assert.True(r1.Ok && r2.Ok, Text(r1) + Text(r2));
        Assert.Equal(sections, ctx.Db.CrossSections.Count);
        Assert.Single(r2.Created.ReusedSections);
        Assert.NotEqual(r1.Schema!.Tag, r2.Schema!.Tag);
        Assert.Null(r2.Analysis);
    }

    [Fact]
    public async Task ExistingSection_ByTag_AndMissingTagIsFieldError()
    {
        using var ctx = Open();
        var first = ctx.Db.CrossSections[0];
        var p = FemWizardDefaults.Beam();
        p.Section = new() { Kind = FemWizardSectionKind.Existing, Tag = first.Tag };
        var r = await FemWizardAuthoring.CreateBeamAsync(ctx, p, null, false, null, CancellationToken.None);
        Assert.True(r.Ok, Text(r));
        Assert.Equal(first.Id, ctx.Db.GetFemMembers(r.Schema!.Id)[0].CrossSectionId);

        p.Section.Tag = "Нет такого";
        int schemas = ctx.Db.FemSchemas.Count;
        var bad = await FemWizardAuthoring.CreateBeamAsync(ctx, p, null, false, null, CancellationToken.None);
        Assert.False(bad.Ok);
        Assert.Contains(bad.Errors, e => e.Path == "section.tag");
        Assert.Equal(schemas, ctx.Db.FemSchemas.Count); // ничего не создано
    }

    [Fact]
    public void DuplicateSchemaTag_AndMechanism_AreFieldErrors()
    {
        using var ctx = Open();
        FemSchemaAuthoring.CreateNew(ctx.Db, "Занято");
        var p = FemWizardDefaults.Beam();
        p.Spatial = true;
        p.Supports = [BeamSupportPresets.Tz, BeamSupportPresets.Tz];
        var errors = FemWizardAuthoring.Validate(ctx.Db, p, "Занято", null);
        Assert.Contains(errors, e => e.Path == "tag");
        Assert.Contains(errors, e => e.Path == "supports" && e.Message.Contains("X"));
    }

    [Fact]
    public async Task SteelFromCatalog_CreatesMaterialAndSection()
    {
        using var ctx = Open();
        var p = FemWizardDefaults.Beam();
        p.Section = new() { Kind = FemWizardSectionKind.SteelCatalog, Profile = "30Б1", Steel = "С255" };
        var r = await FemWizardAuthoring.CreateBeamAsync(ctx, p, null, false, new OneProfile(), CancellationToken.None);
        Assert.True(r.Ok, Text(r));
        var section = ctx.Db.CrossSections.Single(s => s.Id == ctx.Db.GetFemMembers(r.Schema!.Id)[0].CrossSectionId);
        Assert.Equal("30Б1", section.Tag);
        Assert.Contains(r.Created.Materials, m => m.StartsWith("С255"));

        p.Section.Profile = "99Б9";
        Assert.Contains(FemWizardAuthoring.Validate(ctx.Db, p, null, new OneProfile()), e => e.Path == "section.profile");
    }

    static ProfileDB Sortament()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenCS.sln"))) dir = dir.Parent;
        return new ProfileDB(Path.Combine(dir!.FullName, "OpenCS.App", "DataSource", "Sortamenty.db3"));
    }

    [Fact]
    public async Task Truss_Defaults_SchemaTwoSteelSectionsMeshAnalysis()
    {
        using var ctx = Open();
        var r = await FemWizardAuthoring.CreateTrussAsync(ctx, FemWizardDefaults.Truss(), "Ферма", true, Sortament(),
            CancellationToken.None);
        Assert.True(r.Ok, Text(r));
        var members = ctx.Db.GetFemMembers(r.Schema!.Id);
        Assert.Equal(25, members.Count);
        Assert.Equal(2, members.Select(m => m.CrossSectionId).Distinct().Count());
        Assert.All(members, m => Assert.Equal(TrussWizard.InPlaneHinge, m.ReleaseI));
        Assert.Equal(2, ctx.Db.GetFemLoadCases(r.Schema.Id).Count);
        Assert.NotEmpty(ctx.Db.GetFemMeshElements(r.Schema.Id));
        var done = await FemAnalysisExecutor.RunAndSaveAsync(ctx, r.Analysis!);
        Assert.Equal("ok", done!.Status);
    }

    [Fact]
    public void Truss_UnknownHingeTag_IsFieldError()
    {
        using var ctx = Open();
        var p = FemWizardDefaults.Truss();
        p.HingedMembers = ["W99"];
        var e = Assert.Single(FemWizardAuthoring.Validate(ctx.Db, p, null, Sortament()));
        Assert.Equal("hingedMembers[0]", e.Path);
        Assert.Contains("W99", e.Message);
    }

    [Fact]
    public void Localize_FormatsArgs()
    {
        var e = FemWizardAuthoring.Localize([new FemWizardIssue("loadCases[1].tag", "WizardErrTagDuplicate", "Снег")]);
        Assert.Equal(("loadCases[1].tag", "Имя «Снег» уже есть"), (e[0].Path, e[0].Message));
    }

    [Fact]
    public async Task Frame_Defaults_SchemaTwoSectionsMeshAnalysis()
    {
        using var ctx = Open();
        var r = await FemWizardAuthoring.CreateFrameAsync(ctx, FemWizardDefaults.Frame(), "Рама", true, null, CancellationToken.None);
        Assert.True(r.Ok, Text(r));
        var members = ctx.Db.GetFemMembers(r.Schema!.Id);
        Assert.Equal(["B1", "C1", "C2"], members.Select(m => m.ElemTag).Order());
        var col = ctx.Db.CrossSections.Single(s => s.Id == members.Single(m => m.ElemTag == "C1").CrossSectionId);
        var beam = ctx.Db.CrossSections.Single(s => s.Id == members.Single(m => m.ElemTag == "B1").CrossSectionId);
        Assert.Contains("400×400", col.Tag);
        Assert.Contains("300×600", beam.Tag);
        Assert.Equal(3, ctx.Db.GetFemLoadCases(r.Schema.Id).Count);
        Assert.Single(ctx.Db.GetFemNodeLoads(r.Schema.Id));
        Assert.NotEmpty(ctx.Db.GetFemMeshElements(r.Schema.Id));
        var done = await FemAnalysisExecutor.RunAndSaveAsync(ctx, r.Analysis!);
        Assert.Equal("ok", done!.Status);
    }

    [Fact]
    public async Task Frame_SameChoiceForBothRoles_OneSection()
    {
        using var ctx = Open();
        var p = FemWizardDefaults.Frame();
        p.Beams = p.Columns;
        var r = await FemWizardAuthoring.CreateFrameAsync(ctx, p, null, false, null, CancellationToken.None);
        Assert.True(r.Ok, Text(r));
        Assert.Single(r.Created.Sections);
        Assert.Empty(r.Created.ReusedSections);
        Assert.Single(ctx.Db.GetFemMembers(r.Schema!.Id).Select(m => m.CrossSectionId).Distinct());
    }

    [Fact]
    public async Task Frame_RoleErrors_HavePrefix_NothingCreated()
    {
        using var ctx = Open();
        var p = FemWizardDefaults.Frame();
        p.Columns = new() { Kind = FemWizardSectionKind.Existing, Tag = "нет такого" };
        p.Beams.Concrete = "B999";
        int before = ctx.Db.FemSchemas.Count;
        var r = await FemWizardAuthoring.CreateFrameAsync(ctx, p, null, false, null, CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Equal(["beams.concrete", "columns.tag"], r.Errors.Select(e => e.Path).Order());
        Assert.Equal(before, ctx.Db.FemSchemas.Count);
    }

    [Fact]
    public async Task Wizard_StoresKindAndParams_WithSchema_AndAfterReload()
    {
        string json;
        using (var ctx = Open())
        {
            var p = FemWizardDefaults.Beam();
            p.Spans = [4.5, 6.0];
            var r = await FemWizardAuthoring.CreateBeamAsync(ctx, p, "Балка", false, null, CancellationToken.None);
            Assert.True(r.Ok, Text(r));
            Assert.Equal("beam", r.Schema!.WizardKind);
            json = r.Schema.WizardParamsJson!;
            Assert.Equal([4.5, 6.0], FemWizardJson.Read<BeamWizardParams>(json).Spans);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var again = HeadlessProjectContext.Open(_path, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
        var stored = again.Db.FemSchemas.Single(s => s.Tag == "Балка");
        Assert.Equal(("beam", json), (stored.WizardKind, stored.WizardParamsJson));
    }

    [Theory]
    [InlineData("beam")]
    [InlineData("frame")]
    public async Task TreeNodeCreatedBeforeWizardFill_RefreshShowsCounts(string kind)
    {
        using var ctx = Open();
        // узел дерева появляется при CreateNew — до записи мастером узлов, КонЭ и загружений
        var tree = new OpenCS.ViewModels.FemSchemasGroupNode(ctx.Db.FemSchemas, ctx.Db, []);
        var r = kind == "frame"
            ? await FemWizardAuthoring.CreateFrameAsync(ctx, FemWizardDefaults.Frame(), "Р", false, null, CancellationToken.None)
            : await FemWizardAuthoring.CreateBeamAsync(ctx, FemWizardDefaults.Beam(), "Б", false, null, CancellationToken.None);
        Assert.True(r.Ok, Text(r));
        var node = tree.Schemas.Single(s => s.Schema.Id == r.Schema!.Id);
        Assert.Equal(0, node.NodesSubNode.Count);                  // так было: дерево не знало о записи мастера
        tree.Refresh(r.Schema!);
        Assert.Equal(ctx.Db.GetFemNodes(r.Schema!.Id).Count, node.NodesSubNode.Count);
        Assert.True(node.NodesSubNode.Count > 0);
        Assert.True(node.ElementsSubNode.BarCount > 0);
        Assert.Equal(ctx.Db.GetFemLoadCases(r.Schema!.Id).Count, node.LoadCasesSubNode.Count);
        Assert.True(node.LoadCasesSubNode.Count > 0);
    }

    [Fact]
    public async Task Recreate_ReplacesSchema_KeepingTag()
    {
        using var ctx = Open();
        var first = await FemWizardAuthoring.CreateBeamAsync(ctx, FemWizardDefaults.Beam(), "Балка", false, null, CancellationToken.None);
        var p2 = FemWizardDefaults.Beam();
        p2.Spans = [3.0, 3.0];
        var r = await FemWizardAuthoring.RecreateAsync(ctx, first.Schema!,
            tag => FemWizardAuthoring.CreateBeamAsync(ctx, p2, tag, false, null, CancellationToken.None));
        Assert.True(r.Ok, Text(r));
        Assert.DoesNotContain(ctx.Db.FemSchemas, s => s.Id == first.Schema!.Id);
        var now = Assert.Single(ctx.Db.FemSchemas);
        Assert.Equal((r.Schema!.Id, "Балка"), (now.Id, now.Tag));
        Assert.Equal(3, ctx.Db.GetFemNodes(now.Id).Count);
    }

    [Fact]
    public async Task Recreate_WithErrors_KeepsOldSchema()
    {
        using var ctx = Open();
        var first = await FemWizardAuthoring.CreateBeamAsync(ctx, FemWizardDefaults.Beam(), "Балка", false, null, CancellationToken.None);
        var bad = FemWizardDefaults.Beam();
        bad.Spans = [];
        var r = await FemWizardAuthoring.RecreateAsync(ctx, first.Schema!,
            tag => FemWizardAuthoring.CreateBeamAsync(ctx, bad, tag, false, null, CancellationToken.None));
        Assert.False(r.Ok);
        var only = Assert.Single(ctx.Db.FemSchemas);
        Assert.Equal((first.Schema!.Id, "Балка"), (only.Id, only.Tag));
    }
}
