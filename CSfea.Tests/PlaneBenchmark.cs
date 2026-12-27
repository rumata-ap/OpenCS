using System.Diagnostics;
using CSfea.Core;
using CSfea.Materials;
using CSfea.Sparse;
using Xunit.Abstractions;

namespace CSfea.Tests;

/// <summary>Воспроизводимые серии Release. Время не является критерием прохождения.</summary>
public class PlaneBenchmark(ITestOutputHelper output)
{
    // Квадратная сетка с закреплённым контуром. Касательная однородной пробы ДП.
    private static CscMatrix Grid(int n, bool plastic, bool longStride, bool sliding = false)
    {
        int size = sliding ? (n+1)*(2*n+1) : 2*(n-1)*(n-1);
        var coo = new CooMatrix(size,size);
        var k = new double[64];
        var element = new PlaneQ4([(0,0),(1,0),(1,1),(0,1)]);
        Assert.Equal(Status.Success,element.Evaluate(new DruckerPrager(30000,0,.47,.1,1),
            plastic ? new double[] {0,0,-.001,0,-.001,0,0,0} : new double[8],
            new Strain6[4],new Strain6[4],new Stress6[4],new double[8],k,out _));
        int Map(int x,int y,int c)
        {
            // На нижней грани запрещено только вертикальное перемещение.
            if (sliding) return y == 0 ? (c == 0 ? x : -1) : (2*y-1)*(n+1)+2*x+c;
            if (x==0 || x==n || y==0 || y==n) return -1;
            int i = (y-1)*(n-1)+x-1;
            return longStride ? i+c*(size/2) : 2*i+c;
        }
        var map = new int[8];
        for (int y=0;y<n;y++)
            for (int x=0;x<n;x++)
            {
                for (int i=0;i<8;i++)
                    map[i] = Map(x+(i is >=2 and <6 ? 1:0),y+i/4,i%2);
                for (int i=0;i<8;i++)
                    for (int j=0;j<8;j++)
                        if (map[i]>=0 && map[j]>=0) coo.Add(map[i],map[j],k[8*i+j]);
            }
        return coo.ToCsc();
    }

    // Старый номер → новый. Разделитель прямоугольника исключаем последним.
    private static int[] Ordering(int n, string order)
    {
        int side = n-1, nodes = side*side, next = 0;
        var map = new int[2*nodes];
        void Visit(int x, int y, int w, int h)
        {
            if (w*h == 0) return;
            if (order == "separator" && Math.Max(w,h) > 3)
            {
                if (w >= h)
                {
                    Visit(x,y,w/2,h);
                    Visit(x+w/2+1,y,w-w/2-1,h);
                    x += w/2;
                    w = 1;
                }
                else
                {
                    Visit(x,y,w,h/2);
                    Visit(x,y+h/2+1,w,h-h/2-1);
                    y += h/2;
                    h = 1;
                }
            }
            for (int j = y; j < y+h; j++)
            for (int i = x; i < x+w; i++)
            {
                int k = 2*(j*side+i);
                map[k] = order == "field" ? next : 2*next;
                map[k+1] = order == "field" ? nodes+next : 2*next+1;
                next++;
            }
        }
        Visit(0,0,side,side);
        return map;
    }

    // K = A D. В строке h оператор D берёт ε x_h, в остальных — значение
    // либо разность с соседом в сторону h. В обоих случаях P = A e_h.
    private static CscMatrix Augment(CscMatrix grid, int[] map, string mode, double eps, string control)
    {
        int m = grid.Rows, h = mode == "slide" ? 0 : m/2;
        var coo = new CooMatrix(m+1,m+1);
        var load = new double[m];
        if (mode == "slide")
        {
            load[h] = 1;
            coo.Add(map[h],map[h],eps);
        }
        for (int j = 0; j < m; j++)
        {
            for (int t = grid.ColPtr[j]; t < grid.ColPtr[j+1]; t++)
            {
                int i = grid.RowIdx[t];
                double value = grid.Values[t]/30000;
                if (mode != "slide" && j == h)
                {
                    load[i] = value;
                    value *= eps;
                }
                else if (mode == "chain")
                    coo.Add(map[i],map[j+Math.Sign(h-j)],-value);
                coo.Add(map[i],map[j],value);
            }
            double c = control switch
            {
                "miss" => j == h+1 ? 1 : 0,
                "point" => j == h ? 1 : 0,
                _ => 1/Math.Sqrt(m)
            };
            coo.Add(m,map[j],c);
        }
        for (int i = 0; i < m; i++) coo.Add(map[i],m,-load[i]);
        coo.Add(m,m,0);
        return coo.ToCsc();
    }

