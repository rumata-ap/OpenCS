using CSfea.Core;
using CSfea.Materials;
using CSfea.Sparse;

namespace CSfea.Tests;

public partial class EquilibriumPathTests
{
    // При x>0 уравнение y+3 clamp(y,-x,x)=0 имеет единственный корень y=0.
    // Две внешние касательные предсказывают попеременно y=±3x.
    private sealed class SwitchingPoint : IPathModel
    {
        private readonly List<double> seen = [];
        private int changed, period;

        public CscMatrix Tangent { get; } = new(2, 2, [0,2,3], [0,1,1], [1,3,1]);
        public int RedirectChanged => changed;
        public int RedirectPeriod => period;
        public int Commits;
        public void Commit(double lambda) => Commits++;

        private bool Select(double x, double y, bool track)
        {
            double slope = y >= x ? 3 : y <= -x ? -3 : 0;
            bool flipped = Tangent.Values[1] != slope;
            Tangent.Values[1] = slope;
            Tangent.Values[2] = slope == 0 ? 4 : 1;
            if (track)
            {
                changed = flipped ? 1 : 0;
                period = 0;
                if (flipped)
                {
                    for (int i = seen.Count - 1; i >= 0; i--)
                        if (seen[i] == slope) { period = seen.Count - i; break; }
                    seen.Add(slope);
                }
            }
            return flipped;
        }

