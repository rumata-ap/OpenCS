using CScore;
using CScore.Fem;
using OpenCS.Services.Limit;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Окно постановки МПР плит: модель параметров (туда-обратно, ошибки, галочка схем пластин) и разметка окна.</summary>
[Collection("Loc language")]
public sealed class LimitPlateParamsVMTests
{
    public LimitPlateParamsVMTests() => Loc.SetLanguage("ru-RU");

    [Fact]
    public void Load_TryBuild_RoundTrip()
    {
        var p = new FemPlateLimitParams
        {
            H = 0.2, Plates = ["P1", "P2"], Moments = PlateLimitMomentModel.Ndm, CalcType = CalcType.CL, UseUserYieldLines = false,
        };
        var vm = new LimitPlateParamsVM();
        vm.Load(p);
        Assert.False(vm.AutoH);
        var back = vm.TryBuild()!;
        Assert.Equal(new FemAnalysisParams { Limit = p }.ToJson(), new FemAnalysisParams { Limit = back }.ToJson());

        vm.AutoH = true;
        Assert.Null(vm.TryBuild()!.H);
    }

    [Fact]
    public void Errors_H()
    {
        var vm = new LimitPlateParamsVM();
        vm.Load(new FemPlateLimitParams());
        vm.AutoH = false;
        vm.HText = "0";
        Assert.Null(vm.TryBuild());
        Assert.Contains("от 0,01 до 5 м", vm.Error);
        vm.HText = "0,25";
        Assert.Equal(0.25, vm.TryBuild()!.H);
        Assert.Null(vm.Error);
    }

    [Fact]
    public void UseUserYieldLines_LoadAndBuild()
    {
        var vm = new LimitPlateParamsVM();
        vm.Load(new FemPlateLimitParams { UseUserYieldLines = false });
        Assert.False(vm.UseUserYieldLines);
        Assert.False(vm.TryBuild()!.UseUserYieldLines);
        vm.Load(new FemPlateLimitParams());
        Assert.True(vm.TryBuild()!.UseUserYieldLines);
    }

    /// <summary>Постановка со старыми линиями в JSON открывается; линии игнорируются, флаг по умолчанию.</summary>
    [Fact]
    public void OldJsonWithYieldLines_Reads()
    {
        var p = FemAnalysisParams.Parse("""{ "Limit": { "H": 0.5, "YieldLines": [ [[0,0],[1,1]] ] } }""").Limit!;
        Assert.Equal(0.5, p.H);
        Assert.True(p.UseUserYieldLines);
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
                ParamsJson = new FemAnalysisParams { Limit = new FemPlateLimitParams { H = 0.5, UseUserYieldLines = false } }.ToJson(),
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
                Assert.False(lp.UseUserYieldLines);
                Assert.Equal(existing.LoadExpressionJson, built.LoadExpressionJson);
            }
            finally { dlg.Close(); }
        });
    }
}
