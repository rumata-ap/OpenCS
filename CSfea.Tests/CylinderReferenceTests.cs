using Xunit.Abstractions;

namespace CSfea.Tests;

public class CylinderReferenceTests(ITestOutputHelper output)
{
    [Fact]
    public void LameAndFirstYield()
    {
        var c = new CylinderReference(32);
        c.Advance(60);
        for (int i = 0; i <= 32; i++)
        {
            var v = c.At(i);
            double b = 800000 / (v.R * v.R);
            Assert.Equal(20 - b, v.Radial, 10);
            Assert.Equal(20 + b, v.Hoop, 10);
            Assert.Equal(12, v.Axial, 10);
            Assert.Equal(1.3 * (8 + b) * v.R / 200000, v.U, 12);
            Assert.Equal(0, v.EquivalentPlastic);
        }
        double first = 750 / Math.Sqrt(48.16);
        c.Advance(first);
        Assert.Equal(100, c.Front, 10);
        c.Advance(first + .01);
        Assert.True(c.Front > 100 && c.At(0).EquivalentPlastic > 0);
        Assert.Equal(0, c.At(1).EquivalentPlastic);
    }

    [Fact]
    public void MonotoneBranch()
    {
        const int n = 128;
        var c = new CylinderReference(n);
        foreach (var (p, u, b, r) in new[] {
            (150.0,.1608078372,.0999683738,123.61687608),
            (190,.3044905493,.1773268452,165.33432511),
            (198,.3980875836,.2255659624,187.19619714),
            (199.5,.4990866544,.2769337495,200),
            (200,.8558606099,.4569533799,200)})
        {
            c.Advance(p, 2, .5);
            Assert.InRange(Math.Abs(c.Pressure - p), 0, 1e-10);
            Assert.InRange(Math.Abs(c.At(0).U - u), 0, 5e-8);
            Assert.InRange(Math.Abs(c.At(n).U - b), 0, 5e-8);
            Assert.InRange(Math.Abs(c.Front - r), 0, 1e-6);
            Assert.Equal(0, c.At(n).Radial, 10);
            var (energy, dissipation, equilibrium) = c.Integrals();
            Assert.InRange(Math.Abs(equilibrium - p), 0, 1e-7);
            Assert.InRange(Math.Abs(c.Work - energy - dissipation) / c.Work, 0, 1e-9);
            for (int i = 0; i <= n; i++)
            {
                var (radius, _, s, t, z, flow) = c.At(i);
                double q = Math.Sqrt(s * s + t * t + z * z - s * t - s * z - t * z);
                Assert.InRange(q, 0, 250 + 1e-9);
                if (radius < c.Front || c.ThroughPressure > 0)
                {
                    Assert.True(flow > 0);
                    Assert.Equal(250, q, 9);
                }
                else Assert.Equal(0, flow);
            }
        }
        Assert.InRange(Math.Abs(c.ThroughPressure - 199.357033878), 0, 5e-8);
        Assert.Throws<ArgumentOutOfRangeException>(() => c.Advance(CylinderReference.Limit));
    }

