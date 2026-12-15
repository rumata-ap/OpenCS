using CScore.Design;
using CScore.Fem;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Панель параметров подбора продольной арматуры в диалоге задачи: обмен формы с
/// <see cref="RebarDesignParams"/> (сортамент, проценты, η, ручные усилия).
/// </summary>
public sealed class RebarDesignParamsVMTests
{
    [Fact]
    public void ToParams_ClampsAndParsesSymmetry()
    {
        var vm = new RebarDesignParamsVM();
        vm.Load(new RebarDesignParams
        {
            DiametersMm = [12, 16, 20], MinSpacingMm = 30, Symmetry = "both", MinCount = 0, MaxCount = 4,
        });

        var p = vm.ToParams();

        Assert.Equal([12, 16, 20], p.DiametersMm);
        Assert.Equal(30, p.MinSpacingMm, 9);
        Assert.Equal("both", p.Symmetry);
        Assert.Equal(4, p.MaxCount);
    }

    [Fact]
    public void ToParams_ParsesDiametersWithSeparatorsAndGarbage()
    {
        var vm = new RebarDesignParamsVM { DiametersText = "12, abc; 16  20, -5, 0, 16" };
        Assert.Equal("abc", vm.InvalidDiameter);

        Assert.Equal([12, 16, 20], vm.ToParams().DiametersMm);
    }

    [Fact]
    public void ToParams_EmptyDiametersText_FallsBackToDefaults()
    {
        var vm = new RebarDesignParamsVM { DiametersText = "   " };

        Assert.Equal(new RebarDesignParams().DiametersMm, vm.ToParams().DiametersMm);
    }

    [Fact]
    public void Load_Defaults_PutsFullAssortmentInText()
    {
        var vm = new RebarDesignParamsVM();

        Assert.Equal(string.Join(", ", new RebarDesignParams().DiametersMm), vm.DiametersText);
        Assert.True(vm.UseSp63MinPercent);
        Assert.Null(vm.MinPercentOverride);
        Assert.False(vm.EtaEnabled);
    }

    [Fact]
    public void UseSp63MinPercent_ClearsAndRestoresOverride()
    {
        var vm = new RebarDesignParamsVM();
        vm.Load(new RebarDesignParams { MinPercentOverride = 0.15 });

        Assert.False(vm.UseSp63MinPercent);
        Assert.True(vm.MinPercentOverrideEnabled);
        Assert.Equal(0.15, vm.ToParams().MinPercentOverride!.Value, 9);

        vm.UseSp63MinPercent = true;
        Assert.False(vm.MinPercentOverrideEnabled);
        Assert.Null(vm.ToParams().MinPercentOverride);

        vm.UseSp63MinPercent = false;
        Assert.Equal(0.15, vm.ToParams().MinPercentOverride!.Value, 9);
    }

    [Fact]
    public void Eta_RoundTrip_KeepsEditedAndUneditedFields()
    {
        var vm = new RebarDesignParamsVM();
        vm.Load(new RebarDesignParams
        {
            Eta = new FemEtaParams
            {
                Enabled = true, LengthM = 6, MuX = 1.2, MuY = 0.8, Iterative = true,
                PsiX = 0.4, PsiY = 0.6, SlendernessThreshold = 20,
            },
        });

        Assert.True(vm.EtaEnabled);
        Assert.Equal(6.0, vm.EtaL!.Value, 9);
        Assert.Equal(1.2, vm.EtaMuX, 9);
        Assert.Equal(0.8, vm.EtaMuY, 9);
        Assert.True(vm.EtaIterative);

        // ψ и порог панель не правит — сохраняются из загруженных параметров.
        var expected = new FemEtaParams
        {
            Enabled = true, LengthM = 6, MuX = 1.2, MuY = 0.8, Iterative = true,
            PsiX = 0.4, PsiY = 0.6, SlendernessThreshold = 20,
        };
        Assert.True(expected == vm.ToParams().Eta);

        vm.EtaEnabled = false;
        Assert.Null(vm.ToParams().Eta);
    }

    [Fact]
    public void ManualForces_OnlySavedWhenAllowed()
    {
        var vm = new RebarDesignParamsVM();
        vm.UseManualForces = true;
        vm.N = -500;
        vm.Mx = -100;
        vm.My = 25;

        var p = vm.ToParams();
        Assert.True(p.UseManualForces);
        Assert.Equal(-500, p.N, 9);
        Assert.Equal(-100, p.Mx, 9);
        Assert.Equal(25, p.My, 9);

        // Пакетный подбор берёт усилия из набора целиком — ручные усилия не сохраняются.
        vm.AllowManualForces = false;
        Assert.False(vm.ManualForcesActive);
        Assert.False(vm.ToParams().UseManualForces);
    }
}
