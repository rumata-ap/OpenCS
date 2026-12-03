using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Модель окна «Мастер схемы»: доступность «Создать», полная проверка, создание и запоминание параметров.</summary>
[Collection("Loc language")]
public sealed class FemWizardWindowVMTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_wizwin_{Guid.NewGuid():N}");
    string DbPath => Path.Combine(_dir, "p.db");

    public FemWizardWindowVMTests()
    {
        Directory.CreateDirectory(_dir);
        Loc.SetLanguage("ru-RU");
    }

    public void Dispose()
    {
        Loc.SetLanguage(null);
        TestProjectDb.Delete(DbPath);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    HeadlessProjectContext Open()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
    }

    [Fact]
    public async Task Create_WithErrors_Disabled_ThenCreatesAndRaisesCreated()
    {
        using var ctx = Open();
        var vm = new FemWizardWindowVM(ctx, sortament: null, prefsPath: Path.Combine(_dir, "wizards.json"));
        Assert.True(vm.CanCreate, vm.CreateHint);
        vm.Beam.Spans[0].Length = -1;
        Assert.False(vm.CanCreate);
        Assert.Contains("больше нуля", vm.CreateHint);
        Assert.Contains("Пролёт 1", vm.CreateHint);

        vm.Beam.Spans[0].Length = 6;
        vm.SchemaTag = "Мастер";
        FemWizardResult? got = null;
        vm.Created += r => got = r;
        await vm.CreateAsync();
        Assert.True(got!.Ok);
        Assert.Equal("Мастер", got.Schema!.Tag);
        Assert.NotNull(got.Analysis);
        Assert.Equal([6.0], FemWizardPreferences.Load(Path.Combine(_dir, "wizards.json")).Beam!.Spans);
    }

    [Fact]
    public async Task Create_DuplicateTag_ShowsTagError_NothingCreated()
    {
        using var ctx = Open();
        FemSchemaAuthoring.CreateNew(ctx.Db, "Есть");
        var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json")) { SchemaTag = "Есть" };
        Assert.NotNull(vm.TagError);
        Assert.False(vm.CanCreate);
        int before = ctx.Db.FemSchemas.Count;
        await vm.CreateAsync();
        Assert.NotNull(vm.TagError);
        Assert.Equal(before, ctx.Db.FemSchemas.Count);
    }

    [Fact]
    public void UnknownConcreteClass_BlocksCreate_WithErrorUnderField()
    {
        using var ctx = Open();
        var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
        vm.Beam.Section.Concrete = "B999";
        Assert.False(vm.CanCreate);
        Assert.NotNull(vm.Beam.Section.ConcreteError);
        vm.Beam.Section.Concrete = "B30";
        Assert.True(vm.CanCreate, vm.CreateHint);
    }

    [Fact]
    public void SavedParameters_AreRestored()
    {
        using var ctx = Open();
        string prefs = Path.Combine(_dir, "wizards.json");
        var p = FemWizardDefaults.Beam();
        p.Spans = [6, 4];
        p.ConsoleRight = 1.5;
        Assert.True(new FemWizardPreferences { Beam = p }.Save(prefs));
        var vm = new FemWizardWindowVM(ctx, null, prefs);
        Assert.Equal([6.0, 4], vm.Beam.Spans.Select(s => s.Length));
        Assert.True(vm.Beam.HasConsoleRight);
        Assert.Equal(3, vm.Beam.Supports.Count);
    }

    [Fact]
    public async Task SwitchToFrame_CreateMakesFrame_KeepsBeamPrefs()
    {
        using var ctx = Open();
        string prefs = Path.Combine(_dir, "wizards.json");
        FemWizardPreferences.Update(x => x.Beam = new CScore.Fem.Wizards.BeamWizardParams { Spans = [4] }, prefs);
        var vm = new FemWizardWindowVM(ctx, null, prefs);
        vm.Kind = "frame";
        Assert.Same(vm.Frame, vm.Current);
        Assert.True(vm.CanCreate, vm.CreateHint);
        vm.Frame.Joints = CScore.Fem.Wizards.FrameJoints.Pinned;
        vm.Frame.BaseSupport = CScore.Fem.Wizards.FrameBaseSupport.Pinned;
        Assert.False(vm.CanCreate);
        Assert.Contains("Узлы ригелей", vm.CreateHint);
        vm.Frame.BaseSupport = CScore.Fem.Wizards.FrameBaseSupport.Fixed;
        Assert.True(vm.CanCreate, vm.CreateHint);

        FemWizardResult? got = null;
        vm.Created += r => got = r;
        await vm.CreateAsync();
        Assert.True(got!.Ok);
        Assert.Equal(["B1", "C1", "C2"], ctx.Db.GetFemMembers(got.Schema!.Id).Select(m => m.ElemTag).Order());
        var back = FemWizardPreferences.Load(prefs);
        Assert.Equal([4.0], back.Beam!.Spans);
        Assert.Equal(CScore.Fem.Wizards.FrameJoints.Pinned, back.Frame!.Joints);
    }

    [Fact]
    public async Task SwitchToTruss_CreateMakesTruss()
    {
        using var ctx = Open();
        string prefs = Path.Combine(_dir, "wizards.json");
        var vm = new FemWizardWindowVM(ctx, null, prefs);
        // трубы умолчания требуют сортамента — без него ЖБ-сечения
        var p = FemWizardDefaults.Truss();
        p.Chords = new() { Kind = CScore.Fem.Wizards.FemWizardSectionKind.RcRectangle, B = 0.2, H = 0.2, Concrete = "B25", Rebar = "A500" };
        p.Web = new() { Kind = CScore.Fem.Wizards.FemWizardSectionKind.RcRectangle, B = 0.2, H = 0.2, Concrete = "B25", Rebar = "A500" };
        vm.Truss.Load(p);
        vm.Kind = "truss";
        Assert.Same(vm.Truss, vm.Current);
        Assert.True(vm.CanCreate, vm.CreateHint);

        FemWizardResult? got = null;
        vm.Created += r => got = r;
        await vm.CreateAsync();
        Assert.True(got!.Ok);
        var tags = ctx.Db.GetFemMembers(got.Schema!.Id).Select(m => m.ElemTag).ToList();
        Assert.Contains("BC1", tags);
        Assert.Contains("TC1", tags);
        Assert.Contains("W1", tags);
        Assert.Equal(12, FemWizardPreferences.Load(prefs).Truss!.Span);
    }

    [Fact]
    public void UntouchedTag_FollowsKind_EditedTagStays()
    {
        using var ctx = Open();
        var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
        Assert.Equal("Балка", vm.SchemaTag);
        vm.Kind = "plate";
        Assert.Equal("Плита", vm.SchemaTag);
        vm.SchemaTag = "Перекрытие";
        vm.Kind = "frame";
        Assert.Equal("Перекрытие", vm.SchemaTag);
    }

    [Fact]
    public void DefaultKindTag_SkipsTakenNames()
    {
        using var ctx = Open();
        FemSchemaAuthoring.CreateNew(ctx.Db, "Балка");
        var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
        Assert.Equal("Балка 2", vm.SchemaTag);
        Assert.True(vm.CanCreate, vm.CreateHint);
    }

    [Fact]
    public async Task OpenFor_LoadsKindParamsTag_RecreateReplacesSchema()
    {
        using var ctx = Open();
        var p = FemWizardDefaults.Beam();
        p.Spans = [4.5, 3];
        var first = await FemWizardAuthoring.CreateBeamAsync(ctx, p, "Балка Б1", false, null, CancellationToken.None);
        var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json")) { Kind = "plate", CreateAnalysis = false };
        vm.OpenFor(first.Schema!);
        Assert.Equal("beam", vm.Kind);
        Assert.Equal([4.5, 3], vm.Beam.Spans.Select(s => s.Length));
        Assert.Equal("Балка Б1", vm.SchemaTag);
        Assert.Null(vm.TagError);                                  // своё имя — не ошибка
        Assert.True(vm.IsEditing);
        Assert.True(vm.CanRecreate);
        Assert.False(vm.CanCreate);                                // «Создать» — только под другим именем
        Assert.Contains("Пересоздать", vm.CreateHint);

        string? asked = null;
        vm.Confirm = text => { asked = text; return false; };
        vm.Beam.Spans[0].Length = 6;
        await vm.RecreateAsync();
        Assert.Contains("Балка Б1", asked);
        Assert.Contains(ctx.Db.FemSchemas, s => s.Id == first.Schema!.Id);   // отказ — схема та же

        vm.Confirm = _ => true;
        FemWizardResult? got = null;
        vm.Created += r => got = r;
        await vm.RecreateAsync();
        Assert.True(got!.Ok);
        var now = Assert.Single(ctx.Db.FemSchemas);
        Assert.Equal(("Балка Б1", got.Schema!.Id), (now.Tag, now.Id));
        Assert.Equal([6.0, 3], CScore.Fem.Wizards.FemWizardJson.Read<CScore.Fem.Wizards.BeamWizardParams>(now.WizardParamsJson!).Spans);
        Assert.Same(got.Schema, vm.EditedSchema);
    }

    [Fact]
    public void OpenFor_UnreadableParams_HintAndNoRecreate()
    {
        using var ctx = Open();
        var s = FemSchemaAuthoring.CreateNew(ctx.Db, "Старая плита");
        s.WizardKind = "plate";
        s.WizardParamsJson = """{ "a": 6, "b": 6 }""";
        var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
        vm.OpenFor(s);
        Assert.Equal("plate", vm.Kind);
        Assert.False(vm.IsEditing);
        Assert.False(vm.CanRecreate);
        Assert.Contains("Старая плита", vm.CreateHint);
    }
}
