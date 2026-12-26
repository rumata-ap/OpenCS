using CSfea.Core;
using CSfea.Materials;

namespace CSfea.Tests;

/// <summary>Контроль по скалярной энергии. Производные получаем поляризацией без матрицы B.</summary>
public class PlaneVariationalTests
{
    const double E = 200000, Nu = .3, K = E / (3 * (1 - 2 * Nu)), G = E / (2 * (1 + Nu));

    [Fact]
    public void ZeroMeanModeRetainsDeviatorAtLargeBulkModulus()
    {
        const double nu = .499999999999, amplitude = .001;
        var element = new PlaneQ4([(0,0),(1,0),(1,1),(0,1)]);
        // ux = a ξη, uy = 0. Средний след равен нулю, локальный след меняет знак.
        double[] u = [amplitude,0,-amplitude,0,amplitude,0,-amplitude,0];
        var stress = new Stress6[4];
        var f = new double[8];
        Assert.Equal(Status.Success, element.Evaluate(new VonMises(E,nu,1000,0), u,
            new VonMisesState[4], new VonMisesState[4], stress, f, default, out _, true));
        foreach (var s in stress) Assert.InRange(Math.Abs(s.P), 0, 1e-12);
        double work = u.Zip(f, (a,b) => a*b).Sum();
        Assert.Equal(28.0/9 * E/(2*(1+nu)) * amplitude*amplitude, work, 12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnergyForceAndTangent(bool project)
    {
        (double X, double Y)[][] shapes =
        [
            [(0,0), (2,0), (2,1), (0,1)],
            [(0,0), (2,.5), (2.5,2), (.5,1.5)],
            [(0,0), (2,.1), (1.7,1.4), (-.2,.8)],
            [(0,0), (3,0), (.6,1), (0,1)]
        ];
        double[] u = [.2,-.4,.7,-.1,-.3,.5,.1,.6];
        foreach (var nodes in shapes)
        {
            var element = new PlaneQ4(nodes);
            var f = new double[8];
            var k = new double[64];
            var stress = new Stress6[4];
            Assert.Equal(Status.Success, element.Evaluate(new VonMises(E, Nu, 1e9, 0), u,
                new VonMisesState[4], new VonMisesState[4], stress, f, k, out _, project));
            double Energy(double[] v) => Potential(nodes, v, project);
            double energy = Energy(u);
            Assert.Equal(energy, .5 * u.Zip(f, (a,b) => a*b).Sum(), 7);
            for (int i = 0; i < 8; i++)
            {
                double Derivative(double[] v)
                {
                    var w = v.ToArray();
                    w[i] += 1;
                    double plus = Energy(w);
                    w[i] -= 2;
                    return (plus - Energy(w)) / 2;
                }
                Assert.Equal(Derivative(u), f[i], 7);
                for (int j = 0; j < 8; j++)
                {
                    var unit = new double[8];
                    unit[j] = 1;
                    Assert.Equal(Derivative(unit), k[8*i+j], 7);
                }
            }
            if (project)
            {
                double p = K * MeanTrace(nodes, u);
                foreach (var s in stress) Assert.Equal(p, s.P, 7);
            }
        }
    }

    // Интеграл нормального перемещения по границе и площадь по формуле Гаусса.
    static double MeanTrace((double X, double Y)[] x, double[] u)
    {
        double flux = 0, area = 0;
        for (int i = 0; i < 4; i++)
        {
            int j = (i+1)%4;
            area += x[i].X*x[j].Y - x[i].Y*x[j].X;
            flux += (u[2*i]+u[2*j])*(x[j].Y-x[i].Y) - (u[2*i+1]+u[2*j+1])*(x[j].X-x[i].X);
        }
        return flux / area;
    }

    static double Potential((double X, double Y)[] nodes, double[] v, bool project)
    {
        // Дифференцируем билинейные поля целиком по хордам противоположных сторон.
        (double w, double trace, double dev) Point(double r, double s)
        {
            (double R, double S) Grad(Func<int,double> a) =>
                (((1-s)*(a(1)-a(0)) + (1+s)*(a(2)-a(3)))/4,
                 ((1-r)*(a(3)-a(0)) + (1+r)*(a(2)-a(1)))/4);
            var x = Grad(i => nodes[i].X);
            var y = Grad(i => nodes[i].Y);
            var u = Grad(i => v[2*i]);
            var t = Grad(i => v[2*i+1]);
            double w = x.R*y.S - x.S*y.R;
            double a = (u.R*y.S-u.S*y.R)/w, b = (x.R*t.S-x.S*t.R)/w;
            double gamma = (x.R*u.S-x.S*u.R+t.R*y.S-t.S*y.R)/w;
            return (w, a+b, G*(((a-b)*(a-b)+a*a+b*b)/3 + gamma*gamma/2));
        }
        double g = 1/Math.Sqrt(3), energy = 0;
        foreach (double r in new[] {-g,g})
            foreach (double s in new[] {-g,g})
            {
                var q = Point(r,s);
                energy += q.w*(q.dev + (project ? 0 : .5*K*q.trace*q.trace));
            }
        if (!project) return energy;
        var center = Point(0,0);
        Assert.Equal(MeanTrace(nodes,v), center.trace, 12);
        return energy + 2*K*center.w*center.trace*center.trace;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PerfectPlasticShearLosesPhysicalStiffnessOnlyOnLoading(bool project)
    {
        var element = new PlaneQ4([(0,0),(1,0),(1,1),(0,1)]);
        double[] shear = [0,0,0,0,1,0,1,0];
        double[] hourglass = [1,0,-1,0,1,0,-1,0];
        var k = new double[64];
        double Work(double[] v) => k.Select((a,i) => a*v[i/8]*v[i%8]).Sum();
        var accepted = new VonMisesState[4];
        foreach (double gamma in new[] {.01,.0099})
        {
            var trial = new VonMisesState[4];
            Assert.Equal(Status.Success, element.Evaluate(new VonMises(E,Nu,250,0),
                shear.Select(x => gamma*x).ToArray(), accepted, trial, new Stress6[4],
                new double[8], k, out _, project));
            Assert.Equal(gamma == .01 ? 0 : G, Work(shear), 8);
            Assert.True(Work(hourglass) > 1);
            accepted = trial;
        }
    }
}
