using CScore;
using CScore.Fem;
using OpenCS.Services.Limit;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Окно постановки МПР плит: модель параметров (туда-обратно, ошибки, «Взять из результата») и разметка окна.</summary>
[Collection("Loc language")]
public sealed class LimitPlateParamsVMTests
{
    public LimitPlateParamsVMTests() => Loc.SetLanguage("ru-RU");

    [Fact]
    public void Load_TryBuild_RoundTrip()
    {
        var p = new FemPlateLimitParams
        {
            H = 0.2, Plates = ["P1", "P2"], Moments = PlateLimitMomentModel.Ndm, CalcType = CalcType.CL,
            YieldLines = [[[0, 0], [6.5, 6]], [[6, 0], [0, 6], [1, 2]]],
        };
        var vm = new LimitPlateParamsVM();
        vm.Load(p);
        Assert.False(vm.AutoH);
        Assert.Equal(2, vm.Lines.Count);
        Assert.Equal("Линия 2 — 3 верш.", vm.Lines[1].Caption);
        var back = vm.TryBuild()!;
        Assert.Equal(new FemAnalysisParams { Limit = p }.ToJson(), new FemAnalysisParams { Limit = back }.ToJson());

        vm.AutoH = true;
        Assert.Null(vm.TryBuild()!.H);
    }

    /// <summary>Поле вершин доступно только при выбранной линии; удаление линии снимает строку ошибки.</summary>
    [Fact]
    public void HasSelected_AndRemoveClearsError()
    {
        var vm = new LimitPlateParamsVM();
        vm.Load(new FemPlateLimitParams());
        Assert.False(vm.HasSelected);
        vm.AddLineCommand.Execute(null);
        Assert.True(vm.HasSelected);
        vm.Selected!.Text = "1 1";
        Assert.Null(vm.TryBuild());
        Assert.NotNull(vm.Error);
        vm.RemoveLineCommand.Execute(null);
        Assert.Null(vm.Error);
        Assert.False(vm.HasSelected);
        Assert.NotNull(vm.TryBuild());
    }

    [Fact]
    public void Errors_HAndBadLine()
    {
        var vm = new LimitPlateParamsVM();
        vm.Load(new FemPlateLimitParams());
        vm.AutoH = false;
        vm.HText = "0";
        Assert.Null(vm.TryBuild());
        Assert.Contains("от 0,01 до 5 м", vm.Error);

        vm.HText = "0,25";
        vm.AddLineCommand.Execute(null);
        vm.Selected!.Text = "1 1";
        Assert.Null(vm.TryBuild());
        Assert.StartsWith("Линия 1:", vm.Error);
        vm.Selected.Text = "1 1\n2 2";
        Assert.Equal(0.25, vm.TryBuild()!.H);
        Assert.Null(vm.Error);

        vm.RemoveLineCommand.Execute(null);
        Assert.Empty(vm.Lines);
    }

    [Fact]
    public void TakeFromResult_CopiesMainLines()
    {
        var summary = new FemPlateLimitSummary
        {
            Plates =
            [
                new FemLimitPlateSummary
                {
                    Tag = "P1", Lambda = 2,
                    Lines =
                    [
                        new FemLimitLineSummary { Sign = 1, WorkShare = 0.25, Points = [[0, 0, 0], [3, 3, 0]] },
                        new FemLimitLineSummary { Sign = -1, WorkShare = 0.0001, Points = [[0, 0, 0], [1, 0, 0]] },
                    ],
                },
            ],
        };
        var vm = new LimitPlateParamsVM { Result = summary };
        vm.TakeFromResultCommand.Execute(null);
        var line = Assert.Single(vm.Lines);
        Assert.Equal([[0, 0], [3, 3]], vm.TryBuild()!.YieldLines[0]);
        Assert.Same(line, vm.Selected);
    }

    [Fact]
    public void Dialog_WithLimitKind_ParsesAndBuilds()
    {
        StaThread.RunWithApp(_ =>
        {
            var res = System.Windows.Application.Current.Resources;
            if (!res.Contains("InverseBool")) res["InverseBool"] = new OpenCS.Converters.InverseBoolConverter();
            if (!res.Contains("BoolToVisibility")) res["BoolToVisibility"] = new System.Windows.Controls.BooleanToVisibilityConverter();
            var schema = new FemSchema { Id = 1, Tag = "Плита" };
            schema.LoadCases.Add(new FemLoadCase { Id = 7, SchemaId = 1, Tag = "q" });
            var existing = new FemAnalysis
            {
                Id = 3, SchemaId = 1, Tag = "МПР", Kind = FemPlateLimitRunner.AnalysisKind,
                LoadExpressionJson = new FemLoadExpression { Mode = FemLoadExpressionMode.Single, LoadCaseIds = [7] }.ToJson(),
                ParamsJson = new FemAnalysisParams { Limit = new FemPlateLimitParams { H = 0.5, YieldLines = [[[0, 0], [1, 1]]] } }.ToJson(),
            };
            schema.Analyses.Add(existing);
            var dlg = new OpenCS.Views.FemAnalysisDialog(schema, [], existing)
            {
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false,
            };
            try
            {
                dlg.Show();
                dlg.UpdateLayout();
                var panel = (System.Windows.Controls.GroupBox)dlg.FindName("LimitPanel");
                Assert.Equal(System.Windows.Visibility.Visible, panel.Visibility);
                var built = dlg.BuildForTest("тест");
                Assert.NotNull(built);
                Assert.Equal(FemPlateLimitRunner.AnalysisKind, built!.Kind);
                var lp = FemAnalysisParams.Parse(built.ParamsJson).Limit!;
                Assert.Equal(0.5, lp.H);
                Assert.Single(lp.YieldLines);
                Assert.Equal(existing.LoadExpressionJson, built.LoadExpressionJson);
            }
            finally { dlg.Close(); }
        });
    }
}
