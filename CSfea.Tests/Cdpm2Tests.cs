using CSfea.Materials;

namespace CSfea.Tests;

public class Cdpm2Tests
{
    private static readonly Cdpm2Plasticity Model = new(30000, .2, 30, 3);
    private static readonly Cdpm2Plasticity Grassl = new(30000, .2, 30, 3, vertexLaw: Cdpm2VertexLaw.Grassl2013);
    private static readonly Cdpm2Plasticity Relaxed = new(30000, .2, 30, 3, vertexLaw: Cdpm2VertexLaw.GrasslRelaxed);

    // Собственные расчёты одного LTRSpace, OOFEM 7e2b8bbe, damflag 0, Plasticity 96.
    [Fact]
    public void OofemBiaxialContactHistory()
    {
        Cdpm2State state = default;
        for (int i = 1; i <= 1024; i++)
        {
            double e = .0003 * (i / 1024.0);
            var x = Model.Evaluate(new(0, e, e), state);
            Assert.Equal(Status.Success, x.Status);
            state = x.State;
            if (i is not (824 or 825 or 1024)) continue;
            Assert.Equal(i == 824 ? Branch.Smooth : Branch.Apex, x.Branch);
            var (sx, sy, kp) = i switch
            {
                824 => (3.485238636946505, 3.4872817415359, 19.54352938470475),
                825 => (3.488266794347313, 3.488266794347313, 19.57701399586615),
                _ => (3.662800518965227, 3.662800518965227, 25.50995695198564)
            };
            Assert.InRange(Math.Abs(kp - state.Kp), 0, 4e-6);
            Assert.InRange(Math.Abs(sx - x.Effective.Xx), 0, 1.2e-7);
            Assert.InRange(Math.Abs(sy - x.Effective.Yy), 0, 1.2e-7);
            Assert.InRange(Math.Abs(state.Plastic.Xx + (sx - .4 * sy) / 30000), 0, 4e-12);
            Assert.InRange(Math.Abs(state.Plastic.Yy - e + (.8 * sy - .2 * sx) / 30000), 0, 4e-12);
        }
    }

    [Fact]
    public void OofemMixedHistory()
    {
        Strain6 end = new(.00012, -.00015, .00009, .00042, -.00023, .00037);
        Cdpm2Result x = default;
        for (int i = 1; i <= 120; i++)
        {
            x = Model.Evaluate(end * (i / 120.0), x.State);
            Assert.Equal(Status.Success, x.Status);
        }
        Stress6 stress = new(-.107595830043694, -4.5835614080441, -.60492539521754,
            3.48130657627479, -1.90642977093834, 3.06686527892269);
        Strain6 plastic = new(8.899661564638e-5, -1.964761233605e-6, 7.888979825333e-5,
            .000141495473898, -7.748561832493e-5, .000124650777686);
        for (int j = 0; j < 6; j++)
        {
            Assert.InRange(Math.Abs(stress[j] - x.Effective[j]), 0, 5e-8);
            Assert.InRange(Math.Abs(plastic[j] - x.State.Plastic[j]), 0, 3e-12);
        }
        Assert.Equal(7.332746059, x.State.Kp, 8);
    }

    [Fact]
    public void HardeningAndStrengthMeridians()
    {
        Assert.Equal(.3, Model.Hardening(0).Qh1, 13);
        Assert.Equal(.90875, Model.Hardening(.5).Qh1, 13);
        Assert.Equal((1d, 1d), Model.Hardening(1));
        Assert.Equal((1d, 1.002), Model.Hardening(1.2));
        Assert.Equal(0, Model.Yield(new(-9, 0, 0), 0), 12);
        Assert.Equal(0, Model.Yield(new(-27.2625, 0, 0), .5), 12);
        foreach (var stress in new Stress6[] { new(-30, 0, 0), new(3, 0, 0), new(-34.8, -34.8, 0) })
        {
            Assert.Equal(0, Model.Yield(stress, 1), 12);
            Assert.Equal(0, Model.Yield(new(stress.Xx * 1.002, stress.Yy * 1.002, 0), 1.2), 12);
        }
    }

