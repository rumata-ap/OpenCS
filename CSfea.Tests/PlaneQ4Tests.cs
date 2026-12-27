using CSfea.Core;
using CSfea.Materials;


namespace CSfea.Tests;

public class PlaneQ4Tests
{
    static readonly (double X, double Y)[] Skew = [(0, 0), (2, .1), (1.7, 1.4), (-.2, .8)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AffineAndRank(bool project)
    {
        Assert.Throws<ArgumentException>(() => new PlaneQ4([(0, 0), (1, 0), (.4, .4), (0, 1)]));
        foreach (var nodes in new[] { Skew, new (double X, double Y)[] { (0,0), (2,0), (2,1), (0,1) } })
        {
            var element = new PlaneQ4(nodes);
            var law = new VonMises(200000, .3, 250, 1500);
            var u = nodes.SelectMany(p => new[] { .003 * p.X + .004 * p.Y, -.001 * p.X - .0005 * p.Y }).ToArray();
            var states = new VonMisesState[4];
            var stress = new Stress6[4];
            var k = new double[64];
            var expected = law.Evaluate(new(.003, -.0005, 0, .003), default);
            Assert.Equal(Status.Success, element.Evaluate(law, u, new VonMisesState[4], states, stress,
                new double[8], k, out _, project));
            for (int q = 0; q < 4; q++)
            {
                Assert.NotEqual(0, states[q].Plastic.Zz);
                for (int j = 0; j < 6; j++)
                {
                    Assert.Equal(expected.Stress[j], stress[q][j], 8);
                    Assert.Equal(expected.State.Plastic[j], states[q].Plastic[j], 13);
                }
            }
            foreach (var v in new[] { nodes.SelectMany(p => new[] { -p.Y, p.X }).ToArray(),
                new double[] {1,0,1,0,1,0,1,0}, new double[] {0,1,0,1,0,1,0,1} })
                for (int i = 0; i < 8; i++)
                    Assert.Equal(0, Enumerable.Range(0, 8).Sum(j => k[8*i+j]*v[j]), 7);
            // Фиксируем три жёстких движения. Положительные ведущие элементы LDL дают ранг пять.
            for (int i = 2; i < 8; i++)
            {
                if (i == 3) continue;
                Assert.True(k[9*i] > 1e-5);
                for (int j = i+1; j < 8; j++)
                    for (int l = i+1; l < 8; l++)
                        k[8*j+l] -= k[8*j+i]*k[8*i+l]/k[9*i];
            }
        }
    }

    [Fact]
    public void AllColumns()
    {
        Check<ElasticState>(new IsotropicElasticity(30000,.2), false);
        Check<Strain6>(new DruckerPrager(30000, 0, .47, .1, 1), false);
        Check(new DruckerPrager(30000,.2,.47,.1,1).Subdivide(8),false);
        foreach (bool project in new[] { false, true })
            Check<VonMisesState>(new VonMises(200000, .3, 250, 2000), project);

        static void Check<T>(IMaterial3D<T> law, bool project) where T : unmanaged
        {
            var element = new PlaneQ4(Skew);
            double[] u = [0,0,-.01,.001,-.008,-.002,.0005,.001];
            var states = new T[4];
            var trial = new T[4];
            var stress = new Stress6[4];
            var k = new double[64];
            double[] Force(double[] v, bool tangent = false)
            {
                var f = new double[8];
                Assert.Equal(Status.Success, element.Evaluate(law, v, states, trial, stress, f,
                    tangent ? k : default, out _, project));
                return f;
            }
            Force(u.Select(x => x * .6).ToArray());
            trial.CopyTo(states, 0);
            if (law is not IsotropicElasticity) Assert.Equal(4, states.Distinct().Count());
            Force(u, true);
            for (int j = 0; j < 8; j++)
            {
                int hits = 0;
                foreach (double h in new[] { 1e-7, 1e-8, 1e-9 })
                {
                    var v = (double[])u.Clone();
                    v[j] += h;
                    var plus = Force(v);
                    v[j] -= 2*h;
                    var minus = Force(v);
                    double err = 0, scale = 1;
                    for (int i = 0; i < 8; i++)
                    {
                        scale = Math.Max(scale, Math.Abs(k[8*i+j]));
                        err = Math.Max(err, Math.Abs((plus[i]-minus[i])/(2*h)-k[8*i+j]));
                    }
                    if (err <= 1e-7 * scale) hits++;
                }
                Assert.True(hits >= 2);
            }
        }
    }

    [Theory]
    [InlineData(0, .1)]
    [InlineData(.63, .1)]
    [InlineData(.63, .47)]
    public void ReciprocalWork(double angle, double beta)
    {
        var law = new DruckerPrager(30000, 0, .47, beta, 1);
        double c = Math.Cos(angle), s = Math.Sin(angle);
        (double x, double y)[] nodes = [(0,0),(c,s),(c-s,s+c),(-s,c)];
        double[] a = [0,0,c,s,c,s,0,0], b = [0,0,0,0,-s,c,-s,c];
        var k = new double[64];
        var f = new double[8];
        Assert.Equal(Status.Success, new PlaneQ4(nodes).Evaluate(law, a.Select(x => -.001*x).ToArray(),
            new Strain6[4], new Strain6[4], new Stress6[4], f, k, out _));
        double Work(double[] v, double[] w) => Enumerable.Range(0,64).Sum(i => v[i/8]*k[i]*w[i%8]);
        var r = law.Evaluate(new(-.001,0,0), default);
        Assert.Equal(r.Stress.Xx, a.Zip(f, (x,y) => x*y).Sum(), 9);
        if (beta == .47) Assert.Equal(Work(a,b), Work(b,a), 8);
        else
        {
            Assert.Equal(12564.3281284, Work(a,b), 5);
            Assert.Equal(8902.5731251, Work(b,a), 5);
        }
    }
}
