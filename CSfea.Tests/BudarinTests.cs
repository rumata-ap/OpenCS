using CSfea.Materials;

namespace CSfea.Tests;

public class BudarinTests
{
    private static readonly BudarinPlasticity Model = new(30000, .2, 30, 3, 35, -75, .4, .15, .08, .00275, 2, .000001);

    // Эталоны получены одномерным решением по p с исключением X, λ, q и k.
    // Знак задаёт меридиан, а не знак нормы девиатора.
    [Theory]
    [InlineData(1, -82.83581500324763, 20.945750821708128, .0369109598769187, -86.89169619395462)]
    [InlineData(-1, -84.26515354278743, 22.10064946510443, .008154579105439555, -85.90142140527493)]
    public void CapMatchesScalarReduction(int sign, double p, double q, double k, double x)
    {
        double h = -100 / Math.Sqrt(3), a = sign * 30 / Math.Sqrt(6);
        var strain = new IsotropicElasticity(30000, .2).Strain(new(h + 2 * a, h - a, h - a));
        var step = Model.Evaluate(strain, Model.Initial);
        Assert.True(step.Success);
        Assert.InRange(Math.Abs(Math.Sqrt(3) * step.Effective.P - p), 0, 1e-8);
        Assert.InRange(Math.Abs(Math.Sqrt(2 * step.Effective.J2) - q), 0, 1e-8);
        Assert.InRange(Math.Abs(step.State.Kp - k), 0, 1e-9);
        Assert.InRange(Math.Abs(step.State.X - x), 0, 1e-8);
    }

    [Fact]
    public void BeyondTrialTensionBoundaryHasRegularRoot()
    {
        // (2.42) выполнено для предиктора. В конечной точке q>0 и активна g_shear.
        // Здесь проверяется существование корня именно для печатной (2.50).
        double[] trial = [6, 1, 0, -75];
        double[] u = [4.805543541657126, .21008726106871603, 145.78524144540089, -75, 7.508449046989378e-6];
        double[] residual = new double[5];
        Assert.True(Model.Linearize(trial, 1, u, residual, new double[25]));
        Assert.All(residual, value => Assert.InRange(Math.Abs(value), 0, 1e-9));
    }

    [Fact]
    public void StrengthAnchorsAndCap()
    {
        foreach (var s in new Stress6[] { new(3, 0, 0), new(-30, 0, 0), new(-35, -35, 0) })
            Assert.InRange(Math.Abs(Model.Yield(s, 1, -120)), 0, 1e-12);
        double Hydro(double p)
        {
            double s = p / Math.Sqrt(3);
            return Model.Yield(new(s, s, s), 0, -75);
        }
        Assert.True(Hydro(-74) < 0);
        Assert.InRange(Math.Abs(Hydro(-75)), 0, 1e-10);
        Assert.True(Hydro(-76) > 0);
    }

    [Theory]
    [InlineData(-12, 21, .3)]
    [InlineData(-35, 40, .6)]
    [InlineData(-65, 20, .5)]
    [InlineData(.3, 2, 1.2)]
    public void LocalJacobian(double p, double q, double k)
    {
        double[] trial = [p, q, k, -75, 0], u = (double[])trial.Clone();
        double[] r = new double[5], j = new double[25], plus = new double[5], minus = new double[5];
        Assert.True(Model.Linearize(trial, .8, u, r, j));
        Assert.All(r[..4], x => Assert.Equal(0, x));
        u[4] = 2e-6;
        Assert.True(Model.Linearize(trial, .8, u, r, j));
        Assert.True(r[2] > 0);
        if (p == -65) Assert.True(r[3] < 0);
        for (int c = 0; c < 5; c++)
        {
            int passes = 0;
            foreach (double scale in new[] { 1e-5, 1e-6, 1e-7 })
            {
                double old = u[c], h = scale * (c == 4 ? 1e-5 : Math.Max(1, Math.Abs(old)));
                u[c] = old + h;
                Assert.True(Model.Linearize(trial, .8, u, plus, j));
                u[c] = old - h;
                Assert.True(Model.Linearize(trial, .8, u, minus, j));
                u[c] = old;
                Assert.True(Model.Linearize(trial, .8, u, r, j));
                bool ok = true;
                for (int i = 0; i < 5; i++)
                {
                    double exact = j[5 * i + c];
                    ok &= Math.Abs((plus[i] - minus[i]) / (2 * h) - exact) <= 2e-6 * Math.Max(1, Math.Abs(exact));
                }
                if (ok) passes++;
            }
            Assert.True(passes >= 2, $"column {c}");
        }
    }

