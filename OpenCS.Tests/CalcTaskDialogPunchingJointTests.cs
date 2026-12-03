using System.IO;
using CScore;
using System.Threading;
using System.Windows;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.Views;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Узел продавливания в общем окне «Параметры расчётной задачи»: список «Свои параметры» + узлы проекта, ссылка JointId
/// в параметрах задачи; переход на узел у заданных параметров — после вопроса, как в окне продавливания.
/// </summary>
[Collection("AppViewModel pages")]
public class CalcTaskDialogPunchingJointTests
{
    /// <summary>Проект с двумя узлами (толщина плиты 0,25 и 0,30 м) и окном задачи по <paramref name="existing"/>.</summary>
    static void WithJoints(Func<PunchingJoint, PunchingJoint, CalcTask?> existing,
        Action<CalcTaskPropsDlgVM, RecordingNotifier, PunchingJoint, PunchingJoint, Func<bool>> test, bool joints = true) => RunSta(() =>
    {
        string path = Path.Combine(Path.GetTempPath(), $"opencs-taskdlg-pj-{Guid.NewGuid():N}.db");
        var notifier = new RecordingNotifier();
        var app = new AppViewModel(new LogService(), new NullFileDialogService(), path, notifier);
        Loc.SetLanguage("ru-RU");
        try
        {
            var a = new PunchingJoint { Name = "Узел А", Geometry = new PunchingJointGeometry { Slab = new PunchingSlabParams { H = 0.25 } } };
            var b = new PunchingJoint { Name = "Узел Б", Geometry = new PunchingJointGeometry { Slab = new PunchingSlabParams { H = 0.30 } } };
            if (joints) { app.db.SavePunchingJoint(a); app.db.SavePunchingJoint(b); }
            var vm = new CalcTaskPropsDlgVM(app, existing(a, b), new Window());
            bool accepted = false;
            vm.Accept = () => accepted = true;
            test(vm, notifier, a, b, () => accepted);
        }
        finally
        {
            Loc.SetLanguage(null);
            app.db.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                try { File.Delete(path + suffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    });

    static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    static CalcTask Task(PunchingTaskParams p) => new() { Id = 1, Num = 1, Tag = "П1", Kind = "punching", ParamsJson = p.ToJson() };

    static PunchingTaskParams Saved(CalcTaskPropsDlgVM vm) => PunchingTaskParams.Parse(vm.Result!.ParamsJson);

    [Fact]
    public void NewTask_PickJoint_NoQuestion_SavesReference() => WithJoints((_, _) => null, (vm, notifier, a, _, accepted) =>
    {
        vm.SelectedKind = vm.AvailableKinds.First(k => k.Id == "punching");
        Assert.True(vm.ShowPunchingJoint);
        Assert.Equal(3, vm.PunchingJointChoices.Count);
        Assert.Null(vm.SelectedPunchingJoint!.Id);

        vm.SelectedPunchingJoint = vm.PunchingJointChoices.First(c => c.Id == a.Id);
        Assert.Empty(notifier.Questions);
        vm.OkCommand.Execute(null);
        Assert.True(accepted(), string.Join("; ", notifier.Warnings));
        Assert.Equal(a.Id, Saved(vm).JointId);
    });

    [Fact]
    public void ExistingOwnParams_PickJoint_No_KeepsOwn() => WithJoints((_, _) => Task(new PunchingTaskParams { Slab = new() { H = 0.18 } }),
        (vm, notifier, a, _, _) =>
    {
        notifier.ConfirmAnswer = false;
        vm.SelectedPunchingJoint = vm.PunchingJointChoices.First(c => c.Id == a.Id);
        Assert.Single(notifier.Questions);
        Assert.Null(vm.SelectedPunchingJoint!.Id);
        vm.OkCommand.Execute(null);
        Assert.Null(Saved(vm).JointId);
        Assert.Equal(0.18, Saved(vm).Slab.H, 6);
    });

    [Fact]
    public void ExistingOwnParams_PickJoint_Yes_TakesJointSections() => WithJoints((_, _) => Task(new PunchingTaskParams { Slab = new() { H = 0.18 } }),
        (vm, notifier, _, b, _) =>
    {
        notifier.ConfirmAnswer = true;
        vm.SelectedPunchingJoint = vm.PunchingJointChoices.First(c => c.Id == b.Id);
        Assert.Single(notifier.Questions);
        vm.OkCommand.Execute(null);
        Assert.Equal(b.Id, Saved(vm).JointId);
        Assert.Equal(0.30, Saved(vm).Slab.H, 6);
    });

    [Fact]
    public void ExistingWithJoint_Shown_SwitchToOwn_CopiesJointSections() => WithJoints((a, _) => Task(new PunchingTaskParams { JointId = a.Id }),
        (vm, notifier, a, _, _) =>
    {
        Assert.Equal(a.Id, vm.SelectedPunchingJoint!.Id);
        Assert.Contains("Узел А", vm.SelectedPunchingJoint.Title);
        vm.SelectedPunchingJoint = vm.PunchingJointChoices[0];
        Assert.Empty(notifier.Questions);
        vm.OkCommand.Execute(null);
        Assert.Null(Saved(vm).JointId);
        Assert.Equal(0.25, Saved(vm).Slab.H, 6);
    });

    [Fact]
    public void DeletedJoint_Warned() => WithJoints((_, _) => Task(new PunchingTaskParams { JointId = 999 }), (vm, _, _, _, _) =>
    {
        Assert.True(vm.ShowPunchingJointMissing);
        Assert.Null(vm.SelectedPunchingJoint!.Id);
    });

    [Fact]
    public void NoJoints_ListHidden() => WithJoints((_, _) => Task(new PunchingTaskParams()), (vm, _, _, _, _) =>
    {
        Assert.False(vm.ShowPunchingJoint);
        Assert.False(vm.ShowPunchingJointMissing);
    }, joints: false);
}