    // Обратные задачи в главных осях. Заданы κ и конечное одноосное напряжение.
    [Theory]
    [InlineData(-.001555990208004082, .0007348492348924248, -27.2625, .5)]
    [InlineData(-.00332400035121988, .0021741002985368975, -30.06, 1.2)]
    public void Compression(double x, double y, double stress, double kp)
    {
        var result = Model.Evaluate(new(x, y, y), default);
        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(Branch.Smooth, result.Branch);
        Assert.Equal(stress, result.Effective.Xx, 7);
        Assert.Equal(0, result.Effective.Yy, 7);
        Assert.Equal(kp, result.State.Kp, 7);
        if (kp > 1) Assert.Equal(.85, -result.State.Plastic.Yy / result.State.Plastic.Xx, 8);
        var unloaded = Model.Evaluate(result.State.Plastic, result.State);
        Assert.Equal(Branch.Elastic, unloaded.Branch);
        Assert.Equal(default, unloaded.Effective);
        Assert.Equal(result.State, unloaded.State);
    }

    [Fact]
    public void RotatedTensionAfterPeak()
    {
        // (26) даёт нулевые поперечные приращения. Поворот на 45° в XY.
        const double s = 3.006;
        double xh = 1e-6 + .002999 * Math.Exp(-(1 + .1002) / 3 * .077 / .005998);
        double plastic = .2 * xh / 4;
        double x = s / 30000 + plastic, y = -.2 * s / 30000;
        var result = Model.Evaluate(new((x + y) / 2, (x + y) / 2, y, x - y), new(default, 1));
        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(1.2, result.State.Kp, 7);
        Assert.Equal(s / 2, result.Effective.Xy, 8);
        Assert.Equal(s / 2, result.Effective.Xx, 8);
        Assert.Equal(0, result.Effective.Zz, 8);
        Assert.Equal(plastic, result.State.Plastic.Xy, 12);
    }

    [Theory]
    [InlineData(.0002)]
    [InlineData(-.003)]
    public void Hydrostatic(double strain)
    {
        var result = Model.Evaluate(new(strain, strain, strain), default);
        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(Branch.Apex, result.Branch);
        Assert.Equal(0, result.Effective.Q, 10);
        Assert.Equal(0, Model.Yield(result.Effective, result.State.Kp), 9);
        double p = result.Effective.Xx;
        double rh = -p / 30 - 1.0 / 3;
        double xh = rh >= 0 ? .08 - .077 * Math.Exp(-rh / 2) : .000001 + .002999 * Math.Exp(rh * .077 / .005998);
        Assert.Equal(Math.Abs(strain - p / 50000) / xh, result.State.Kp, 9);
    }

    [Fact]
    public void RejectedTrialPreservesHistory()
    {
        Cdpm2State state = new(new(.0001, 0, 0), .2);
        var bad = Model.Evaluate(new(double.NaN, 0, 0), state);
        Assert.Equal(Status.InvalidInput, bad.Status);
        Assert.Equal(state, bad.State);
    }

    [Fact]
    public void PureShearStrengthAndRotation()
    {
        // θ = π/6. Положительный корень квадратного уравнения (21).
        const double tau = 2.9773969440625097;
        Assert.Equal(0, Model.Yield(new(0, 0, 0, tau), 1), 12);
        Assert.Equal(0, Model.Yield(new(tau, -tau, 0), 1), 12);
    }

    [Fact]
    public void TensileApexAfterPeak()
    {
        // При κ = 1.2 на оси (18) сводится к m0 p/fc = qh2.
        const double p = 30 * 1.002 / 10.197931034482757;
        double xh = 1e-6 + .002999 * Math.Exp(-(p / 30 + 1.0 / 3) * .077 / .005998);
        double e = p / 50000 + .2 * xh;
        var result = Model.Evaluate(new(e, e, e), new(default, 1));
        Assert.Equal(Branch.Apex, result.Branch);
        Assert.InRange(Math.Abs(p - result.Effective.Xx), 0, 5e-11);
        Assert.Equal(1.2, result.State.Kp, 8);
    }