    [Fact]
    public void LocalFlowFromMeasuredIncrements()
    {
        // Восстановление двух компонент пластической деформации из выходных полей
        // без параметризации поверхности. Проверяем нормальность и масштаб множителя.
        static (double Hoop, double Axial) Plastic(CylinderReference.Point v) =>
            (v.U / v.R - (v.Hoop - .3 * (v.Radial + v.Axial)) / 200000,
             -(v.Axial - .3 * (v.Radial + v.Hoop)) / 200000);

        const int n = 128;
        var c = new CylinderReference(n);
        CylinderReference.Point[] Sample(double p)
        {
            c.Advance(p, 2, .5);
            return Enumerable.Range(0, n + 1).Select(c.At).ToArray();
        }
        foreach (var (p, h) in new[] { (190.0, .001), (200, .00001) })
        {
            var before = Sample(p - h);
            var middle = Sample(p);
            var after = Sample(p + h);
            for (int i = 0; i <= n; i++)
            {
                if (before[i].EquivalentPlastic == 0) continue;
                var v = middle[i];
                var start = Plastic(before[i]);
                var end = Plastic(after[i]);
                double delta = after[i].EquivalentPlastic - before[i].EquivalentPlastic;
                Assert.True(delta > 0);
                double mean = (v.Radial + v.Hoop + v.Axial) / 3;
                Assert.InRange(Math.Abs((end.Hoop - start.Hoop) / delta - 1.5 * (v.Hoop - mean) / 250), 0, 1e-7);
                Assert.InRange(Math.Abs((end.Axial - start.Axial) / delta - 1.5 * (v.Axial - mean) / 250), 0, 1e-7);
            }
        }
    }

    [Fact]
    public void IndependentRefinements()
    {
        static double Solve(int n, int div, double step)
        {
            var c = new CylinderReference(n);
            c.Advance(200, div, step);
            return c.At(0).U;
        }
        double fine = Solve(128, 4, .25);
        Assert.InRange(Math.Abs(fine - Solve(64, 8, .25)), 0, 3e-7);
        double medium = Solve(128, 2, .5);
        double coarse = Solve(128, 1, 1);
        Assert.True(Math.Abs(fine - medium) < .1 * Math.Abs(medium - coarse));
        Assert.InRange(Math.Abs(fine - Solve(128, 8, .125)), 0, 2e-9);
    }

    [Fact]
    public void Series()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_CYLINDER") is not string directory) return;
        var rows = new List<string> { "n,div,step,p,ua,ub,front,work,energy,dissipation,residual,equilibrium,through" };
        using var field = File.CreateText(Path.Combine(directory, "field.csv"));
        field.WriteLine("n,div,step,p,r,u,s,t,z,flow");
        foreach (var (n, div, step) in new (int, int, double)[] {
            (32,16,.25),(64,8,.25),(128,4,.25),(256,2,.25),(512,1,.25),
            (512,2,.125),(1024,1,.125),
            (128,1,4),(128,2,2),(128,4,1),(128,8,.5),(128,16,.25)})
        {
            var c = new CylinderReference(n);
            foreach (double p in new[] { 60.0, 110, 150, 190, 198, 199.5, 200, 200.09 })
            {
                c.Advance(p, div, step);
                var (e, d, q) = c.Integrals();
                rows.Add(FormattableString.Invariant(
                    $"{n},{div},{step},{p},{c.At(0).U},{c.At(n).U},{c.Front},{c.Work},{e},{d},{(c.Work - e - d) / c.Work},{q - p},{c.ThroughPressure}"));
                if (n >= 128)
                    for (int i = 0; i <= n; i++)
                    {
                        var v = c.At(i);
                        field.WriteLine(FormattableString.Invariant($"{n},{div},{step},{p},{v.R},{v.U},{v.Radial},{v.Hoop},{v.Axial},{v.EquivalentPlastic}"));
                    }
            }
        }
        File.WriteAllLines(Path.Combine(directory, "series.csv"), rows);
        output.WriteLine(rows[^1]);
        using var curve = File.CreateText(Path.Combine(directory, "curve.csv"));
        curve.WriteLine("p,ua,ub,front,work,energy,dissipation");
        var path = new CylinderReference(128);
        for (int i = 1; i <= 180; i++)
        {
            double p = i <= 100 ? 1.9 * i : CylinderReference.Limit - (CylinderReference.Limit - 190) * Math.Exp(-.1 * (i - 100));
            path.Advance(p, 2, .5);
            var (e, d, _) = path.Integrals();
            curve.WriteLine(FormattableString.Invariant(
                $"{p},{path.At(0).U},{path.At(128).U},{path.Front},{path.Work},{e},{d}"));
        }
    }
}
