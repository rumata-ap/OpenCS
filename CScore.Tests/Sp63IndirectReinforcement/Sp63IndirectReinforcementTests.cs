using System;
using CScore;
using CScore.Sp63.IndirectReinforcement;
using Xunit;

namespace CScore.Tests.Sp63IndirectReinforcement;

/// <summary>Тесты Приложения И СП 63.13330.2018 (ред. Изм. № 1) и формулы (8.86).</summary>
public sealed class Sp63IndirectReinforcementTests
{
    static MaterialChars CreateB25Concrete() => new()
    {
        Tag = "B25",
        Type = MatType.Concrete,
        TypeCalc = CalcType.N,
        Class = 25,
        E = 30_000_000,       // 30 000 МПа = 30e6 кПа
        Fc = -14_500,         // Rb = 14.5 МПа = 14 500 кПа
        Ft = 1_050,           // Rbt = 1.05 МПа
        Ec0 = -0.002,
        Ec1 = -(0.6 * 14_500 / 30_000_000.0),
        Ec1Red = -0.0015,
        Ec2 = -0.0035,
        Et0 = 0.0001,
        Et1 = 0.00006,
        Et1Red = 0.00008,
        Et2 = 0.00015,
    };

    [Fact]
    public void MuXy_Formula886_MatchesManualCalculation()
    {
        // 5 стержней ∅8 (As = 50.265 мм² = 5.0265e-5 м²) в каждом направлении,
        // длина 0.34 м, площадь ядра 0.34 × 0.34 = 0.1156 м², шаг s = 0.08 м.
        var mesh = new Sp63IndirectMeshParams(
            Nx: 5, Asx: 5.0265e-5, Lx: 0.34,
            Ny: 5, Asy: 5.0265e-5, Ly: 0.34,
            AreaEf: 0.34 * 0.34,
            Spacing: 0.08);

        double expected = (5 * 5.0265e-5 * 0.34 + 5 * 5.0265e-5 * 0.34) / (0.1156 * 0.08);
        Assert.Equal(expected, Sp63IndirectReinforcementFormulas.MuXy(mesh), 10);
    }

    [Fact]
    public void Compute_B25_MatchesAppendixIFormulas()
    {
        // Rb = 14.5 МПа, Rs,xy = 350 МПа, μxy = 0.02, εb0 = 0.002, εb2 = 0.0035
        double rb = 14_500.0;
        double rsxy = 350_000.0;
        double mu = 0.02;
        double e0 = 0.002;
        double e2 = 0.0035;

        double expectedAlpha = (mu * 350.0) / (14.5 + 10.0);              // 7.0 / 24.5 = 2/7
        double expectedPhi = 1.0 / (0.23 + expectedAlpha);
        double expectedRbRed = rb + expectedPhi * mu * rsxy;              // < 2*Rb
        double expectedEps0Red = e0 + 0.02 * expectedAlpha;
        double expectedEps2Red = e2 * (expectedEps0Red / e0);
        double expectedNu0 = rb / expectedRbRed;

        var res = Sp63IndirectReinforcementFormulas.Compute(rb, e0, e2, mu, rsxy);

        Assert.Equal(expectedAlpha, res.AlphaRed, 10);
        Assert.Equal(expectedPhi, res.Phi, 10);
        Assert.False(res.IsRbRedCapped);
        Assert.Equal(expectedRbRed, res.RbRed, 8);
        Assert.Equal(expectedEps0Red, res.EpsB0Red, 10);
        Assert.Equal(expectedEps2Red, res.EpsB2Red, 10);
        Assert.Equal(expectedNu0, res.Nu0, 10);
    }

    [Fact]
    public void Compute_HighMu_CapsRbRedAtTwoRb()
    {
        var res = Sp63IndirectReinforcementFormulas.Compute(
            rbKpa: 14_500, epsB0: 0.002, epsB2: 0.0035, muXy: 0.10, rsxyKpa: 350_000);

        Assert.True(res.IsRbRedCapped);
        Assert.Equal(29_000.0, res.RbRed, 8);
        Assert.Equal(0.5, res.Nu0, 10);
    }