    [Fact]
    public void ShearPathWithReversal()
    {
        var elastic = new IsotropicElasticity(30000, .2);
        Cdpm2State state = default;
        int plasticSteps = 0;
        foreach (int direction in new[] { 1, -1 })
        for (int i = 1; i <= 80; i++)
        {
            double gamma = (direction > 0 ? i : 80 - i) * .00001;
            Strain6 total = new(0, 0, 0, gamma);
            var result = Model.Evaluate(total, state);
            Assert.Equal(Status.Success, result.Status);
            var reconstructed = elastic.Stress(total - result.State.Plastic);
            Assert.Equal(result.Effective.Xy, reconstructed.Xy, 9);
            Assert.Equal(result.Effective.Xx, reconstructed.Xx, 9);
            if (result.Branch == Branch.Elastic)
                Assert.Equal(state, result.State);
            else
            {
                plasticSteps++;
                Assert.True(result.State.Kp > state.Kp);
                Assert.Equal(0, Model.Yield(reconstructed, result.State.Kp), 8);
            }
            state = result.State;
        }
        Assert.True(plasticSteps > 10);
    }
    [Theory]
    [InlineData(.000002)]
    [InlineData(-.00001)]
    public void ConstrainedAxialPath(double step)
    {
        Cdpm2State state = default;
        for (int i = 1; i <= 150; i++)
        {
            var result = Model.Evaluate(new(i * step, 0, 0), state);
            Assert.True(result.Status == Status.Success, $"i={i}, κ={state.Kp}, {result.Status}");
            Assert.True(result.State.Kp >= state.Kp);
            Assert.True(Model.Yield(result.Effective, result.State.Kp) < 1e-9);
            state = result.State;
        }
        Assert.True(state.Kp > 0);
    }

    private const double M = 10.197931034482757;
    private static readonly Cdpm2Plasticity Perfect = new(30000, .2, 30, 3, q0: 1, hp: 0, vertexLaw: Cdpm2VertexLaw.Grassl2013);

    [Theory]
    [InlineData(.0002)]
    [InlineData(-.003)]
    public void ApproachAxisFromBothMeridiansAndShear(double e)
    {
        var axis = Model.Evaluate(new(e, e, e), default);
        Assert.Equal(Branch.Apex, axis.Branch);
        double previous = double.PositiveInfinity;
        foreach (double d in new[] { 1e-5, 1e-6, 1e-7 })
        {
            // Равная тензорная норма девиаторной деформации при θ = 0, π/3, π/6.
            double u = d / Math.Sqrt(6);
            var shear = Model.Evaluate(new(e, e, e, Math.Sqrt(2) * d), default);
            Assert.Equal(Branch.Apex, shear.Branch);
            foreach (double z in new[] { u, -u })
            {
                var meridian = Model.Evaluate(new(e + 2 * z, e - z, e - z), default);
                Assert.Equal(Branch.Apex, meridian.Branch);
                Assert.Equal(shear.Effective.P, meridian.Effective.P, 8);
                Assert.Equal(shear.State.Kp, meridian.State.Kp, 8);
            }
            double error = Math.Abs(shear.State.Kp - axis.State.Kp);
            if (double.IsFinite(previous)) Assert.InRange(error / previous, .009, .011);
            previous = error;
        }
    }

    [Fact]
    public void ShearAtApexBoundaryChangesLodeFactor()
    {
        // При qh1 = qh2 = 1 на границе d = v gr/gp. На оси 4cos²θ = 4,
        // при оставшемся чистом сдвиге 4cos²θ = 3.
        const double e = 30 / M / 50000 + 1e-5;
        const double ag = .3 + M / 2;
        double gp = ag * Math.Pow(ag * 1.85 / (.7 * (3 + M / 2)), 3 * (1 / M - .1 / 3) / 1.1);
        double gamma = 3e-5 * M / (Math.Sqrt(3) * gp);
        var inside = Perfect.Evaluate(new(e, e, e, gamma * .999999), default);
        var outside = Perfect.Evaluate(new(e, e, e, gamma * 1.000001), default);
        Assert.Equal(Branch.Apex, inside.Branch);
        Assert.Equal(Branch.Smooth, outside.Branch);
        Assert.InRange(outside.Effective.Xy, 1e-8, 1e-6);
        Assert.InRange(Math.Abs(outside.Effective.P - 30 / M), 0, 1e-6);
        Assert.Equal(.75, outside.State.Kp / inside.State.Kp, 5);
    }

