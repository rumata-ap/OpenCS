using System.Windows;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;
using OpenCS.Views.Helpers;
using OpenCS.Views.Wizards;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Окно «Мастер схемы» создаётся в STA без Application: разметка, привязки, эскиз на месте.</summary>
[Collection("Loc language")]
public sealed class FemWizardWindowTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_wizwnd_{Guid.NewGuid():N}");
    string DbPath => Path.Combine(_dir, "p.db");

    public FemWizardWindowTests()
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

    /// <summary>Отложенные привязки и раскладка — в очереди диспетчера.</summary>
    static void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
        System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => { }));

    [Fact]
    public void Window_BuildsWithSketch_AndSpatialLoadsVisible()
    {
        TestProjectDb.Create(DbPath);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var ctx = HeadlessProjectContext.Open(DbPath, new TestLog(), new RecordingNotifier(), new RecordingBusyHost());
                var vm = new FemWizardWindowVM(ctx, null, Path.Combine(_dir, "wizards.json"));
                Assert.True(vm.Beam.Sketch != null, string.Join("; ", vm.Beam.Errors.Select(e => e.Path + ": " + e.Message)));
                var window = new FemWizardWindow(vm);
                window.Measure(new Size(1180, 760));
                window.Arrange(new Rect(0, 0, 1180, 760));
                window.UpdateLayout();
                Pump();
                var canvas = Assert.IsType<WizardSketchCanvas>(window.FindName("SketchCanvas"));
                Assert.NotNull(canvas.Sketch);
                Assert.Single(canvas.Sketch!.Items.OfType<SketchDistributed>());

                vm.Beam.Spatial = true;
                vm.Beam.SketchView = SketchView.XY;
                Pump();
                Assert.Same(vm.Beam.Sketch, canvas.Sketch);
                window.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }
}