    [Fact]
    public void Compute_ZeroMu_ReturnsUnmodifiedConcrete()
    {
        var res = Sp63IndirectReinforcementFormulas.Compute(
            rbKpa: 14_500, epsB0: 0.002, epsB2: 0.0035, muXy: 0.0, rsxyKpa: 350_000);

        Assert.Equal(0.0, res.AlphaRed, 12);
        Assert.False(res.IsRbRedCapped);
        Assert.Equal(14_500.0, res.RbRed, 8);
        Assert.Equal(0.002, res.EpsB0Red, 12);
        Assert.Equal(0.0035, res.EpsB2Red, 12);
        Assert.Equal(1.0, res.Nu0, 12);
    }

    [Fact]
    public void InvalidInputs_ThrowArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Sp63IndirectReinforcementFormulas.MuXy(new Sp63IndirectMeshParams(4, 1e-4, 0.3, 4, 1e-4, 0.3, 0.0, 0.1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Sp63IndirectReinforcementFormulas.MuXy(new Sp63IndirectMeshParams(4, 1e-4, 0.3, 4, 1e-4, 0.3, 0.1, -0.05)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Sp63IndirectReinforcementFormulas.Compute(0, 0.002, 0.0035, 0.01, 350_000));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Sp63IndirectReinforcementFormulas.Compute(14_500, 0.002, 0.0035, -0.01, 350_000));
    }

    [Fact]
    public void CreateConfinedChars_RejectsNonConcrete()
    {
        var steel = new MaterialChars { Type = MatType.ReSteelF, Fc = -350_000, E = 200_000_000 };
        Assert.Throws<ArgumentException>(() =>
            Sp63IndirectReinforcementMaterial.CreateConfinedChars(steel, 0.01, 350_000));
    }

    [Fact]
    public void BuildL2_ConfinedConcrete_MatchesReducedPeakAndZeroMuParity()
    {
        var b25 = CreateB25Concrete();
        var (confined, res) = Sp63IndirectReinforcementMaterial.CreateConfinedChars(b25, 0.015, 350_000);
        var dL2 = Sp63IndirectReinforcementMaterial.BuildL2(b25, 0.015, 350_000);

        static double SigAt(Diagramm d, double eps)
        {
            d.Ic.Derivative(eps, out double sig);
            return sig;
        }

        Assert.Equal(DiagrammType.L2, dL2.Type);
        Assert.Equal(-res.RbRed, SigAt(dL2, confined.Ec1Red), 6);
        Assert.Equal(-res.RbRed, SigAt(dL2, -res.EpsB2Red), 6);

        var dBase = b25.D2L();
        var dZero = Sp63IndirectReinforcementMaterial.BuildL2(b25, 0.0, 350_000);
        Assert.Equal(SigAt(dBase, -0.0015), SigAt(dZero, -0.0015), 6);
        Assert.Equal(SigAt(dBase, -0.0035), SigAt(dZero, -0.0035), 6);
    }

    [Fact]
    public void BuildL3_ConfinedConcrete_MatchesReducedPoints()
    {
        var b25 = CreateB25Concrete();
        var (confined, res) = Sp63IndirectReinforcementMaterial.CreateConfinedChars(b25, 0.015, 350_000);
        var dL3 = Sp63IndirectReinforcementMaterial.BuildL3(b25, 0.015, 350_000);

        static double SigAt(Diagramm d, double eps)
        {
            d.Ic.Derivative(eps, out double sig);
            return sig;
        }

        Assert.Equal(DiagrammType.L3, dL3.Type);
        Assert.Equal(-0.6 * res.RbRed, SigAt(dL3, confined.Ec1), 5);
        Assert.Equal(-res.RbRed, SigAt(dL3, -res.EpsB0Red), 5);
        Assert.Equal(-res.RbRed, SigAt(dL3, -res.EpsB2Red), 5);
    }

    [Fact]
    public void BuildSp63_ConfinedConcrete_UsesReducedPeakAndEps0Override()
    {
        var b25 = CreateB25Concrete();
        var (_, res) = Sp63IndirectReinforcementMaterial.CreateConfinedChars(b25, 0.015, 350_000);
        var dSp63 = Sp63IndirectReinforcementMaterial.BuildSp63(b25, 0.015, 350_000);

        Assert.Equal(DiagrammType.SP63, dSp63.Type);
        // Пик криволинейной диаграммы должен быть в (−εb0,red, −Rb,red),
        // а не пересчитан к обычному бетону по формуле (Г.8).
        Assert.True(res.EpsB0Red > Math.Abs(b25.Ec0));
        dSp63.Ic.Derivative(-res.EpsB0Red, out double peakSig);
        Assert.Equal(-res.RbRed, peakSig, 1);
    }
}