    [Fact]
    public void HydrostaticSubstepsConvergeToIntegratedHardening()
    {
        // От κ = 1 до 11. Интеграл xh(κ) dκ даёт 4√3 Δεp_xx.
        const double a = .077 / .005998, b = .01 * a / M;
        double integral = 1e-5 + .002999 * Math.Exp(-a * (1 / M + 1d / 3)) * (1 - Math.Exp(-10 * b)) / b;
        const double e0 = 30 / M / 50000;
        double e1 = 1.1 * e0 + integral / (4 * Math.Sqrt(3));
        double previous = 0;
        foreach (int n in new[] { 8, 16, 32, 64, 128, 256 })
        {
            var r = Grassl.EvaluateSubsteps(new(e0, e0, e0), new(e1, e1, e1), new(default, 1), n);
            Assert.Equal(Branch.Apex, r.Branch);
            double error = r.State.Kp - 11;
            Assert.InRange(error * n, .44, .46);
            if (previous > 0) Assert.InRange(previous / error, 1.99, 2.02);
            previous = error;
            Assert.Equal(30 * (1.1 + .01 * error) / M, r.Effective.P, 8);
        }
    }

    [Fact]
    public void RotatingShearConvergesToContinuousFlow()
    {
        // Поворот (τxy, τyz) при p = 0. Интегрируем направление потока по углу.
        const double tau = 2.9773969440625097, gamma = tau / 12500, d = .0002;
        const double ag = .3 + M / 2;
        double gp = ag * Math.Pow(ag * 1.85 / (.7 * (3 + M / 2)), -.1 / 1.1);
        double gr = 3 * Math.Sqrt(2) * tau / 30 + M / Math.Sqrt(6);
        double v = d * gp / gr, xh = 1e-6 + .002999 * Math.Exp(-.077 / .005998 / 3);
        double kp = Math.PI / 2 * 3 * Math.Sqrt(v * v / 3 + d * d) / xh;
        foreach (int n in new[] { 64, 128, 256 })
        {
            Cdpm2Result r = default;
            for (int i = 1; i <= n; i++)
            {
                double w = Math.PI * i / (2 * n), e = v * w / 3;
                double xy = gamma * Math.Cos(w) + Math.Sqrt(2) * d * Math.Sin(w);
                double yz = gamma * Math.Sin(w) + Math.Sqrt(2) * d * (1 - Math.Cos(w));
                r = Perfect.Evaluate(new(e, e, e, xy, yz), r.State);
                Assert.Equal(Branch.Smooth, r.Branch);
            }
            Assert.InRange(n * r.Effective.Xy, 1.6, 1.65);
            Assert.InRange(n * (tau - r.Effective.Yz), .84, .87);
            Assert.InRange(n * (kp - r.State.Kp), .53, .60);
        }
    }

    [Fact]
    public void RetryRestartsFromOriginalHistory()
    {
        Strain6 end = new(-.003, -.001, -.001);
        Assert.Equal(Status.InvalidReturn, Model.Evaluate(end, default).Status);
        var half = Model.Evaluate(end * .5, default);
        Assert.Equal(Status.Success, half.Status);
        var expected = Model.Evaluate(end, half.State);
        Assert.Equal(Branch.Smooth, expected.Branch);
        Assert.Equal(expected, Model.EvaluateSubsteps(default, end, default, 1, 4));
    }