    // A — полная касательная ДП. На пути x_h=b t, x_ост=z λ,
    // λ=2t−t²+ε b/a (t²−t). В t=1 имеем K=A diag(1,…,ε,…,1).
    [Fact]
    public void ChordSeries()
    {
        string? dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        bool memory = dir != null && Environment.GetEnvironmentVariable("CSFEA_MEMORY") == "1";
        using var usage = memory ? File.CreateText(Path.Combine(dir!,"memory.csv")) : null;
        usage?.WriteLine("n,a,b,eps,power,factors,allocated,liveBefore,liveAfter,peakBefore,peakAfter");
        using var log = dir == null || memory ? null : File.CreateText(Path.Combine(dir,"chord.csv"));
        log?.WriteLine("n,a,b,eps,d,rhs,power,nnz,factors,bytes,ms,eta,dx,eta1,dx1,retry,finalEta,finalDx");
        foreach (int n in dir == null ? new[] {6} : [8,16,24])
        {
            var grid = Grid(n,true,false);
            int m = grid.Rows, h = m/2;
            var z = Enumerable.Range(0,m).Select(i => i == h ? 0 : Math.Cos(i)/Math.Sqrt(m)).ToArray();
            double norm2 = 1+Dense.Dot(z,z);
            double[] levels = dir == null ? [1,1e-5] : [1,1e-4,1e-8,1e-12];
            foreach (double a in levels)
            foreach (double b in levels)
            foreach (double eps in new[] {0,1e-12})
            {
                double d = 1/Math.Sqrt(norm2+b*b);
                var p = z.ToArray();
                p[h] = a;
                var load = grid.Multiply(p);
                var coo = new CooMatrix(m+1,m+1);
                for (int j = 0; j < m; j++)
                {
                    for (int t = grid.ColPtr[j]; t < grid.ColPtr[j+1]; t++)
                        coo.Add(grid.RowIdx[t],j,grid.Values[t]/30000*(j == h ? eps : 1));
                    coo.Add(j,m,-load[j]/30000);
                    coo.Add(m,j,d*(j == h ? b : z[j]));
                }
                coo.Add(m,m,d);
                var original = coo.ToCsc();
                var tangent = new double[m+1];
                tangent[h] = 1/(d*(b+norm2*eps/a));
                tangent[m] = eps/a*tangent[h];
                for (int i = 0; i < m; i++)
                    if (i != h) tangent[i] = tangent[m]*z[i];
                var unit = new double[m+1];
                unit[m] = 1;
                var wave = Enumerable.Range(1,m+1).Select(i => Math.Sin(i)).ToArray();
                var loads = new[] { ("tangent",unit,tangent), ("wave",original.Multiply(wave),wave) };
                if (dir != null && n == 8 && eps == 0 && (a == 1 || a == 1e-12) && (b == 1 || b == 1e-12))
                {
                    using var dump = File.CreateText(Path.Combine(dir,FormattableString.Invariant($"B-{a}-{b}.csv")));
                    for (int j = 0; j <= m; j++)
                    for (int t = original.ColPtr[j]; t < original.ColPtr[j+1]; t++)
                        dump.WriteLine(FormattableString.Invariant($"{original.RowIdx[t]},{j},{original.Values[t]}"));
                    foreach (double v in loads[1].Item2) dump.WriteLine(FormattableString.Invariant($"-1,-1,{v}"));
                }
                if (memory)
                {
                    if (a == b && (a == 1 || a == 1e-12))
                        MeasureFactors(usage!,original,n,a,eps);
                    continue;
                }
                var baseline = new SparseLuSolver();
                baseline.Factorize(original);
                foreach (int power in new[] {0,-10,-40})
                {
                    var matrix = new CscMatrix(m+1,m+1,original.ColPtr,original.RowIdx,original.Values.ToArray());
                    for (int j = 0; j <= m; j++)
                    {
                        int t = matrix.ColPtr[j+1]-1;
                        Assert.Equal(m,matrix.RowIdx[t]);
                        matrix.Values[t] = Math.ScaleB(matrix.Values[t],power);
                    }
                    long start = GC.GetAllocatedBytesForCurrentThread();
                    var lu = new SparseLuSolver();
                    lu.Factorize(matrix);
                    long bytes = GC.GetAllocatedBytesForCurrentThread()-start;
                    var times = new double[3];
                    for (int j = 0; j < times.Length; j++)
                    {
                        long tick = Stopwatch.GetTimestamp();
                        lu.Factorize(matrix);
                        times[j] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
                    }
                    Array.Sort(times);
                    foreach (var (name,rhs,exact) in loads)
                    {
                        var r = new double[m+1];
                        var w = new double[m+1];
                        var scaled = rhs.ToArray();
                        scaled[m] = Math.ScaleB(rhs[m],power);
                        var x = lu.Solve(scaled);
                        double Error() => x.Select((v,i) => Math.Abs(v-exact[i])).Max()/exact.Max(Math.Abs);
                        double eta = original.BackwardError(rhs,x,r,w), dx = Error();
                        if (dir != null && n == 8 && eps == 0 && power == 0 && name == "wave" &&
                            (a == 1 || a == 1e-12) && (b == 1 || b == 1e-12))
                        {
                            using var solution = File.CreateText(Path.Combine(dir,FormattableString.Invariant($"x-{a}-{b}.csv")));
                            foreach (double value in x) solution.WriteLine(FormattableString.Invariant($"{value}"));
                        }
                        r[m] = Math.ScaleB(r[m],power);
                        lu.SolveInto(r,w);
                        for (int i = 0; i <= m; i++) x[i] += w[i];
                        double eta1 = original.BackwardError(rhs,x,r,w), dx1 = Error();
                        bool retry = !(eta <= 1e-10 || eta1 <= 1e-10);
                        double finalEta = eta <= 1e-10 ? eta : eta1, finalDx = eta <= 1e-10 ? dx : dx1;
                        if (retry)
                        {
                            baseline.SolveInto(rhs,x);
                            finalEta = original.BackwardError(rhs,x,r,w);
                            finalDx = Error();
                        }
                        log?.WriteLine(FormattableString.Invariant(
                            $"{n},{a},{b},{eps},{d},{name},{power},{matrix.Nnz},{lu.FactorEntries},{bytes},{times[1]},{eta},{dx},{eta1},{dx1},{retry},{finalEta},{finalDx}"));
                        if (a == 1 && b == 1)
                        {
                            Assert.InRange(finalEta,0,1e-10);
                            Assert.InRange(finalDx,0,1e-8);
                        }
                    }
                }
            }
        }
    }

