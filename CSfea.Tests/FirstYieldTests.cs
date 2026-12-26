using CSfea.Core;
using CSfea.Materials;
using CSfea.Sparse;

namespace CSfea.Tests;

public partial class EquilibriumPathTests
{
    [Fact]
    public void FirstYieldSeries()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"events.csv"));
        log?.WriteLine("H,T,offset,radius,maxCuts,size,event,force,constraint,cos,cuts,it,eta,probes,phi,gamma,tau,gammaP,r,continued,targetError");
        const double g = 200000/2.6, unit = .005;
        double ty = 400/Math.Sqrt(3);
        foreach (int h in new[] {0,2000})
        foreach (int t in new[] {200,1000})
        foreach (double offset in new[] {0,-.0001,.0001})
        foreach (double s in new[] {.1,.01,.001,.0001,.00001,.000001})
        foreach (int cuts in new[] {0,8})
        {
            var model = new ShearPoint(h);
            var path = new EquilibriumPath(model,[t],[unit,1],[t],0,true);
            // Те же базы, что в ShearSeries, включая уже пластическую.
            Assert.Equal(NewtonStatus.Converged,path.Advance(double.Hypot(ty/g/unit,ty/t)+offset,2,0).Status);
            double gamma = path.U[0], tau = path.Lambda*t;
            var state = model.State;
            var a = path.AdvanceToYield(s,s,cuts);
            Assert.True(a.Status == NewtonStatus.Converged,a.ToString());
            Assert.Equal(0,a.Cuts);
            Assert.Equal(2,model.Commits);
            Assert.Equal(offset < 0 && s >= .0001,a.AtYield);
            double u = path.U[0], stress = path.Lambda*t;
            var accepted = model.State;
            double phi = Math.Sqrt(3)*g*Math.Abs(u-state.Plastic.Xy)-(400+h*state.EquivalentPlasticStrain);
            if (a.AtYield)
            {
                Assert.InRange(Math.Abs(phi),0,6e-12);
                Assert.Equal(state,accepted);
                Assert.InRange(Math.Abs(a.Size-.0001),0,1e-15);
            }
            else Assert.Equal(s,a.Size);

            double me = g*unit/t, mp = me*h/(3*g+h);
            double le = double.Hypot(1,me), lp = double.Hypot(1,mp);
            double b = offset < 0 ? -offset : 0;
            double dot = b*(1+me*mp)/(le*lp);
            double delta = Math.Max(0,(s-b)*(s+b));
            double z = delta/(Math.Sqrt(dot*dot+delta)+dot);
            bool more = a.AtYield && s > b;
            if (more)
            {
                var end = path.AdvanceToYield(z,z,0);
                Assert.True(end.Status == NewtonStatus.Converged && !end.AtYield,end.ToString());
            }
            double expected = gamma+unit*(Math.Min(b,s)/le+z/lp);
            double rp = Math.Max(0,(Math.Sqrt(3)*g*expected-400)/(3*g+h));
            double error = double.Hypot((path.U[0]-gamma)/unit,(path.Lambda*t-tau)/t)-s;
            Assert.InRange(Math.Abs(error),0,2e-12);
            Assert.InRange(Math.Abs(path.U[0]-expected),0,2e-14);
            Assert.InRange(Math.Abs(path.Lambda*t-g*(expected-Math.Sqrt(3)*rp)),0,1e-8);
            Assert.InRange(Math.Abs(path.MaxBackwardError),0,1e-10);
            Assert.InRange(Math.Abs(model.State.EquivalentPlasticStrain-rp),0,2e-14);
            log?.WriteLine(FormattableString.Invariant(
                $"{h},{t},{offset},{s},{cuts},{a.Size},{a.AtYield},{a.ForceError},{a.ConstraintError},{a.DirectionCosine},{a.Cuts},{a.Iterations},{path.MaxBackwardError},{a.Probes},{phi},{u},{stress},{accepted.Plastic.Xy},{accepted.EquivalentPlasticStrain},{more},{error}"));
        }
    }

    [Fact]
    public void FirstYieldReverse()
    {
        const double g = 200000/2.6;
        foreach (bool arc in new[] {true,false})
        foreach (double factor in new[] {1,1024})
        foreach (int h in new[] {0,2000})
        foreach (int t in new[] {200,1000})
        {
            var model = new ShearPoint(h);
            var path = new EquilibriumPath(model,[factor*t],[.005,1/factor],[t],0,arc);
            foreach (int sign in new[] {1,-1})
            {
                var state = model.State;
                double stress = sign*(400+h*state.EquivalentPlasticStrain)/Math.Sqrt(3);
                double gamma = state.Plastic.Xy+stress/g;
                var hit = path.AdvanceToYield(4,4,0);
                Assert.True(hit.AtYield,hit.ToString());
                Assert.Equal(state,model.State);
                Assert.InRange(Math.Abs(path.U[0]-gamma),0,1e-15);
                Assert.InRange(Math.Abs(path.Lambda*t*factor-stress),0,1e-10);
                var next = path.AdvanceToYield(.2,.2,0);
                Assert.True(!next.AtYield && next.Status == NewtonStatus.Converged);
                Assert.True(sign*(model.State.Plastic.Xy-state.Plastic.Xy)>0);
                path.Reverse();
            }
            Assert.Equal(4,model.Commits);
        }
    }

    // Две параллельные точки и дополнительная нелинейная пружина.
    private sealed class Pair(double second, double spring) : IYieldPathModel
    {
        public readonly ShearPoint A = new(), B = new(2000,second);
        public CscMatrix Tangent { get; } = new(1,1,[0,1],[0],[0d]);
        private double gamma;

        public double FirstYield(ReadOnlySpan<double> origin, ReadOnlySpan<double> direction,
            out bool onTransition)
        {
            double a = A.FirstYield(origin,direction,out bool first);
            double b = B.FirstYield(origin,direction,out bool other);
            onTransition = a <= b ? first : other;
            return Math.Min(a,b);
        }

        private void Assemble() => Tangent.Values[0] =
            A.Tangent.Values[0]+B.Tangent.Values[0]+2*spring*gamma;

        public bool Redirect(ReadOnlySpan<double> direction)
        {
            bool change = A.Redirect(direction) | B.Redirect(direction);
            if (change) Assemble();
            return change;
        }

        public bool Trial(ReadOnlySpan<double> u, Span<double> f, bool tangent)
        {
            Span<double> extra = stackalloc double[1];
            if (!A.Trial(u,f,tangent) || !B.Trial(u,extra,tangent)) return false;
            gamma = u[0];
            f[0] += extra[0]+spring*gamma*gamma;
            if (tangent) Assemble();
            return true;
        }

        public void Commit() { A.Commit(); B.Commit(); }
    }

    [Theory]
    [InlineData(400)]
    [InlineData(399.999)]
    [InlineData(400.001)]
    [InlineData(420)]
    public void CompetingYield(double second)
    {
        var pair = new Pair(second,0);
        var path = new EquilibriumPath(pair,[1000],[.005,1],[1000],0,true);
        foreach (double y in new[] {400,second}.Distinct().Order())
        {
            var a = path.AdvanceToYield(1,1,0);
            Assert.True(a.AtYield,a.ToString());
            Assert.InRange(Math.Abs(path.U[0]-y/Math.Sqrt(3)*2.6/200000),0,2e-16);
        }
        var end = path.AdvanceToYield(.1,.1,0);
        Assert.True(end.Status == NewtonStatus.Converged && !end.AtYield);
        Assert.True(pair.A.State.EquivalentPlasticStrain>0 && pair.B.State.EquivalentPlasticStrain>0);
    }

    [Fact]
    public void CurvedYieldRollback()
    {
        const double k = 1e6;
        (double,double,PathStep) Run(bool fail)
        {
            var model = new Pair(440,k);
            var path = new EquilibriumPath(model,[1000],[.005,1],[1000],0,true);
            Assert.Equal(NewtonStatus.Converged,path.Advance(.1,.1,0).Status);
            if (fail)
            {
                var u = path.U.ToArray();
                double lambda = path.Lambda;
                Assert.Equal(NewtonStatus.IterationLimit,path.AdvanceToYield(1,1,0,1).Status);
                Assert.Equal(u,path.U.ToArray());
                Assert.Equal(lambda,path.Lambda);
                Assert.Equal(default,model.A.State);
                Assert.Equal(default,model.B.State);
                Assert.Equal(1,model.A.Commits);
                Assert.Equal(1,model.B.Commits);
            }
            var a = path.AdvanceToYield(1,1,0);
            Assert.True(a.AtYield && a.Probes>1,a.ToString());
            double y = 400/Math.Sqrt(3), gamma = y*2.6/200000;
            Assert.InRange(Math.Abs(path.U[0]-gamma),0,1e-15);
            Assert.InRange(Math.Abs(path.Lambda-(2*y+k*gamma*gamma)/1000),0,1e-10);
            Assert.Equal(2,model.A.Commits);
            Assert.Equal(default,model.A.State);
            return (path.U[0],path.Lambda,a);
        }
        Assert.Equal(Run(false),Run(true));
    }
}