    [Fact]
    public void HydrostaticReturnSelectsFirstOfThreeRoots()
    {
        const double e = .000746787940423642;
        var material = new Cdpm2Plasticity(30000, .2, 30, 3, hp: .001, vertexLaw: Cdpm2VertexLaw.Grassl2013);
        // Три решения исходных уравнений одного шага при одной и той же пробе.
        foreach (double k in new[] { 1016.5850924705614, 1626.808233188284, 2431.33462319059 })
        {
            double p = (1 + .001 * (k - 1)) / M;
            double x = 1e-6 + .002999 * Math.Exp(-(p + 1d / 3) * .077 / .005998);
            Assert.Equal(e, 30 * p / 50000 + (k - 1) * x / (4 * Math.Sqrt(3)), 14);
            Assert.True(e > 30 * p / 50000);
        }
        var result = material.Evaluate(new(e, e, e), new(default, 1));
        Assert.Equal(Branch.Apex, result.Branch);
        Assert.Equal(1016.5850924705614, result.State.Kp, 6);
    }

    [Fact]
    public void ContactInsideStep825UsesIncomingAngleThenAxisLaw()
    {
        // Проба из Plasticity 93. Переносим начало отсчёта на принятую εp.
        const double sx = 3.490121439590696, sy = 3.499488697916573;
        const double de = .0003 / 1024;
        Strain6 end = new((sx - .4 * sy) / 30000, (.8 * sy - .2 * sx) / 30000, (.8 * sy - .2 * sx) / 30000);
        Strain6 start = end - new Strain6(0, de, de);
        Cdpm2State state = new(default, 19.54352683950358);
        // Независимое скалярное решение по κ на вершине OOFEM (Plasticity 95).
        var vertex = Model.Evaluate(end, state);
        Assert.Equal(Branch.Apex, vertex.Branch);
        Assert.Equal(19.577011291963153, vertex.State.Kp, 8);
        Assert.Equal(3.4882667148173385, vertex.Effective.P, 9);
        Assert.Equal(vertex, Model.EvaluateSubsteps(start, end, state, 1));
        Assert.Equal(Status.InvalidReturn, Grassl.Evaluate(end, state).Status);
        var result = Grassl.EvaluateSubsteps(start, end, state, 1);
        Assert.Equal(Branch.Apex, result.Branch);
        // Независимое исключение доли шага через κ контакта, см. Plasticity 94.
        Assert.Equal(19.601019155079868, result.State.Kp, 8);
        Assert.Equal(3.4889729716953917, result.Effective.P, 9);
        var split = start - (start - end) * .7964129165151955;
        var atContact = Grassl.EvaluateSubsteps(start, split, state, 1);
        Assert.Equal(19.57582541255701, atContact.State.Kp, 8);
    }

    private static double AxisRatio(double k)
    {
        double h = .99 + .01 * k, ag = M / 2 + .3 * h;
        return Math.Sqrt(6) * ag / M * Math.Pow(ag * 1.85 / (.7 * (3 * h + M / 2)), 3 * (1 / M - .1 / 3) / 1.1);
    }

    [Theory]
    [InlineData(31.5, true, 1e-8)]
    [InlineData(31.6, false, 1e-8)]
    [InlineData(31.566493313880727, false, .0003 / 65536)]
    public void AxisAdmissibilityAndBoundedContinuation(double k, bool admissible, double de)
    {
        double e = 30 * (.99 + .01 * k) / M / 50000;
        Strain6 start = new(e, e, e);
        Strain6 end = new(e, e + de, e + de);
        Cdpm2State state = new(default, k);
        var strict = Grassl.EvaluateSubsteps(start, end, state, 1);
        Assert.Equal(admissible ? Status.Success : Status.InvalidReturn, strict.Status);
        var result = Relaxed.EvaluateSubsteps(start, end, state, 1);
        Assert.Equal(Branch.Apex, result.Branch);
        if (admissible) Assert.Equal(strict, result);
        else Assert.Equal(state, strict.State);
        double next = result.State.Kp, p = (.99 + .01 * next) / M;
        double d = de * Math.Sqrt(2d / 3), v = 2 * de - .0018 * .01 * (next - k) / M;
        double x = 1e-6 + .002999 * Math.Exp(-(p + 1d / 3) * .077 / .005998);
        double weight = (next - k) * x / Math.Sqrt(v * v / 3 + d * d);
        Assert.Equal(p * 30, result.Effective.P, 9);
        if (admissible)
        {
            Assert.True(v / d > AxisRatio(next));
            Assert.Equal(4, weight, 5);
        }
        else
        {
            Assert.Equal(AxisRatio(next), v / d, 8);
            Assert.InRange(weight, 3.99, 3.99999);
        }
    }