        public bool Redirect(ReadOnlySpan<double> direction) => Select(direction[0], direction[1], true);

        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            if (u[0] < 0) return false;
            forces[0] = u[0];
            forces[1] = u[1] + 3 * Math.Clamp(u[1], -u[0], u[0]);
            if (tangent)
            {
                Select(u[0], u[1], false);
                seen.Clear();
                seen.Add(Tangent.Values[1]);
                changed = 0;
                period = 0;
            }
            return true;
        }
    }

    [Fact]
    public void CyclingPredictorRequiresConvergedDisplacementCorrection()
    {
        var model = new SwitchingPoint();
        EquilibriumPath Create(bool arc) => new(model,[1,0],[1,1,1],[1,1],0,arc);
        double expectedDir = 6 / Math.Sqrt(11);
        var arc = Create(true).Advance(1,1);
        Assert.Equal(NewtonStatus.SearchFailed, arc.Status);
        Assert.False(arc.ApproximatePredictor);
        Assert.True(double.IsNaN(arc.PredictorForceError));
        Assert.True(double.IsNaN(arc.PredictorConstraintError));
        Assert.Equal(2, arc.Redirects);
        Assert.Equal(2, arc.RedirectPeriod);
        Assert.Equal(1, arc.RedirectChanged);
        Assert.Equal(expectedDir, arc.DirectionError, 13);
        var path = Create(false);
        var failed = path.Advance(1,1,maxCuts:0,maxIterations:1);
        Assert.True(failed.ApproximatePredictor);
        Assert.Equal(NewtonStatus.IterationLimit, failed.Status);
        Assert.Equal(2, failed.Redirects);
        Assert.Equal(2, failed.RedirectPeriod);
        Assert.Equal(1, failed.RedirectChanged);
        Assert.Equal(expectedDir, failed.DirectionError, 13);
        Assert.Equal(0, model.Commits);
        Assert.Equal(0, path.Lambda);
        Assert.Equal(new double[2], path.U.ToArray());

        var step = path.Advance(1,1,maxCuts:0);
        Assert.True(step.ApproximatePredictor);
        Assert.Equal(6, step.PredictorForceError);
        Assert.Equal(0, step.PredictorConstraintError);
        Assert.Equal(2, step.Redirects);
        Assert.Equal(2, step.RedirectPeriod);
        Assert.Equal(1, step.RedirectChanged);
        Assert.Equal(expectedDir, step.DirectionError, 13);
        Assert.Equal(0, step.ForceError);
        Assert.Equal(NewtonStatus.Converged, step.Status);
        Assert.Equal(1, model.Commits);
        Assert.Equal(1, path.Lambda);
        Assert.Equal(new double[] { 1, 0 }, path.U.ToArray());
    }

    private sealed class SlopeSequence(double[] sequence, int changedPerStep = 1) : IPathModel
    {
        private readonly List<double> seen = [];
        private int index, changed, period;
        public CscMatrix Tangent { get; } = new(2, 2, [0,2,3], [0,1,1], [1,sequence[0],1]);
        public int RedirectChanged => changed;
        public int RedirectPeriod => period;
        public void Commit(double lambda) { }

        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            forces[0] = u[0];
            forces[1] = u[1];
            if (tangent)
            {
                Tangent.Values[1] = u[0] == 0 && u[1] == 0 ? sequence[0] : 0;
                index = 0;
                seen.Clear();
                seen.Add(Tangent.Values[1]);
                changed = 0;
                period = 0;
            }
            return true;
        }

        public bool Redirect(ReadOnlySpan<double> direction)
        {
            double next = sequence[Math.Min(index + 1, sequence.Length - 1)];
            index++;
            bool flipped = next != Tangent.Values[1];
            Tangent.Values[1] = next;
            changed = flipped ? changedPerStep : 0;
            period = 0;
            if (flipped)
            {
                for (int i = seen.Count - 1; i >= 0; i--)
                    if (seen[i] == next) { period = seen.Count - i; break; }
                seen.Add(next);
            }
            return flipped;
        }
    }

    [Fact]
    public void RedirectDiagnosticsDistinguishesCycleFromLimitAndConvergence()
    {
        // Согласование после двух переоценок: невязка направления и период равны нулю.
        var okPath = new EquilibriumPath(new SlopeSequence([3, 1, 0, 0]), [1, 0], [2, 3, 5], [7, 11], 0, false);
        var ok = okPath.Advance(1, 1, maxCuts: 0);
        Assert.Equal(NewtonStatus.Converged, ok.Status);
        Assert.False(ok.ApproximatePredictor);
        Assert.Equal(2, ok.Redirects);
        Assert.Equal(0, ok.RedirectPeriod);
        Assert.Equal(0, ok.RedirectChanged);
        Assert.Equal(0, ok.DirectionError);

        // Цикл периода 3 при неединичных масштабах: ранний выход при первом повторе (pass=3, redirects=4).
        double[] cyc = [0, 3, 1, -2, 3, 1, -2, 3, 1];
        double[] units = [2, 3, 5], fUnits = [7, 11];
        // На pass=3 решаем с s_old = cyc[3] = -2, после Redirect s_new = cyc[4] = 3 (повтор cyc[1]).
        // K_old = [[1,0],[-2,1]], t = [1, 4/3, 0.4], ||t|| = sqrt(1+16/9+0.16).
        // r_dir[1] = ((3 - (-2)) * (1 * 2 / ||t||)) / 11 = 10 / (11 * ||t||).
        double expectedCyc = 10 / (11 * Math.Sqrt(1 + 16d / 9 + 0.16));
        foreach (bool arc in new[] { true, false })
        {
            var path = new EquilibriumPath(new SlopeSequence(cyc, changedPerStep: 5), [1, 0], units, fUnits, 0, arc);
            var step = path.Advance(1, 1, maxCuts: 0);
            Assert.Equal(arc ? NewtonStatus.SearchFailed : NewtonStatus.Converged, step.Status);
            Assert.Equal(!arc, step.ApproximatePredictor);
            Assert.Equal(4, step.Redirects);
            Assert.Equal(3, step.RedirectPeriod);
            Assert.Equal(5, step.RedirectChanged);
            Assert.Equal(expectedCyc, step.DirectionError, 13);
        }

        // Не-циклическая релаксация длиннее прежнего лимита 8 (12 смен набора) успешно сходится.
        double[] conv12 = [13, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 0, 0];
        var convPath = new EquilibriumPath(new SlopeSequence(conv12, changedPerStep: 3), [1, 0], units, fUnits, 0, true);
        var convStep = convPath.Advance(1, 1, maxCuts: 0);
        Assert.Equal(NewtonStatus.Converged, convStep.Status);
        Assert.False(convStep.ApproximatePredictor);
        Assert.Equal(12, convStep.Redirects);
        Assert.Equal(0, convStep.RedirectPeriod);
        Assert.Equal(0, convStep.RedirectChanged);
        Assert.Equal(0, convStep.DirectionError);

        // Простое исчерпание расширенного лимита 48 проходов без повтора набора: период равен нулю.
        double[] lim = Enumerable.Range(0, 49).Select(i => (double)i).ToArray();
        // На pass=47: s_old = 47, s_new = 48, t = [1, -94/3, 0.4], r_dir[1] = (48-47)*(2/||t||)/11.
        double expectedLim = 2 / (11 * Math.Sqrt(1 + Math.Pow(94d / 3, 2) + 0.16));
        var limPath = new EquilibriumPath(new SlopeSequence(lim, changedPerStep: 12), [1, 0], units, fUnits, 0, true);
        var limStep = limPath.Advance(1, 1, maxCuts: 0);
        Assert.Equal(NewtonStatus.SearchFailed, limStep.Status);
        Assert.Equal(48, limStep.Redirects);
        Assert.Equal(0, limStep.RedirectPeriod);
        Assert.Equal(12, limStep.RedirectChanged);
        Assert.Equal(expectedLim, limStep.DirectionError, 13);
    }

    // Два стержня, свободная вершина (x,w), w вниз. Длины в мм, силы в Н.
    private sealed class Truss : ISmoothPathModel
    {
        public CscMatrix Tangent { get; } = new(2, 2, [0,2,4], [0,1,0,1], new double[4]);
        public void Commit(double lambda) { }

        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            double l0 = Math.Sqrt(1010000);
            forces.Clear();
            var k = Tangent.Values;
            if (tangent) Array.Clear(k);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                double x = u[0] + sign*1000, y = u[1]-100;
                double length = Math.Sqrt(x*x + y*y);
                double nx = x/length, ny = y/length;
                double axial = 2e7 * ((length-l0)/l0);
                forces[0] += axial*nx;
                forces[1] += axial*ny;
                if (!tangent) continue;
                double g = axial/length, b = 2e7/l0 - g;
                k[0] += g + b*nx*nx;
                k[1] += b*nx*ny;
                k[2] += b*nx*ny;
                k[3] += g + b*ny*ny;
            }
            return true;
        }
    }

    [Fact]
    public void TrussCorrections()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var file = dir == null ? null : File.CreateText(Path.Combine(dir,"systems.csv"));
        file?.WriteLine("run,step,probe,status,cos,endW,endL,kind,it,s,force,constraint,eta,x,w,L,kxx,kwx,cx,kxw,kww,cw,px,pw,d,fx,fw,g,dx,dw,dL");
        var samples = new List<EquilibriumPath.LinearSample>();
        EquilibriumPath Create() => new(new Truss(),[0,10000],[100,100,1],[1e4,1e4],1,true)
            { Samples = samples };
        var path = Create();
        void Write(string run, int step, string status, double cos = double.NaN)
        {
            int probe = 0;
            foreach (var a in samples)
            {
                if (a.Kind == EquilibriumPath.SystemKind.Predictor) probe++;
                if (file == null) continue;
                var data = a.Point.Concat(a.Values).Concat(a.Rhs)
                    .Concat(a.Solution ?? [double.NaN,double.NaN,double.NaN]);
                file.Write(FormattableString.Invariant(
                    $"{run},{step},{probe},{status},{cos},{path.U[1]},{path.Lambda},{a.Kind},{a.Iteration},{a.Size},{a.ForceError},{a.ConstraintError},{a.Eta},"));
                file.WriteLine(string.Join(",",data.Select(v => v.ToString("R",System.Globalization.CultureInfo.InvariantCulture))));
            }
            samples.Clear();
        }

        foreach (int sign in new[] {1,-1})
        {
            if (sign < 0) path.Reverse();
            int turns = 0;
            for (int i = 0; i < 100 && (sign > 0 ? path.U[1] < 210 : path.U[1] > 0); i++)
            {
                var turn = path.LocateLoadTurn(.08);
                Assert.Equal(turn.Probes,samples.Count(a => a.Kind == EquilibriumPath.SystemKind.Slope));
                Write($"turn{sign}",i,turn.Status.ToString());
                if (turn.Status == TurnStatus.Found) turns++;
                var step = path.Advance(.08,.08,0);
                Assert.Equal(NewtonStatus.Converged,step.Status);
                Assert.Equal(step.Iterations,samples.Count);
                Assert.Equal(1,samples[0].Rhs[2]);
                Assert.InRange(Math.Abs(Exact(path.U[1])-1e4*path.Lambda),0,1.1e-6);
                Write($"arc{sign}",i,step.Status.ToString(),step.DirectionCosine);
            }
            Assert.Equal(2,turns);
        }

        // Первая коррекция: нормаль сферы почти ортогональна текущей касательной.
        // k(w) k(0) = −1 в безразмерных координатах.
        double l0 = Math.Sqrt(1010000), k0 = 4e5*(1/l0-1e6/Math.Pow(l0,3));
        double l = Math.Cbrt(1e6/(1/l0+1/(4e5*k0)));
        double critical = (1-Math.Sqrt(l*l-1e6)/100)*double.Hypot(1,k0);
        for (int i = 2; i <= 14; i += 2)
        foreach (int sign in new[] {1,-1})
        {
            path = Create();
            double s = critical*(1+sign*Math.Pow(10,-i));
            var step = path.Advance(s,s,0);
            Write("stress",sign*i,step.Status.ToString(),step.DirectionCosine);
            Assert.NotEqual(NewtonStatus.Converged,step.Status);
            Assert.Equal(0,path.U[1]);
            Assert.Equal(0,path.Lambda);
        }
    }

    [Fact]
    public void LocateBothTurnsWithoutCommitting()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var file = dir == null ? null : File.CreateText(Path.Combine(dir,"turns.csv"));
        file?.WriteLine("size,w,P,dw,dP,slope,width,probes,eta");
        double y = Math.Sqrt(Math.Pow(1e6*Math.Sqrt(1010000),2.0/3)-1e6);
        foreach (double s in new[] {.08,.04,.02,.01})
        {
            var path = new EquilibriumPath(new Truss(),[0,10000],[100,100,1],[1e4,1e4],1,true);
            int found = 0;
            for (int i = 0; i < 600 && path.U[1] < 210; i++)
            {
                double before = path.U[1];
                var result = path.LocateLoadTurn(s);
                Assert.True(result.Status is TurnStatus.Found or TurnStatus.NoBracket,result.ToString());
                var turn = result.Turn;
                Assert.Equal(before,path.U[1]);
                if (turn is LoadTurn t)
                {
                    double w = 100 + (found++ == 0 ? -y : y);
                    double dw = t.U[1]-w, dp = t.Lambda*1e4-Exact(w);
                    Assert.InRange(Math.Abs(dw),0,2e-7);
                    Assert.InRange(Math.Abs(dp),0,2e-8);
                    Assert.InRange(Math.Abs(t.Slope),0,1e-8);
                    Assert.InRange(t.Width,0,1e-9);
                    file?.WriteLine(FormattableString.Invariant(
                        $"{s},{t.U[1]},{t.Lambda*1e4},{dw},{dp},{t.Slope},{t.Width},{t.Probes},{path.MaxBackwardError}"));
                }
                Assert.Equal(NewtonStatus.Converged,path.Advance(s,s,0).Status);
            }
            Assert.Equal(2,found);
        }
    }

    private sealed class Asymptote : ISmoothPathModel
    {
        public CscMatrix Tangent { get; } = new(1,1,[0,1],[0],[0d]);
        public void Commit(double lambda) { }
        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            double a = 1/(1+u[0]);
            forces[0] = 1-a;
            if (tangent) Tangent.Values[0] = a*a;
            return true;
        }
    }

    [Fact]
    public void TurnControlsAndHistory()
    {
        var model = new Scalar();
        var path = new EquilibriumPath(model,[1],[1,1],[1],0,false);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.75,1).Status);
        Assert.Equal(TurnStatus.NoBracket,path.LocateLoadTurn(.25).Status);
        model.Limit = 1.1;
        var failed = path.LocateLoadTurn(.5);
        Assert.Equal(TurnStatus.ProbeFailed,failed.Status);
        Assert.Equal(NewtonStatus.InvalidResidual,failed.Failure);
        Assert.Equal(1,failed.Probes);
        model.Limit = double.PositiveInfinity;
        var search = path.LocateLoadTurn(.5);
        Assert.Equal(TurnStatus.Found,search.Status);
        var turn = search.Turn;
        Assert.True(turn.HasValue);
        Assert.Equal(1,turn.Value.U[0]);
        Assert.Equal(1,model.Commits);
        Assert.Equal(.75,model.History);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.125,1).Status);
        Assert.Equal(.875,model.History);
        Assert.Equal(1,turn.Value.U[0]);

        var kink = new ShearPoint(0);
        Assert.Equal(TurnStatus.NotApplicable,new EquilibriumPath(kink,[200],[.005,1],[200],0,true).LocateLoadTurn(1.4).Status);
        Assert.Equal(0,kink.Commits);
        var mechanism = new EquilibriumPath(new Coupled(true),[0,1],[1,1,1],[1,1],0,true).LocateLoadTurn(.1);
        Assert.Equal(TurnStatus.ProbeFailed,mechanism.Status);
        Assert.Equal(NewtonStatus.LinearFailure,mechanism.Failure);
        var asymptote = new EquilibriumPath(new Asymptote(),[1],[1,1],[1],0,false);
        Assert.Equal(NewtonStatus.Converged,asymptote.Advance(1e5,1e5).Status);
        Assert.Equal(TurnStatus.NoBracket,asymptote.LocateLoadTurn(1e4).Status);
        // Независимое радиальное решение. Положительные убывающие секущие
        // вблизи предельного давления, без смены направления.
        var cylinder = new CylinderReference(128);
        double previous = double.PositiveInfinity;
        foreach (double gap in new[] {.1,.01,.001,.0001,.00001})
        {
            double p = cylinder.Pressure, u = cylinder.At(0).U;
            cylinder.Advance(CylinderReference.Limit-gap,2,.5);
            double slope = (cylinder.Pressure-p)/(cylinder.At(0).U-u);
            Assert.True(slope > 0 && slope < previous);
            previous = slope;
        }
        var coupled = new EquilibriumPath(new Coupled(),[0,1],[1,1,1],[1,1],0,true);
        int turns = 0;
        for (int i = 0; i < 100; i++)
        {
            if (coupled.LocateLoadTurn(.025).Turn is LoadTurn t)
            {
                turns++;
                Assert.InRange(Math.Abs(t.U[1]-1/Math.Sqrt(6)),0,1e-8);
            }
            Assert.Equal(NewtonStatus.Converged,coupled.Advance(.025,.025,tolerance:1e-12).Status);
        }
        Assert.Equal(1,turns);
        Assert.True(coupled.U[0] < 0);
    }

    private static double Exact(double w)
    {
        double y = 100-w;
        return 4e7*y*(1/Math.Sqrt(1e6+y*y) - 1/Math.Sqrt(1010000));
    }

    [Theory]
    [InlineData(false, .01)]
    [InlineData(true, .08)]
    [InlineData(true, .04)]
    [InlineData(true, .02)]
    [InlineData(true, .01)]
    public void BothFolds(bool arc, double size)
    {
        var path = new EquilibriumPath(new Truss(), [0,10000], [100,100,1], [1e4,1e4], 1, arc);
        var dir = Environment.GetEnvironmentVariable("CSFEA_PATH");
        using var file = dir == null ? null : File.CreateText(Path.Combine(dir,
            (arc ? "arc" : "disp") + (int)Math.Round(size*100) + ".csv"));
        file?.WriteLine("w,P,force,constraint,iterations,cuts,cosine");
        double lastW = 0, lastP = 0, peak = 0, trough = 0;
        int reversals = 0, slope = 1;
        for (int i = 0; i < 1000 && (arc ? lastW < 220 : i < 220); i++)
        {
            var step = path.Advance(size, size, maxCuts: 0);
            Assert.True(step.Status == NewtonStatus.Converged, $"{i} {step} {path.MaxBackwardError}");
            double w = path.U[1], p = path.Lambda*1e4;
            Assert.InRange(Math.Abs(path.U[0]), 0, 1e-12);
            Assert.True(w > lastW);
            Assert.InRange(Math.Abs(p - Exact(w)), 0, 1.01e-6);
            double dw = (w-lastW)/100, dp = (p-lastP)/1e4;
            Assert.InRange(Math.Abs((arc ? Math.Sqrt(dw*dw+dp*dp) : dw)/size-1), 0, 1.01e-10);
            if (Math.Sign(dp) != slope) { slope = Math.Sign(dp); reversals++; }
            if (w < 100) peak = Math.Max(peak, p);
            trough = Math.Min(trough, p);
            lastW = w;
            lastP = p;
            file?.WriteLine(FormattableString.Invariant(
                $"{w:R},{p:R},{step.ForceError:R},{step.ConstraintError:R},{step.Iterations},{step.Cuts},{step.DirectionCosine:R}"));
        }
        Assert.True(lastW > 219.99);
        Assert.Equal(2, reversals);
        double wc = 100-Math.Sqrt(Math.Pow(1e6*Math.Sqrt(1010000), 2.0/3)-1e6);
        Assert.InRange(Exact(wc)-peak, -1e-6, 4e4*size*size);
        Assert.InRange(Exact(wc)+trough, -1e-6, 4e4*size*size);
        Assert.True(path.MaxBackwardError <= 1e-10);
    }

    [Fact]
    public void RescalingReferenceAndMetric()
    {
        EquilibriumPath Create(double factor, double weight) =>
            new(new Truss(), [0,1e4*factor], [100,100,weight/factor], [1e4,1e4], 1, true);
        var a = Create(1,1);
        var b = Create(1e6,1);
        var c = Create(1,4);
        for (int i = 0; i < 220; i++)
        {
            foreach (var path in new[] {a,b,c})
                Assert.Equal(NewtonStatus.Converged, path.Advance(.02,.02).Status);
            Assert.InRange(Math.Abs(a.U[1]-b.U[1]), 0, 1e-8);
            Assert.InRange(Math.Abs(a.Lambda-1e6*b.Lambda), 0, 1e-10);
            Assert.InRange(Math.Abs(c.Lambda*1e4-Exact(c.U[1])), 0, 1.01e-6);
        }
        Assert.True(c.U[1] > a.U[1]+10);
    }

    private sealed class Scalar(double slope = 2) : ISmoothPathModel
    {
        public CscMatrix Tangent { get; } = new(1, 1, [0,1], [0], [0.0]);
        public int Commits;
        public double Accepted, History, Limit = double.PositiveInfinity;
        private double candidate, history;
        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            candidate = u[0];
            history = History + Math.Abs(candidate-Accepted);
            forces[0] = candidate*(slope-candidate);
            if (tangent) Tangent.Values[0] = slope-2*candidate;
            return candidate <= Limit;
        }
        public void Commit(double lambda) { Commits++; Accepted = candidate; History = history; }
    }

    [Fact]
    public void SingularTangentAtAcceptedPointAndRollback()
    {
        var model = new Scalar();
        var path = new EquilibriumPath(model, [1], [1,1], [1], 0, false);
        Assert.Equal(NewtonStatus.Converged, path.Advance(1,1).Status);
        Assert.Equal(0, model.Tangent.Values[0]);
        model.Limit = 1.3;
        var failed = path.Advance(1,1,maxCuts:1);
        Assert.Equal(NewtonStatus.InvalidResidual, failed.Status);
        Assert.True(double.IsNaN(failed.PredictorForceError));
        Assert.Equal(1, model.Commits);
        Assert.Equal(1, path.U[0]);
        Assert.Equal(1, path.Lambda);
        Assert.Equal(1, model.History);
        var result = path.Advance(1,1);
        Assert.Equal(NewtonStatus.Converged, result.Status);
        Assert.Equal(2, result.Cuts);
        Assert.Equal(.0625, result.PredictorForceError);
        Assert.Equal(0, result.PredictorConstraintError);
        Assert.Equal(0, result.ForceError);
        Assert.Equal(2, model.Commits);
        Assert.Equal(1.25, model.History);
        Assert.Equal(.9375, path.Lambda);
        Assert.True(path.Advance(.025,1).NextSize > .025);
    }

    // x=y−y³, λ=y−2x. Выбранная компонента x меняет направление после складки λ.
    private sealed class Coupled(bool mechanism = false) : ISmoothPathModel
    {
        public bool TwoModes;
        public CscMatrix Tangent { get; } = new(2, 2, [0,2,4], [0,1,0,1], new double[4]);
        public void Commit(double lambda) { }
        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            double x = u[0], y = u[1];
            forces[0] = mechanism ? 0 : x-y+y*y*y;
            forces[1] = y-2*x;
            if (tangent)
            {
                Tangent.Values[0] = mechanism ? 0 : 1;
                Tangent.Values[1] = -2;
                Tangent.Values[2] = mechanism ? 0 : 3*y*y-1;
                Tangent.Values[3] = 1;
                if (TwoModes) Array.Clear(Tangent.Values);
            }
            return true;
        }
    }

    [Fact]
    public void TwoNullModesRollback()
    {
        var model = new Coupled();
        var path = new EquilibriumPath(model,[0,1],[1,1,1],[1,1],0,true);
        var clean = new EquilibriumPath(new Coupled(),[0,1],[1,1,1],[1,1],0,true);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.1,.1).Status);
        clean.Advance(.1,.1);
        var u = path.U.ToArray();
        double lambda = path.Lambda;
        model.TwoModes = true;
        Assert.Equal(NewtonStatus.LinearFailure,path.Advance(.1,.1).Status);
        Assert.Equal(u,path.U.ToArray());
        Assert.Equal(lambda,path.Lambda);
        model.TwoModes = false;
        Assert.Equal(clean.Advance(.1,.1),path.Advance(.1,.1));
        Assert.Equal(clean.U.ToArray(),path.U.ToArray());
        Assert.Equal(clean.Lambda,path.Lambda);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void FollowsTurningDisplacement(int sign)
    {
        var path = new EquilibriumPath(new Coupled(), [0,1], [1,1,1], [1,1], 0, true, sign);
        double previous = 0;
        for (int i = 0; i < 100; i++)
        {
            var step = path.Advance(.025,.025, maxCuts:0);
            Assert.True(step.Status == NewtonStatus.Converged, $"{i} {step} {path.MaxBackwardError}");
            double x = path.U[0], y = path.U[1];
            Assert.True(sign*y > previous);
            Assert.InRange(Math.Abs(x-y+y*y*y), 0, 1e-10);
            Assert.InRange(Math.Abs(path.Lambda-y+2*x), 0, 1.01e-10);
            previous = sign*y;
        }
        Assert.True(previous > 1);
        Assert.True(sign*path.U[0] < 0);
    }

    [Fact]
    public void UnrestrainedModeIsNotAFold()
    {
        var path = new EquilibriumPath(new Coupled(true), [0,1], [1,1,1], [1,1], 0, true);
        Assert.Equal(NewtonStatus.LinearFailure, path.Advance(.01,.01).Status);
        Assert.Equal(0, path.Lambda);
    }

    [Fact]
    public void ArcCutRetainsOrientationAndHistory()
    {
        var model = new Scalar();
        var path = new EquilibriumPath(model, [1], [1,1], [1], 0, true);
        var clean = new EquilibriumPath(new Scalar(), [1], [1,1], [1], 0, true);
        double size = .05;
        for (int i = 0; i < 20; i++)
        {
            var step = path.Advance(size,.12);
            Assert.Equal(NewtonStatus.Converged, step.Status);
            Assert.Equal(step, clean.Advance(size,.12));
            size = step.NextSize;
        }
        Assert.True(model.Accepted > 1);
        model.Limit = model.Accepted+.02;
        Assert.Equal(NewtonStatus.InvalidResidual, path.Advance(.3,.3,maxCuts:0).Status);
        Assert.Equal(20, model.Commits);
        var result = path.Advance(.3,.3);
        Assert.Equal(NewtonStatus.Converged, result.Status);
        Assert.True(result.Cuts > 0);
        Assert.Equal(NewtonStatus.Converged, clean.Advance(result.Size,.3).Status);
        Assert.Equal(clean.Lambda, path.Lambda);
        Assert.Equal(clean.U[0], model.History);
        Assert.Equal(21, model.Commits);
    }

    [Fact]
    public void ArcChecksRoundedChordBeforeCommit()
    {
        var model = new Scalar();
        var path = new EquilibriumPath(model, [1], [1,1], [1], 0, false);
        Assert.Equal(NewtonStatus.Converged, path.Advance(1,1).Status);
        path.SetControl(0,true);
        // В вершине прогноз горизонтален. Прибавление к единице
        // искажает десятичный шаг, а меньший шаг исчезает целиком.
        foreach (double h in new[] { 1e-9, 1e-20 })
        {
            var step = path.Advance(h,h,maxCuts:0);
            Assert.Equal(NewtonStatus.SearchFailed, step.Status);
            Assert.Equal(0, step.ConstraintError);
            Assert.Equal(0, step.PredictorConstraintError);
            Assert.Equal(Math.Abs((1+h)-1-h)/h, step.ChordError);
            Assert.Equal(1, model.Commits);
            Assert.Equal(1, path.U[0]);
        }
        double exact = Math.ScaleB(1,-30);
        var accepted = path.Advance(exact,exact,maxCuts:0);
        Assert.Equal(NewtonStatus.Converged, accepted.Status);
        Assert.Equal(0, accepted.ChordError);
        Assert.Equal(1+exact, path.U[0]);
        Assert.Equal(2, model.Commits);
    }

    [Fact]
    public void ArcPassesThroughParabolaVertex()
    {
        var path = new EquilibriumPath(new Scalar(), [1], [1,1], [1], 0, true);
        // Парабола λ=2u−u². Хорда до вершины имеет длину √2.
        var first = path.Advance(Math.Sqrt(2),2,maxCuts:0);
        Assert.Equal(NewtonStatus.Converged, first.Status);
        Assert.InRange(Math.Abs(path.U[0]-1), 0, 1e-10);
        Assert.Equal(NewtonStatus.Converged, path.Advance(.1,.1).Status);
        Assert.True(path.Lambda < 1 && path.U[0] > 1);
    }

    [Fact]
    public void RejectsDistantIntersectionAndRetries()
    {
        var model = new Scalar();
        var path = new EquilibriumPath(model, [1], [1,1], [1], 0, true);
        var rejected = path.Advance(1.75,2,maxCuts:0);
        Assert.True(rejected.Status == NewtonStatus.SearchFailed && rejected.DirectionCosine < .8,
            rejected.ToString());
        Assert.Equal(0, model.Commits);
        var step = path.Advance(1.75,2);
        Assert.Equal(NewtonStatus.Converged, step.Status);
        Assert.Equal(1, step.Cuts);
        Assert.Equal(1, model.Commits);
        Assert.True(model.Accepted < 1);
    }

    [Fact]
    public void TrussSeries()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_PATH");
        if (dir == null) return;
        using var log = File.CreateText(Path.Combine(dir,"timing.csv"));
        log.WriteLine("arc,series,steps,iterations,nsPerStep,bytes,maxBackwardError");
        foreach (bool arc in new[] {false,true})
        for (int series = -4; series < 7; series++)
        {
            var path = new EquilibriumPath(new Truss(), [0,10000], [100,100,1], [1e4,1e4], 1, arc);
            double size = arc ? .002 : .001;
            int steps = 0, iterations = 0;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            while (path.U[1] < 220 && steps < 5000)
            {
                var step = path.Advance(size,size,maxCuts:0);
                if (step.Status != NewtonStatus.Converged) throw new InvalidOperationException(step.ToString());
                iterations += step.Iterations;
                steps++;
                if (steps == 10)
                {
                    bytes = GC.GetAllocatedBytesForCurrentThread();
                    start = System.Diagnostics.Stopwatch.GetTimestamp();
                    iterations = 0;
                }
            }
            double ns = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalNanoseconds/(steps-10);
            bytes = GC.GetAllocatedBytesForCurrentThread()-bytes;
            Assert.True(path.U[1] >= 220);
            if (series >= 0)
                log.WriteLine(FormattableString.Invariant(
                    $"{arc},{series},{steps-10},{iterations},{ns:R},{bytes},{path.MaxBackwardError:R}"));
        }
    }

    [Theory]
    [InlineData(0,200)]
    [InlineData(2000,200)]
    [InlineData(2000,1000)]
    public void DirectedYieldAndReverse(double h, double t)
    {
        const double g = 200000/2.6, unit = .005;
        double ty = 400/Math.Sqrt(3), gp = g*h/(3*g+h);
        foreach (bool arc in new[] {true,false})
        foreach (double factor in new[] {1,1024})
        {
            var model = new ShearPoint(h);
            var path = new EquilibriumPath(model,[t*factor],[unit,1/factor],[t],0,arc);
            double gamma = 0, tau = 0, r = 0;
            void Segment(double dg, double slope)
            {
                double dt = slope*dg;
                double s = arc ? double.Hypot(dg/unit,dt/t) : Math.Abs(dg/unit);
                var a = path.Advance(s,s,0);
                Assert.True(a.Status == NewtonStatus.Converged,a.ToString());
                gamma += dg;
                tau += dt;
                r += Math.Abs(dg-dt/g)/Math.Sqrt(3);
                Assert.InRange(Math.Abs(path.U[0]-gamma),0,1e-14);
                Assert.InRange(Math.Abs(path.Lambda*t*factor-tau),0,1e-8);
                Assert.InRange(Math.Abs(model.State.EquivalentPlasticStrain-r),0,1e-14);
                Assert.InRange(Math.Abs(model.State.Plastic.Xy-(gamma-tau/g)),0,1e-14);
                Assert.InRange(path.MaxBackwardError,0,1e-10);
            }
            Segment(ty/g-.00001,g);
            Segment(.00001,g);
            Segment(.001,gp);
            Segment(.0005,gp);
            path.Reverse();
            Segment(-tau/g,g);
            Segment(-(400+h*r)/Math.Sqrt(3)/g,g);
            Segment(-.001,gp);
            Assert.Equal(7,model.Commits);
        }
    }

    [Fact]
    public void ShearSeries()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_STUDY") is not string dir) return;
        using var file = File.CreateText(Path.Combine(dir,"shear.csv"));
        file.WriteLine("H,T,offset,radius,maxCuts,first,gamma0,r0,K0,status,force,constraint,cos,cuts,it,eta,commits,gamma,tau,r");
        const double g = 200000/2.6;
        double ty = 400/Math.Sqrt(3);
        foreach (int h in new[] {0,2000})
        foreach (int t in new[] {200,1000})
        foreach (double offset in new[] {0,-.0001,.0001})
        foreach (double s in new[] {.1,.01,.001,.0001,.00001,.000001})
        foreach (int cuts in new[] {0,8})
        {
            var model = new ShearPoint(h);
            var path = new EquilibriumPath(model,[t],[.005,1],[t],0,true);
            var first = path.Advance(double.Hypot(ty/g/.005,ty/t)+offset,2,0);
            double gamma = path.U[0], r = model.State.EquivalentPlasticStrain;
            model.Trial(path.U,new double[1],true);
            double k = model.Tangent.Values[0];
            var state = model.State;
            var a = path.Advance(s,s,cuts);
            Assert.Equal(NewtonStatus.Converged,first.Status);
            if (a.Status != NewtonStatus.Converged)
            {
                Assert.True(offset < 0);
                Assert.Equal(1,model.Commits);
                Assert.Equal(state,model.State);
                Assert.Equal(gamma,path.U[0]);
            }
            else
            {
                // Отрезок до излома длины b, далее единичный луч v.
                // Для второго пересечения |b e + z v|² = s².
                double me = g*.005/t, mp = me*h/(3*g+h);
                double le = double.Hypot(1,me), lp = double.Hypot(1,mp);
                double b = Math.Max(0,(ty/g-gamma)/.005)*le;
                double dot = b*(1+me*mp)/(le*lp);
                double z = Math.Sqrt(dot*dot+Math.Max(0,a.Size*a.Size-b*b))-dot;
                double expected = gamma+.005*(Math.Min(b,a.Size)/le+z/lp);
                double rp = Math.Max(0,(Math.Sqrt(3)*g*expected-400)/(3*g+h));
                Assert.InRange(Math.Abs(path.U[0]-expected),0,2e-12);
                Assert.InRange(Math.Abs(model.State.EquivalentPlasticStrain-rp),0,2e-12);
                Assert.InRange(Math.Abs(path.Lambda*t-g*(expected-Math.Sqrt(3)*rp)),0,3e-7);
                Assert.Equal(2,model.Commits);
            }
            file.WriteLine(FormattableString.Invariant(
                $"{h},{t},{offset},{s},{cuts},{first.Status},{gamma},{r},{k},{a.Status},{a.ForceError},{a.ConstraintError},{a.DirectionCosine},{a.Cuts},{a.Iterations},{path.MaxBackwardError},{model.Commits},{path.U[0]},{path.Lambda*t},{model.State.EquivalentPlasticStrain}"));
        }
    }

    private sealed class ShearPoint(double h = 2000, double yield = 400) : IYieldPathModel
    {
        private readonly VonMises law = new(200000,.3,yield,h);
        public double FirstYield(ReadOnlySpan<double> origin, ReadOnlySpan<double> direction,
            out bool onTransition)
        {
            onTransition = transition && (strain.Xy-State.Plastic.Xy)*direction[0] > 0;
            return law.FirstYield(new(0,0,0,origin[0]),State,new(0,0,0,direction[0]));
        }
        private VonMisesState candidate;
        private Strain6 strain;
        private bool transition;

        public bool Redirect(ReadOnlySpan<double> direction)
        {
            if (!transition) return false;
            Span<double> d = stackalloc double[36];
            var result = law.EvaluateDirected(strain, State, new Strain6(0,0,0,direction[0]), d);
            Assert.Equal(Status.Success,result.Status);
            bool changed = d[21] != Tangent.Values[0];
            Tangent.Values[0] = d[21];
            return changed;
        }
        public VonMisesState State { get; private set; }
        public CscMatrix Tangent { get; } = new(1,1,[0,1],[0],[0d]);
        public int Commits;
        public void Commit(double lambda) { State = candidate; Commits++; }
        public bool Trial(ReadOnlySpan<double> u, Span<double> forces, bool tangent)
        {
            Span<double> d = stackalloc double[36];
            strain = new Strain6(0,0,0,u[0]);
            var result = law.Evaluate(strain, State, tangent ? d : default);
            transition = result.OnTransition;
            if (result.Status != Status.Success) return false;
            candidate = result.State;
            forces[0] = result.Stress.Xy;
            if (tangent) Tangent.Values[0] = d[21];
            return true;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlasticTrialCannotLeakIntoHistory(bool arc)
    {
        var model = new ShearPoint();
        var path = new EquilibriumPath(model, [1000], [.005,1], [1000], 0, arc);
        Assert.Equal(NewtonStatus.IterationLimit, path.Advance(2,2,maxIterations:1,maxCuts:0).Status);
        Assert.Equal(default, model.State);
        const double g = 200000/2.6;
        for (int i = 0; i < 10; i++)
        {
            var step = path.Advance(.25,.25,maxCuts:0);
            Assert.True(step.Status == NewtonStatus.Converged, step.ToString());
            double gamma = path.U[0];
            double r = Math.Max(0,(Math.Sqrt(3)*g*gamma-400)/(3*g+2000));
            Assert.InRange(Math.Abs(model.State.EquivalentPlasticStrain-r),0,1e-14);
            Assert.InRange(Math.Abs(1000*path.Lambda-g*(gamma-Math.Sqrt(3)*r)),0,1.01e-7);
        }
        Assert.True(model.State.EquivalentPlasticStrain > 0);
    }

    [Fact]
    public void ArcLeavesExactlySingularOrigin()
    {
        var path = new EquilibriumPath(new Scalar(0), [1], [1,1], [1], 0, true);
        Assert.Equal(NewtonStatus.Converged, path.Advance(.1,.1).Status);
        Assert.True(path.U[0] > 0);
        Assert.InRange(Math.Abs(path.Lambda + path.U[0]*path.U[0]), 0, 1e-10);
    }

    [Fact]
    public void TrussTangentAwayFromSymmetryAndAtFolds()
    {
        var model = new Truss();
        double[] f = new double[2], fp = new double[2], fm = new double[2];
        double wc = 42.36074651689875;
        foreach (double w in new[] {wc, 100, 200-wc})
        {
            model.Trial([0,w],f,true);
            var k = model.Tangent.Values;
            Assert.True(k[0] > 39000);
            Assert.Equal(0,k[1]);
            Assert.Equal(0,k[2]);
            if (w == 100) Assert.True(k[3] < 0);
            else Assert.InRange(Math.Abs(k[3]),0,1e-10);

            // На оси смешанные производные тождественно нулевые.
            double[] u = [13,w+7];
            model.Trial(u,f,true);
            const double h = .01;
            for (int j = 0; j < 2; j++)
            {
                u[j] += h;
                model.Trial(u,fp,false);
                u[j] -= 2*h;
                model.Trial(u,fm,false);
                u[j] += h;
                for (int i = 0; i < 2; i++)
                    Assert.InRange(Math.Abs(k[2*j+i]-(fp[i]-fm[i])/(2*h)),0,5e-6);
            }
        }
    }
}
