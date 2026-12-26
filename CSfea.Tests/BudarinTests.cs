using CSfea.Materials;

namespace CSfea.Tests;

public class BudarinTests
{
    private static readonly BudarinPlasticity Model = new(30000, .2, 30, 3, 35, -75, .4, .15, .08, .00275, 2, .000001);
    private static readonly IsotropicElasticity Elastic = new(30000, .2);

    private static Strain6 Trial(double p, double signedQ)
    {
        double h = p / Math.Sqrt(3), a = signedQ / Math.Sqrt(6);
        return Elastic.Strain(new(h + 2 * a, h - a, h - a));
    }

    // Обратные задачи и независимые скалярные решения из заметки 09.
    [Theory]
    [InlineData(6, 1, 4.805543541657, .210087261069, 145.7852414454)]
    [InlineData(6, -1, 4.914362898262, .246970733305, 34.3008415496)]
    [InlineData(6.607330852974, 1, 5.089468320253, .000034555129, 186.6660248988)]
    [InlineData(6.607430852973505, 1, 5.089514966270, 0, 186.6728040595)]
    [InlineData(6.607530852974, 1, 5.089514966270, 0, 186.6772989271)]
    [InlineData(6, 0, 5.089514966270, 0, 49.077383699929)]
    [InlineData(-80, 0, -77.046349259880, 0, .003329599095, 0, -77.046349259880)]
    [InlineData(-54.235508854592, 40.993390041886, -54.235181983650, 30.993463600786, 1.041834456545, 1, -75.000226462831)]
    [InlineData(-54.234508854592, 40.993390041886, -54.234508854592, 30.993390041886, 1.041835276674, 1)]
    [InlineData(-54.233827534300, 40.993390038349, -54.234094753362, 30.993390038349, 1.041835591910, 1)]
    [InlineData(-54.233663004411, 40.993390036434, -54.233994753362, 30.993390036434, 1.041835668038, 1)]
    [InlineData(-54.233562992694, 40.993390034107, -54.233894753362, 30.993390034107, 1.041835744164, 1)]
    public void Transition(double pt, double qt, double p, double q, double k, double kn = 0, double x = -75)
    {
        var strain = Trial(pt, qt);
        var step = Model.Evaluate(strain, Model.Initial with { Kp = kn });
        Assert.True(step.Success, step.ToString());
        Assert.InRange(Math.Abs(Math.Sqrt(3) * step.Effective.P - p), 0, 1e-8);
        Assert.InRange(Math.Abs(Math.Sqrt(2 * step.Effective.J2) - q), 0, 1e-8);
        Assert.InRange(Math.Abs(step.State.Kp - k), 0, 1e-9 * Math.Max(1, k));
        Assert.InRange(Math.Abs(step.State.X - x), 0, 1e-8);
        Assert.InRange(Math.Abs(Model.Yield(step.Effective, step.State.Kp, step.State.X)), 0, 1e-8);
        var recovered = Elastic.Stress(strain - step.State.Plastic);
        for (int i = 0; i < 6; i++)
            Assert.InRange(Math.Abs(recovered[i] - step.Effective[i]), 0, 1e-9);
        Assert.Equal(step.State, Model.Evaluate(strain, step.State).State);
    }

    [Fact]
    public void HydrostaticCompressionThenShear()
    {
        var cap = Model.Evaluate(Trial(-80, 0), Model.Initial);
        Assert.True(cap.Success);
        var unloaded = Model.Evaluate(cap.State.Plastic, cap.State);
        Assert.True(unloaded.Success);
        Assert.Equal(cap.State, unloaded.State);
        const double q = 4.138483724392163;
        var gamma = Strain6.Unit(3) * (q / (Math.Sqrt(2) * Elastic.G));
        var before = Model.Evaluate(cap.State.Plastic - gamma * -.99999, cap.State);
        var after = Model.Evaluate(cap.State.Plastic - gamma * -1.00001, cap.State);
        Assert.True(before.Success && after.Success);
        Assert.Equal(cap.State, before.State);
        Assert.True(after.State.Kp > cap.State.Kp);
        Assert.Equal(cap.State.X, after.State.X);
    }

