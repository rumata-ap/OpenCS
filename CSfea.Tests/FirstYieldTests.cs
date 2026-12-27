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
        log?.WriteLine("H,T,offset,radius,maxCuts,size,event,force,constraint,cos,cuts,it,eta,probes,phi,gamma,tau,gammaP,r,continued,targetError,calls,commits");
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
            var center = path.Normalized.ToArray();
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
            int calls = 0;
            if (more)
            {
                var end = path.ContinueToSphere(center,s,out calls,out bool reached);
                Assert.True(reached);
                Assert.True(end.Status == NewtonStatus.Converged && !end.AtYield,end.ToString());
                Assert.InRange(Math.Abs(end.Size-z),0,2e-12);
                Assert.Equal(3,model.Commits);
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
                $"{h},{t},{offset},{s},{cuts},{a.Size},{a.AtYield},{a.ForceError},{a.ConstraintError},{a.DirectionCosine},{a.Cuts},{a.Iterations},{path.MaxBackwardError},{a.Probes},{phi},{u},{stress},{accepted.Plastic.Xy},{accepted.EquivalentPlasticStrain},{more},{error},{calls},{model.Commits}"));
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
        public double Limit = double.PositiveInfinity;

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
            if (u[0] > Limit) return false;
            if (!A.Trial(u,f,tangent) || !B.Trial(u,extra,tangent)) return false;
            gamma = u[0];
            f[0] += extra[0]+spring*gamma*gamma;
            if (tangent) Assemble();
            return true;
        }

        public void Commit(double lambda) { A.Commit(lambda); B.Commit(lambda); }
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

    [Fact]
    public void OriginalSphereAcrossTwoEvents()
    {
        var pair = new Pair(440,1e6);
        var path = new EquilibriumPath(pair,[1000],[.005,1],[1000],0,true);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.1,.1,0).Status);
        var center = path.Normalized.ToArray();
        Assert.True(path.AdvanceToYield(1,1,0).AtYield);
        var first = path.Normalized.ToArray();
        pair.Limit = path.U[0];
        var failed = path.ContinueToSphere(center,1,out _,out bool reached);
        Assert.Equal(NewtonStatus.InvalidResidual,failed.Status);
        Assert.False(reached);
        Assert.Equal(first,path.Normalized.ToArray());
        Assert.Equal(2,pair.A.Commits);
        pair.Limit = double.PositiveInfinity;
        var second = path.ContinueToSphere(center,1,out _,out reached);
        Assert.True(second.AtYield && !reached,second.ToString());
        Assert.InRange(Math.Abs(path.U[0]-440/Math.Sqrt(3)*2.6/200000),0,1e-15);
        Assert.Equal(3,pair.A.Commits);
        var last = path.ContinueToSphere(center,1,out _,out reached);
        Assert.True(reached && !last.AtYield,last.ToString());
        Assert.Equal(4,pair.A.Commits);
        Assert.InRange(Math.Abs(double.Hypot(path.Normalized[0]-center[0],path.Lambda-center[1])-1),0,1e-11);
        double g = 200000/2.6, u = path.U[0];
        double Stress(double y) => g*u-3*g*(g*u-y/Math.Sqrt(3))/(3*g+2000);
        Assert.InRange(Math.Abs(path.Lambda*1000-Stress(400)-Stress(440)-1e6*u*u),0,1e-7);
    }

    [Theory]
    [InlineData(-1e6)]
    [InlineData(1e6)]
    public void CurvatureChangesPrediction(double spring)
    {
        var pair = new Pair(440,spring);
        var path = new EquilibriumPath(pair,[1000],[.005,1],[1000],0,true);
        double tau = 400/Math.Sqrt(3), gamma = tau*2.6/200000;
        double prediction = double.Hypot(gamma/.005,2*tau/1000);
        double expected = double.Hypot(gamma/.005,(2*tau+spring*gamma*gamma)/1000);
        var hit = path.AdvanceToYield(1,1,0);
        Assert.True(hit.AtYield,hit.ToString());
        Assert.Equal(Math.Sign(spring),Math.Sign(hit.Size-prediction));
        Assert.InRange(Math.Abs(hit.Size-expected),0,1e-10);
        Assert.Equal(1,pair.A.Commits);
    }

    // Заданная кинематическая ветвь. Точки Мизеса служат датчиками,
    // их напряжения не входят в уравнения x=λ, y=h(x).
    private sealed class Sensors(bool loop, Func<double,(double,double)>? curve = null) : IYieldPathModel
    {
        public readonly ShearPoint A = new(2000,loop ? 1200 : 400), B = new();
        public CscMatrix Tangent { get; } = new(2,2,[0,2,3],[0,1,1],[1,0,1]);
        public bool Trial(ReadOnlySpan<double> u, Span<double> f, bool tangent)
        {
            double x = u[0];
            double h = loop ? 2*x*x*(2-x)*(2-x) : .9*x+.2*x*x;
            if (tangent) Tangent.Values[1] = loop ? -8*x*(2-x)*(1-x) : -.9-.4*x;
            if (curve != null)
            {
                (h,double slope) = curve(x);
                if (tangent) Tangent.Values[1] = -slope;
            }
            Span<double> scratch = stackalloc double[1];
            f[0] = x;
            f[1] = u[1]-h;
            return A.Trial([Unit*x],scratch,tangent) && B.Trial([Unit*u[1]],scratch,tangent);
        }
        private static readonly double Unit = 400/Math.Sqrt(3)*2.6/200000;
        public double FirstYield(ReadOnlySpan<double> origin, ReadOnlySpan<double> direction,
            out bool onTransition)
        {
            double a = A.FirstYield([Unit*origin[0]],[Unit*direction[0]],out bool first);
            double b = B.FirstYield([Unit*origin[1]],[Unit*direction[1]],out bool second);
            onTransition = a <= b ? first : second;
            return Math.Min(a,b);
        }
        public void Commit(double lambda) { A.Commit(lambda); B.Commit(lambda); }
    }

    [Fact]
    public void ChangingLeaderAndHiddenExcursion()
    {
        static EquilibriumPath Create(Sensors model) => new(model,[1,0],[1,1,1],[1,1],0,false);
        var sensors = new Sensors(false);
        Assert.InRange(Math.Abs(sensors.FirstYield([0,0],[1,.9],out _)-1),0,1e-14);
        var path = Create(sensors);
        var hit = path.AdvanceToYield(1.2,1.2,0);
        Assert.True(hit.AtYield,hit.ToString());
        Assert.InRange(Math.Abs(path.U[0]-2/(.9+Math.Sqrt(1.61))),0,1e-13);
        Assert.InRange(Math.Abs(path.U[1]-1),0,1e-13);
        Assert.Equal(1,sensors.B.Commits);
        var leader = Create(new Sensors(false));
        Assert.Equal(YieldScanStatus.Contact,leader.ScanToYield(1.2,5,128).Status);
        Assert.InRange(Math.Abs(leader.U[0]-path.U[0]),0,1e-13);

        // Контрпример к достаточности проверки одной хорды. За пределами
        // контракта AdvanceToYield большой шаг пропускает оба пересечения.
        var full = Create(new Sensors(true));
        var large = full.AdvanceToYield(2,2,0);
        Assert.Equal(NewtonStatus.Converged,large.Status);
        Assert.False(large.AtYield);
        Assert.Equal(0,full.U[1]);
        var split = Create(new Sensors(true));
        double root = 1-Math.Sqrt(1-1/Math.Sqrt(2));
        var small = split.AdvanceToYield(.5,.5,0);
        Assert.True(small.AtYield,small.ToString());
        Assert.InRange(Math.Abs(split.U[0]-root),0,1e-13);
        var scanned = Create(new Sensors(true));
        Assert.Equal(YieldScanStatus.Contact,scanned.ScanToYield(2,4,96).Status);
        Assert.InRange(Math.Abs(scanned.U[0]-root),0,1e-13);
    }

    [Fact]
    public void HiddenPeakSeries()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"peaks.csv"));
        log?.WriteLine("center,width,height,mode,status,error,probes,assemblies,lu,us,bytes");
        foreach (double center in new[] {.25,.317,.503,.839})
        foreach (double width in new[] {.125,.012,.001})
        foreach (double height in new[] {2,1.000001,1,.999999})
        foreach (string mode in new[] {"grid","adaptive","bound"})
        {
            // C², максимум на ближайшем к центру конце или в самом центре.
            double Shape(double x) => Math.Max(0,1-x*x);
            (double,double) Peak(double x)
            {
                double z = (x-center)/width, q = Shape(z);
                return (height*q*q*q,-6*height*z*q*q/width);
            }
            bool Clear(double a,double b) => Peak(Math.Clamp(center,a,b)).Item1 < 1-1e-12;
            var model = new Sensors(true,Peak);
            var path = new EquilibriumPath(model,[1,0],[1,1,1],[1,1],0,false);
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            var scan = path.ScanToYield(1,6,256,mode=="adaptive",mode=="bound" ? Clear : null);
            bytes = GC.GetAllocatedBytesForCurrentThread()-bytes;
            double us = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            double root = center-width*Math.Sqrt(1-Math.Cbrt(1/height));
            bool found = scan.Status == YieldScanStatus.Contact;
            double error = found ? Math.Abs(path.U[0]-root) : double.NaN;
            log?.WriteLine(FormattableString.Invariant(
                $"{center},{width},{height},{mode},{scan.Status},{error},{scan.Probes},{path.Assemblies},{path.Factorizations},{us},{bytes}"));
            if (found)
            {
                Assert.True(height >= 1);
                Assert.InRange(error,0,height == 1 ? 2e-8 : 1e-10);
            }
            if (scan.Status == YieldScanStatus.Unresolved)
            {
                Assert.True(height == 1 || (height == 2 && width == .001));
                Assert.Equal(0,model.B.Commits);
                continue;
            }
            if (mode == "bound")
                Assert.True(scan.Status == (height < 1 ? YieldScanStatus.Excluded : YieldScanStatus.Contact),
                    $"{center} {width} {height} {scan}");
            else Assert.True(found || scan.Status == YieldScanStatus.Sampled,scan.ToString());
            Assert.Equal(1,model.B.Commits);
        }
    }

    [Fact]
    public void OriginalSphereHiddenReturn()
    {
        // Локальный радиус растёт, расстояние до заданного центра — нет.
        static (double,double) Pulse(double x)
        {
            double z = (Math.Sqrt(2)*x-.39)/.033;
            double q = Math.Max(0,1-z*z);
            return (.03*q*q*q,-.18*Math.Sqrt(2)*z*q*q/.033);
        }
        var model = new Sensors(true,Pulse);
        var path = new EquilibriumPath(model,[1,0],[1,1,1],[1,1],0,true);
        Assert.True(double.Hypot(.39,.93)>1);
        Assert.True(double.Hypot(.423,.9)<1);
        var step = path.ContinueToSphere([0,-.9,0],1,out _,out bool reached);
        Assert.True(step.Status == NewtonStatus.Converged && reached);
        // Вне контракта монотонности секущая попадает в третье пересечение.
        Assert.InRange(Math.Abs(path.U[0]-Math.Sqrt(.095)),0,2e-11);
    }

    [Fact]
    public void OriginalSphereSmallGap()
    {
        var model = new Sensors(true,_ => (0,0));
        var path = new EquilibriumPath(model,[1,0],[1,1,1],[1,1],0,true);
        double[] center = path.Normalized.ToArray();
        Assert.Equal(NewtonStatus.Converged,path.Advance(.5,1).Status);
        var start = path.Normalized.ToArray();
        var tiny = path.ContinueToSphere(center,.5+1e-12,out int calls,out bool reached);
        Assert.True(reached && tiny.Status == NewtonStatus.Converged);
        Assert.Equal(0,calls);
        Assert.Equal(0,tiny.Size);
        Assert.InRange(tiny.ConstraintError,0,1e-11);
        Assert.Equal(start,path.Normalized.ToArray());
        Assert.Equal(1,model.A.Commits);
        var next = path.ContinueToSphere(center,.5001,out _,out reached);
        Assert.True(reached && next.Status == NewtonStatus.Converged);
        Assert.InRange(Math.Abs(path.U[0]*Math.Sqrt(2)-.5001),0,1e-14);
    }

    [Fact]
    public void ScanCloseEvents()
    {
        var pair = new Pair(400.001,0);
        var path = new EquilibriumPath(pair,[1000],[.005,1],[1000],0,true);
        foreach (double y in new[] {400,400.001})
        {
            var scan = path.ScanToYield(1,4,128);
            Assert.True(scan.Status == YieldScanStatus.Contact,$"{y} {scan}");
            Assert.InRange(Math.Abs(path.U[0]-y/Math.Sqrt(3)*2.6/200000),0,2e-16);
        }
    }

    [Fact]
    public void ScanRollback()
    {
        foreach (bool reverse in new[] {false,true})
        {
            (YieldScan,double[],VonMisesState) Run(bool exhaust)
            {
                var point = new ShearPoint();
                var path = new EquilibriumPath(point,[1000],[.005,1],[1000],0,true);
                Assert.Equal(NewtonStatus.Converged,path.Advance(.9,1).Status);
                if (reverse) path.Reverse();
                if (exhaust)
                {
                    var before = point.State;
                    Assert.Equal(YieldScanStatus.Budget,path.ScanToYield(2,6,2).Status);
                    Assert.Equal(before,point.State);
                    Assert.Equal(1,point.Commits);
                }
                var scan = path.ScanToYield(2,6,160);
                Assert.Equal(reverse ? YieldScanStatus.Contact : YieldScanStatus.Sampled,scan.Status);
                return (scan,path.Normalized.ToArray(),point.State);
            }
            var clean = Run(false);
            var retry = Run(true);
            Assert.Equal(clean.Item1,retry.Item1);
            Assert.Equal(clean.Item2,retry.Item2);
            Assert.Equal(clean.Item3,retry.Item3);
        }
    }
}
