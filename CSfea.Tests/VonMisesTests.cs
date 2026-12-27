using CSfea.Materials;

namespace CSfea.Tests;

public class VonMisesTests
{
    private const double E = 200000, Nu = .3, Y = 400, H = 2000;
    private static readonly VonMises Steel = new(E, Nu, Y, H);
    private static readonly Strain6 Mixed = new(.005, -.001, 0, .006, .004, -.003);

    private static void Near(double expected, double actual, double tolerance = 1e-8) =>
        Assert.InRange(Math.Abs(expected - actual), 0, tolerance);

    [Fact]
    public void FirstYieldAgainstStrainInvariant()
    {
        var state = Steel.Evaluate(Mixed,default).State;
        var origin = Mixed - (Mixed-state.Plastic)*.35;
        double limit = Y+H*state.EquivalentPlasticStrain;
        foreach (var direction in new[] { Mixed, Mixed * -1, new Strain6(1,-2,3,-4,5,-6) })
        {
            // Независимая бисекция по разностям главных координатных компонент.
            double lo = 0, hi = 2;
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo+hi)/2;
                var e = origin-state.Plastic-direction*(-mid);
                static double Sq(double x) => x*x;
                double q = E/(2+2*Nu)*Math.Sqrt(2*(Sq(e.Xx-e.Yy)+Sq(e.Yy-e.Zz)+Sq(e.Zz-e.Xx))
                    +3*(Sq(e.Xy)+Sq(e.Yz)+Sq(e.Xz)));
                if (q < limit) lo = mid;
                else hi = mid;
            }
            double hit = Steel.FirstYield(origin,state,direction);
            Near(hi,hit,hi*1e-13);
            Assert.True(Steel.Evaluate(origin-direction*(-hit),state).OnTransition);
        }
        Assert.Equal(double.PositiveInfinity,Steel.FirstYield(origin,state,new(1,1,1)));
        Assert.True(double.IsNaN(Steel.FirstYield(Mixed,default,Mixed)));
        double y = Y/Math.Sqrt(3)*2.6/E;
        var start = new Strain6(0,0,0,y);
        foreach (double a in new[] {0,1e-9,1e-5,1.0})
        {
            var d = new Strain6(0,0,0,-a,1);
            double hit = Steel.FirstYield(start,default,d);
            if (a < 1e-7) Assert.Equal(double.PositiveInfinity,hit);
            else Near(2*y*a/(1+a*a),hit,1e-17);
        }
    }

    [Fact]
    public void DirectedMixedPathMatchesOneSidedDifferences()
    {
        var v = new Strain6(.6,-.5,.1,.7,-.2,.3);
        foreach (var law in new[] { Steel, new VonMises(E,Nu,Y,0) })
        {
            var accepted = law.Evaluate(Mixed,default);
            Assert.Equal(Branch.Smooth,accepted.Branch);
            var state = accepted.State;
            var basis = law.Evaluate(Mixed,state);
            Assert.True(basis.OnTransition);
            Assert.Equal(state,basis.State);
            // Сдвиги (γxy,γyz) пропорциональны (6,4), поэтому (2,−3) касается поверхности.
            foreach (var direction in new[] {v,v * -1,new Strain6(0,0,0,2,-3),new Strain6(1,1,1)})
            {
                var d = new double[36];
                Assert.Equal(basis,law.EvaluateDirected(Mixed,state,direction,d));
                var path = law.WithRestart();
                var point = path.Evaluate(Mixed,default).State;
                var matrix = new double[36];
                var restart = path.Restart(point,path.Loading(point,direction),matrix);
                Assert.Equal(Status.Success,restart.Status);
                Assert.Equal(point,restart.State);
                Assert.Equal(basis.Stress,restart.Stress);
                Assert.Equal(d,matrix);
                int passes = 0;
                foreach (double h in new[] {1e-7,1e-8,1e-9,1e-10,1e-11})
                {
                    var probe = law.Evaluate(Mixed-direction*(-h),state);
                    Assert.Equal(Status.Success,probe.Status);
                    double error = 0;
                    for (int i = 0; i < 6; i++)
                    {
                        double product = 0;
                        for (int j = 0; j < 6; j++) product += d[6*i+j]*direction[j];
                        double fd = (probe.Stress[i]-basis.Stress[i])/h;
                        error = Math.Max(error,Math.Abs(fd-product));
                    }
                    if (error <= 2e-6*E) passes++;
                }
                Assert.True(passes >= 2, $"v={direction}, passes={passes}");
                Assert.Equal(accepted.State,state);
                Assert.Equal(basis,law.Evaluate(Mixed,state));
            }
        }
    }

    [Fact]
    public void DeviatoricSplitPreservesHistoryAndConsistentTangent()
    {
        var state = Steel.Initial;
        var full = new double[36];
        var dev = new double[36];
        Strain6[] path = [new(.0001,0,0), Mixed, new(.0049,-.001,0,.0059,.004,-.003),
            new(-.004,.001,-.002,-.003,.002,.005)];
        foreach (var e in path)
        {
            var a = Steel.Evaluate(e, state, full);
            var b = Steel.Deviatoric.Evaluate(e, state, dev);
            Assert.Equal(Status.Success, a.Status);
            Assert.Equal(a.Status, b.Status);
            Assert.Equal(a.Branch, b.Branch);
            Assert.Equal(a.State, b.State);
            Near(0, b.Stress.P, 1e-12);
            for (int i = 0; i < 6; i++)
            {
                Near(a.Stress[i], b.Stress[i] + (i < 3 ? Steel.BulkModulus*e.Trace : 0));
                for (int j = 0; j < 6; j++)
                    Near(full[6*i+j], dev[6*i+j] + (i < 3 && j < 3 ? Steel.BulkModulus : 0));
            }
            state = a.State;
        }
    }

    [Fact]
    public void OpenSeesBrickHistory()
    {
        // OpenSees 3.8.0, stdBrick, J2Plasticity. Аффинные перемещения, четыре принятых шага.
        // Внешний интегратор слегка недоводит возврат до поверхности, допуск в МПа.
        Strain6[] strains = [new(.005, 0, 0), Mixed, new(.003, 0, 0, .005, .003, -.002),
            new(-.004, .001, -.002, -.003, .002, .005)];
        Stress6[] expected = [
            new(1102.115005745081, 698.942497127460, 698.942497127460),
            new(780.302803858401, 582.537657544457, 637.159538597142, 163.865643158055, 109.243762105370, -81.932821579028),
            new(357.225880781478, 620.999196005996, 521.774923212527, 86.942566234979, 32.320685182293, -5.009744655951),
            new(-1018.363871661003, -676.725524964135, -804.910603374862, -120.796874254620, -10.195686575731, 121.942054688741)];
        var state = Steel.Initial;
        for (int i = 0; i < strains.Length; i++)
        {
            var a = Steel.Evaluate(strains[i], state);
            Assert.Equal(Status.Success, a.Status);
            for (int j = 0; j < 6; j++) Near(expected[i][j], a.Stress[j], 1e-5);
            Near(0, a.State.Plastic.Trace, 1e-15);
            if (i == 2) Assert.Equal(state, a.State);
            else
            {
                Near(Y + H * a.State.EquivalentPlasticStrain, a.Stress.Q);
                Assert.True(a.State.EquivalentPlasticStrain > state.EquivalentPlasticStrain);
            }
            state = a.State;
        }
    }

    [Fact]
    public void FreeLateralFacesAndReversal()
    {
        // Независимое одномерное решение в напряжениях с упругой разгрузкой.
        double plastic = 0, r = 0;
        var state = Steel.Initial;
        foreach (double axial in new[] { .001, .005, .004, .002, -.004, .006 })
        {
            double trial = E * (axial - plastic);
            double dr = Math.Max(0, (Math.Abs(trial) - Y - H * r) / (E + H));
            r += dr;
            plastic += Math.Sign(trial) * dr;
            double stress = E * (axial - plastic);
            double lateral = -Nu * stress / E - plastic / 2;
            var a = FreeSides(Steel, axial, state, out double calculated);
            Near(lateral, calculated, 1e-13);
            Assert.Equal(Status.Success, a.Status);
            Near(stress, a.Stress.Xx);
            Near(0, a.Stress.Yy);
            Near(0, a.Stress.Zz);
            Near(plastic, a.State.Plastic.Xx, 1e-14);
            Near(r, a.State.EquivalentPlasticStrain, 1e-14);
            state = a.State;
        }
        Assert.True(r > Math.Abs(plastic));
    }

    // Смешанное управление для осесимметричной пробы. Задана εxx, ищем εyy = εzz при σyy = σzz = 0.
    private static MaterialTrial<T> FreeSides<T>(IMaterial3D<T> model, double axial, in T state,
        out double lateral) where T : unmanaged
    {
        Span<double> d = stackalloc double[36];
        lateral = 0;
        for (int i = 0; i < 12; i++)
        {
            var a = model.Evaluate(new(axial, lateral, lateral), state, d);
            Assert.Equal(Status.Success, a.Status);
            Near(a.Stress.Yy, a.Stress.Zz);
            if (Math.Abs(a.Stress.Yy) < 1e-9) return a;
            lateral -= a.Stress.Yy / (d[7] + d[8]);
        }
        throw new InvalidOperationException();
    }

    [Fact]
    public void RepeatedTrialDoesNotAccumulateRoundoff()
    {
        var elastic = new IsotropicElasticity(E, Nu);
        var state = Steel.Initial;
        for (int i = 0; i < 1000; i++)
        {
            double t = i * .023;
            var e = new Strain6(.006 * Math.Sin(t), .002 * Math.Sin(2 * t), 0,
                .008 * Math.Cos(t), -.003 * Math.Sin(t), .004 * Math.Cos(3 * t));
            var a = Steel.Evaluate(e, state);
            Assert.Equal(Status.Success, a.Status);
            var next = a.State;
            var stress = elastic.Stress(e - next.Plastic);
            for (int j = 0; j < 6; j++) Near(stress[j], a.Stress[j]);
            double dr = next.EquivalentPlasticStrain - state.EquivalentPlasticStrain;
            Assert.True(dr >= 0);
            Near((Y + H * next.EquivalentPlasticStrain) * dr, a.Stress.Work(next.Plastic - state.Plastic), 1e-12);
            Assert.Equal(next, Steel.Evaluate(e, next).State);
            state = next;
        }
    }

    [Fact]
    public void RotatedPureShearAndHydrostaticShift()
    {
        const double gamma = .009, v = .001;
        double g = E / (2 * (1 + Nu));
        double r = (Math.Sqrt(3) * g * gamma - Y) / (3 * g + H);
        double tau = (Y + H * r) / Math.Sqrt(3);
        var diagonal = Steel.Evaluate(new(gamma / 2, -gamma / 2, 0), default);
        Near(tau, diagonal.Stress.Xx);
        Near(-tau, diagonal.Stress.Yy);
        for (int j = 3; j < 6; j++)
        {
            var e = new Strain6(v, v, v) - Strain6.Unit(j) * -gamma;
            var a = Steel.Evaluate(e, default);
            Near(E * v / (1 - 2 * Nu), a.Stress.P);
            Near(tau, a.Stress[j]);
            Near(Math.Sqrt(3) * r, a.State.Plastic[j], 1e-14);
            Near(diagonal.State.EquivalentPlasticStrain, a.State.EquivalentPlasticStrain, 1e-14);
        }
    }

    [Fact]
    public void TangentAndPerfectPlasticLimit()
    {
        var state = Steel.Evaluate(new(.005, 0, 0), default).State;
        MaterialsTests.CheckColumns(Steel, Mixed, state, Branch.Smooth);
        MaterialsTests.CheckColumns(Steel, state.Plastic, state, Branch.Elastic);
        var perfect = new VonMises(E, Nu, Y, 0);
        var cone = new DruckerPrager(E, Nu, 0, 0, Y);
        var d = new double[36];
        var reference = new double[36];
        foreach (var e in new[] { Mixed, state.Plastic, new Strain6(-.003, .002, -.001, .003) })
        {
            var a = perfect.Evaluate(e, state, d);
            var b = cone.Evaluate(e, state.Plastic, reference);
            Assert.Equal(Status.Success, a.Status);
            Assert.Equal(Status.Success, b.Status);
            for (int i = 0; i < 6; i++)
            {
                Near(b.Stress[i], a.Stress[i]);
                Near(b.Plastic[i], a.State.Plastic[i], 1e-14);
            }
            for (int i = 0; i < 36; i++) Near(reference[i], d[i]);
        }
        Steel.Evaluate(Mixed, state, d);
        for (int i = 0; i < 36; i++) Near(d[i], d[i % 6 * 6 + i / 6]);
    }

    [Fact]
    public void BoundaryAndInvalidTrials()
    {
        var m = new VonMises(2, 0, 2, 1);
        var e = Strain6.Unit(0);
        var a = m.Evaluate(e, default);
        Assert.True(a.OnTransition);
        Assert.Equal(Branch.Elastic, a.Branch);
        Assert.True(m.Evaluate(e * Math.BitIncrement(1.0), default).OnTransition);
        Assert.Equal(Branch.Smooth, m.Evaluate(e * (1 + 1e-12), default).Branch);
        Assert.Equal(Branch.Smooth, m.Evaluate(e * 1.001, default).Branch);
        Assert.Equal(Branch.Elastic, m.Evaluate(new(1, 1, 1), default).Branch);
        Assert.Throws<ArgumentOutOfRangeException>(() => new VonMises(E, Nu, Y, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VonMises(E, Nu, double.NaN, H));
        Assert.Throws<ArgumentException>(() => m.Evaluate(e, default, new double[35]));
        Assert.Equal(Status.InvalidInput, m.Evaluate(e, new(default, -1)).Status);
        Assert.Equal(Status.InvalidInput, m.Evaluate(e, new(default, double.NaN)).Status);
        Assert.Equal(Status.Overflow, Steel.Evaluate(e * double.MaxValue, default).Status);
        Assert.Equal(Status.Overflow, Steel.Evaluate(e, new(default, double.MaxValue)).Status);
        Assert.Equal(a, m.Evaluate(e, default));
    }

    [Fact]
    public void ParallelTrialsAndAllocations()
    {
        IMaterial3D<VonMisesState> model = Steel;
        var history = model.Evaluate(new(.005, 0, 0), model.Initial).State;
        Strain6[] inputs = [Mixed, history.Plastic, new(double.NaN, 0, 0)];
        var results = new MaterialTrial<VonMisesState>[3000];
        Parallel.For(0, results.Length, i =>
        {
            Span<double> buffer = stackalloc double[36];
            results[i] = model.Evaluate(inputs[i % 3], history, buffer);
        });
        for (int i = 0; i < results.Length; i++)
            Assert.Equal(Steel.Evaluate(inputs[i % 3], history), results[i]);
        Assert.Equal(Status.InvalidInput, results[2].Status);
        Span<double> d = stackalloc double[36];
        double sum = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 12000; i++)
            {
                var a = model.Evaluate(inputs[i % 3], history, i % 2 == 0 ? d : default);
                if (a.Status == Status.Success) sum += a.Stress.Xx;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            if (pass == 1) Assert.Equal(0, bytes);
        }
        Assert.True(sum > 0);
    }
}
