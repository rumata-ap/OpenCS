using CSfea.Materials;

namespace CSfea.Tests;

public class Cdpm2TangentTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly Cdpm2Plasticity Model = new(30000, .2, 30, 3);
    private static readonly Cdpm2Damage Damage = new(Model, .1, 100, .0001);
    private static readonly Strain6 Mix = new(.00012, -.00015, .00009, .00042, -.00023, .00037);
    private static readonly Strain6 Compression = new(-.00332400035121988, .0021741002985368975, .0021741002985368975);

    [Theory]
    [InlineData("elastic")]
    [InlineData("pre")]
    [InlineData("mix")]
    [InlineData("engineering")]
    [InlineData("apex")]
    [InlineData("hydro")]
    [InlineData("hydroC")]
    [InlineData("compression")]
    [InlineData("both")]
    [InlineData("second")]
    [InlineData("open")]
    [InlineData("repeated")]
    public void ColumnsFromFixedHistory(string path)
    {
        var material = path == "engineering" ? new Cdpm2Damage(Model, .1, 100, .0001, norm: Cdpm2DamageNorm.OofemEngineering) : Damage;
        var state = default(Cdpm2DamageState);
        Strain6 e = path switch
        {
            "elastic" => Mix * .01,
            "pre" => new(-.001556, .000735, .00071, .00008, .00003, .00004),
            "apex" => new(0, .0003, .0003),
            "hydroC" => new(-.003, -.003, -.003),
            "hydro" => new(.0002, .0002, .0002),
            "both" => Compression - new Strain6(0, -.00003, .00001, .00008, .00002, -.00005),
            "compression" => Compression - new Strain6(0, .000015, .000035, .00008, .00002, -.00005),
            "second" => new(.00045, 0, 0),
            "open" => new(.0015, 0, 0),
            _ => Mix
        };
        if (path is "mix" or "engineering" or "repeated")
        {
            for (int i = 1; i <= 90; i++)
            {
                var step = material.Evaluate(Mix * (i / 120.0), state);
                Assert.Equal(Status.Success, step.Status);
                state = step.State;
            }
            if (path == "repeated")
            {
                var strain = new IsotropicElasticity(30000, .2).Strain(new Stress6(13d / 9, -2d / 9, -2d / 9, -10d / 9, -20d / 9, -10d / 9));
                e = state.Plasticity.Plastic - strain * (-1);
            }
        }
        var matrix = new double[36];
        var x = material.Evaluate(e, state, matrix);
        Assert.Equal(Status.Success, x.Status);
        Assert.Equal(material.Evaluate(e, state), x);
        var columns = new Cdpm2Derivative[6];
        var y = Model.Evaluate(e, state.Plasticity, columns);
        Assert.Equal(Status.Success, y.Status);
        output.WriteLine($"{path} {y.Branch} k={y.State.Kp:G6} t={x.State.Tension.Omega:G6} c={x.State.Compression.Omega:G6} a={x.State.Alpha:G6}");
        Assert.Equal(path switch
        {
            "elastic" or "repeated" => Branch.Elastic,
            "apex" or "hydro" or "hydroC" => Branch.Apex,
            _ => Branch.Smooth
        }, y.Branch);
        if (path == "both")
        {
            Assert.True(x.State.Alpha is > 0 and < 1);
            Assert.True(x.State.Tension.Omega > 0 && x.State.Compression.Omega > 0);
        }
        if (path == "mix") Assert.True(Math.Abs(matrix[1] - matrix[6]) > 1);
        // Для κp дополнительно берём промежуточный шаг из-за вычитания близких чисел.
        double[] steps = [1e-7, 1e-8, 1e-9, 3e-8];
        var worst = new double[steps.Length];
        var failures = new List<string>();
        for (int j = 0; j < 6; j++)
        {
            var col = columns[j];
            var errors = new double[4, steps.Length];
            for (int m = 0; m < steps.Length; m++)
            {
                double h = steps[m];
                var d = Strain6.Unit(j) * h;
                var plus = material.Evaluate(e - d * (-1), state);
                var minus = material.Evaluate(e - d, state);
                Assert.Equal(Status.Success, plus.Status);
                Assert.Equal(Status.Success, minus.Status);
                double Error(Func<int, double> exact, Func<Cdpm2DamageResult, int, double> read, int size = 6)
                {
                    double norm = 1, error = 0;
                    for (int i = 0; i < size; i++)
                    {
                        norm = Math.Max(norm, Math.Abs(exact(i)));
                        error = Math.Max(error, Math.Abs(exact(i) - (read(plus, i) - read(minus, i)) / (2 * h)));
                    }
                    return error / norm;
                }
                errors[0, m] = Error(i => matrix[6 * i + j], (r, i) => r.Nominal[i]);
                errors[1, m] = Error(i => col.Effective[i], (r, i) => r.Effective[i]);
                errors[2, m] = Error(i => col.Plastic[i], (r, i) => r.State.Plasticity.Plastic[i]);
                errors[3, m] = Error(i => col.Kp, (r, i) => r.State.Plasticity.Kp, 1);
                worst[m] = Math.Max(worst[m], errors[0, m]);
            }
            for (int q = 0; q < 4; q++)
                if (Enumerable.Range(0, q == 3 ? steps.Length : 3).Count(m => errors[q, m] <= 1e-7) < 2)
                    failures.Add($"j={j} q={q} {errors[q, 0]:E2} {errors[q, 1]:E2} {errors[q, 2]:E2} {errors[q, 3]:E2}");
        }
        output.WriteLine(string.Join(" ", worst.Select(w => w.ToString("E3"))));
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.15)]
    [InlineData(1)]
    public void OneSidedOpeningSlopes(double fraction)
    {
        double lo = 0, hi = .0015;
        var state = default(Cdpm2DamageState);
        if (fraction == 1)
        {
            for (int i = 1; i <= 1000; i++)
            {
                hi = i * 2e-6;
                var step = At(hi);
                if (step.State.Tension.Omega == 1) break;
                state = step.State;
                lo = hi;
            }
        }
        Cdpm2DamageResult At(double e, double[]? matrix = null)
        {
            var result = Damage.Evaluate(new(e, 0, 0), state, matrix);
            Assert.Equal(Status.Success, result.Status);
            return result;
        }
        bool Above(double e)
        {
            var t = At(e).State.Tension;
            return fraction switch
            {
                0 => t.Omega > 0,
                1 => t.Omega == 1,
                _ => t.K1 + t.Omega * t.K2 > .001 * fraction
            };
        }
        for (int i = 0; i < 52; i++)
        {
            double mid = (lo + hi) / 2;
            if (Above(mid)) hi = mid;
            else lo = mid;
        }
        Assert.False(Above(lo));
        Assert.True(Above(hi));
        double Slope(double h)
        {
            double e = lo + h * .001;
            var matrix = new double[36];
            var center = At(e, matrix);
            Assert.Equal(h > 0, Above(e));
            var first = At(e + h);
            var second = At(e + 2 * h);
            for (int i = 0; i < 6; i++)
            {
                double fd = (-3 * center.Nominal[i] + 4 * first.Nominal[i] - second.Nominal[i]) / (2 * h);
                Assert.InRange(Math.Abs(fd - matrix[6 * i]), 0, .001 + 1e-6 * Math.Abs(fd));
            }
            return matrix[0];
        }
        double left = Slope(-1e-9), right = Slope(1e-9);
        output.WriteLine($"{fraction} e={lo:G12} Dxx={left:G9} / {right:G9}");
        Assert.True(Math.Abs(left - right) > 1);
    }

    [Fact]
    public void ZeroStressSelectsClosureAndReloadingPreservesDamage()
    {
        var matrix = new double[36];
        foreach (var e in new[] { Mix, Compression })
        {
            var state = Damage.Evaluate(e, default).State;
            var zero = state.Plasticity.Plastic;
            var unloaded = Damage.Evaluate(zero, state, matrix);
            Assert.Equal(Status.Success, unloaded.Status);
            Assert.Equal(default, unloaded.Nominal);
            const double h = 1e-9;
            var closed = Damage.Evaluate(zero - Strain6.Unit(0) * h, state);
            var opened = Damage.Evaluate(zero - Strain6.Unit(0) * (-h), state);
            Assert.Equal(Status.Success, closed.Status);
            Assert.Equal(Status.Success, opened.Status);
            Assert.Equal(matrix[0], -closed.Nominal.Xx / h, 4);
            Assert.Equal((1 - state.Tension.Omega) * 100000 / 3, opened.Nominal.Xx / h, 4);
            var reloaded = Damage.Evaluate(zero - Strain6.Unit(0) * 1e-5, unloaded.State, matrix);
            Assert.Equal(Status.Success, reloaded.Status);
            Assert.Equal(state.Compression.Omega, reloaded.State.Compression.Omega);
            Assert.Equal((1 - state.Compression.Omega) * 100000 / 3, matrix[0], 6);
        }
    }

    [Fact]
    public void CompressionMeridianHasTwoDirectionalSlopes()
    {
        var columns = new Cdpm2Derivative[6];
        var x = Model.Evaluate(Compression, default, columns);
        Assert.Equal(Branch.Smooth, x.Branch);
        const double h = 1e-9;
        var d = Strain6.Unit(4) * h;
        var a = Model.Evaluate(Compression - d, default);
        var b = Model.Evaluate(Compression - d * (-1), default);
        Assert.Equal(Branch.Smooth, a.Branch);
        Assert.Equal(Branch.Smooth, b.Branch);
        Assert.True(a.State.Kp > x.State.Kp);
        Assert.Equal(a.State.Kp, b.State.Kp, 12);
        Assert.Equal(0, columns[4].Kp, 10);
    }

    [Fact]
    public void TangentRotatesWithShear()
    {
        var shear = new double[36];
        var principal = new double[36];
        var x = Damage.Evaluate(new(0, 0, 0, .0008), default, shear);
        var y = Damage.Evaluate(new(.0004, -.0004, 0), default, principal);
        Assert.Equal(Status.Success, x.Status);
        Assert.Equal(Status.Success, y.Status);
        Assert.True(x.State.Tension.Omega > 0);
        Assert.Equal((principal[0] - principal[1] - principal[6] + principal[7]) / 4, shear[21], 6);
    }

    [Fact]
    public void RejectsWrongBufferAndLeavesFailedTrialUntouched()
    {
        var state = Damage.Evaluate(Mix, default).State;
        Assert.Throws<ArgumentException>(() => Damage.Evaluate(Mix, state, new double[35]));
        var matrix = Enumerable.Repeat(42d, 36).ToArray();
        var result = Damage.Evaluate(new(double.NaN, 0, 0), state, matrix);
        Assert.Equal(Status.InvalidInput, result.Status);
        Assert.Equal(state, result.State);
        Assert.All(matrix, value => Assert.Equal(42, value));
    }

    [Fact]
    public void ZeroPrincipalStressSelectsNegativeSide()
    {
        var opened = Damage.Evaluate(new(.00025, 0, 0), default);
        Assert.Equal(Status.Success, opened.Status);
        Assert.True(opened.State.Tension.Omega > 0);
        var residual = opened.State.Plasticity.Plastic;
        var state = Damage.Evaluate(residual, opened.State).State;
        var e = residual with { Xy = .00004 };
        var matrix = new double[36];
        var x = Damage.Evaluate(e, state, matrix);
        Assert.Equal(Status.Success, x.Status);
        Assert.Equal(0, x.Effective.Zz);
        const double h = 1e-9;
        var lower = Damage.Evaluate(e - Strain6.Unit(2) * h, state);
        var upper = Damage.Evaluate(e - Strain6.Unit(2) * (-h), state);
        Assert.Equal(Status.Success, lower.Status);
        Assert.Equal(Status.Success, upper.Status);
        Assert.Equal(matrix[14], -lower.Nominal.Zz / h, 4);
        Assert.Equal(matrix[14] * (1 - state.Tension.Omega), upper.Nominal.Zz / h, 4);
    }
}
