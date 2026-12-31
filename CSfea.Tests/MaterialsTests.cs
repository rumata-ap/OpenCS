using CSfea.Materials;

namespace CSfea.Tests;

public class MaterialsTests
{
    private static readonly DruckerPrager Model = new(30000, 0, .47, .1, 1);
    private static readonly Strain6 Compression = new(-.001, 0, 0);
    private static readonly Strain6 Hydro = new(.0001, .0001, .0001);

    private static void Near(double expected, double actual, double tol = 1e-8) =>
        Assert.InRange(Math.Abs(actual - expected), 0, tol);

    [Fact]
    public void RestartOneSided()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1);
        var d = new double[36];
        foreach (int count in new[] {1,4,16})
        {
            var m = Assert.IsAssignableFrom<IRestartMaterial<DruckerPrager.SubstepState>>(law.Subdivide(count));
            var e = new Strain6(-.0001,0,0,.0002);
            var start = m.Evaluate(e,default);
            Assert.Equal(Branch.Smooth,start.Branch);
            foreach (int sign in new[] {1,-1})
            {
                var v = new Strain6(.1,-.2,.3,sign,.4,-.5);
                bool loading = m.Loading(start.State,v);
                Assert.Equal(sign > 0,loading);
                var r = m.Restart(start.State,loading,d);
                Assert.Equal(Status.Success,r.Status);
                Assert.Equal(start.State,r.State);
                const double h = 1e-9;
                var full = m.Evaluate(e-v*(-h),start.State);
                var half = m.Evaluate(e-v*(-h/2),start.State);
                Assert.Equal(r.Branch,full.Branch);
                Assert.Equal(r.Branch,half.Branch);
                for (int i = 0; i < 6; i++)
                {
                    double numeric = (4*(half.Stress[i]-r.Stress[i])-(full.Stress[i]-r.Stress[i]))/h;
                    Near(numeric,Enumerable.Range(0,6).Sum(j => d[6*i+j]*v[j]),1e-4);
                }
            }
            var apex = m.Evaluate(Hydro,default);
            Assert.Equal(Branch.Apex,apex.Branch);
            Assert.Equal(Status.NoTangent,m.Restart(apex.State,false,d).Status);
        }
    }

    [Fact]
    public void ComposedTangent()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1);
        Assert.Throws<ArgumentOutOfRangeException>(() => law.Subdivide(0));
        Strain6 start = new(-.0002,0,0,.0004), end = new(-.0004,.0001,0,-.00015,.0005);
        var state = new DruckerPrager.SubstepState(start,law.Evaluate(start,default).Plastic);
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"composition.csv"));
        log?.WriteLine("n,xx,xy,yz,fdError,lastError");
        foreach (int n in new[] {1,2,4,8,16,32,64,128})
        {
            var model = law.Subdivide(n);
            double[] d = new double[36], last = new double[36];
            var result = model.Evaluate(end,state,d);
            Assert.Equal(Status.Success,result.Status);
            Assert.Equal(result,model.Evaluate(end,state));
            var p = state.Plastic;
            MaterialResponse a = default;
            for (int i = 1; i <= n; i++)
            {
                a = law.Evaluate(end-(end-start)*((double)(n-i)/n),p,last);
                Assert.Equal(Status.Success,a.Status);
                p = a.Plastic;
            }
            double error = 0, naive = 0;
            for (int j = 0; j < 6; j++)
            {
                Near(a.Stress[j],result.Stress[j],1e-12);
                Near(p[j],result.State.Plastic[j],1e-15);
                var h = Strain6.Unit(j)*1e-9;
                var plus = model.Evaluate(end-h*(-1),state);
                var minus = model.Evaluate(end-h,state);
                Assert.Equal(Status.Success,plus.Status);
                Assert.Equal(Status.Success,minus.Status);
                for (int r = 0; r < 6; r++)
                {
                    double fd = (plus.Stress[r]-minus.Stress[r])/2e-9;
                    error = Math.Max(error,Math.Abs(fd-d[6*r+j]));
                    naive = Math.Max(naive,Math.Abs(fd-last[6*r+j]));
                }
            }
            log?.WriteLine(FormattableString.Invariant(
                $"{n},{a.Stress.Xx},{a.Stress.Xy},{a.Stress.Yz},{error},{naive}"));
            Assert.InRange(error,0,1e-3);
            if (n >= 8) Assert.True(naive > 100);
        }
    }

    [Fact]
    public void EngineeringShearAndElasticity()
    {
        var elastic = new IsotropicElasticity(30000, 0);
        for (int i = 3; i < 6; i++)
        {
            var e = Strain6.Unit(i) * 1e-5;
            var s = elastic.Stress(e);
            Near(.15, s[i]);
            Near(.15 * Math.Sqrt(3), s.Q);
            Near(0, s.P);
            Near(1.5e-6, s.Work(e), 1e-15);
            Near(1e-5, elastic.Strain(s)[i], 1e-15);
        }
        var r = Model.Evaluate(new(-1e-5, 0, 0), default);
        Assert.Equal(Branch.Elastic, r.Branch);
        Near(-.3, r.Stress.Xx);
        Near(-.747, r.Yield);
        Assert.Equal(default, r.Plastic);
    }

    [Fact]
    public void ConstrainedCompressionAndUnloading()
    {
        var a = Model.Evaluate(Compression, default);
        Assert.Equal(Status.Success, a.Status);
        Assert.Equal(Branch.Smooth, a.Branch);
        Near(24.3, a.TrialYield);
        Near(.000534418297779, a.Lambda, 1e-12);
        Near(0, a.Yield);
        Near(-14.501869364, a.Stress.Xx);
        Near(-.000516604354519, a.Plastic.Xx, 1e-12);
        for (int i = 1; i <= 2; i++)
        {
            Near(-8.550692764, a.Stress[i]);
            Near(.000285023092149, a.Plastic[i], 1e-12);
        }
        Near(.1 * a.Lambda, a.Plastic.Trace, 1e-15);
        var b = Model.Evaluate(new(-.00099, 0, 0), a.Plastic);
        Assert.Equal(Branch.Elastic, b.Branch);
        Near(.3, b.Stress.Xx - a.Stress.Xx);
        Near(a.Stress.Yy, b.Stress.Yy);
        Near(a.Stress.Zz, b.Stress.Zz);
        Near(-.253, b.Yield);
        Assert.Equal(a.Plastic, b.Plastic);
        Assert.Equal(a, Model.Evaluate(Compression, default));
    }

    [Fact]
    public void ApexAndExceptions()
    {
        foreach (var e in new[] { Hydro, Hydro with { Xy = .00001 } })
        {
            var a = Model.Evaluate(e, default);
            Assert.Equal(Branch.Apex, a.Branch);
            Near(1 / .47, a.Stress.P);
            Near(0, a.Stress.Q);
            Near(.1 * a.Lambda, a.Plastic.Trace, 1e-15);
        }
        var fixedPressure = new DruckerPrager(30000, 0, .47, 0, 1);
        Assert.Equal(Status.NoSolution, fixedPressure.Evaluate(Hydro, default).Status);
        Assert.Equal(Status.InvalidInput, Model.Evaluate(new(double.NaN, 0, 0), default).Status);
        Assert.Equal(Status.Overflow, Model.Evaluate(new(double.MaxValue, 0, 0), default).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(1, .5, 0, 0, 1));
        Assert.Throws<ArgumentException>(() => Model.Evaluate(default, default, new double[6]));
    }

    [Fact]
    public void ConsistentTangent()
    {
        double[] d = new double[36];
        Model.Evaluate(Compression, default, d);
        Near(12564.3281284, d[1], 1e-5);
        Near(8902.5731251, d[6], 1e-5);
        CheckColumns(Model, Compression, default, Branch.Smooth);
        CheckColumns(Model, Hydro, default, Branch.Apex);
        CheckColumns(Model, default, default, Branch.Elastic);
        var mixed = new Strain6(-.001, -.0002, .0001, .001, -.0004, .0003);
        var history = Model.Evaluate(Compression, default).Plastic;
        CheckColumns(new DruckerPrager(30000, .21, .47, .1, 1), mixed, history, Branch.Smooth);
        var associated = new DruckerPrager(30000, .21, .25, .25, 1);
        CheckColumns(associated, mixed, history, Branch.Smooth);
        associated.Evaluate(mixed, history, d);
        for (int i = 0; i < 36; ++i) Near(d[i], d[i % 6 * 6 + i / 6]);
    }

    internal static void CheckColumns<T>(IMaterial3D<T> model, Strain6 e, T history, Branch branch) where T : unmanaged
    {
        Span<double> d = stackalloc double[36];
        d.Fill(double.NaN);
        var a = model.Evaluate(e, history, d);
        Assert.Equal(Status.Success, a.Status);
        Assert.Equal(model.Evaluate(e, history), a);
        Assert.Equal(branch, a.Branch);
        for (int j = 0; j < 6; j++)
        {
            int passes = 0;
            foreach (double step in new[] { 1e-7, 1e-8, 1e-9 })
            {
                var delta = Strain6.Unit(j) * step;
                var plus = model.Evaluate(e - delta * -1, history);
                var minus = model.Evaluate(e - delta, history);
                Assert.Equal(Status.Success, plus.Status);
                Assert.Equal(Status.Success, minus.Status);
                Assert.Equal(branch, plus.Branch);
                Assert.Equal(branch, minus.Branch);
                double norm = 1, error = 0;
                for (int i = 0; i < 6; i++)
                {
                    double exact = d[i * 6 + j];
                    double fd = (plus.Stress[i] - minus.Stress[i]) / (2 * step);
                    norm = Math.Max(norm, Math.Abs(exact));
                    error = Math.Max(error, Math.Abs(exact - fd));
                }
                if (error <= 1e-7 * norm) passes++;
            }
            Assert.True(passes >= 2, $"{branch}, j={j}, passes={passes}");
        }
    }

    [Fact]
    public void BranchBoundariesAndZeroAngles()
    {
        var fixedP = new DruckerPrager(3, 0, 1, 0, 3);
        var limit = new Strain6(1, 1, 1, 2);
        var r = fixedP.Evaluate(limit, default);
        Assert.True(r.OnTransition);
        Assert.Equal(Branch.Apex, r.Branch);
        Near(3, r.Stress.P);
        Assert.Equal(Status.NoTangent, fixedP.Evaluate(limit, default, new double[36]).Status);
        Assert.Equal(Branch.Smooth, fixedP.Evaluate(limit with { Xx = .999 }, default).Branch);
        Assert.Equal(Status.NoSolution, fixedP.Evaluate(limit with { Xx = 1.001 }, default).Status);
        var mises = new DruckerPrager(3, 0, 0, 0, 3);
        Assert.True(mises.Evaluate(new(1, 0, 0), default).OnTransition);
        Assert.Equal(Branch.Elastic, mises.Evaluate(new(.999, 0, 0), default).Branch);
        Assert.Equal(Branch.Smooth, mises.Evaluate(new(1.001, 0, 0), default).Branch);
        var cone = new DruckerPrager(3, 0, 1, 1.5, 3);
        // pₜ = 4, qₜ = 3, при β = 1.5 возврат ровно на границу вершины.
        var edge = new Strain6(2, 1, 1);
        Assert.True(cone.Evaluate(edge, default).OnTransition);
        Assert.Equal(Branch.Smooth, cone.Evaluate(edge with { Yy = .999 }, default).Branch);
        Assert.Equal(Branch.Apex, cone.Evaluate(edge with { Yy = 1.001 }, default).Branch);
    }

    [Fact]
    public void DilatantApexResolvesBothSides()
    {
        // G=3, K=2, p=3, q=9, Kβ=1. Граница c=2 представима точно.
        var e = new Strain6(.5,.5,.5,1,1,1);
        var d = new double[36];
        foreach (double c in new[] {Math.BitIncrement(2),2,Math.BitDecrement(2)})
        {
            var law = new DruckerPrager(6,0,1,.5,c);
            var r = law.Evaluate(e,default,d);
            Assert.Equal(Status.Success,r.Status);
            Assert.Equal(c > 2 ? Branch.Smooth : Branch.Apex,r.Branch);
            Assert.Equal(c == 2,r.OnTransition);
            Near(.3*Math.Max(c-2,0),r.Stress.Xy,1e-30);
            Near(c > 2 ? -.6 : 0,d[18],1e-14);
            Near(.5*r.Lambda,r.Plastic.Trace,1e-15);
            Assert.Equal(r,law.Evaluate(e,default));
        }
        // При αp=c любой разрешимый ненулевой сдвиг даёт f=q и q_end=q/10.
        var tiny = new DruckerPrager(6,0,1,.5,3)
            .Evaluate(new(.5,.5,.5,1e-20,1e-20,1e-20),default,d);
        Assert.Equal(Branch.Smooth,tiny.Branch);
        Near(3e-21,tiny.Stress.Xy,1e-35);
        Near(-.6,d[18],1e-14);
    }

    [Fact]
    public void FixedPressureResolvesLastRadiusBelowApex()
    {
        var e = new Strain6(.0001,.0001,.0001,.002);
        double c = Math.BitIncrement(3);
        var d = new double[36];
        var result = new DruckerPrager(30000,0,1,0,c).Evaluate(e,default,d);
        Assert.Equal(Status.Success,result.Status);
        Assert.Equal(Branch.Smooth,result.Branch);
        Near((c-3)/Math.Sqrt(3),result.Stress.Xy,1e-30);
        Near(-10000/Math.Sqrt(3),d[18]);
        Assert.Equal(Status.NoTangent,new DruckerPrager(30000,0,1,0,3).Evaluate(e,default,d).Status);
        Assert.Equal(Status.NoTangent,new DruckerPrager(30000,0,1,0,3)
            .Evaluate(e with { Xy = 1e-21 },default,d).Status);
        Assert.Equal(Status.NoSolution,new DruckerPrager(30000,0,1,0,Math.BitDecrement(3)).Evaluate(e,default,d).Status);
    }

    [Fact]
    public void NonAssociatedShearReversal()
    {
        // Независимое пересечение прямой течения с гранью в плоскости (p, τ).
        double p = 0, tau = 0, previous = 0, volume = 0, slip = 0;
        double root = Math.Sqrt(3);
        Strain6 history = default;
        foreach (double gamma in new[] {.001,.00096,-.001,-.00096,.0015})
        {
            double trial = tau+15000*(gamma-previous);
            int sign = Math.Sign(trial);
            bool plastic = root*Math.Abs(trial)+.47*p > 1;
            double lo = 0, hi = plastic ? Math.Abs(trial) : 0;
            for (int i = 0; i < 60 && plastic; i++)
            {
                double drop = (lo+hi)/2;
                double pressure = p-10000*.1*drop/(15000*root);
                if (root*(Math.Abs(trial)-drop)+.47*pressure > 1) lo = drop;
                else hi = drop;
            }
            tau = trial-sign*hi;
            slip += sign*hi/15000;
            volume += .1*hi/(15000*root);
            p = -10000*volume;
            var e = new Strain6(0,0,0,gamma);
            var a = Model.Evaluate(e,history);
            Assert.Equal(Status.Success,a.Status);
            var branch = plastic ? Branch.Smooth : Branch.Elastic;
            Assert.Equal(branch,a.Branch);
            Near(p,a.Stress.P);
            Near(tau,a.Stress.Xy);
            Near(volume,a.Plastic.Trace,1e-15);
            Near(slip,a.Plastic.Xy,1e-15);
            CheckColumns(Model,e,history,branch);
            Assert.Equal(a,Model.Evaluate(e,history));
            history = a.Plastic;
            previous = gamma;
        }
    }

    [Fact]
    public void RotatingShearWithReversal()
    {
        // Задаём непрерывное решение через вращение касательных напряжений.
        // Между полуоборотами — упругий проход через центр к противоположной грани.
        const double total = .0002, g = 15000, k = 10000, beta = .1, alpha = .47;
        double root = Math.Sqrt(3);
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"rotation.csv"));
        log?.WriteLine("n,stress,volume,slip,endP,endXY,endYZ,lambda,skew");
        double previous = double.PositiveInfinity;
        foreach (int n in new[] {16,32,64,128,256,512,1024,2048})
        {
            Strain6 history = default;
            double stress = 0, volume = 0, slip = 0, lambda = 0, skew = 0;
            double[] d = new double[36];
            MaterialResponse a = default;
            for (int pass = 0; pass < 2; pass++)
            {
                int sign = 1-2*pass;
                if (pass == 1)
                {
                    var middle = Model.Evaluate(new(0,0,0,0,2*root*total/Math.PI),history);
                    Assert.Equal(Status.Success,middle.Status);
                    Assert.Equal(Branch.Elastic,middle.Branch);
                    Assert.Equal(history,middle.Plastic);
                }
                for (int i = 0; i <= n; i++)
                {
                    double t = (double)i/n, angle = Math.PI*t;
                    double l = total*(pass+t), p = -k*beta*l, q = 1-alpha*p;
                    double xy = q*Math.Cos(angle)/root, yz = q*sign*Math.Sin(angle)/root;
                    double px = root*total*Math.Sin(angle)/Math.PI;
                    double py = root*total*(1-sign*Math.Cos(angle))/Math.PI;
                    var e = new Strain6(0,0,0,px+xy/g,py+yz/g);
                    a = Model.Evaluate(e,history,d);
                    Assert.Equal(Status.Success,a.Status);
                    if (i == n/2)
                    {
                        CheckColumns(Model,e,history,Branch.Smooth);
                        skew = Math.Max(skew,Math.Abs(d[4]-d[24]));
                    }
                    lambda += a.Lambda;
                    history = a.Plastic;
                    stress = Math.Max(stress,Math.Max(Math.Abs(a.Stress.P-p),
                        double.Hypot(a.Stress.Xy-xy,a.Stress.Yz-yz)));
                    volume = Math.Max(volume,Math.Abs(history.Trace-beta*l));
                    slip = Math.Max(slip,double.Hypot(history.Xy-px,history.Yz-py));
                }
            }
            log?.WriteLine(FormattableString.Invariant(
                $"{n},{stress},{volume},{slip},{a.Stress.P},{a.Stress.Xy},{a.Stress.Yz},{lambda},{skew}"));
            Assert.True(skew > 1000);
            Near(beta*lambda,history.Trace,1e-14);
            // Первый порядок по длине шага при вращении направления течения.
            if (n > 16) Assert.InRange(previous/stress,1.9,2.1);
            Assert.InRange(n*stress,0,1.1);
            Assert.InRange(n*volume,0,2.3e-5);
            Assert.InRange(n*slip,0,7.5e-5);
            previous = stress;
        }
    }

    [Fact]
    public void RotationAndFlowDirection()
    {
        var a = Model.Evaluate(Compression, default);
        var b = Model.Evaluate(new(-.0005, -.0005, 0, -.001), default);
        Near((a.Stress.Xx + a.Stress.Yy) / 2, b.Stress.Xx);
        Near((a.Stress.Xx - a.Stress.Yy) / 2, b.Stress.Xy);
        Near(a.Plastic.Xx - a.Plastic.Yy, b.Plastic.Xy, 1e-14);
        Near(3 * b.Lambda * b.Stress.Xy / b.Stress.Q, b.Plastic.Xy, 1e-14);
        var c = Model.Evaluate(new(0, 0, -.001), default);
        Near(a.Stress.Xx, c.Stress.Zz);
        Near(a.Stress.Zz, c.Stress.Xx);
    }

    [Fact]
    public void IndependentHistoriesAndRejectedTrials()
    {
        var first = Model.Evaluate(Compression, default);
        var e = new Strain6(-.00099, 0, 0);
        var reference = Model.Evaluate(e, first.Plastic);
        var other = Model.Evaluate(e, default);
        Assert.NotEqual(reference, other);
        Assert.Equal(Status.InvalidInput, Model.Evaluate(new(0, double.NaN, 0), first.Plastic).Status);
        var results = new MaterialResponse[4096];
        Parallel.For(0, results.Length, i =>
        {
            Span<double> d = stackalloc double[36];
            results[i] = Model.Evaluate(e, i % 2 == 0 ? first.Plastic : default, d);
        });
        for (int i = 0; i < results.Length; i++)
            Assert.Equal(i % 2 == 0 ? reference : other, results[i]);
    }

    [Fact]
    public void NoManagedAllocations()
    {
        Span<double> d = stackalloc double[36];
        var inputs = new[] { default, Compression, Hydro, new Strain6(double.NaN, 0, 0) };
        double sum = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
            {
                var response = Model.Evaluate(inputs[i % 4], default, i % 8 < 4 ? d : default);
                sum += response.Stress.Xx;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (pass == 1) Assert.Equal(0, bytes);
        }
        Assert.True(sum < 0);
    }

    [Fact]
    public void ExtremeParametersCannotProduceSuccessfulNonFiniteTangent()
    {
        var large = new DruckerPrager(30, 0, double.MaxValue, 0, 1);
        var e = new Strain6(0, 0, 0, 2);
        Assert.Equal(Status.Overflow, large.Evaluate(e, default, new double[36]).Status);
    }

    [Fact]
    public void MohrCoulombConversion()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, -.01, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, Math.PI / 2, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, double.NaN, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, .2, -.01, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, .2, Math.PI / 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, .2, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, .2, 0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DruckerPrager.FromMohrCoulomb(30000, .25, .2, 0, 1, (DruckerPragerMatch)99));

        // Треска (φ = ψ = 0): угловые конусы имеют радиус q = 2c', вписанный — q = √3 c'.
        var tc0 = DruckerPrager.FromMohrCoulomb(30000, .25, 0, 0, 2.5, DruckerPragerMatch.TriaxialCompression);
        var te0 = DruckerPrager.FromMohrCoulomb(30000, .25, 0, 0, 2.5, DruckerPragerMatch.TriaxialExtension);
        var in0 = DruckerPrager.FromMohrCoulomb(30000, .25, 0, 0, 2.5, DruckerPragerMatch.Inscribed);
        Assert.Equal(0, tc0.Alpha);
        Assert.Equal(0, tc0.Beta);
        Near(5, tc0.Cohesion, 1e-13);
        Assert.Equal(0, te0.Alpha);
        Near(5, te0.Cohesion, 1e-13);
        Assert.Equal(0, in0.Alpha);
        Near(2.5 * Math.Sqrt(3), in0.Cohesion, 1e-13);

        // φ = 30°, ψ = 10°, c' = 2.5 МПа.
        double phi = Math.PI / 6, psi = Math.PI / 18, cPrime = 2.5;
        double sinPhi = Math.Sin(phi), cosPhi = Math.Cos(phi), sinPsi = Math.Sin(psi);
        var tc = DruckerPrager.FromMohrCoulomb(30000, .25, phi, psi, cPrime, DruckerPragerMatch.TriaxialCompression);
        var te = DruckerPrager.FromMohrCoulomb(30000, .25, phi, psi, cPrime, DruckerPragerMatch.TriaxialExtension);
        var ins = DruckerPrager.FromMohrCoulomb(30000, .25, phi, psi, cPrime, DruckerPragerMatch.Inscribed);

        Near(6 * sinPhi / (3 - sinPhi), tc.Alpha, 1e-14);
        Near(6 * sinPsi / (3 - sinPsi), tc.Beta, 1e-14);
        Near(6 * cPrime * cosPhi / (3 - sinPhi), tc.Cohesion, 1e-14);
        Near(6 * sinPhi / (3 + sinPhi), te.Alpha, 1e-14);
        Near(6 * sinPsi / (3 + sinPsi), te.Beta, 1e-14);
        Near(6 * cPrime * cosPhi / (3 + sinPhi), te.Cohesion, 1e-14);
        Near(3 * sinPhi / Math.Sqrt(3 + sinPhi * sinPhi), ins.Alpha, 1e-14);
        Near(3 * sinPsi / Math.Sqrt(3 + sinPsi * sinPsi), ins.Beta, 1e-14);
        Near(3 * cPrime * cosPhi / Math.Sqrt(3 + sinPhi * sinPhi), ins.Cohesion, 1e-14);

        // Все три конуса сходятся в гидростатической вершине c / α = c' / tan φ.
        double apex = cPrime / Math.Tan(phi);
        Near(apex, tc.Cohesion / tc.Alpha, 1e-12);
        Near(apex, te.Cohesion / te.Alpha, 1e-12);
        Near(apex, ins.Cohesion / ins.Alpha, 1e-12);

        // Прямая проверка критерия МК σ₁(1 + sin φ) − σ₃(1 − sin φ) = 2c' cos φ.
        double sigma1 = -5;
        double sigma3 = -(2 * cPrime * cosPhi - sigma1 * (1 + sinPhi)) / (1 - sinPhi);
        var sComp = new Stress6(sigma1, sigma1, sigma3);
        Near(0, sComp.Q + tc.Alpha * sComp.P - tc.Cohesion, 1e-12);

        double sigma3Ext = -5;
        double sigma1Ext = (2 * cPrime * cosPhi + sigma3Ext * (1 - sinPhi)) / (1 + sinPhi);
        var sExt = new Stress6(sigma1Ext, sigma3Ext, sigma3Ext);
        Near(0, sExt.Q + te.Alpha * sExt.P - te.Cohesion, 1e-12);

        // Вписанный конус при ψ = φ точно совпадает с ассоциированной плоской деформацией (f = 0 и dεᵖzz = 0).
        var ps = DruckerPrager.FromMohrCoulomb(30000, .25, phi, phi, cPrime, DruckerPragerMatch.Inscribed);
        double sigmaM = -10, radius = cPrime * cosPhi - sigmaM * sinPhi;
        double qPs = 3 * Math.Sqrt(3) * radius / Math.Sqrt(9 - ps.Alpha * ps.Alpha);
        double sz = -2 * ps.Alpha * qPs / 9;
        double pPs = sigmaM + sz / 2;
        var sPs = new Stress6(sigmaM + radius, sigmaM - radius, pPs + sz);
        Near(0, sPs.Q + ps.Alpha * sPs.P - ps.Cohesion, 1e-12);
        Near(0, 1.5 * sPs.Deviator.Zz / sPs.Q + ps.Beta / 3, 1e-14);

        // В девиаторной плоскости p = −10: q_DP ≤ q_MC(θ) с точным касанием.
        double qDp = ps.Cohesion - ps.Alpha * (-10);
        double minGap = double.PositiveInfinity;
        for (int i = 0; i <= 60; i++)
        {
            double gamma = -Math.PI / 6 + Math.PI / 3 * i / 60;
            double qMc = 3 * (cPrime * cosPhi + 10 * sinPhi) / (Math.Sqrt(3) * Math.Cos(gamma) - sinPhi * Math.Sin(gamma));
            Assert.True(qDp <= qMc + 1e-12);
            minGap = Math.Min(minGap, qMc - qDp);
        }
        double gammaTouch = Math.Atan(-sinPhi / Math.Sqrt(3));
        double qTouch = 3 * (cPrime * cosPhi + 10 * sinPhi) / (Math.Sqrt(3) * Math.Cos(gammaTouch) - sinPhi * Math.Sin(gammaTouch));
        Near(qDp, qTouch, 1e-12);
        Assert.InRange(minGap, 0, 1e-3);
    }

    [Fact]
    public void BoundaryValidationAndSubstepAllocations()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, -.1, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, double.NaN, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, 0, -.1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, 0, double.PositiveInfinity, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, 0, 0, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DruckerPrager(30000, .2, 1e200, 1e200, 1));

        // Цилиндр с дилатансией (α = 0, β > 0): q = c и tr Δεᵖ = β λ на гладкой ветви.
        var dilatantCyl = new DruckerPrager(30000, .2, 0, .15, 2);
        var eCyl = new Strain6(-.001, .0002, 0, .0006);
        var rCyl = dilatantCyl.Evaluate(eCyl, default);
        Assert.Equal(Status.Success, rCyl.Status);
        Assert.Equal(Branch.Smooth, rCyl.Branch);
        Near(2, rCyl.Stress.Q, 1e-12);
        Near(.15 * rCyl.Lambda, rCyl.Plastic.Trace, 1e-14);
        CheckColumns(dilatantCyl, eCyl, default, Branch.Smooth);

        // Валидация Subdivide / Restart / PlaneStrain / Tensors.
        var sub = Assert.IsAssignableFrom<IRestartMaterial<DruckerPrager.SubstepState>>(
            new DruckerPrager(30000, .23, .47, .1, 1).Subdivide(4));
        var badState = new DruckerPrager.SubstepState(default, new(double.NaN, 0, 0));
        Assert.Equal(Status.InvalidInput, sub.Evaluate(Compression, badState).Status);
        Assert.Equal(Status.Overflow, sub.Evaluate(new(1e308, 0, 0), new(new(-1e308, 0, 0), default)).Status);
        var d36 = new double[36];
        Assert.Equal(Status.InvalidInput, sub.Restart(badState, false, d36).Status);
        Assert.Equal(Status.InvalidInput, sub.Restart(new(new(double.NaN, 0, 0), default), false, d36).Status);
        Assert.Throws<ArgumentException>(() => sub.Restart(default, false, new double[9]));
        Assert.Equal(Status.InvalidInput, sub.Restart(default, true, d36).Status);
        Assert.Equal(Status.InvalidInput, sub.Restart(new(Hydro, default), false, d36).Status);

        var d9 = new double[9];
        Assert.Throws<ArgumentException>(() => PlaneStrain.Evaluate(sub, default, 0, 0, 0, new double[36]));
        Assert.Throws<ArgumentException>(() => PlaneStrain.Restart(sub, default, false, new double[36]));
        var psEval = PlaneStrain.Evaluate(sub, default, -.001, 0, 0, d9);
        Assert.Equal(Status.Success, psEval.Status);
        Assert.Equal(Status.Success, PlaneStrain.Evaluate(sub, default, -.001, 0, 0).Status);
        Assert.Equal(Status.Success, PlaneStrain.Restart(sub, psEval.State, true, d9).Status);

        var sText = new Stress6(1, 2, 3, 4, 5, 6).ToString();
        Assert.Contains("4", sText);
        Assert.Equal(1 + 4 + 9 + 16 + 25 + 36, new Stress6(1, 2, 3, 4, 5, 6).Work(new(1, 2, 3, 4, 5, 6)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Strain6()[6]);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Stress6()[-1]);

        // Нулевые управляемые аллокации в Subdivide / Restart / Loading / PlaneStrain.
        Span<double> buf36 = stackalloc double[36], buf9 = stackalloc double[9];
        var yieldState = sub.Evaluate(new(-.0001, 0, 0, .0002), default).State;
        var dir = new Strain6(.1, -.2, .3, 1, .4, -.5);
        double sink = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++)
            {
                var a = sub.Evaluate(Compression, default, i % 2 == 0 ? buf36 : default);
                var b = PlaneStrain.Evaluate(sub, default, -.0001, 0, .0002, buf9);
                bool load = sub.Loading(yieldState, dir);
                var c = PlaneStrain.Restart(sub, yieldState, load, buf9);
                sink += a.Stress.Xx + b.Stress.Yy + c.Stress.Xy;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (pass == 1) Assert.Equal(0, bytes);
        }
        Assert.True(double.IsFinite(sink));
    }

    [Fact]
    public void MixedLoadingTraceAndYield()
    {
        var dp = new DruckerPrager(32000, .24, .38, .08, 2);
        var random = new Random(410);
        double Next() => (random.NextDouble() - .5) * .002;
        Strain6 history = default;
        for (int step = 0; step < 1000; step++)
        {
            var e = new Strain6(Next(), Next(), Next(), Next(), Next(), Next());
            var a = dp.Evaluate(e, history);
            Assert.Equal(Status.Success, a.Status);
            Near(.08 * a.Lambda, (a.Plastic - history).Trace, 1e-14);
            if (a.Branch == Branch.Elastic) Assert.Equal(history, a.Plastic);
            else Near(0, a.Yield);
            history = a.Plastic;
        }
    }
}