    [Fact]
    public void MeridianSweep()
    {
        // Сетка независимых проб. При qₜ ≤ 25 обе вершины меридианов
        // удовлетворяют достаточной оценке единственности возврата в P.
        foreach (double kn in new[] { 0, .35, 1 })
        foreach (double q in new[] { -25, -5, -.01, .01, 5, 25, 50 })
        for (int p = -160; p <= 40; p++)
        {
            var old = Model.Initial with { Kp = kn };
            var strain = Trial(p, q);
            var result = Model.Evaluate(strain, old);
            Assert.True(result.Success, $"p={p}, q={q}, k={kn}, iterations={result.Iterations}");
            var next = result.State;
            Assert.True(next.Kp >= kn && next.X <= old.X);
            double f = Model.Yield(result.Effective, next.Kp, next.X);
            if (next != old) Assert.InRange(Math.Abs(f), 0, 1e-8);
            else Assert.True(f <= 1e-10);
            var repeat = Model.Evaluate(strain, next);
            Assert.True(repeat.Success && repeat.State == next, $"repeat p={p}, q={q}, k={kn}, f={f}");
        }
    }

    [Fact]
    public void ScalarReturnSatisfiesFiveEquationsAtIntermediateAngles()
    {
        double[] trial = new double[4], u = new double[5], residual = new double[5], jacobian = new double[25];
        int checkedPoints = 0;
        for (int angle = 1; angle < 12; angle++)
        for (int pt = -120; pt <= 12; pt += 3)
        foreach (double qt in new[] { 1, 15, 45 })
        {
            double theta = Math.PI * angle / 36;
            double Principal(int i) => pt / Math.Sqrt(3) + qt * Math.Sqrt(2.0 / 3)
                * Math.Cos(theta + i * 2 * Math.PI / 3);
            var strain = Elastic.Strain(new(Principal(0), Principal(1), Principal(2)));
            var result = Model.Evaluate(strain, Model.Initial);
            Assert.True(result.Success, $"p={pt}, q={qt}, angle={angle}");
            double q = Math.Sqrt(2 * result.Effective.J2);
            if (q < 1e-8 || result.State == Model.Initial) continue;
            trial[0] = pt;
            trial[1] = qt;
            trial[3] = -75;
            u[0] = Math.Sqrt(3) * result.Effective.P;
            u[1] = q;
            u[2] = result.State.Kp;
            u[3] = result.State.X;
            u[4] = 0;
            Assert.True(Model.Linearize(trial, Math.Cos(theta), u, residual, jacobian));
            // Вторая строка линейна по λ при фиксированных p,q,k,X.
            u[4] = -residual[1] / jacobian[9];
            Assert.True(Model.Linearize(trial, Math.Cos(theta), u, residual, jacobian));
            for (int i = 0; i < 5; i++)
                Assert.InRange(Math.Abs(residual[i]), 0, i == 2 ? 1e-9 * Math.Max(1, u[2]) : 1e-8);
            checkedPoints++;
        }
        Assert.True(checkedPoints > 500);
    }

    [Fact]
    public void CompetingRegularRootsDoNotCommitApex()
    {
        var model = new BudarinPlasticity(30000, .2, 30, 3, 35, -75, .4, .01, .08, .00275, 2, .000001);
        var result = model.Evaluate(Trial(144.73811579164197, 100), model.Initial);
        Assert.False(result.Success);
        Assert.Equal(model.Initial, result.State);
    }

    [Theory]
    [InlineData(1, .004592550475)]
    [InlineData(-1, .001148137619)]
    public void NearAxisPreservesDirectionalLimit(int sign, double limit)
    {
        foreach (double q in new[] { 1e-4, 1e-7, 1e-10 })
        {
            var result = Model.Evaluate(Trial(-80, sign * q), Model.Initial);
            Assert.True(result.Success);
            Assert.InRange(Math.Abs(result.State.Kp - limit), 0, 1e-9);
            Assert.InRange(Math.Sqrt(2 * result.Effective.J2) / q, .934, .937);
        }
    }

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
        foreach (var e in new Strain6[] { new(double.MaxValue, 0, 0), new(double.NaN, 0, 0) })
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
        Strain6[] inputs = [new(-.0015, -.0014, -.0014), Trial(6, 1), Trial(7, 1), Trial(-80, 0), Trial(6, 0)];
        foreach (var input in inputs)
        {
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
