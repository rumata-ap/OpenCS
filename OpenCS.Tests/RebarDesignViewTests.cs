using System.Windows;
using System.Windows.Controls;
using CScore;
using CScore.Design;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using OpenCS.Views;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Загрузка панели и смена варианта в реальном представлении WPF.</summary>
[Collection("AppViewModel pages")]
public class RebarDesignViewTests
{
    [Theory]
    [InlineData("rebar_design", true)]
    [InlineData("rebar_design", false)]
    [InlineData("rebar_design_batch", false)]
    public void CreateAndReopenDesignTask(string kind, bool manual) => StaThread.RunWithApp(_ =>
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"opencs-design-{Guid.NewGuid():N}.db");
        var notifier = new RecordingNotifier();
        var app = new AppViewModel(new LogService(), new NullFileDialogService(), path, notifier);
        try
        {
            var section = RebarDesignTestProject.CreateSection(app.db);
            if (!app.CrossSections.Contains(section)) app.CrossSections.Add(section);
            var set = new ForceSet { Tag = "РСУ", Items = [new LoadItem { N = -100 }] };
            if (!manual) ForceSetAuthoring.Save(app.db, set);
            Loc.SetLanguage("ru-RU");
            var vm = new CalcTaskPropsDlgVM(app, null, new Window(), "uls") { Accept = () => { } };
            vm.SelectedKind = Assert.Single(vm.AvailableKinds, k => k.Id == kind && k.GroupKey == "uls");
            Assert.True(CalcTaskPropsDlgVM.KindMatches(vm.SelectedKind, "подбор НДМ"));
            Assert.True(vm.ShowRebarDesignFields);
            Assert.Equal(kind == "rebar_design", vm.RebarDesign.AllowManualForces);
            vm.SelectedSection = app.CrossSections.Single(s => s.Id == section.Id);
            vm.RebarDesign.UseManualForces = manual;
            vm.RebarDesign.N = -100;
            vm.RebarDesign.MaxRows = 2;
            vm.RebarDesign.DiametersText = "16 20";
            vm.RebarDesign.MinCount = vm.RebarDesign.MaxCount = 2;
            if (!manual) vm.SelectedForceSet = Assert.Single(vm.ForceSets);
            Assert.Equal(!manual, vm.ShowStandardForce);
            Assert.False(vm.ShowForceItem);
            vm.OkCommand.Execute(null);
            Assert.True(vm.Result != null, string.Join("; ", notifier.Warnings));
            var task = vm.Result;
            Assert.Equal(kind, task.Kind);
            Assert.Equal(manual ? 0 : set.Id, task.ForceSetId);
            Assert.Equal(0, task.ForceItemId);
            app.db.SaveCalcTask(task);
            var edit = new CalcTaskPropsDlgVM(app, task, new Window());
            Assert.Equal(kind, edit.Kind);
            Assert.Equal(manual, edit.RebarDesign.ManualForcesActive);
            Assert.Equal(2, edit.RebarDesign.MaxRows);
            var result = TaskRunner.Run(task, vm.SelectedSection, new LoadItem(),
                ctx: new TaskRunContext { Database = app.db });
            Assert.True(result.Status == "ok", result.DataJson);
        }
        finally
        {
            Loc.SetLanguage(null);
            app.db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    });

    [Fact]
    public void SelectSecondLayoutUpdatesResultAndSketch() => StaThread.RunWithApp(application =>
    {
        var (db,section,path) = RebarDesignTestProject.Create();
        var previous = application.Resources["BoolToVisibility"];
        application.Resources["BoolToVisibility"] = new BooleanToVisibilityConverter();
        AppViewModel? app = null;
        try
        {
            var task = new CalcTask { Id = 1, Kind = "rebar_design", SectionId = section.Id,
                CalcType = CalcType.C, ParamsJson = new RebarDesignParams { Exact = true, MaxRows = 2,
                    DiametersMm = [16,20], MinCount = 2, MaxCount = 2, SurfaceCoverMm = 25,
                    UseManualForces = true, N = -100 }.ToJson() };
            var result = new RebarDesignHandler().Run(task,section,new LoadItem(),
                CalcSettings.Default,new TaskRunContext { Database = db });
            app = new AppViewModel(new LogService(),new NullFileDialogService(),path+".view.db",new RecordingNotifier());
            app.CrossSections.Add(section);
            var panel = new RebarDesignParamsPanel { DataContext = new RebarDesignParamsVM() };
            panel.Measure(new Size(450,1200));
            var view = new RebarDesignResultView(result,app,task);
            var scroll = Assert.IsType<ScrollViewer>(view.FindName("PageScroll"));
            var sketch = Assert.IsType<OpenCS.Views.Helpers.RebarDesignSketch>(view.FindName("Sketch"));
            var tables = Assert.IsType<Grid>(view.FindName("Tables"));
            var apply = Assert.IsType<Button>(view.FindName("ApplyButton"));
            void Layout(int width, int height)
            {
                view.Measure(new Size(width,height));
                view.Arrange(new Rect(0,0,width,height));
                view.UpdateLayout();
                Assert.Equal(Visibility.Visible, apply.Visibility);
                Assert.True(apply.ActualHeight > 0);
                var bottom = apply.TranslatePoint(new Point(apply.ActualWidth, apply.ActualHeight), view);
                Assert.InRange(bottom.Y, scroll.ActualHeight, height);
                Assert.InRange(bottom.X, 0, width);
            }
            Layout(1110,630);
            Assert.Equal(0, scroll.ScrollableHeight);
            Assert.True(sketch.TranslatePoint(new Point(sketch.ActualWidth,0),view).X <= tables.TranslatePoint(new Point(),view).X);
            Layout(710,380);
            Assert.True(scroll.ScrollableHeight > 0);
            Assert.True(sketch.TranslatePoint(new Point(0,sketch.ActualHeight),view).Y <= tables.TranslatePoint(new Point(),view).Y);
            var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,0,-120)
                { RoutedEvent = UIElement.MouseWheelEvent };
            sketch.RaiseEvent(wheel);
            view.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            Layout(1110,630);
            var grid = Assert.IsType<DataGrid>(view.FindName("Alternatives"));
            var first = Assert.IsType<RebarDesignResultVM>(view.DataContext);
            grid.SelectedIndex = 1;
            var second = Assert.IsType<RebarDesignResultVM>(view.DataContext);
            Assert.Same(grid.SelectedItem,second);
            Assert.NotSame(first,second);
            Assert.NotEqual(first.Area,second.Area);
            Assert.NotEmpty(second.SketchZones);
            Assert.Single(second.Combinations,c => c.Worst);
        }
        finally
        {
            if (previous == null) application.Resources.Remove("BoolToVisibility");
            else application.Resources["BoolToVisibility"] = previous;
            app?.db.Dispose();
            db.Dispose();
            RebarDesignTestProject.Delete(path);
            RebarDesignTestProject.Delete(path+".view.db");
        }
    });
}
