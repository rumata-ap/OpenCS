using CSfea.Materials;

namespace CSfea.Tests;

public class Cdpm2EnergyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly Strain6 Tension = new(.0003, 0, 0);
    private static readonly Strain6 Compression = new(-.00332400035121988, .0021741002985368975, .0021741002985368975);

    private sealed class Path(double nu = .2, double h = 100)
    {
        public readonly Cdpm2Damage Material = new(new(30000, nu, 30, 3), .1, h, .0001);
        public readonly IsotropicElasticity Elastic = new(30000, nu);
        public Strain6 Total;
        public Cdpm2DamageResult Point;
        public Cdpm2DamageState State => Point.State;
        public Strain6 Residual => State.Plasticity.Plastic;
        public double Work, PlasticWork, DamageWork, Remainder;
        public double Energy => .5 * Point.Nominal.Work(Total - Residual);

        public Strain6 At(Stress6 effective) => Residual - Elastic.Strain(effective) * -1;

        public void Go(Strain6 target, int count = 1)
        {
            var start = Total;
            for (int i = 1; i <= count; i++)
            {
                var end = i == count ? target : start - (start - target) * ((double)i / count);
                var old = State;
                var next = Material.Evaluate(end, old);
                Assert.True(next.Status == Status.Success, $"{next.Status} {i}/{count} {end}");
                var state = next.State;
                Assert.True(state.Plasticity.Kp >= old.Plasticity.Kp);
                CheckHistory(old.Tension, state.Tension);
                CheckHistory(old.Compression, state.Compression);

                var dp = state.Plasticity.Plastic - Residual;
                var e0 = Total - Residual;
                var e1 = end - state.Plasticity.Plastic;
                var de = end - Total;
                Work += .5 * (Point.Nominal.Work(de) + next.Nominal.Work(de));
                PlasticWork += .5 * (Point.Nominal.Work(dp) + next.Nominal.Work(dp));

                // Перекрёстные произведения для точного разложения трапеции.
                double p = Cdpm2Damage.Split(Point.Effective).Positive.Work(e1);
                double q = Cdpm2Damage.Split(next.Effective).Positive.Work(e0);
                double dt = state.Tension.Omega - old.Tension.Omega;
                double dc = state.Compression.Omega - old.Compression.Omega;
                DamageWork += .25 * ((dt - dc) * (p + q) +
                    dc * (Point.Effective.Work(e1) + next.Effective.Work(e0)));
                Remainder += .25 * (old.Compression.Omega + state.Compression.Omega
                    - old.Tension.Omega - state.Tension.Omega) * (p - q);
                Total = end;
                Point = next;
            }
            Assert.InRange(Math.Abs(Work - Energy - PlasticWork - DamageWork - Remainder), 0, 2e-13);
        }

        private static void CheckHistory(Cdpm2Softening a, Cdpm2Softening b)
            => Assert.True(b.K >= a.K && b.K1 >= a.K1 && b.K2 >= a.K2 && b.Omega >= a.Omega);
    }

    private void Report(int n, Path p) => output.WriteLine(
        $"N={n} W={p.Work:G12} U={p.Energy:G12} P={p.PlasticWork:G12} D={p.DamageWork:G12} R={p.Remainder:G12} " +
        $"k={p.State.Plasticity.Kp:G10} t={p.State.Tension.Omega:G10} c={p.State.Compression.Omega:G10} ep={p.Residual}");

    [Fact]
    public void ElasticLoop()
    {
        var path = new Path();
        path.Go(new(0, 0, 0, .00001, -.00002, .00001));
        Assert.Equal(.5 * 12500 * 6e-10, path.Work, 15);
        path.Go(new(.000005, -.000006, .000002));
        path.Go(default);
        Assert.Equal(0, path.Work, 15);
        Assert.Equal(0, path.State.Plasticity.Kp);
        Assert.Equal(0, path.State.Tension.Omega);
        Assert.Equal(0, path.State.Compression.Omega);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RadialUnloadAndReload(bool compression)
    {
        var path = new Path();
        var peak = compression ? Compression : Tension;
        path.Go(peak, compression ? 1 : 150);
        Report(0, path);
        var original = path.Point;
        var residual = path.Residual;
        double w = path.Work, u = path.Energy;
        Assert.True(u > 0 && Math.Abs(residual.Xx) > .0001);
        Assert.True((compression ? path.State.Compression : path.State.Tension).Omega > 0);
        path.Go(residual, 32);
        Assert.Equal(default, path.Point.Nominal);
        Assert.Equal(residual, path.Residual);
        Assert.Equal(w - u, path.Work, 13);
        if (!compression)
        {
            path.Go(path.At(new(-2, -1, -1)));
            Assert.Equal(-2, path.Point.Nominal.Xx, 12);
            path.Go(residual);
            path.Go(path.At(new(2, 1, 1)));
            Assert.Equal(2 * (1 - original.State.Tension.Omega), path.Point.Nominal.Xx, 12);
            path.Go(residual);
        }
        path.Go(peak, 32);
        Assert.Equal(w, path.Work, 13);
        Assert.Equal(original.State.Plasticity, path.State.Plasticity);
        Assert.Equal(original.State.Tension.Omega, path.State.Tension.Omega, 11);
        Assert.Equal(original.State.Compression.Omega, path.State.Compression.Omega, 11);
        Assert.Equal(original.Nominal.Xx, path.Point.Nominal.Xx, 9);
    }

    [Theory]
    [InlineData(.2, false)]
    [InlineData(.2, true)]
    [InlineData(0, false)]
    public void ClosedHistoryOnConstantCompressionFraction(double nu, bool reverse)
    {
        var path = new Path(nu);
        path.Go(Tension, 150);
        path.Go(path.Residual);
        path.Go(path.At(new(-20, 0, 0)));
        path.Go(path.Residual);

        // Две дуги конуса α=1/2. На обеих x²+z²=y², x,z>0, y<0.
        const int n = 64;
        void Move(double radius, double fraction)
        {
            double angle = .2 + (reverse ? 1 - fraction : fraction) * .5;
            path.Go(path.At(new(radius * Math.Cos(angle), -radius, radius * Math.Sin(angle))));
        }
        Move(.5, 0);
        var start = path.State;
        var e = path.Total;
        double w = path.Work;
        Move(1, 0);
        for (int i = 1; i <= n; i++) Move(1, (double)i / n);
        Move(.5, 1);
        for (int i = n - 1; i >= 0; i--) Move(.5, (double)i / n);
        Assert.Equal(e, path.Total);
        Assert.Equal(start.Plasticity, path.State.Plasticity);
        Assert.Equal(start.Tension, path.State.Tension);
        Assert.Equal(start.Compression, path.State.Compression);
        Assert.Equal(start.Equivalent, path.State.Equivalent);
        Assert.Equal(start.Alpha, path.State.Alpha);
        Assert.Equal(start.EquivalentC, path.State.EquivalentC, 15);
        double expected = nu / 60000 * (start.Tension.Omega - start.Compression.Omega)
            * .75 * (Math.Cos(.7) + Math.Sin(.7) - Math.Cos(.2) - Math.Sin(.2));
        if (reverse) expected = -expected;
        output.WriteLine($"loop={path.Work - w:G12} expected={expected:G12} t={start.Tension.Omega:G12}");
        Assert.True(start.Tension.Omega > .1 && start.Compression.Omega == 0);
        Assert.Equal(expected, path.Work - w, 14);
    }

    [Theory]
    [InlineData(.2, true)]
    [InlineData(.2, false)]
    [InlineData(0, true)]
    public void FrozenEnergyGradient(double nu, bool mixed)
    {
        var path = new Path(nu);
        path.Go(Tension, 150);
        path.Go(path.Residual);
        path.Go(path.At(new(1, mixed ? -1 : .5, .25, .1, -.1, .05)));
        double EnergyAt(Strain6 e)
        {
            var trial = path.Material.Evaluate(e, path.State);
            Assert.Equal(Status.Success, trial.Status);
            Assert.Equal(path.State.Plasticity, trial.State.Plasticity);
            Assert.Equal(path.State.Tension.Omega, trial.State.Tension.Omega);
            Assert.Equal(path.State.Compression.Omega, trial.State.Compression.Omega);
            return .5 * trial.Nominal.Work(e - path.Residual);
        }
        double error = 0;
        for (int j = 0; j < 6; j++)
        {
            var h = Strain6.Unit(j) * 1e-9;
            double gradient = (EnergyAt(path.Total - h * -1) - EnergyAt(path.Total - h)) / 2e-9;
            error = Math.Max(error, Math.Abs(gradient - path.Point.Nominal[j]));
        }
        output.WriteLine($"gradient error={error:G10}");
        if (mixed && nu != 0) Assert.InRange(error, .01, 1);
        else Assert.InRange(error, 0, 1e-9);
    }

    [Theory]
    [InlineData(25, .2015988383)]
    [InlineData(50, .3963257722)]
    [InlineData(100, .7097415469)]
    public void CompressionBeyondPeak(double h, double tension)
    {
        // Задаём Δκp и восстанавливаем полную деформацию по одноосному потоку.
        double previous = 0, change = 0;
        foreach (int n in new[] { 16, 64, 256 })
        {
            var path = new Path(h: h);
            path.Go(Compression);
            double initial = path.Work;
            var plastic = path.Residual;
            for (int i = 1; i <= n; i++)
            {
                double k = 1.2 + .8 * i / n;
                double q = 1 + .01 * (k - 1);
                double xh = .08 - .077 * Math.Exp(-(q - 1) / 6);
                double axial = .8 / n * xh / Math.Sqrt(1 + 2 * .85 * .85);
                plastic -= new Strain6(axial, -.85 * axial, -.85 * axial);
                path.Go(plastic - new Strain6(.001 * q, -.0002 * q, -.0002 * q));
                Assert.Equal(k, path.State.Plasticity.Kp, 8);
                Assert.Equal(-30 * q, path.Point.Effective.Xx, 8);
                Assert.Equal(0, path.Point.Effective.Yy, 8);
            }
            Report(n, path);
            output.WriteLine($"postpeak={path.Work - initial:G12} stress={path.Point.Nominal.Xx:G12}");
            double increment = path.Work - initial;
            if (n == 256)
            {
                Assert.InRange(Math.Abs(increment - previous) / change, .24, .26);
                Assert.Equal(.044871211758, increment, 9);
                Assert.Equal(-26.7929438844, path.Point.Nominal.Xx, 7);
                Assert.Equal(.1157444263, path.State.Compression.Omega, 8);
                Assert.Equal(tension, path.State.Tension.Omega, 8);
            }
            change = Math.Abs(increment - previous);
            previous = increment;
            double energy = path.Energy, work = path.Work;
            var peak = path.Total;
            path.Go(path.Residual, 16);
            Assert.Equal(work - energy, path.Work, 12);
            path.Go(peak, 16);
            Assert.Equal(work, path.Work, 12);
        }
    }

    // Поворот тензора на +45° вокруг z, сдвиги деформаций инженерные.
    private static Strain6 Rotate(Strain6 e) => new(
        (e.Xx + e.Yy - e.Xy) / 2, (e.Xx + e.Yy + e.Xy) / 2, e.Zz,
        e.Xx - e.Yy, (e.Xz + e.Yz) / Math.Sqrt(2), (e.Xz - e.Yz) / Math.Sqrt(2));

    private static Path Cycle(int n, bool mixed, bool rotate)
    {
        var path = new Path();
        Strain6 Transform(Strain6 e) => rotate ? Rotate(e) : e;
        var shear = Transform(new(0, 0, 0, .0008));
        path.Go(shear, n);
        if (mixed)
            path.Go(Transform(new(.00012, -.00015, .00009, .00042, -.00023, .00037)), n);
        else
        {
            path.Go(path.Residual, n);
            path.Go(path.Residual - shear, n);
            path.Go(path.Residual, n);
        }
        path.Go(default, n);
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CyclicRefinement(bool mixed)
    {
        double previous = 0, coarseChange = 0;
        foreach (int n in new[] { 64, 256, 1024, 4096 })
        {
            var path = Cycle(n, mixed, false);
            Report(n, path);
            Assert.Equal(default, path.Total);
            Assert.True(path.State.Plasticity.Kp > 1 && path.Residual.Trace > .0001);
            if (n == 256) coarseChange = Math.Abs(path.Work - previous);
            if (n == 4096)
            {
                Assert.True(Math.Abs(path.Work - previous) < .1 * coarseChange);
                Assert.Equal(mixed ? .00223720247743 : .00297899163164, path.Work, 10);
                Assert.Equal(mixed ? .00108511117311 : .00129304346250, path.Energy, 10);
                Assert.Equal(mixed ? -.00005924958375 : -.00007776683480, path.Remainder, 10);
                Assert.Equal(mixed ? .3693715762 : .6566793402, path.State.Tension.Omega, 8);
            }
            previous = path.Work;
            if (n != 1024) continue;
            var rotated = Cycle(n, mixed, true);
            Assert.Equal(path.Work, rotated.Work, 11);
            Assert.Equal(path.Energy, rotated.Energy, 11);
            Assert.Equal(path.PlasticWork, rotated.PlasticWork, 11);
            Assert.Equal(path.DamageWork, rotated.DamageWork, 11);
            Assert.Equal(path.Remainder, rotated.Remainder, 11);
            Assert.Equal(path.State.Plasticity.Kp, rotated.State.Plasticity.Kp, 8);
            Assert.Equal(path.State.Compression.Omega, rotated.State.Compression.Omega, 9);
            Assert.Equal(path.State.EquivalentC, rotated.State.EquivalentC, 12);
            Assert.Equal(path.State.Tension.Omega, rotated.State.Tension.Omega, 9);
            for (int j = 0; j < 6; j++)
                Assert.Equal(Rotate(path.Residual)[j], rotated.Residual[j], 12);
        }
    }
}
