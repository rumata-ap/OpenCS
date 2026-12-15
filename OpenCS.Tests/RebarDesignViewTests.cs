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
            view.Measure(new Size(900,950));
            view.Arrange(new Rect(0,0,900,950));
            view.UpdateLayout();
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