    [Fact]
    public void OofemVertexConvergesOnBiaxialPath()
    {
        Strain6 end = new(0, .0003, .0003);
        // Предел из независимого интегрирования по κ. Вклад шага входа
        // зависит от положения контакта внутри шага, проверяем границу ошибки.
        for (int n = 1; n <= 8192; n *= 2)
        {
            var result = Model.EvaluateSubsteps(default, end, default, n);
            Assert.Equal(Branch.Apex, result.Branch);
            Assert.InRange(n * Math.Abs(result.State.Kp - 25.50446001305), 0, 12);
            Assert.InRange(n * Math.Abs(result.Effective.P - 3.66263881150), 0, .36);
            Assert.Equal(0, Model.Yield(result.Effective, result.State.Kp), 9);
            Assert.Equal(0, result.Effective.Q, 10);
        }
    }

    [Fact]
    public void OofemVertexUsesThirdOfTraceAndTensorShear()
    {
        const double k = 1.5, pressure = 30 * 1.005 / M;
        double x = 1e-6 + .002999 * Math.Exp(-(pressure / 30 + 1d / 3) * .077 / .005998);
        // Задаём объёмную и девиаторную компоненты в отношении 4:3.
        double e = pressure / 50000 + .4 * x, gamma = Math.Sqrt(2) * .3 * x;
        var result = Model.Evaluate(new(e, e, e, 0, 0, gamma), new(default, 1));
        Assert.Equal(Branch.Apex, result.Branch);
        Assert.Equal(k, result.State.Kp, 8);
        Assert.Equal(pressure, result.Effective.P, 9);
        Assert.Equal(0, result.Effective.Xz);
        Assert.Equal(gamma, result.State.Plastic.Xz, 14);
    }

    [Fact]
    public void BiaxialPathConvergesWithExplicitAxisRelaxation()
    {
        Strain6 end = new(0, .0003, .0003);
        var strict = Grassl.EvaluateSubsteps(default, end, default, 1024);
        Assert.Equal(new Cdpm2Result(Status.InvalidReturn, default), strict);
        double previous = 0, delta = 0;
        foreach (int n in new[] { 512, 1024, 2048, 4096 })
        {
            var result = Relaxed.EvaluateSubsteps(default, end, default, n);
            Assert.Equal(Branch.Apex, result.Branch);
            double k = result.State.Kp;
            // Независимое интегрирование по κ (Рунге — Кутта и квадратуры).
            Assert.InRange(n * (46.3390311248 - k), 16, 18);
            Assert.InRange(n * (4.27554463646 - result.Effective.P), .47, .53);
            Assert.Equal(30 * (.99 + .01 * k) / M, result.Effective.P, 9);
            if (n >= 2048) Assert.InRange(delta / (k - previous), 1.85, 2.05);
            delta = k - previous;
            previous = k;
        }
    }

    [Fact]
    public void FailedSubdivisionDiscardsSuccessfulPrefix()
    {
        Cdpm2State state = new(default, 1);
        Strain6 end = new(0, .0003, .0003);
        var half = Grassl.Evaluate(end * .5, state);
        Assert.Equal(Branch.Smooth, half.Branch);
        Assert.True(half.State.Kp > state.Kp);
        var failure = Grassl.EvaluateSubsteps(default, end, state, 2, 16);
        Assert.Equal(new Cdpm2Result(Status.InvalidReturn, state), failure);
        Assert.Throws<ArgumentOutOfRangeException>(() => Grassl.EvaluateSubsteps(default, end, state, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grassl.EvaluateSubsteps(default, end, state, 2, 1));
    }
}
