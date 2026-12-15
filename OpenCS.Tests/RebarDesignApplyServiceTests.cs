using CScore.Design;
using OpenCS.Services;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Применение результата подбора к параметрическому сечению
/// (<see cref="RebarDesignApplyService"/>): одноосный режим переписывает верхний и нижний ряды,
/// двухосный — контурную раскладку.
/// </summary>
public sealed class RebarDesignApplyServiceTests
{
    [Fact]
    public void FailedCandidate_RemainsVisibleButCannotReplaceReinforcement()
    {
        var vm = new OpenCS.Views.RebarDesignResultVM(new CScore.CalcResult
        {
            DataJson = """
                {"status":"not_passed","zones":[{"kind":"edgeTop","count":2,"diameterMm":12}],
                 "rows":[{"index":0,"passed":false,"utilization":1.2}]}
                """
        }, true, null);
        Assert.True(vm.HasZones);
        Assert.True(vm.HasCombinations);
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var service = new ParametricRcSectionProjectService(db);
            Assert.False(RebarDesignApplyService.TryApply(section, vm.Result, service, out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.False(vm.CanApply);
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }

    [Fact]
    public void NoLayout_DoesNotShowFictitiousZeroValues()
    {
        var vm = new OpenCS.Views.RebarDesignResultVM(new CScore.CalcResult
        {
            DataJson = """{"status":"not_applicable","reason":"test"}"""
        }, true, null);
        Assert.Empty(vm.SummaryText);
        Assert.Empty(vm.ModeText);
        Assert.False(vm.CanApply);
    }

    [Fact]
    public void Apply_Uniaxial_UpdatesUpperLowerRebar()
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var result = new RebarDesignResult
            {
                Status = RebarDesignStatus.Ok, IsBiaxial = false, CoverM = 0.04,
                Zones = [
                    new(RebarDesignZoneKind.EdgeBottom, 3, 20, 3*Math.PI*0.02*0.02/4, [], -0.21, 0.05),
                    new(RebarDesignZoneKind.EdgeTop, 2, 12, 2*Math.PI*0.012*0.012/4, [], 0.21, 0.05),
                ],
            };
            var service = new ParametricRcSectionProjectService(db);
            RebarDesignApplyService.Apply(section, result, service);
            Assert.True(service.TryGetDefinition(section, out var d));
            Assert.Equal(3, d.LowerRebar!.Count);
            Assert.Equal(0.02, d.LowerRebar.DiameterM, 6);
            Assert.Equal(2, d.UpperRebar!.Count);
            Assert.Equal(0.012, d.UpperRebar.DiameterM, 6);
            Assert.Equal(-0.21, d.LowerRebar.CoordinateM, 6);
            Assert.Equal(0.21, d.UpperRebar.CoordinateM, 6);
            // Режимы не смешиваются: контурная раскладка заменена рядами.
            Assert.Null(d.PerimeterRebar);
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }

    [Fact]
    public void Apply_Biaxial_UpdatesPerimeterRebar()
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var result = new RebarDesignResult
            {
                Status = RebarDesignStatus.Ok, IsBiaxial = true, CoverM = 0.04,
                Zones = [
                    new(RebarDesignZoneKind.Corner, 4, 16, 4*Math.PI*0.016*0.016/4, [], null, 0.24),
                    new(RebarDesignZoneKind.EdgeBottom, 1, 20, Math.PI*0.02*0.02/4, [], -0.21, 0.20),
                    new(RebarDesignZoneKind.EdgeTop, 2, 16, 2*Math.PI*0.016*0.016/4, [], 0.21, 0.09),
                    new(RebarDesignZoneKind.EdgeLeft, 1, 12, Math.PI*0.012*0.012/4, [], null, 0.38),
                ],
            };
            var service = new ParametricRcSectionProjectService(db);
            RebarDesignApplyService.Apply(section, result, service);
            Assert.True(service.TryGetDefinition(section, out var d));

            var perimeter = d.PerimeterRebar;
            Assert.NotNull(perimeter);
            Assert.Null(d.UpperRebar);
            Assert.Null(d.LowerRebar);
            Assert.Equal(0.016, perimeter!.CornerDiameterM, 6);
            Assert.Equal(0.04, perimeter.CoverM, 6);
            Assert.Equal(2, perimeter.EffectiveTopCount);
            Assert.Equal(1, perimeter.EffectiveBottomCount);
            Assert.Equal(1, perimeter.EffectiveLeftCount);
            Assert.Equal(0, perimeter.EffectiveRightCount);
            Assert.Equal(0.016, perimeter.EffectiveTopDiameterM, 6);
            Assert.Equal(0.02, perimeter.EffectiveBottomDiameterM, 6);
            Assert.Equal(0.012, perimeter.EffectiveLeftDiameterM, 6);
            // Пропущенная правая грань получает общий диаметр нижней грани.
            Assert.Equal(0.02, perimeter.EffectiveRightDiameterM, 6);
            Assert.Equal(0.02, perimeter.IntermediateDiameterM, 6);
            Assert.Equal(1, perimeter.CountAlongWidth);
            Assert.Equal(1, perimeter.CountAlongHeight);
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }
}
