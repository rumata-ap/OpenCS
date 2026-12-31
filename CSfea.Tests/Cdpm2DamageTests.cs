using CSfea.Materials;

namespace CSfea.Tests;

public class Cdpm2DamageTests
{
    private static readonly Cdpm2Plasticity Model = new(30000, .2, 30, 3);
    private static readonly Cdpm2Damage Damage = new(Model, .1, 100, .0001);

    [Fact]
    public void TensorDamageIsInvariantUnderRotation()
    {
        Cdpm2DamageResult shear = default, principal = default;
        for (int i = 1; i <= 80; i++)
        {
            double e = i * .000005;
            shear = Damage.Evaluate(new(0, 0, 0, 2 * e), shear.State);
            principal = Damage.Evaluate(new(e, -e, 0), principal.State);
            Assert.Equal(Status.Success, shear.Status);
            Assert.Equal(Status.Success, principal.Status);
            Assert.Equal(principal.State.Tension.Omega, shear.State.Tension.Omega, 9);
            Assert.Equal((principal.Nominal.Xx - principal.Nominal.Yy) / 2, shear.Nominal.Xy, 8);
        }
        Assert.Equal(.32451037765, shear.State.Tension.Omega, 9);
    }

    [Theory]
    [InlineData(50, -.59254648791403, 3.34405860527285)]
    [InlineData(100, -1.26361865022475, 3.1541355864625)]
    public void OofemNominalMixedHistory(double h, double xx, double xy)
    {
        var material = new Cdpm2Damage(Model, .1, h, .0001, norm: Cdpm2DamageNorm.OofemEngineering);
        Strain6 end = new(.00012, -.00015, .00009, .00042, -.00023, .00037);
        Cdpm2DamageResult x = default;
        for (int i = 1; i <= 120; i++)
        {
            x = material.Evaluate(end * (i / 120.0), x.State);
            Assert.Equal(Status.Success, x.Status);
            Assert.Equal(0, x.State.Compression.K1);
        }
        Assert.InRange(Math.Abs(xx - x.Nominal.Xx), 0, 5e-8);
        Assert.InRange(Math.Abs(xy - x.Nominal.Xy), 0, 5e-8);
    }

    [Fact]
    public void EquivalentStrainAtStrength()
    {
        Assert.Equal(.0001, Model.EquivalentStrain(new(3, 0, 0)), 14);
        Assert.Equal(.0001, Model.EquivalentStrain(new(-30, 0, 0)), 14);
        Assert.Equal(.0001, Model.EquivalentStrain(new(0, 0, 0, 2.97739694406251)), 14);
        Assert.Equal(0, Model.EquivalentStrain(new(-10, -10, -10)));
    }

    [Fact]
    public void RepeatedAndZeroPrincipalStresses()
    {
        // 2I - 5 n⊗n при n=(1,2,2)/3. Сжатие только вдоль n.
        var (p, alpha) = Cdpm2Damage.Split(new(13d / 9, -2d / 9, -2d / 9, -10d / 9, -20d / 9, -10d / 9));
        Assert.Equal(9d / 17, alpha, 13);
        Stress6 expected = new(16d / 9, 10d / 9, 10d / 9, -4d / 9, -8d / 9, -4d / 9);
        for (int j = 0; j < 6; j++) Assert.Equal(expected[j], p[j], 13);
        (p, alpha) = Cdpm2Damage.Split(new(0, 0, 0, -2));
        Assert.Equal(.5, alpha, 13);
        Assert.Equal(1, p.Xx, 13);
        Assert.Equal(-1, p.Xy, 13);
        Assert.Equal(0, p.Zz);
        Assert.Equal((default(Stress6), 0d), Cdpm2Damage.Split(default));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void OpeningFollowsBothSegmentsAndCompleteFailure(double h)
    {
        var material = new Cdpm2Damage(Model, .06, h, .0001);
        Cdpm2DamageResult x = default;
        bool first = false, second = false;
        for (int i = 1; i <= 600; i++)
        {
            var prev = x.State;
            x = material.Evaluate(new(i * .000002, 0, 0), prev);
            Assert.Equal(Status.Success, x.Status);
            var t = x.State.Tension;
            Assert.True(t.Omega >= prev.Tension.Omega);
            Assert.Equal(0, x.State.Compression.Omega);
            if (t.Omega == 0) continue;
            double w = (t.K1 + t.Omega * t.K2) * h;
            double strength = w <= .009 ? 3 - 2.1 * w / .009 : .9 * Math.Max(0, .06 - w) / .051;
            Assert.Equal(strength, 30000 * t.K * (1 - t.Omega), 10);
            first |= w < .009;
            second |= w > .009 && w < .06;
        }
        Assert.True(first && second);
        Assert.Equal(1, x.State.Tension.Omega);
        Assert.Equal(default, x.Nominal);
    }

    [Fact]
    public void CompressionExponentialIsIndependentOfBandWidth()
    {
        Strain6 e = new(-.00332400035121988, .0021741002985368975, .0021741002985368975);
        var x = Damage.Evaluate(e, default);
        Assert.Equal(Status.Success, x.Status);
        var c = x.State.Compression;
        Assert.InRange(c.Omega, .001, .99);
        Assert.Equal(.0001002 / 15, c.K2, 12);
        Assert.Equal(-30 * Math.Exp(-(c.K1 + c.Omega * c.K2) / .0001), x.Nominal.Xx, 7);
        var y = new Cdpm2Damage(Model, .1, 50, .0001).Evaluate(e, default);
        Assert.Equal(c, y.State.Compression);
        Assert.Equal(x.Nominal.Xx, y.Nominal.Xx, 8);
        var zero = Damage.Evaluate(x.State.Plasticity.Plastic, x.State);
        Assert.Equal(0, zero.State.EquivalentC, 13);
        var repeated = Damage.Evaluate(e, zero.State);
        Assert.Equal(Status.Success, repeated.Status);
        Assert.Equal(c.Omega, repeated.State.Compression.Omega, 10);
        Assert.Equal(x.Nominal.Xx, repeated.Nominal.Xx, 8);
    }

    [Fact]
    public void CrackClosesWithoutHealingOrPrePeakCompressiveDamage()
    {
        Cdpm2DamageResult x = default;
        for (int i = 1; i <= 150; i++)
            x = Damage.Evaluate(new(i * .000002, 0, 0), x.State);
        Assert.True(x.State.Tension.Omega > 0);
        var residual = x.State.Plasticity.Plastic;
        var unloaded = Damage.Evaluate(residual, x.State);
        Assert.Equal(Status.Success, unloaded.Status);
        Assert.Equal(default, unloaded.Nominal);
        Assert.Equal(x.State.Tension, unloaded.State.Tension);
        var closed = Damage.Evaluate(residual - new Strain6(.00001, 0, 0), unloaded.State);
        Assert.Equal(Status.Success, closed.Status);
        Assert.True(closed.Nominal.Xx < 0);
        Assert.Equal(closed.Effective, closed.Nominal);
        Assert.Equal(x.State.Tension, closed.State.Tension);
        Assert.Equal(0, closed.State.Compression.K1);
        var reopened = Damage.Evaluate(residual - new Strain6(-.00001, 0, 0), unloaded.State);
        Assert.Equal(reopened.Effective.Xx * (1 - x.State.Tension.Omega), reopened.Nominal.Xx, 12);
        var failure = Damage.Evaluate(new(double.NaN, 0, 0), closed.State);
        Assert.Equal(Status.InvalidInput, failure.Status);
        Assert.Equal(closed.State, failure.State);
    }
}