    [Fact]
    public void RepeatedShearAndRollback()
    {
        var state = Model.Initial;
        var end = new Strain6(-.0003, 0, 0, .0015);
        for (int i = 1; i <= 50; i++)
        {
            var step = Model.Evaluate(end * (i / 50.0), state);
            Assert.True(step.Success && step.State.Kp >= state.Kp, $"step {i}");
            state = step.State;
        }
        Assert.True(state.Kp > 0);
        foreach (var e in new Strain6[] { new(.001, .001, .001), new(-.003, -.003, -.003), new(double.NaN, 0, 0) })
        {
            var rejected = Model.Evaluate(e - state.Plastic * -1, state);
            Assert.False(rejected.Success);
            Assert.Equal(state, rejected.State);
        }
        Assert.Equal(state, Model.Evaluate(end, state).State);
    }

    [Fact]
    public void NoHeapAllocationAndParallelRepeatability()
    {
        Strain6 input = new(-.0015, -.0014, -.0014);
        var expected = Model.Evaluate(input, Model.Initial);
        Assert.True(expected.Success);
        Parallel.For(0, 256, _ => Assert.Equal(expected, Model.Evaluate(input, Model.Initial)));
        long before = GC.GetAllocatedBytesForCurrentThread();
        int iterations = 0;
        for (int i = 0; i < 1000; i++)
            iterations += Model.Evaluate(input, Model.Initial).Iterations;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(expected.Iterations * 1000, iterations);
    }

    [Fact]
    public void CapEvolutionMatchesPlasticTrace()
    {
        var state = Model.Initial;
        for (int i = 1; i <= 10; i++)
        {
            var step = Model.Evaluate(new Strain6(-.0015, -.0014, -.0014) * (i * .1), state);
            Assert.True(step.Success);
            state = step.State;
            Assert.InRange(Math.Abs(state.X + 75 - 20000 * state.Plastic.Trace), 0, 1e-8);
        }
        Assert.True(state.X < -75);
    }

    [Fact]
    public void InverseUniaxialStep()
    {
        // Обратная задача при k=1/4: σxx=−Rb√c, Δλ=k xh/‖m‖, ε=S:σ+Δλ m.
        var step = Model.Evaluate(new(-.001151901325291756, .0003554019680527594, .0003554019680527594), Model.Initial);
        Assert.True(step.Success);
        Assert.InRange(Math.Abs(step.State.Kp - .25), 0, 1e-9);
        Assert.InRange(Math.Abs(step.Effective.Xx + 27.407883238638746), 0, 1e-8);
        Assert.InRange(Math.Abs(step.Effective.Yy), 0, 1e-8);
    }

    [Theory]
    [InlineData(-.0003, 0, .0015)]
    [InlineData(-.0015, -.0014, 0)]
    public void ReturnAndUnload(double axial, double lateral, double shear)
    {
        Strain6 e = new(axial, lateral, lateral, shear);
        var step = Model.Evaluate(e, Model.Initial);
        Assert.True(step.Success && step.State.Kp > 0, step.ToString());
        Assert.InRange(Math.Abs(Model.Yield(step.Effective, step.State.Kp, step.State.X)), 0, 1e-8);
        if (lateral < 0) Assert.True(step.State.X < -75);
        else Assert.Equal(-75, step.State.X);
        var elastic = new IsotropicElasticity(30000, .2);
        var recovered = elastic.Stress(e - step.State.Plastic);
        for (int i = 0; i < 6; i++)
            Assert.InRange(Math.Abs(recovered[i] - step.Effective[i]), 0, 1e-9);
        var unload = Model.Evaluate(e - elastic.Strain(step.Effective) * .01, step.State);
        Assert.True(unload.Success);
        Assert.Equal(step.State, unload.State);
    }
}
