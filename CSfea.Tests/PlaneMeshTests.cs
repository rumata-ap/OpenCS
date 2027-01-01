using CSfea.Core;
using CSfea.Materials;
using CSfea.Sparse;
using Xunit.Abstractions;

namespace CSfea.Tests;

public class PlaneMeshTests(ITestOutputHelper output)
{
    internal static PlaneStrainMesh<VonMisesState> Ring(int nr, int nt, bool project = false, int threads = 1,
        double nu = .3, bool distort = false, Action<(double X, double Y)[], double[]>? capture = null)
        => RingWith(new VonMises(200000,nu,250,0),nr,nt,project,threads,distort,capture);

    private static PlaneStrainMesh<T> RingWith<T>(IMaterial3D<T> law, int nr, int nt, bool project = false,
        int threads = 1, bool distort = false, Action<(double X, double Y)[], double[]>? capture = null)
        where T : unmanaged
    {
        var nodes = new (double X, double Y)[(nr+1)*(nt+1)];
        var cells = new List<int[]>();
        var bc = new Dictionary<int,double>();
        var f = new double[2*nodes.Length];
        for (int j = 0; j <= nt; j++)
        {
            double theta = Math.PI*j/(2*nt);
            for (int i = 0; i <= nr; i++)
            {
                int id = j*(nr+1)+i;
                double r = 100.0 + 100.0*i/nr;
                double angle = theta;
                if (distort && i > 0 && i < nr && j > 0 && j < nt)
                    angle += .18*Math.Sin(3*i+2*j)*Math.PI/(2*nt);
                nodes[id] = (r*Math.Cos(angle), r*Math.Sin(angle));
                if (j == 0) bc[2*id+1] = 0;
                if (j == nt) bc[2*id] = 0;
                if (j*i != 0) cells.Add([id-nr-2,id-nr-1,id,id-1]);
                if (i == 0 && j > 0) PlaneQ4.AddPressure(nodes, id, id-nr-1, 1, f);
            }
        }
        capture?.Invoke(nodes, f);
        return new(law, nodes, cells.ToArray(), f, bc, project, threads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2000)]
    public void MisesShearRestart(double h)
    {
        const double g = 200000/2.6;
        var law = new VonMises(200000,.3,250,h).WithRestart();
        var mesh = new PlaneStrainMesh<VonMises.PathState>(law,
            [(0,0),(1,0),(1,1),(0,1)],[[0,1,2,3]],[0,0,0,0,100,0,100,0],
            new Dictionary<int,double>{{0,0},{1,0},{2,0},{3,0},{5,0},{7,0}});
        var path = mesh.CreatePath(4,false,.01,1,100);
        Assert.Throws<InvalidOperationException>(() => path.AdvanceToYield(.1,.1));
        double plastic = 0, accumulated = 0, gamma = 0;
        for (int step = 1; step <= 20; step++)
        {
            if (step is 7 or 17) path.Reverse();
            gamma += step is >= 7 and <= 16 ? -.001 : .001;
            // Независимое скалярное решение. τт = σт/√3, dσт = H |dγp|/√3.
            double trial = g*(gamma-plastic);
            double dg = Math.Max(0,Math.Abs(trial)-(250+h*accumulated)/Math.Sqrt(3))/(g+h/3);
            plastic += Math.CopySign(dg,trial);
            accumulated += dg/Math.Sqrt(3);
            var result = path.Advance(.1,.1,maxCuts:0);
            Assert.True(result.Status == NewtonStatus.Converged,result.ToString());
            Assert.Equal(gamma,mesh.Displacements[6],12);
            Assert.Equal(g*(gamma-plastic),200*mesh.Factor,8);
            foreach (var s in mesh.States)
            {
                Assert.Equal(gamma,s.Total.Xy,12);
                Assert.Equal(plastic,s.History.Plastic.Xy,12);
                Assert.Equal(accumulated,s.History.EquivalentPlasticStrain,12);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2000)]
    public void MisesRingRestart(double h)
    {
        var law = new VonMises(200000,.3,250,h);
        var mesh = RingWith(law.WithRestart(),4,8,distort:true);
        var check = RingWith(law,4,8,distort:true);
        var path = mesh.CreatePath(0,true,.4,200,100,areaWeighted:true);
        for (int step = 1; step <= 13; step++)
        {
            if (step == 12) path.Reverse();
            if (step == 11)
            {
                var history = mesh.States.ToArray();
                var u = mesh.Displacements.ToArray();
                Assert.Equal(NewtonStatus.IterationLimit,path.Advance(.09,.09,maxCuts:0,maxIterations:1).Status);
                Assert.Equal(history,mesh.States.ToArray());
                Assert.Equal(u,mesh.Displacements.ToArray());
            }
            var result = path.Advance(.09,.09,maxCuts:0);
            Assert.True(result.Status == NewtonStatus.Converged,result.ToString());
            Assert.True(check.Advance(mesh.Factor,tolerance:1e-10,maxCuts:0));
            for (int i = 0; i < mesh.Displacements.Length; i++)
                Assert.Equal(check.Displacements[i],mesh.Displacements[i],8);
            for (int i = 0; i < mesh.States.Length; i++)
                Assert.Equal(check.States[i].EquivalentPlasticStrain,mesh.States[i].History.EquivalentPlasticStrain,10);
        }
        Assert.True(mesh.States[0].History.EquivalentPlasticStrain > 0);
    }
    [Fact]
    public void AreaMetric()
    {
        // Трапеция шириной 2−y. Нижняя пара интегралов по 5/12, верхняя по 1/3.
        var cell = new PlaneQ4([(0,0),(2,0),(1,1),(0,1)]);
        var weights = new double[4];
        cell.NodalAreas(weights);
        for (int i = 0; i < 4; i++) Assert.Equal(i < 2 ? 5.0/12 : 1.0/3,weights[i],14);

        var mesh = new PlaneStrainMesh<ElasticState>(new IsotropicElasticity(2,0),
            [(0,0),(1,0),(1,1),(0,1)],[[0,1,2,3]],[0,0,2,0,0,0,0,0],
            new Dictionary<int,double>{{0,0},{1,0},{3,0},{4,0},{5,0},{6,0},{7,0}});
        Assert.Throws<ArgumentException>(() => mesh.CreatePath(2,false,3,4,5,areaWeighted:true));
        var path = mesh.CreatePath(2,true,3,4,5,areaWeighted:true);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.1,.1).Status);
        Assert.Equal(.1/Math.Sqrt(1.0/9+1.0/16),mesh.Factor,13);
    }

    [Fact]
    public void PathScaling()
    {
        // Отдельный процесс для каждой комбинации. Выгрузка матриц и замер памяти раздельны.
        var config = Environment.GetEnvironmentVariable("CSFEA_SCALE");
        if (config == null) return;
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY")!;
        var args = config.Split('-');
        int n = int.Parse(args[0]), threads = int.Parse(args[1]);
        bool distort = args[2] == "1", area = args[3] == "area", arc = args[3] != "disp";
        bool dump = args[4] == "dump";
        using var log = File.CreateText(Path.Combine(dir,config+".csv"));
        log.AutoFlush = true;
        log.WriteLine("step,status,u,p,lu,assemblies,ms,peak,live,eta,plastic");
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        long baseline = GC.GetTotalMemory(true);
        var mesh = RingWith(law,n,2*n,threads:threads,distort:distort);
        var path = mesh.CreatePath(0,arc,area ? .01/Math.Sqrt(2) : arc ? .01*n : .004,.55,10,areaWeighted:area);
        double size = arc ? .1 : .25;
        for (int step = 1; step <= (arc ? 12 : 28); step++)
        {
            if (dump) path.Samples = new();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            var result = path.Advance(size,size,maxCuts:0);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            process.Refresh();
            long peak = process.PeakWorkingSet64;
            long live = step == 12 ? GC.GetTotalMemory(true)-baseline : 0;
            int count = 0;
            foreach (var state in mesh.States) if (state.Plastic.Trace > 0) count++;
            log.WriteLine(FormattableString.Invariant(
                $"{step},{result.Status},{mesh.Displacements[0]},{mesh.Factor},{path.Factorizations},{mesh.Assemblies},{ms},{peak},{live},{path.MaxBackwardError},{count}"));
            if (result.Status != NewtonStatus.Converged) break;
            if (!dump) continue;
            int k = 0;
            foreach (var sample in path.Samples!.Where(s => s.Kind == EquilibriumPath.SystemKind.Correction))
            {
                using var writer = new BinaryWriter(File.Create(Path.Combine(dir,$"{config}-{step:D2}-{k++:D2}.bin")));
                WriteSystem(writer,path.SampleMatrix(sample),sample);
            }
        }
        GC.KeepAlive(path);
    }

    private static void WriteSystem(BinaryWriter dump, CscMatrix a, EquilibriumPath.LinearSample sample)
    {
        dump.Write(a.Rows);
        dump.Write(a.Nnz);
        foreach (int i in a.ColPtr) dump.Write(i);
        foreach (int i in a.RowIdx) dump.Write(i);
        foreach (double x in a.Values) dump.Write(x);
        foreach (double x in sample.Rhs) dump.Write(x);
        foreach (double x in sample.Solution!) dump.Write(x);
    }
    [Fact]
    public void SecantRetryHistory()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var clean = RingWith(law,8,16);
        var retry = RingWith(law,8,16);
        Assert.True(clean.Advance(.55*7/8,7,maxCuts:0));
        Assert.True(clean.Advance(.55,maxCuts:0,retrySecant:true));
        Assert.True(retry.Advance(.55*7/8,7,maxCuts:0));
        var before = retry.States.ToArray();
        Assert.False(retry.Advance(.55,maxCuts:0));
        Assert.Equal(NewtonStatus.SearchFailed,retry.Attempts[^1].Result);
        Assert.Equal(before,retry.States.ToArray());
        Assert.True(retry.Advance(.55,maxCuts:0,retrySecant:true));
        Assert.Equal(clean.Displacements.ToArray(),retry.Displacements.ToArray());
        Assert.Equal(clean.States.ToArray(),retry.States.ToArray());
    }

    [Fact]
    public void DilatantRing()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1);
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"dilatant.csv"));
        log?.WriteLine("nr,global,local,inner,plastic,lu,assemblies,ms,accepted,attempts");
        foreach (int n in new[] {2,4,8})
        foreach (int steps in new[] {2,4,8,16})
        foreach (int local in new[] {1,4})
        {
            var mesh = RingWith(law.Subdivide(local),n,2*n);
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            Assert.True(mesh.Advance(.55,steps,maxCuts:0,retrySecant:true),mesh.Attempts[^1].ToString());
            Assert.Equal(steps,mesh.Steps);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            double volume = mesh.States.ToArray().Max(s => s.Plastic.Trace);
            double u = mesh.Displacements[0];
            Assert.True(volume > 0 && mesh.LuSolves > 0);
            Assert.InRange(u,.0033,.0038);
            if (n == 8 && steps == 16 && local == 4)
                Assert.InRange(Math.Abs(u-.00369142119213),0,1e-11);
            Assert.InRange(Math.Abs(u-mesh.Displacements[4*n*(n+1)+1]),0,1e-10);
            log?.WriteLine(FormattableString.Invariant(
                $"{n},{steps},{local},{u},{volume},{mesh.LuSolves},{mesh.Assemblies},{ms},{mesh.Steps},{mesh.Attempts.Count}"));
        }
    }

    [Fact]
    public void RingCorrections()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"corrections.csv"));
        log?.WriteLine("name,run,dim,nnz,factors,ms,eta");
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        foreach (int n in dir == null ? new[] {4} : new[] {4,8,16})
        foreach (bool arc in new[] {false,true})
        {
            var mesh = RingWith(law,n,2*n);
            var path = mesh.CreatePath(0,arc,arc ? .01*n : .004,.55,10);
            double size = arc ? .1 : .08;
            for (int step = 1; step <= 11; step++)
            {
                if (step == 11) path.Samples = new();
                var result = path.Advance(size,size,maxCuts:0);
                Assert.True(result.Status == NewtonStatus.Converged,result.ToString());
            }
            Assert.True(mesh.States[0].Plastic.Trace > 0);
            var sample = path.Samples!.First(s => s.Kind == EquilibriumPath.SystemKind.Correction);
            var a = path.SampleMatrix(sample);
            Assert.InRange(a.BackwardError(sample.Rhs,sample.Solution!,new double[a.Rows],new double[a.Rows]),0,1e-10);
            if (dir == null) continue;
            string name = $"ring-{n}-{arc}";
            using var dump = new BinaryWriter(File.Create(Path.Combine(dir,name+".bin")));
            WriteSystem(dump,a,sample);
            var lu = new SparseLuSolver();
            var solution = new double[a.Rows];
            for (int run = -3; run < 9; run++)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                lu.Factorize(a);
                lu.SolveInto(sample.Rhs,solution);
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (run >= 0) log!.WriteLine(FormattableString.Invariant(
                    $"{name},{run},{a.Rows},{a.Nnz},{lu.FactorEntries},{ms},{sample.Eta}"));
            }
        }
    }

    [Fact]
    public void PathSupportsAndUnits()
    {
        // Единичный квадрат с единственным свободным ux второго узла.
        // При ν=0 интеграл BᵀCB равен (E+G)/3=1.
        static PlaneStrainMesh<ElasticState> Square(double support) => new(new IsotropicElasticity(2,0),
            [(0,0),(1,0),(1,1),(0,1)],[[0,1,2,3]],[0,0,2,0,0,0,0,0],
            new Dictionary<int,double>{{0,support},{1,0},{3,0},{4,0},{5,0},{6,0},{7,0}});
        Assert.Throws<NotSupportedException>(() => Square(.1).CreatePath(2,true,1,1,1));
        foreach (bool arc in new[] {false,true})
        {
            var mesh = Square(0);
            var path = mesh.CreatePath(2,arc,3,4,5);
            Assert.Equal(NewtonStatus.Converged,path.Advance(.1,.1).Status);
            double lambda = .1/Math.Sqrt(4.0/9+(arc ? 1.0/16 : 0));
            Assert.Equal(lambda,mesh.Factor,13);
            Assert.Equal(2*lambda,mesh.Displacements[2],13);
            Assert.Equal(2*lambda,mesh.InternalForces[2],13);
        }
    }

    [Fact]
    public void SwitchControlAfterFailedPlasticStep()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var mesh = RingWith(law,4,8);
        var path = mesh.CreatePath(0,false,.004,.55,10);
        for (int i = 0; i < 10; i++)
            Assert.Equal(NewtonStatus.Converged,path.Advance(.08,.08,maxCuts:0).Status);
        var history = mesh.States.ToArray();
        Assert.True(history[0].Plastic.Trace > 0);
        var start = path.Normalized.ToArray();
        var pressure = mesh.Factor;
        const int end = 2*8*5+1;
        double before = mesh.Displacements[end];
        Assert.Equal(NewtonStatus.IterationLimit,path.Advance(.08,.08,maxCuts:0,maxIterations:1).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => mesh.PathCoordinate(end-1));
        int index = mesh.PathCoordinate(end);
        path.SetControl(index,false);
        Assert.Equal(start,path.Normalized.ToArray());
        Assert.Equal(history,mesh.States.ToArray());
        Assert.Equal(pressure,mesh.Factor);
        Assert.Equal(10,mesh.Steps);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.03,.03,maxCuts:0).Status);
        Assert.Equal(before+.03*.004,mesh.Displacements[end],14);
        Assert.True(mesh.States[0].Plastic.Trace > history[0].Plastic.Trace);

        start = path.Normalized.ToArray();
        path.SetControl(index,true,-1);
        Assert.Throws<ArgumentOutOfRangeException>(() => path.SetControl(0,false,0));
        Assert.Throws<ArgumentOutOfRangeException>(() => path.SetControl(start.Length-1,false));
        Assert.Equal(NewtonStatus.Converged,path.Advance(.05,.05,maxCuts:0).Status);
        var delta = path.Normalized.ToArray().Zip(start,(a,b) => a-b).ToArray();
        Assert.True(delta[index] < 0);
        Assert.Equal(.05,Math.Sqrt(delta.Sum(x => x*x)),11);
        double u = mesh.Displacements[0];
        path.SetControl(mesh.PathCoordinate(0),false,-1);
        Assert.Equal(NewtonStatus.Converged,path.Advance(.02,.02,maxCuts:0).Status);
        Assert.Equal(u-.02*.004,mesh.Displacements[0],14);
        Assert.Equal(13,mesh.Steps);
    }

    [Fact]
    public void RingPath()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"ring-path.csv"));
        log?.WriteLine("arc,step,p,u,epv,errorU,errorStress,errorHistory,assemblies,lu");
        foreach (bool arc in new[] {false,true})
        {
            var mesh = RingWith(law,4,8);
            var replay = RingWith(law,4,8);
            Assert.Throws<ArgumentOutOfRangeException>(() => mesh.CreatePath(1,arc,1,1,1));
            var path = mesh.CreatePath(0,arc,arc ? .04 : .004,.55,10);
            Assert.Throws<InvalidOperationException>(() => mesh.Advance(.1));
            Assert.Throws<InvalidOperationException>(() => path.AdvanceToYield(.1,.1));
            double size = arc ? .1 : .08;
            for (int step = 1; step <= 13; step++)
            {
                if (step == 11)
                {
                    var states = mesh.States.ToArray();
                    var u = mesh.Displacements.ToArray();
                    var stresses = mesh.Stresses.ToArray();
                    var forces = mesh.InternalForces.ToArray();
                    var p = mesh.Factor;
                    var fail = path.Advance(size,size,maxCuts:0,maxIterations:1);
                    Assert.Equal(NewtonStatus.IterationLimit,fail.Status);
                    Assert.Equal(p,mesh.Factor);
                    Assert.Equal(p,path.Lambda);
                    Assert.Equal(states,mesh.States.ToArray());
                    Assert.Equal(u,mesh.Displacements.ToArray());
                    Assert.Equal(stresses,mesh.Stresses.ToArray());
                    Assert.Equal(forces,mesh.InternalForces.ToArray());
                }
                if (step == 12) path.Reverse();
                var result = path.Advance(size,size,maxCuts:0);
                Assert.True(result.Status == NewtonStatus.Converged,result.ToString());
                Assert.Equal(step,mesh.Steps);
                Assert.Equal(path.Lambda,mesh.Factor);
                Assert.Equal(step <= 11,mesh.Factor > replay.Factor);
                Assert.True(replay.Advance(mesh.Factor,tolerance:1e-10,maxCuts:0,directional:true));
                double du = 0, ds = 0, dh = 0;
                for (int i = 0; i < mesh.Displacements.Length; i++)
                    du = Math.Max(du,Math.Abs(mesh.Displacements[i]-replay.Displacements[i]));
                for (int i = 0; i < mesh.States.Length; i++)
                for (int j = 0; j < 6; j++)
                {
                    ds = Math.Max(ds,Math.Abs(mesh.Stresses[i][j]-replay.Stresses[i][j]));
                    dh = Math.Max(dh,Math.Abs(mesh.States[i].Plastic[j]-replay.States[i].Plastic[j]));
                }
                Assert.InRange(du,0,1e-11);
                Assert.InRange(ds,0,1e-8);
                Assert.InRange(dh,0,1e-12);
                if (step == 10) Assert.True(mesh.States[0].Plastic.Trace > 0);
                log?.WriteLine(FormattableString.Invariant(
                    $"{arc},{step},{mesh.Factor},{mesh.Displacements[0]},{mesh.States[0].Plastic.Trace},{du},{ds},{dh},{mesh.Assemblies},{path.Factorizations}"));
            }
        }
    }

    [Fact]
    public void DirectionalRing()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"restart.csv"));
        log?.WriteLine("repeat,steps,directional,u,attempts,assemblies,lu,ms,allocated");
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var check = RingWith(law,8,16);
        Assert.True(check.Advance(.55*7/8,7,maxCuts:0));
        var history = check.States.ToArray();
        var displacement = check.Displacements.ToArray();
        Assert.False(check.Advance(.55,maxCuts:0,maxIterations:2,directional:true));
        Assert.Equal(history,check.States.ToArray());
        Assert.Equal(displacement,check.Displacements.ToArray());
        Assert.True(check.Advance(.55,maxCuts:0,directional:true));
        foreach (int steps in new[] {8,16})
        for (int repeat = 0; repeat < (log == null ? 1 : 16); repeat++)
        {
            double first = 0;
            foreach (bool direct in new[] {repeat%2 == 0,repeat%2 != 0})
            {
                var mesh = RingWith(law,8,16);
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                bool ok = mesh.Advance(.55,steps,maxCuts:0,retrySecant:!direct,directional:direct);
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes = GC.GetAllocatedBytesForCurrentThread()-bytes;
                Assert.True(ok,mesh.Attempts[^1].ToString());
                if (direct) Assert.Equal(steps,mesh.Attempts.Count);
                double u = mesh.Displacements[0];
                if (first != 0) Assert.InRange(Math.Abs(u-first),0,1e-11);
                first = u;
                log?.WriteLine(FormattableString.Invariant(
                    $"{repeat},{steps},{direct},{u},{mesh.Attempts.Count},{mesh.Assemblies},{mesh.LuSolves},{ms},{bytes}"));
            }
        }
    }

    [Fact]
    public void DilatantFields()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"ring-fields.csv"));
        log?.WriteLine("nr,nt,steps,local,p,u,r,sr,st,sz,mean,epv");
        var law = new DruckerPrager(30000,.23,.47,.1,1);
        foreach (var (n,nt,steps,local) in new (int,int,int,int)[] {
            (4,8,16,4),(8,16,16,4),(16,32,16,4),(32,64,16,4),
            (8,64,16,4),(16,64,16,4),(16,32,8,4),(16,32,32,4),
            (16,32,16,1),(16,32,16,16) })
        {
            if (log == null && (nt != 32 || steps != 16 || local != 4)) continue;
            var mesh = RingWith(law.Subdivide(local),n,nt);
            for (int step = 1; step <= steps; step++)
            {
                double p = .55*step/steps;
                Assert.True(mesh.Advance(p,maxCuts:0,retrySecant:true),mesh.Attempts[^1].ToString());
                if (step == steps)
                {
                    // Непрерывное решение по движущемуся фронту, исследование 54.
                    Assert.InRange(Math.Abs(mesh.Displacements[0]/.003718419925319-1),0,
                        n switch { 4 => .022, 8 => .008, 16 => .0016, _ => .0003 });
                    Assert.InRange(mesh.States[0].Plastic.Trace,0.5e-6,1.6e-6);
                    if (n == 16 && nt == 32)
                    {
                        Assert.InRange(Math.Abs(mesh.Stresses[0].P-.02915872054),0,.035);
                        Assert.InRange(Math.Abs(mesh.Stresses[0].Zz-.01923074749),0,.026);
                        Assert.InRange(Math.Abs(mesh.States[0].Plastic.Trace-1.326435923e-6),0,6.5e-8);
                    }
                }
                if (log == null) continue;
                // Первый сектор, билинейное отображение обеих точек у начального луча.
                double h = Math.PI/(2*nt), t = (1-1/Math.Sqrt(3))/2;
                double x = 1-t+t*Math.Cos(h), y = t*Math.Sin(h), d = x*x+y*y;
                for (int i = 0; i < n; i++)
                for (int j = 0; j < 2; j++)
                {
                    int index = 4*i+j;
                    double r = (100+100*(i+(j == 0 ? t : 1-t))/n)*Math.Sqrt(d);
                    var s = mesh.Stresses[index];
                    double sr = (x*x*s.Xx+2*x*y*s.Xy+y*y*s.Yy)/d;
                    log.WriteLine(FormattableString.Invariant(
                        $"{n},{nt},{steps},{local},{p},{mesh.Displacements[0]},{r},{sr},{s.Xx+s.Yy-sr},{s.Zz},{s.P},{mesh.States[index].Plastic.Trace}"));
                }
            }
        }
    }

    [Fact]
    public void NearlyIncompressibleRing()
    {
        foreach (bool distort in new[] {false,true})
        foreach (double nu in new[] {.3,.4999,.499999})
        foreach (bool project in new[] {false,true})
        foreach (int n in new[] {4,8,16,32})
        {
            var mesh = Ring(n,2*n,project,nu:nu,distort:distort);
            // При K/G ≈ 5·10⁵ невязка на мелкой сетке выходит на плато выше 10⁻⁹.
            double tolerance = nu > .49999 ? 5e-8 : 1e-9;
            Assert.True(mesh.Advance(60, tolerance:tolerance, maxCuts:0), mesh.Attempts[^1].ToString());
            foreach (var state in mesh.States) Assert.Equal(0, state.EquivalentPlasticStrain);
            // Ламе при 60 МПа. A = 20 МПа, B = 800000 МПа·мм², σzz = 2νA.
            double inner = (1+nu)/200000*((1-2*nu)*2000+8000);
            double p = 40*(1+nu)/3;
            double du = 0;
            for (int j = 0; j <= 2*n; j++)
            {
                double angle = Math.PI*j/(4*n);
                int k = 2*j*(n+1);
                double x = mesh.Displacements[k]/inner - Math.Cos(angle);
                double y = mesh.Displacements[k+1]/inner - Math.Sin(angle);
                du = Math.Max(du, Math.Sqrt(x*x+y*y));
            }
            double dp = mesh.Stresses.ToArray().Max(s => Math.Abs(s.P/p-1));
            output.WriteLine($"ring {distort} {nu} {project} {n} {du:G9} {dp:G9} {mesh.Attempts[^1].Residual:G6}");
            if (project)
            {
                Assert.InRange(du, 0, (distort ? .7 : .15)/(n*n));
                Assert.InRange(dp, 0, distort ? .6/Math.Sqrt(n) : .2/(n*n));
            }
            else if (nu == .3) Assert.InRange(du, 0, .5/(n*n));
        }
    }

    [Fact]
    public void ProjectedPlasticPathMatchesUncondensedSystem()
    {
        // Независимая реализация Q1/P0, блочный Ньютон с неизвестным p/G, SuperLU.
        // Источник и воспроизведение — Plasticity 28, cross.csv. Та же дискретизация.
        var mesh = Ring(8,16,project:true,distort:true);
        (double load, double inner, double outer, double mean, double xy)[] path =
        [
            (190, .302665387057059, .176195706082778, 31.0573059418, -142.7189031033),
            (198, .390804097301206, .221878157339950, 24.5774534241, -142.7167900215),
            (199.5, .431112871047168, .242473391778111, 23.3300868036, -142.7056988043),
            (200, .548087299751207, .302051531315747, 22.9363117077, -142.6915724036)
        ];
        foreach (var (load, inner, outer, mean, xy) in path)
        {
            Assert.True(mesh.Advance(load, load == 190 ? 40 : 4, maxCuts:0), mesh.Attempts[^1].ToString());
            // Слой 2, сектор 7 (с нуля), точка (+,−).
            var s = mesh.Stresses[4*(7*8+2)+1];
            double du = Math.Max(Math.Abs(mesh.Displacements[0]-inner), Math.Abs(mesh.Displacements[16]-outer));
            double ds = Math.Max(Math.Abs(s.P-mean), Math.Abs(s.Xy-xy));
            output.WriteLine($"cross {load} {du:E6} {ds:E6}");
            Assert.InRange(du, 0, 1e-8);
            Assert.InRange(ds, 0, 1e-5);
        }
    }

    [Fact]
    public void OpenSeesPath()
    {
        double[] inner = [.00950196355389647,.01900392710779281,.02850589066168915,.03800785421558549,
            .04750981776948183,.05701178132337820,.06651374487727454,.07601570843117086,.0855176719850672,
            .09501963553896355,.1045215990928599,.1144084770146462,.1272727339002958,.1413935591878058,
            .1594777432133432,.1804373324116528,.2082986028963262,.2445285493425941,.297640094089247];
        double[] outer = [.00605098177694828,.01210196355389645,.01815294533084462,.02420392710779278,
            .03025490888474114,.03630589066168916,.04235687243863733,.04840785421558548,.05445883599253364,
            .06050981776948182,.06656079954642999,.07280715640018386,.0805557722122003,.08892864985858476,
            .09930038488737122,.1111055237061753,.1263823189240905,.1458635924368124,.173840723527264];
        var mesh = Ring(8,16);
        double error = 0;
        for (int i = 0; i < 19; i++)
        {
            Assert.True(mesh.Advance(10*(i+1), maxCuts:0),mesh.Attempts[^1].ToString());
            error = Math.Max(error, Math.Max(Math.Abs(mesh.Displacements[0]-inner[i]),
                Math.Abs(mesh.Displacements[16]-outer[i])));
            output.WriteLine($"{i+1} {mesh.Displacements[0]:G12} {mesh.Displacements[16]:G12} max={error:G5}");
            Assert.InRange(error,0,1e-6);
        }
    }

    [Fact]
    public void Lame()
    {
        double previous = 1;
        foreach (int n in new[] {4,8,16})
        {
            var mesh = Ring(n,2*n);
            Assert.True(mesh.Advance(60));
            // u=(1+ν)/E [(1−2ν)Ar+B/r], A=20, B=800000.
            double err = Math.Abs(mesh.Displacements[0]/.0572-1);
            output.WriteLine($"Lame {n} {mesh.Displacements[0]:G12} {err:E5}");
            Assert.True(err < previous*.35);
            previous = err;
            Assert.Equal(0, mesh.States[0].EquivalentPlasticStrain);
            Assert.InRange(Math.Abs(mesh.Stresses[0].Zz-12),0,34.0/n);
            Assert.InRange(Math.Abs(mesh.Displacements[2*n]/.0364-1),0,.2/(n*n));
        }
    }

    [Fact]
    public void GeneralReducedSystem()
    {
        var law = new DruckerPrager(30000,0,.47,.1,1);
        var s = law.Evaluate(new(-.001,0,0),default).Stress;
        double[] f = [0,0,s.Xx/2,0,0,0,0,s.Yy/2];
        var mesh = new PlaneStrainMesh<Strain6>(law, [(0,0),(1,0),(1,1),(0,1)], [[0,1,2,3]], f,
            new Dictionary<int,double>{{0,0},{1,0},{3,0},{4,-.001},{5,0},{6,0}});
        Assert.True(mesh.Advance(1, maxCuts:0));
        Assert.True(mesh.LuSolves > 0);
        Assert.Equal(-.001, mesh.Displacements[2], 11);
        Assert.Equal(0, mesh.Displacements[7], 11);
        Assert.Equal(-s.Xx/2,mesh.InternalForces[0],8);
        var k = new double[64];
        new PlaneQ4([(0,0),(1,0),(1,1),(0,1)]).Evaluate(law,mesh.Displacements,new Strain6[4],
            new Strain6[4],new Stress6[4],new double[8],k,out _);
        var coo = new CooMatrix(2,2);
        int[] free = [2,7];
        for (int i=0;i<2;i++)
            for (int j=0;j<2;j++) coo.Add(i,j,k[8*free[i]+free[j]]);
        var a = coo.ToDense();
        Assert.True(Math.Abs(a[0,1]-a[1,0]) > 100);
        double[] rhs = [1,-2];
        var du = SparseLuSolver.SolveOnce(coo.ToCsc(),rhs);
        var dense = DenseLinAlg.Solve(a,rhs);
        for (int i=0;i<2;i++) Assert.Equal(dense[i],du[i],13);
    }

    [Theory]
    [InlineData(1e-190)]
    [InlineData(1e190)]
    public void ForceNormSurvivesSquaringRange(double load)
    {
        // Единичный квадрат, свободна только u₂. При ν=0 K₂₂=(E+G)/3=1.
        var mesh = new PlaneStrainMesh<ElasticState>(new IsotropicElasticity(2,0),
            [(0,0),(1,0),(1,1),(0,1)],[[0,1,2,3]],[0,0,load,0,0,0,0,0],
            new Dictionary<int,double>{{0,0},{1,0},{3,0},{4,0},{5,0},{6,0},{7,0}});
        Assert.True(mesh.Advance(1,forceScale:Math.Abs(load),maxCuts:0));
        Assert.Equal(1,mesh.Displacements[2]/load,12);
    }

    // Заниженная касательная приводит первую пробу за предел допустимой деформации.
    private sealed class HalfTangent : IMaterial3D<ElasticState>
    {
        readonly IsotropicElasticity law = new(2,0);
        public ElasticState Initial => default;
        public int Rejected;
        public MaterialTrial<ElasticState> Evaluate(in Strain6 e, in ElasticState state, Span<double> d = default)
        {
            if (e.Xx > .001) { Rejected++; return new(Status.InvalidReturn); }
            var result = law.Evaluate(e,state,d);
            for (int i=0;i<d.Length;i++) d[i] *= .5;
            return result;
        }
    }

    [Fact]
    public void AcceptedAttemptDoesNotReportRejectedProbe()
    {
        var law = new HalfTangent();
        var mesh = new PlaneStrainMesh<ElasticState>(law,
            [(0,0),(1,0),(1,1),(0,1)],[[0,1,2,3]],[0,0,.001,0,0,0,0,0],
            new Dictionary<int,double>{{0,0},{1,0},{3,0},{4,0},{5,0},{6,0},{7,0}});
        Assert.True(mesh.Advance(1,maxCuts:0));
        Assert.True(law.Rejected>0);
        Assert.Equal(Status.Success,Assert.Single(mesh.Attempts).MaterialStatus);
        Assert.Equal(-1,mesh.Attempts[0].FailedPoint);
    }

    // Искусственный предел допустимого приращения для проверки дробления.
    private sealed class Limited : IMaterial3D<VonMisesState>
    {
        readonly VonMises law = new(200000,.3,250,2000);
        public VonMisesState Initial => default;
        public double Limit = double.PositiveInfinity;
        public MaterialTrial<VonMisesState> Evaluate(in Strain6 e, in VonMisesState state, Span<double> d = default)
        {
            var r = law.Evaluate(e,state,d);
            return r.State.EquivalentPlasticStrain-state.EquivalentPlasticStrain > Limit
                ? new(Status.InvalidReturn) : r;
        }
    }

    [Fact]
    public void RollbackAndRetry()
    {
        static PlaneStrainMesh<VonMisesState> Make(Limited law) => new(law,
            [(0,0),(1,0),(2,0),(0,1),(1,1),(2,1)], [[0,1,4,3],[1,2,5,4]], new double[12],
            new Dictionary<int,double>{{0,0},{1,0},{2,.003},{3,0},{4,.008},{5,0},{6,0},{8,.003},{10,.008}});
        var law = new Limited();
        var mesh = Make(law);
        Assert.True(mesh.Advance(1,forceScale:100));
        var old = mesh.States.ToArray();
        Assert.NotEqual(old[0],old[4]);
        var u = mesh.Displacements.ToArray();
        var stress = mesh.Stresses.ToArray();
        var forces = mesh.InternalForces.ToArray();
        void Unchanged()
        {
            Assert.Equal(1,mesh.Steps);
            Assert.Equal(1,mesh.Factor);
            Assert.Equal(old,mesh.States.ToArray());
            Assert.Equal(u,mesh.Displacements.ToArray());
            Assert.Equal(stress,mesh.Stresses.ToArray());
            Assert.Equal(forces,mesh.InternalForces.ToArray());
        }
        Assert.False(mesh.Advance(2,maxIterations:1,maxCuts:0));
        Assert.Equal(NewtonStatus.IterationLimit,mesh.Attempts[^1].Result);
        Unchanged();
        Assert.False(mesh.Advance(2,searches:0,maxCuts:0));
        Assert.Equal(NewtonStatus.SearchFailed,mesh.Attempts[^1].Result);
        Unchanged();
        law.Limit = .0035;
        Assert.False(mesh.Advance(2,maxCuts:0));
        Assert.True(mesh.Attempts[^1].FailedPoint >= 0);
        Unchanged();
        Assert.True(mesh.Advance(2,maxCuts:1));
        Assert.Equal(3,mesh.Steps);
        var reference = Make(new());
        Assert.True(reference.Advance(1,forceScale:100));
        Assert.True(reference.Advance(2,steps:2));
        Assert.Equal(reference.States.ToArray(),mesh.States.ToArray());
        Assert.Equal(reference.Displacements.ToArray(),mesh.Displacements.ToArray());
    }

    [Fact]
    public void ParallelHistory()
    {
        var reference = Ring(12,24);
        Assert.True(reference.Advance(175,5),reference.Attempts[^1].ToString());
        foreach (int threads in new[] {2,4,-1})
        {
            var mesh = Ring(12,24,threads:threads);
            Assert.True(mesh.Advance(175,5));
            Assert.Equal(reference.Displacements.ToArray(),mesh.Displacements.ToArray());
            Assert.Equal(reference.States.ToArray(),mesh.States.ToArray());
            Assert.Equal(reference.Attempts,mesh.Attempts);
        }
    }
    [Fact]
    public void LimitPower()
    {
        double exact = 500/Math.Sqrt(3)*Math.Log(2);
        Assert.Equal(200.09435564,exact,8);
        double previous = double.PositiveInfinity;
        foreach (int n in new[] {4,8,16,32,64})
        {
            // Один сектор. Для скорости C/r средний след в каждой ячейке нулевой.
            // Нормируем скорость так, чтобы все точки попали на поверхность Мизеса.
            double theta = Math.PI/(4*n), c = Math.Cos(theta), s = Math.Sin(theta);
            double power = 0;
            var law = new VonMises(200000,.3,250,0);
            for (int i = 0; i < n; i++)
            {
                double a = 100.0+100.0*i/n, b = 100.0+100.0*(i+1)/n;
                var cell = new PlaneQ4([(a,0),(b,0),(b*c,b*s),(a*c,a*s)]);
                double[] v = [100/a,0,100/b,0,100*c/b,100*s/b,100*c/a,100*s/a];
                var f = new double[8];
                var stress = new Stress6[4];
                var state = new VonMisesState[4];
                Assert.Equal(Status.Success,cell.Evaluate(law,v,new VonMisesState[4],state,stress,f,default,out _,true));
                Assert.All(state,x => Assert.True(x.EquivalentPlasticStrain > 0));
                Assert.All(stress,x => Assert.InRange(Math.Abs(x.P),0,1e-8));
                power += v.Zip(f,(x,y) => x*y).Sum();
            }
            double pressure = power/(100*s);
            output.WriteLine($"power {n} {pressure:F10}");
            double error = Math.Abs(pressure-exact);
            Assert.True(error < previous*.3);
            previous = error;
        }
        Assert.True(previous < .02);
    }

    [Theory]
    [InlineData(.9,.85)]
    [InlineData(1,1)]
    public void Patch(double x, double y)
    {
        (double X,double Y)[] nodes = [(0,0),(1,0),(2,0),(0,1),(x,y),(2,1),(0,2),(1,2),(2,2)];
        int[][] cells = [[0,1,4,3],[1,2,5,4],[3,4,7,6],[4,5,8,7]];
        var bc = new Dictionary<int,double>();
        for (int i = 0; i < 9; i++)
        {
            if (i == 4) continue;
            bc[2*i] = .003*nodes[i].X+.001*nodes[i].Y;
            bc[2*i+1] = -.0005*nodes[i].Y;
        }
        var law = new VonMises(200000,.3,250,1500);
        var mesh = new PlaneStrainMesh<VonMisesState>(law,nodes,cells,new double[18],bc);
        Assert.True(mesh.Advance(1,forceScale:100,maxCuts:0));
        Assert.Equal(.003*x+.001*y,mesh.Displacements[8],11);
        Assert.Equal(-.0005*y,mesh.Displacements[9],11);
        var expected = law.Evaluate(new(.003,-.0005,0,.001),default);
        foreach (var stress in mesh.Stresses)
            for (int i=0;i<6;i++) Assert.Equal(expected.Stress[i],stress[i],6);
    }

    [Fact]
    public void MohrCoulombBiaxialAndOedometer()
    {
        // 1. Ассоциированная плоская деформация (Inscribed, φ = ψ = 30°, c' = 0.5 МПа)
        // на искажённой сетке 2×2 Q4 при пропорциональном сжатии σ_h = 0.25 σ_v.
        // Аналитический предел МК: σ_v [ (1 − sin φ) − 0.25 (1 + sin φ) ] = 2 c' cos φ ⇒ σ_v,lim = 4√3 МПа.
        const double w = 100, h = 100, cPrime = .5;
        double phi = Math.PI / 6;
        double limit = 4 * Math.Sqrt(3);
        var law = DruckerPrager.FromMohrCoulomb(30000, .25, phi, phi, cPrime, DruckerPragerMatch.Inscribed).Subdivide(4);
        (double X, double Y)[] nodes =
        [
            (0, 0), (w / 2, 0), (w, 0),
            (0, h / 2), (.45 * w, .55 * h), (w, h / 2),
            (0, h), (w / 2, h), (w, h)
        ];
        int[][] cells = [[0, 1, 4, 3], [1, 2, 5, 4], [3, 4, 7, 6], [4, 5, 8, 7]];
        var load = new double[18];
        // Верхняя грань (справа налево, материал слева): давление p_v = 1.
        PlaneQ4.AddPressure(nodes, 8, 7, 1, load);
        PlaneQ4.AddPressure(nodes, 7, 6, 1, load);
        // Правая грань (снизу вверх, материал слева): боковое давление p_h = 0.25.
        PlaneQ4.AddPressure(nodes, 2, 5, .25, load);
        PlaneQ4.AddPressure(nodes, 5, 8, .25, load);
        var bc = new Dictionary<int, double> { { 0, 0 }, { 1, 0 }, { 3, 0 }, { 5, 0 }, { 6, 0 }, { 12, 0 } };
        var mesh = new PlaneStrainMesh<DruckerPrager.SubstepState>(law, nodes, cells, load, bc);
        var dp = DruckerPrager.FromMohrCoulomb(30000, .25, phi, phi, cPrime, DruckerPragerMatch.Inscribed);
        // Управляем вертикальным перемещением верхнего правого угла (DOF 17, вниз → −1).
        var path = mesh.CreatePath(17, false, .01, limit, 10, direction: -1);

        // Первый шаг упругий, затем релаксация σzz до установившегося идеально-пластического плато.
        var step1 = path.Advance(.5, .5, maxCuts: 2);
        Assert.Equal(NewtonStatus.Converged, step1.Status);
        Assert.True(mesh.Factor > 0 && mesh.Factor < limit);
        DruckerPrager.SubstepState[] beforePlateau = [];
        for (int i = 0; i < 8; i++)
        {
            if (i == 7) beforePlateau = mesh.States.ToArray();
            var step = path.Advance(i == 0 ? 2.0 : 5.0, 5.0, maxCuts: 4);
            Assert.Equal(NewtonStatus.Converged, step.Status);
        }

        Assert.InRange(Math.Abs(mesh.Factor - limit), 0, 1e-8);
        double ry = mesh.InternalForces[1] + mesh.InternalForces[3] + mesh.InternalForces[5];
        Assert.InRange(Math.Abs(ry - mesh.Factor * w), 0, 1e-8);
        for (int q = 0; q < mesh.States.Length; q++)
        {
            var s = mesh.Stresses[q];
            Assert.InRange(Math.Abs(s.Q + dp.Alpha * s.P - dp.Cohesion), 0, 1e-9);
            // На установившемся плато при ψ = φ приращение Δεᵖ_zz равно нулю.
            Assert.InRange(Math.Abs(mesh.States[q].Plastic.Zz - beforePlateau[q].Plastic.Zz), 0, 1e-12);
        }

        // Разгрузка через Reverse(): возврат в упругость с сохранением остаточных пластических деформаций.
        double peakLoad = mesh.Factor;
        var plasticPeak = mesh.States[0].Plastic;
        path.Reverse();
        var unload = path.Advance(.5, .5, maxCuts: 0);
        Assert.Equal(NewtonStatus.Converged, unload.Status);
        Assert.True(mesh.Factor < peakLoad);
        Assert.Equal(plasticPeak, mesh.States[0].Plastic);

        // 2. Неассоциированное одометрическое сжатие (ψ = 0 ⇒ β = 0):
        // при εxx = εzz = 0 давление p = K εyy не меняется пластическим течением, q = c − αp.
        var oedoLaw = DruckerPrager.FromMohrCoulomb(30000, .25, phi, 0, cPrime, DruckerPragerMatch.Inscribed);
        var oedo = new PlaneStrainMesh<Strain6>(oedoLaw, [(0, 0), (1, 0), (1, 1), (0, 1)], [[0, 1, 2, 3]],
            new double[8], new Dictionary<int, double>
            {
                { 0, 0 }, { 1, 0 }, { 2, 0 }, { 3, 0 }, { 4, 0 }, { 5, -.0005 }, { 6, 0 }, { 7, -.0005 }
            });
        Assert.True(oedo.Advance(1, forceScale: 1, maxCuts: 0));
        double pExpected = 20000 * (-.0005);
        double qExpected = oedoLaw.Cohesion - oedoLaw.Alpha * pExpected;
        for (int q = 0; q < 4; q++)
        {
            Assert.InRange(Math.Abs(oedo.States[q].Trace), 0, 1e-15);
            Assert.InRange(Math.Abs(oedo.Stresses[q].P - pExpected), 0, 1e-10);
            Assert.InRange(Math.Abs(oedo.Stresses[q].Q - qExpected), 0, 1e-10);
        }
    }

    private sealed class FoldLaw : IMaterial3D<double>
    {
        public double Initial => 0;

        public MaterialTrial<double> Evaluate(in Strain6 e, in double state, Span<double> tangent = default)
        {
            if (!tangent.IsEmpty)
            {
                tangent.Clear();
                tangent[0] = 2;
                tangent[1] = tangent[6] = -1;
                tangent[7] = 1 - 2 * e.Yy;
                tangent[21] = 1;
            }
            return new(Status.Success, Stress: new(2 * e.Xx - e.Yy, e.Yy * (1 - e.Yy) - e.Xx, 0, e.Xy), State: e.Yy);
        }
    }

    [Fact]
    public void BoundaryArcPassesFold()
    {
        // Единичный квадрат с двумя свободными вертикальными перемещениями сверху.
        // Из σyy = 0 следует u = v(1−v). После v = 1/2 опора идёт назад.
        var mesh = new PlaneStrainMesh<double>(new FoldLaw(),
            [(0,0),(1,0),(1,1),(0,1)], [[0,1,2,3]], new double[8],
            new Dictionary<int,double> { [0]=0, [1]=0, [2]=1, [3]=0, [4]=1, [6]=0 });
        var path = mesh.CreateBoundaryArc(1, 1, 1);
        double v = 0, peak = 0;
        for (int i = 0; i < 25; i++)
        {
            var step = path.Advance(.05, .05);
            Assert.Equal(NewtonStatus.Converged, step.Status);
            Assert.Equal(0, step.Cuts);
            Assert.True(mesh.Displacements[5] > v);
            v = mesh.Displacements[5];
            Assert.Equal(v, mesh.Displacements[7], 9);
            Assert.Equal(v * (1 - v), path.Lambda, 9);
            Assert.Equal(path.Lambda, mesh.Displacements[2]);
            Assert.Equal(path.Lambda, mesh.Displacements[4]);
            peak = Math.Max(peak, path.Lambda);
        }
        Assert.InRange(peak, .249, .25);
        Assert.True(path.Lambda < .2);
    }
}