    // Отдельный запуск: принудительная сборка мусора исказила бы хронометраж.
    private static void MeasureFactors(TextWriter log, CscMatrix matrix, int n, double a, double eps)
    {
        using var process = Process.GetCurrentProcess();
        foreach (int power in new[] {0,-40})
        {
            for (int j = 0; j < matrix.Cols; j++)
            {
                int t = matrix.ColPtr[j+1]-1;
                matrix.Values[t] = Math.ScaleB(matrix.Values[t],power);
            }
            process.Refresh();
            long peak = process.PeakWorkingSet64;
            long live = GC.GetTotalMemory(true);
            long start = GC.GetAllocatedBytesForCurrentThread();
            var solver = new SparseLuSolver();
            solver.Factorize(matrix);
            long bytes = GC.GetAllocatedBytesForCurrentThread()-start;
            process.Refresh();
            long high = process.PeakWorkingSet64;
            long after = GC.GetTotalMemory(true);
            log.WriteLine(FormattableString.Invariant(
                $"{n},{a},{a},{eps},{power},{solver.FactorEntries},{bytes},{live},{after},{peak},{high}"));
            GC.KeepAlive(solver);
        }
    }

    [Fact]
    public void Degeneration()
    {
        string? dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        using var log = dir == null ? null : File.CreateText(Path.Combine(dir,"stability.csv"));
        log?.WriteLine("n,mode,order,control,eps,power,m,nnz,factors,pivot,growth,eta,dx,eta1,dx1,ms");
        foreach (int n in dir == null ? new[] {6} : [8,16,24])
        foreach (string mode in new[] {"column","chain","slide"})
        {
            var grid = Grid(n,true,false,mode == "slide");
            int m = grid.Rows;
            foreach (string order in new[] {"node","separator"})
            {
                int[] map = Ordering(mode == "slide" ? n+2 : n,order);
                if (mode == "slide")
                {
                    // Сжать номера после удаления закреплённых компонент.
                    var indices = Enumerable.Range(0,map.Length).Where(i => i >= 2*(n+1) || i%2 == 0);
                    var sorted = indices.Select(i => map[i]).ToArray();
                    var ranks = sorted.Order().ToArray();
                    map = sorted.Select(i => Array.BinarySearch(ranks,i)).ToArray();
                }
                Assert.Equal(Enumerable.Range(0,m),map.Order());
                if (mode == "column")
                {
                    var bad = new SparseLuSolver();
                    Assert.Throws<InvalidOperationException>(() => bad.Factorize(Augment(grid,map,mode,0,"miss")));
                    Assert.Throws<InvalidOperationException>(() => bad.InspectFactors());
                }
                var exact = new double[m+1];
                for (int j = 0; j < m; j++) exact[map[j]] = Math.Sin(j+1);
                exact[m] = .5;
                foreach (string control in new[] {"point","dense"})
                foreach (double eps in new[] {1.0,1e-4,1e-8,1e-12,0,-1e-8})
                {
                    var original = Augment(grid,map,mode,eps,control);
                    var rhs = original.Multiply(exact);
                    if (dir != null && n == 8 && order == "node" && eps == 0)
                    {
                        using var dump = File.CreateText(Path.Combine(dir,$"{mode}-{control}.csv"));
                        for (int j = 0; j <= m; j++)
                        for (int t = original.ColPtr[j]; t < original.ColPtr[j+1]; t++)
                            dump.WriteLine(FormattableString.Invariant($"{original.RowIdx[t]},{j},{original.Values[t]}"));
                        foreach (double value in rhs) dump.WriteLine(FormattableString.Invariant($"-1,-1,{value}"));
                    }
                    var lu = new SparseLuSolver();
                    foreach (int power in dir == null ? new[] {0,-10,-40} : [10,0,-10,-20,-40])
                    {
                        var a = new CscMatrix(m+1,m+1,original.ColPtr,original.RowIdx,original.Values.ToArray());
                        var b = rhs.ToArray();
                        b[m] = Math.ScaleB(b[m],power);
                        for (int t = 0; t < a.Nnz; t++)
                            if (a.RowIdx[t] == m) a.Values[t] = Math.ScaleB(a.Values[t],power);
                        lu.Factorize(a);
                        long start = Stopwatch.GetTimestamp();
                        lu.Factorize(a);
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        var (pivot,upper) = lu.InspectFactors();
                        double growth = upper/a.Values.Max(Math.Abs);
                        var x = lu.Solve(b);
                        var r = new double[m+1];
                        var w = new double[m+1];
                        double Error() => x.Select((v,i) => Math.Abs(v-exact[i])).Max();
                        double eta = original.BackwardError(rhs,x,r,w), dx = Error();
                        if (mode == "column" && eps == 0 && control == "point")
                            Assert.Equal(map[m/2],pivot);
                        // Одно уточнение с теми же факторами, невязка в double.
                        r[m] = Math.ScaleB(r[m],power);
                        lu.SolveInto(r,w);
                        for (int i = 0; i <= m; i++) x[i] += w[i];
                        double eta1 = original.BackwardError(rhs,x,r,w), dx1 = Error();
                        log?.WriteLine(FormattableString.Invariant(
                            $"{n},{mode},{order},{control},{eps},{power},{m},{a.Nnz},{lu.FactorEntries},{pivot},{growth},{eta},{dx},{eta1},{dx1},{ms}"));
                        if (power == 0)
                        {
                            Assert.InRange(eta,0,1e-10);
                            Assert.InRange(dx,0,1e-8);
                        }
                        Assert.InRange(eta1,0,1e-10);
                        Assert.InRange(dx1,0,1e-8);
                    }
                }
            }
        }
    }

    [Fact]
    public void BorderSeries()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_STUDY") is not string dir) return;
        using var file = File.CreateText(Path.Combine(dir,"border.csv"));
        file.WriteLine("n,order,mode,threads,run,dof,entries,factors,buildUs,factorMs,solveUs,bytes,eta,dx");
        foreach (int n in new[] {8,16,24,32})
        foreach (string order in new[] {"node","field","separator"})
        {
            if (order == "field" && n > 16) continue;
            var grid = Grid(n,true,false);
            int m = grid.Rows;
            int[] map = Ordering(n,order);
            Assert.Equal(Enumerable.Range(0,m),map.Order());
            var coo = new CooMatrix(m,m);
            for (int j = 0; j < m; j++)
            for (int p = grid.ColPtr[j]; p < grid.ColPtr[j+1]; p++)
                coo.Add(map[grid.RowIdx[p]],map[j],grid.Values[p]);
            var k = coo.ToCsc();
            foreach (string mode in new[] {"K","control","arc","scaled","parallel","smallControl","smallArc"})
            {
                bool bare = mode == "K", parallel = mode == "parallel";
                int dim = bare ? m : m+1, center = map[m/2];
                bool control = mode is "control" or "smallControl";
                double weight = mode == "scaled" ? 1e4 : mode is "smallControl" or "smallArc" ? 1.0/1024 : 1;
                var row = new double[m];
                var exact = new double[dim];
                for (int j = 0; j < m; j++)
                {
                    row[map[j]] = control ? (map[j] == center ? weight : 0) :
                        weight/Math.Sqrt(2*m);
                    exact[map[j]] = Math.Sin(j+1);
                }
                if (!bare) exact[m] = .5;
                int[] ptr = new int[dim+1], rows = new int[k.Nnz+(bare ? 0 : 2*m+1)];
                for (int j = 0; j < m; j++)
                {
                    ptr[j+1] = k.ColPtr[j+1] + (bare ? 0 : j+1);
                    Array.Copy(k.RowIdx,k.ColPtr[j],rows,ptr[j],k.ColPtr[j+1]-k.ColPtr[j]);
                    if (!bare) rows[ptr[j+1]-1] = m;
                }
                ptr[dim] = rows.Length;
                if (!bare) for (int i = 0; i <= m; i++) rows[ptr[m]+i] = i;
                var a = new CscMatrix(dim,dim,ptr,rows,new double[rows.Length]);
                var options = new ParallelOptions { MaxDegreeOfParallelism = 4 };
                Action<int> column = j =>
                {
                    for (int p = k.ColPtr[j]; p < k.ColPtr[j+1]; p++)
                        a.Values[p+(bare ? 0 : j)] = k.Values[p]/30000;
                    if (bare) return;
                    a.Values[ptr[j+1]-1] = row[j];
                    a.Values[ptr[m]+j] = j == center ? -1 : 0;
                };
                void Assemble()
                {
                    if (parallel) Parallel.For(0,m,options,column);
                    else for (int j = 0; j < m; j++) column(j);
                    if (!bare) a.Values[^1] = control ? 0 : weight/Math.Sqrt(2);
                }
                Assemble();
                // Правая часть по исходной нумерации, независимо от сборки каймы.
                var b = new double[dim];
                var f = grid.Multiply(Enumerable.Range(1,m).Select(i => Math.Sin(i)).ToArray());
                for (int i = 0; i < m; i++) b[map[i]] = f[i]/30000;
                if (!bare)
                {
                    b[center] -= .5;
                    b[m] = control ? weight*exact[center] :
                        weight*(exact.Take(m).Sum()/Math.Sqrt(2*m)+.5/Math.Sqrt(2));
                }
                var lu = new SparseLuSolver();
                var x = new double[dim];
                var r = new double[dim];
                var w = new double[dim];
                for (int run = -4; run < 7; run++)
                {
                    long bytes = GC.GetTotalAllocatedBytes(true);
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < 8; i++) Assemble();
                    double build = Stopwatch.GetElapsedTime(start).TotalMicroseconds/8;
                    start = Stopwatch.GetTimestamp();
                    lu.Factorize(a);
                    double factor = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < 8; i++) lu.SolveInto(b,x);
                    double solve = Stopwatch.GetElapsedTime(start).TotalMicroseconds/8;
                    bytes = GC.GetTotalAllocatedBytes(true)-bytes;
                    double error = a.BackwardError(b,x,r,w);
                    double dx = 0;
                    for (int i = 0; i < dim; i++) dx = Math.Max(dx,Math.Abs(x[i]-exact[i]));
                    Assert.InRange(error,0,1e-10);
                    Assert.InRange(dx,0,1e-8);
                    if (run >= 0) file.WriteLine(FormattableString.Invariant(
                        $"{n},{order},{mode},{(parallel ? 4 : 1)},{run},{dim},{a.Nnz},{lu.FactorEntries},{build},{factor},{solve},{bytes},{error},{dx}"));
                }
            }
        }
    }

    [Fact]
    public void SparseSeries()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_SPARSE_BENCH") != "1") return;
        foreach (int n in new[] {8,16,24,32})
        foreach (string mode in new[] {"cold","reuse","field","spdLU","chol1","chol4"})
        {
            bool chol = mode.StartsWith("chol",StringComparison.Ordinal);
            if (mode=="field" && n>16) continue;
            var a = Grid(n,!chol && mode!="spdLU",mode=="field");
            var sn = new SupernodalCholeskySolver {MaxDegreeOfParallelism=mode=="chol4"?4:1};
            var lu = new SparseLuSolver();
            var b = a.Multiply(Enumerable.Range(0,a.Rows).Select(i=>Math.Sin(i+1)).ToArray());
            var x = new double[a.Rows];
            var w = new double[a.Rows];
            var r = new double[a.Rows];
            long start = Stopwatch.GetTimestamp();
            if (chol) sn.AnalyzePattern(a);
            double symbolic = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            for (int run=-5;run<7;run++)
            {
                long bytes = GC.GetTotalAllocatedBytes(true);
                start = Stopwatch.GetTimestamp();
                if (chol) sn.Factorize(a);
                else
                {
                    if (mode=="cold") lu = new();
                    lu.Factorize(a);
                }
                double factor = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                start = Stopwatch.GetTimestamp();
                for (int i=0;i<16;i++)
                    if (chol) sn.SolveInto(b,x,w);
                    else lu.SolveInto(b,x);
                double solve = Stopwatch.GetElapsedTime(start).TotalMicroseconds/16;
                bytes = GC.GetTotalAllocatedBytes(true)-bytes;
                double error = a.BackwardError(b,x,r,w);
                Assert.InRange(error,0,1e-11);
                if (run>=0) output.WriteLine(FormattableString.Invariant(
                    $"sparse {n} {mode} {a.Rows} {a.Nnz} {(chol?sn.Analysis!.StoredL:lu.FactorEntries)} {symbolic:F5} {factor:F5} {solve:F4} {bytes} {error:E4} {Dense.MaxAbs(r):E4}"));
            }
        }
    }

    [Fact]
    public void Refinement()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_PLANE_BENCH") != "1") return;
        foreach (bool project in new[] { false, true })
            foreach (var (n, steps) in new[] { (8,10),(8,20),(8,40),(8,80),(4,40),(16,40),(32,40) })
            {
                var m = PlaneMeshTests.Ring(n,2*n,project);
                foreach (double p in new[] {190.0,198,199.5,200})
                {
                    bool ok = m.Advance(p,p == 190 ? steps : 4,maxCuts:3);
                    var s = m.Stresses;
                    double spread = Math.Abs(s[0].P-s[1].P);
                    output.WriteLine($"grid {project} {n} {steps} {m.Factor} {m.Displacements[0]:F9} {m.Displacements[2*n]:F9} {spread:F5} {m.Attempts.Count-m.Steps} {m.Attempts[^1].Result}");
                    Assert.True(ok);
                }
            }
    }

    [Fact]
    public void ProjectionStudy()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_PROJECTION") is not string directory) return;
        foreach (bool distort in new[] {false,true})
        foreach (int n in new[] {8,16,32})
        {
            using var file = File.CreateText(Path.Combine(directory,$"ring-{n}-{distort}.csv"));
            (double X, double Y)[] nodes = [];
            double[] f = [];
            var mesh = PlaneMeshTests.Ring(n,2*n,true,nu:.499999,distort:distort,
                capture:(xy,load) => (nodes,f) = (xy,load));
            Assert.True(mesh.Advance(60,tolerance:5e-8,maxCuts:0));
            output.WriteLine($"snapshot {n} {distort} {mesh.Solves} {mesh.MaxBackwardError:E4} {mesh.Attempts[^1].Residual:E4}");
            file.WriteLine("x,y,fx,fy,ux,uy,ix,iy");
            for (int i = 0; i < nodes.Length; i++)
            {
                int j = 2*i;
                var u = mesh.Displacements;
                var r = mesh.InternalForces;
                file.WriteLine(FormattableString.Invariant($"{nodes[i].X},{nodes[i].Y},{60*f[j]},{60*f[j+1]},{u[j]},{u[j+1]},{r[j]},{r[j+1]}"));
            }
        }

        var element = new PlaneQ4([(0,0),(2,.1),(1.7,1.4),(-.2,.8)]);
        MeasureElement(element, false, "point False");
        MeasureElement(element, true, "point True");
    }

    private void MeasureElement(PlaneQ4 element, bool project, string label)
    {
        var law = new VonMises(200000,.3,250,0);
        double[] v = [0,0,.005,0,.006,.001,0,0];
        var force = new double[8];
        var k = new double[64];
        var stress = new Stress6[4];
        var state = new VonMisesState[4];
        var trial = new VonMisesState[4];
        foreach (bool tangent in new[] {false,true})
        {
            var times = new double[11];
            for (int run = -10; run < times.Length; run++)
            {
                const int count = 50000;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                    if (element.Evaluate(law,v,state,trial,stress,force,tangent ? k : default,out _,project) != Status.Success)
                        throw new InvalidOperationException();
                double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds/count;
                if (run < 0) continue;
                Assert.Equal(bytes,GC.GetAllocatedBytesForCurrentThread());
                times[run] = ns;
            }
            Array.Sort(times);
            output.WriteLine($"{label} {tangent} {times[5]:F1} [{times[0]:F1},{times[^1]:F1}] {force[0]:G8}");
        }
    }

    [Fact]
    public void Speed()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_PLANE_BENCH") != "1") return;
        MeasureElement(new PlaneQ4([(0,0),(1,0),(1,1),(0,1)]), false, "element");
        foreach (int threads in new[] {1,2,4,Environment.ProcessorCount})
        {
            for (int run = -10; run < 7; run++)
            {
                var m = PlaneMeshTests.Ring(16,32,threads:threads);
                long bytes = GC.GetTotalAllocatedBytes(true);
                long start = Stopwatch.GetTimestamp();
                bool ok = m.Advance(190,19);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes = GC.GetTotalAllocatedBytes(true)-bytes;
                Assert.True(ok);
                if (run < 0) continue;
                output.WriteLine(FormattableString.Invariant($"speed {threads} {ms:F3} {1000*m.AssemblySeconds:F3} {1000*m.SolveSeconds:F3} {1000*m.FactorSeconds:F3} {bytes} {m.Assemblies} {m.Tangents} {m.Solves} {m.LuSolves} {m.Displacements[0]:G12}"));
            }
        }
    }

    [Fact]
    public void CylinderComparison()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_RING") is not string directory) return;
        using var file = File.CreateText(Path.Combine(directory,"ring.csv"));
        file.WriteLine("project,n,nt,mult,p,ua,ub,cuts");
        foreach (bool project in new[] {false,true})
        foreach (var (n,nt,mult) in new[] {(32,64,1),(32,64,2),(32,64,4),(32,64,8),
            (32,32,1),(32,128,1),(16,64,1),(64,64,1),
            (16,64,4),(64,64,4),(32,32,4),(32,128,4)})
        {
            var mesh = PlaneMeshTests.Ring(n,nt,project);
            foreach (double p in new[] {190.0,198,199.5,200})
            {
                Assert.True(mesh.Advance(p,(p==190 ? 40 : 4)*mult,maxCuts:0));
                file.WriteLine(FormattableString.Invariant(
                    $"{project},{n},{nt},{mult},{p},{mesh.Displacements[0]},{mesh.Displacements[2*n]},{mesh.Attempts.Count-mesh.Steps}"));

            }
        }
    }
}
