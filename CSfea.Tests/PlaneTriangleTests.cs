using CSfea.Core;
using CSfea.Materials;

namespace CSfea.Tests;

public class PlaneTriangleTests
{
    static TriangleRule Rule(int p) => p == 2 ? TriangleRule.P2 : TriangleRule.P4;

    [Fact]
    public void ProjectedTracePreservesDeviatorAndUsesFullDruckerPragerTangent()
    {
        var nodes = Rule(4).Nodes.Select(t => (X:t.B/4d,Y:t.C/4d)).ToArray();
        Assert.Throws<NotSupportedException>(() => new PlaneTriangle(Rule(2).Nodes.Select(t => (t.B/2d,t.C/2d)).ToArray(),bBar:true));
        var element = new PlaneTriangle(nodes,composite:true,bBar:true);
        var points = Rule(4).Quadrature(true);
        var law = (IRestartMaterial<DruckerPrager.SubstepState>)new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var zero = new DruckerPrager.SubstepState[points.Length];
        var state = zero.ToArray();
        var stress = new Stress6[points.Length];
        var u = nodes.SelectMany(t => new[]{.0001*Math.Pow(t.X,4)+.0003*t.Y,0d}).ToArray();
        double[] Eval(double[] v, double[] k)
        {
            var f = new double[30];
            Assert.Equal(Status.Success,element.Evaluate(law,v,zero,state,stress,f,k,out _));
            return f;
        }
        var matrix = new double[900];
        var force = Eval(u,matrix);
        double work = 0;
        var moments = new double[6];
        var active = new bool[points.Length];
        element.Redirect(law,state,u,active);
        for (int q = 0; q < points.Length; q++)
        {
            var (x,y,w) = points[q];
            var e = state[q].Total;
            double trace = .0004*x*x*x;
            Assert.Equal(trace,e.Xx-e.Zz,14);
            Assert.Equal(e.Yy,e.Zz,14);
            Assert.Equal(.0003,e.Xy,14);
            Assert.Equal(law.Loading(state[q],e),active[q]);
            for (int j = 0; j < 6; j++) moments[j] += w*(trace-e.Trace)*Rule(2).Shape(j,x,y).N;
            for (int j = 0; j < 4; j++) work += w*stress[q][j]*e[j];
        }
        Assert.Contains(state,a => Math.Abs(a.Total.Zz)>1e-8);
        Assert.All(moments,a => Assert.True(Math.Abs(a)<1e-16));
        Assert.Equal(work,u.Zip(force,(a,b)=>a*b).Sum(),13);
        var direction = Enumerable.Range(1,30).Select(i=>Math.Sin(i)).ToArray();
        const double h = 1e-9;
        var plus = Eval(u.Zip(direction,(a,b)=>a+h*b).ToArray(),[]);
        var minus = Eval(u.Zip(direction,(a,b)=>a-h*b).ToArray(),[]);
        for (int i = 0; i < 30; i++)
            Assert.Equal((plus[i]-minus[i])/(2*h),direction.Select((v,j)=>v*matrix[30*i+j]).Sum(),2);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void InterpolationAndMoments(int p)
    {
        var r = Rule(p);
        var nodes = r.Nodes.Select(n => (x:(double)n.B/p,y:(double)n.C/p)).ToArray();
        for (int i = 0; i < nodes.Length; i++)
        for (int j = 0; j < nodes.Length; j++)
            Assert.Equal(i == j ? 1 : 0,r.Shape(i,nodes[j].x,nodes[j].y).N);
        foreach (var (x,y,w) in r.Points.Concat(r.Quadrature(true)).Append((.17,.33,1d)).Append((.4,.6,1d)))
        {
            Assert.True(w > 0 && x > 0 && y > 0 && x+y <= 1);
            for (int a = 0; a <= p; a++)
            for (int b = 0; b <= p-a; b++)
            {
                double M(double s,double t) => Math.Pow(s,a)*Math.Pow(t,b);
                double v = 0, dx = 0, dy = 0;
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = r.Shape(i,x,y);
                    double f = M(nodes[i].x,nodes[i].y);
                    v += f*n.N;
                    dx += f*n.X;
                    dy += f*n.Y;
                }
                Assert.Equal(M(x,y),v,12);
                Assert.Equal(a*M(x,y)/x,dx,12);
                Assert.Equal(b*M(x,y)/y,dy,12);
            }
        }
        static double F(int n) => n == 0 ? 1 : n*F(n-1);
        foreach (var points in new[]{r.Points,r.Quadrature(true)})
        for (int a = 0; a <= 2*p-2; a++)
        for (int b = 0; b <= 2*p-2-a; b++)
            Assert.Equal(F(a)*F(b)/F(a+b+2),
                points.Sum(q => q.W*Math.Pow(q.X,a)*Math.Pow(q.Y,b)),14);
        for (int i = 0; i <= p; i++)
        {
            Assert.Equal(r.Shape(i,.37,0).N,r.Shape(p-i,.63,0).N,13);
            if (p == 2 && i != 1)
                Assert.Equal(0,r.Points.Sum(q => q.W*r.Shape(i,q.X,q.Y).N),14);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(4,true)]
    public void RankWorkAndTangent(int p, bool bBar = false)
    {
        var r = Rule(p);
        var nodes = r.Nodes.Select(n => (X:(2.0*n.B+.3*n.C)/p,Y:1.5*n.C/p)).ToArray();
        var e = new PlaneTriangle(nodes,bBar:bBar);
        int n = 2*nodes.Length, m = r.Points.Length;
        var k = new double[n*n];
        var law = new VonMises(200000,.3,250,1500);
        var states = new VonMisesState[m];
        var stress = new Stress6[m];
        double[] Eval(double[] v, double[] matrix)
        {
            var f = new double[n];
            Assert.Equal(Status.Success,e.Evaluate(law,v,new VonMisesState[m],states,stress,f,matrix,out _));
            return f;
        }
        Eval(new double[n],k);
        foreach (var v in new[] { nodes.SelectMany(t => new[]{-t.Y,t.X}).ToArray(),
            nodes.SelectMany(_ => new[]{1d,0}).ToArray(),nodes.SelectMany(_ => new[]{0d,1}).ToArray() })
            for (int i = 0; i < n; i++)
                Assert.True(Math.Abs(v.Select((x,j)=>x*k[i*n+j]).Sum()) < 1e-8);
        // Положительность после закрепления A и вертикали B.
        var free = Enumerable.Range(2,n-2).Where(i=>i!=2*p+1).ToArray();
        foreach (int i in free)
        foreach (int j in free.Where(j=>j<=i))
        {
            double a = k[n*i+j];
            foreach (int h in free.Where(h=>h<j)) a -= k[n*i+h]*k[n*j+h];
            if (i == j) Assert.True(a > 1e-4);
            k[n*i+j] = i == j ? Math.Sqrt(a) : a/k[n*j+j];
        }
        var u = nodes.SelectMany(t=>new[]{.003*t.X+.004*t.Y,-.001*t.X-.0005*t.Y}).ToArray();
        var force = Eval(u,k);
        var s = law.Evaluate(new(.003,-.0005,0,.003),default).Stress;
        foreach (var t in stress)
            for (int j = 0; j < 6; j++) Assert.Equal(s[j],t[j],8);
        Assert.Equal(1.5*(.003*s.Xx-.0005*s.Yy+.003*s.Xy),u.Zip(force,(a,b)=>a*b).Sum(),10);
        var d = Enumerable.Range(0,n).Select(i=>Math.Sin(i+1)).ToArray();
        const double h0 = 1e-8;
        var plus = Eval(u.Zip(d,(a,b)=>a+h0*b).ToArray(),[]);
        var minus = Eval(u.Zip(d,(a,b)=>a-h0*b).ToArray(),[]);
        for (int i = 0; i < n; i++)
            Assert.True(Math.Abs((plus[i]-minus[i])/(2*h0)-d.Select((v,j)=>v*k[n*i+j]).Sum()) < .002);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void CurvedEdge(int p)
    {
        var edge = Enumerable.Range(0,p+1).ToArray();
        var nodes = edge.Select(i=>(X:(double)i/p,Y:Math.Pow((double)i/p,2))).ToArray();
        var f = new double[2*nodes.Length];
        PlaneTriangle.AddPressure(nodes,edge,1,f);
        for (int a = 0; a <= p; a++)
        {
            Assert.Equal(-2d/(a+2),edge.Sum(i=>Math.Pow(nodes[i].X,a)*f[2*i]),12);
            Assert.Equal(1d/(a+1),edge.Sum(i=>Math.Pow(nodes[i].X,a)*f[2*i+1]),12);
        }
        Array.Reverse(edge);
        PlaneTriangle.AddPressure(nodes,edge,1,f);
        Assert.All(f,x=>Assert.Equal(0,x,12));
        var folded = Rule(p).Nodes.Select(t=>((double)t.B/p,t.C*(1.0-1.01*t.B/p)/p)).ToArray();
        Assert.Throws<ArgumentException>(()=>new PlaneTriangle(folded));
    }

    // n × nt макроячеек, диагональ от (0,0) к (1,1). Геометрия P1, P2 либо узлы на окружностях.
    static PlaneStrainMesh<T> Ring<T>(IMaterial3D<T> law, int p, int n, int nt, int geometry,
        int threads, out double[] radii, Action<double[]>? capture = null, bool composite = false,
        bool bBar = false) where T : unmanaged
    {
        int stride = 4*n+1;
        var nodes = new (double X,double Y)[stride*(4*nt+1)];
        var bc = new Dictionary<int,double>();
        var cells = new List<int[]>();
        var load = new double[2*nodes.Length];
        (double X,double Y) Polar(int id)
        {
            double a = Math.PI*(id/stride)/(8*nt), r = 100+25.0*(id%stride)/n;
            return (r*Math.Cos(a),r*Math.Sin(a));
        }
        for (int j = 0; j < 4*nt; j += 4)
        for (int i = 0; i < 4*n; i += 4)
        foreach (var (b,c) in new[]{(4,4+4*stride),(4+4*stride,4*stride)})
        {
            int a = j*stride+i;
            foreach (var (_,u,v) in Rule(4).Nodes)
            {
                int id = a+(u*b+v*c)/4;
                if (geometry == 4) nodes[id] = Polar(id);
                else if (geometry == 1)
                {
                    var x = Polar(a);
                    var y = Polar(a+b);
                    var z = Polar(a+c);
                    nodes[id] = (((4-u-v)*x.X+u*y.X+v*z.X)/4,((4-u-v)*x.Y+u*y.Y+v*z.Y)/4);
                }
                else
                {
                    double x = 0, y = 0;
                    for (int k = 0; k < 6; k++)
                    {
                        var (_,l,h) = Rule(2).Nodes[k];
                        var t = Polar(a+(l*b+h*c)/2);
                        double w = Rule(2).Shape(k,u/4d,v/4d).N;
                        x += w*t.X;
                        y += w*t.Y;
                    }
                    nodes[id] = (x,y);
                }
            }
        }
        for (int i = 0; i < stride; i++)
        {
            bc[2*i+1] = 0;
            bc[2*(4*nt*stride+i)] = 0;
        }
        var rs = new List<double>();
        var rule = Rule(p);
        for (int j = 0; j < 4*nt; j += p)
        {
            PlaneTriangle.AddPressure(nodes,Enumerable.Range(0,p+1).Select(k=>(j+p-k)*stride).ToArray(),1,load);
            for (int i = 0; i < 4*n; i += p)
            foreach (var (b,c) in new[]{(1,1+stride),(1+stride,stride)})
            {
                var cell = rule.Nodes.Select(t=>j*stride+i+t.B*b+t.C*c).ToArray();
                cells.Add(cell);
                foreach (var q in rule.Quadrature(composite))
                {
                    double x = 0, y = 0;
                    for (int k = 0; k < cell.Length; k++)
                    {
                        var t = nodes[cell[k]];
                        double w = rule.Shape(k,q.X,q.Y).N;
                        x += w*t.X;
                        y += w*t.Y;
                    }
                    rs.Add(Math.Sqrt(x*x+y*y));
                }
            }
        }
        radii = rs.ToArray();
        capture?.Invoke(load);
        return new(law,nodes,cells.ToArray(),load,bc,threads:threads,compositeTriangles:composite,bBar:bBar);
    }

    [Fact]
    public void BBarMeshRedirectAndRollback()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        Assert.Throws<NotSupportedException>(() => Ring(law,2,1,1,2,1,out _,bBar:true));
        Assert.Throws<NotSupportedException>(() => new PlaneStrainMesh<DruckerPrager.SubstepState>(
            law,[(0,0),(1,0),(1,1),(0,1)],[[0,1,2,3]],new double[8],new Dictionary<int,double>(),bBar:true));

        var mesh = Ring(law,4,2,4,2,1,out _,bBar:true);
        var clean = Ring(law,4,2,4,2,1,out _,bBar:true);
        var replay = Ring(law,4,2,4,2,1,out _,bBar:true);
        var path = mesh.CreatePath(0,false,.004,.55,10);
        var cleanPath = clean.CreatePath(0,false,.004,.55,10);

        // Чисто упругий шаг: проекция следа уже даёт ненулевую Total.Zz.
        var elastic = path.Advance(.5,.5,maxCuts:0);
        Assert.Equal(NewtonStatus.Converged,elastic.Status);
        double f1 = mesh.Factor;
        Assert.Equal(0,elastic.Redirects);
        Assert.Equal(0,elastic.RedirectPeriod);
        Assert.Equal(0,elastic.RedirectChanged);
        Assert.Equal(0,elastic.DirectionError);
        Assert.Contains(mesh.States.ToArray(),s => Math.Abs(s.Total.Zz) > 1e-12);
        Assert.Equal(NewtonStatus.Converged,cleanPath.Advance(.5,.5,maxCuts:0).Status);

        // Выход части точек на поверхность текучести.
        var yielded = path.Advance(.5,.5,maxCuts:2);
        Assert.Equal(NewtonStatus.Converged,yielded.Status);
        double f2 = mesh.Factor;
        Assert.Contains(mesh.States.ToArray(),s => s.Plastic.Trace > 1e-14);
        Assert.Contains(mesh.States.ToArray(),s => s.Plastic.Trace == 0);
        Assert.Equal(NewtonStatus.Converged,cleanPath.Advance(.5,.5,maxCuts:2).Status);

        // Откат на пластическом состоянии с сохранением всех принятых полей.
        var factor = mesh.Factor;
        var steps = mesh.Steps;
        var u = mesh.Displacements.ToArray();
        var states = mesh.States.ToArray();
        var stresses = mesh.Stresses.ToArray();
        var forces = mesh.InternalForces.ToArray();
        var failed = path.Advance(.125,.125,maxCuts:0,maxIterations:1);
        Assert.Equal(NewtonStatus.IterationLimit,failed.Status);
        Assert.Equal(factor,mesh.Factor);
        Assert.Equal(factor,path.Lambda);
        Assert.Equal(steps,mesh.Steps);
        Assert.Equal(u,mesh.Displacements.ToArray());
        Assert.Equal(states,mesh.States.ToArray());
        Assert.Equal(stresses,mesh.Stresses.ToArray());
        Assert.Equal(forces,mesh.InternalForces.ToArray());

        // Повтор сходится через Redirect, совпадает с чистым путём и с Advance(directional:true) на тех же множителях.
        var next = path.Advance(.125,.125,maxCuts:2);
        var cleanNext = cleanPath.Advance(.125,.125,maxCuts:2);
        Assert.Equal(NewtonStatus.Converged,next.Status);
        Assert.Equal(NewtonStatus.Converged,cleanNext.Status);
        Assert.True(next.Redirects >= 1);
        Assert.Equal(0,next.RedirectPeriod);
        Assert.Equal(0,next.RedirectChanged);
        Assert.Equal(0,next.DirectionError);
        Assert.Equal(clean.Factor,mesh.Factor);
        Assert.Equal(clean.Displacements.ToArray(),mesh.Displacements.ToArray());
        Assert.Equal(clean.States.ToArray(),mesh.States.ToArray());
        Assert.Equal(clean.Stresses.ToArray(),mesh.Stresses.ToArray());

        foreach (double f in new[] { f1, f2, mesh.Factor })
            Assert.True(replay.Advance(f,tolerance:1e-10,maxCuts:2,directional:true));
        Assert.InRange(Math.Abs(replay.Displacements[0]-mesh.Displacements[0]),0,1e-11);
        Assert.Contains(replay.States.ToArray(),s => Math.Abs(s.Total.Zz) > 1e-12);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void CompositeFront(int p)
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var mesh = Ring(law,p,4,8,2,4,out var radii,composite:true);
        Assert.Equal(4*8*2*48,mesh.States.Length);
        Assert.Equal(radii.Length,mesh.States.Length);
        Assert.True(mesh.Advance(.55,16,maxCuts:4,directional:true));
        Assert.Equal(.55,mesh.Factor);
        Assert.InRange(Math.Abs(mesh.Displacements[0]/.00371841992532-1),0,.001);
        for (int i = 0; i < radii.Length; i++)
        {
            double trace = mesh.States[i].Plastic.Trace;
            var s = mesh.Stresses[i];
            double f = s.Q+.47*s.P-1;
            Assert.True(f <= 1e-10);
            // На этой сетке точки по обе стороны эталонного фронта из опыта 54
            // разделены зазором. На произвольной сетке такого свойства нет.
            Assert.Equal(radii[i] < 121.639144913,trace > 1e-14);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void RingHistory(int p)
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var mesh = Ring(law,p,3,6,2,1,out var r);
        var clean = Ring(law,p,3,6,2,4,out _);
        Assert.Equal(24*3*6,r.Length);
        Assert.True(mesh.Advance(.45,4));
        var old = mesh.States.ToArray();
        Assert.False(mesh.Advance(.55,maxIterations:1,maxCuts:0));
        Assert.Equal(old,mesh.States.ToArray());
        Assert.True(mesh.Advance(.55,4,retrySecant:true));
        Assert.True(clean.Advance(.45,4));
        Assert.True(clean.Advance(.55,4,retrySecant:true));
        Assert.Equal(clean.Displacements.ToArray(),mesh.Displacements.ToArray());
        Assert.Equal(clean.States.ToArray(),mesh.States.ToArray());
        Assert.InRange(Math.Abs(mesh.Displacements[0]/.00371841992532-1),0,.02);
        Assert.Contains(mesh.States.ToArray(),x=>x.Plastic.Trace>0);
        Assert.Contains(mesh.States.ToArray(),x=>x.Plastic.Trace==0);
    }

    [Fact]
    public void TriangleStudy()
    {
        var dir = Environment.GetEnvironmentVariable("CSFEA_STUDY");
        if (dir == null) return;
        using var log = File.CreateText(Path.Combine(dir,"triangles.csv"));
        log.AutoFlush = true;
        log.WriteLine("p,n,nt,geometry,m,law,target,actual,u,lastPlastic,firstElastic,ms,allocated,live,steps,assemblies,status");
        foreach (var (n,nt,g,m) in new[]{(2,4,2,1),(4,8,2,1),(4,8,1,1),(4,8,4,1),(4,8,2,2),(4,8,2,4),(4,16,2,1),(8,16,2,1)})
        foreach (int p in new[]{2,4})
        {
            void Run<T>(IMaterial3D<T> law,string name,Func<T,double> plastic,
                params (double pressure,int steps)[] path) where T : unmanaged
            {
                long before = GC.GetTotalMemory(true);
                var mesh = Ring(law,p,n,nt,g,4,out var radii);
                long start = System.Diagnostics.Stopwatch.GetTimestamp(), bytes = GC.GetTotalAllocatedBytes(true);
                foreach (var (target,steps) in path)
                {
                    bool ok = mesh.Advance(target,m*steps,maxCuts:4,directional:name == "DP");
                    double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long allocated = GC.GetTotalAllocatedBytes(true)-bytes;
                    long live = GC.GetTotalMemory(true)-before;
                    double last = 0, first = double.PositiveInfinity;
                    for (int i = 0; i < radii.Length; i++)
                        if (plastic(mesh.States[i]) > 1e-14) last = Math.Max(last,radii[i]);
                        else first = Math.Min(first,radii[i]);
                    log.WriteLine(FormattableString.Invariant(
                        $"{p},{n},{nt},{g},{m},{name},{target},{mesh.Factor},{mesh.Displacements[0]},{last},{first},{ms},{allocated},{live},{mesh.Steps},{mesh.Assemblies},{mesh.Attempts[^1].Result}"));
                    if (!ok) break;
                }
            }
            Run(new VonMises(200000,.3,250,0),"Lame",s=>s.EquivalentPlasticStrain,(60,1));
            Run(new VonMises(200000,.4999,250,0),"Bulk",s=>s.EquivalentPlasticStrain,(60,1));
            Run(new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4),"DP",s=>s.Plastic.Trace,(.55,16));
            Run(new VonMises(200000,.3,250,0),"Mises",s=>s.EquivalentPlasticStrain,(190,40),(198,4),(199.5,4),(200,4));
        }
    }

    // Независимое интегрирование всех пар векторных мономов на единичном симплексе.
    [Theory]
    [InlineData(2,3)]
    [InlineData(4,12)]
    public void ExactElasticMatrix(int p, int m)
    {
        var nodes = (from j in Enumerable.Range(0,p+1)
                     from i in Enumerable.Range(0,p+1-j)
                     select (x:(double)i/p,y:(double)j/p)).ToArray();
        int n = 2*nodes.Length;
        var k = new double[n*n];
        // E=5, ν=1/4 дают λ=μ=2.
        Assert.Equal(Status.Success,new PlaneTriangle(nodes).Evaluate(new VonMises(5,.25,1,0),
            new double[n],new VonMisesState[m],new VonMisesState[m],new Stress6[m],new double[n],k,out _));
        static double Fact(int a) => a == 0 ? 1 : a*Fact(a-1);
        var basis = (from a in Enumerable.Range(0,p+1)
                     from b in Enumerable.Range(0,p+1-a)
                     from c in Enumerable.Range(0,2)
                     select (a,b,c)).ToArray();
        foreach (var (a,b,c) in basis)
        foreach (var (d,e,h) in basis)
        {
            double Moment(int x,int y) => x < 0 || y < 0 ? 0 : Fact(x)*Fact(y)/Fact(x+y+2);
            double exact = c == h
                ? (c == 0 ? 6 : 2)*a*d*Moment(a+d-2,b+e)+(c == 0 ? 2 : 6)*b*e*Moment(a+d,b+e-2)
                : 2*(a*e+b*d)*Moment(a+d-1,b+e-1);
            double value = 0;
            for (int i = 0; i < nodes.Length; i++)
            for (int j = 0; j < nodes.Length; j++)
                value += Math.Pow(nodes[i].x,a)*Math.Pow(nodes[i].y,b)*k[n*(2*i+c)+2*j+h]
                    *Math.Pow(nodes[j].x,d)*Math.Pow(nodes[j].y,e);
            Assert.InRange(Math.Abs(value-exact),0,1e-11);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ParallelAssembly(int p)
    {
        var law = new VonMises(200000,.3,250,0);
        // Крупная сетка для включения параллельной сборки по цветам.
        double[] load = [];
        var left = Ring(law,p,8,32,2,1,out _,f=>load=f);
        var right = Ring(law,p,8,32,2,4,out _);
        Assert.True(left.Advance(60));
        Assert.True(right.Advance(60));
        Assert.Equal(left.InternalForces.ToArray(),right.InternalForces.ToArray());
        Assert.Equal(left.Stresses.ToArray(),right.Stresses.ToArray());
        Assert.InRange(Math.Abs(left.Displacements[0]/.0572-1),0,.0001);
        // Проекции равнодействующей давления на каждую ось равны p·a.
        double x = -60*load[2*128*33], y = -60*load[1];
        for (int i = 0; i < 33; i++) x += left.InternalForces[2*(128*33+i)];
        for (int i = 0; i < 33; i++) y += left.InternalForces[2*i+1];
        Assert.Equal(-6000,x,5);
        Assert.Equal(-6000,y,5);
    }

    [Fact]
    public void RedirectDiagnosticsOnDruckerPragerRing()
    {
        var law = new DruckerPrager(30000,.23,.47,.1,1).Subdivide(4);
        var mesh = Ring(law,4,2,4,2,1,out _,composite:true);
        var path = mesh.CreatePath(0,false,.004,.55,10);
        // Первый шаг из нуля чисто упругий: активных точек нет.
        var elastic = path.Advance(.5,.5,maxCuts:0);
        Assert.Equal(NewtonStatus.Converged,elastic.Status);
        Assert.Equal(0,elastic.Redirects);
        Assert.Equal(0,elastic.RedirectPeriod);
        Assert.Equal(0,elastic.RedirectChanged);
        Assert.Equal(0,elastic.DirectionError);
        // После выхода части точек на поверхность текучести следующий шаг требует Redirect.
        var yielded = path.Advance(.5,.5,maxCuts:2);
        Assert.Equal(NewtonStatus.Converged,yielded.Status);
        Assert.Contains(mesh.States.ToArray(),s=>s.Plastic.Trace > 1e-14);
        var next = path.Advance(.125,.125,maxCuts:2);
        Assert.Equal(NewtonStatus.Converged,next.Status);
        Assert.True(next.Redirects >= 1);
        Assert.Equal(0,next.RedirectPeriod);
        Assert.Equal(0,next.RedirectChanged);
        Assert.Equal(0,next.DirectionError);
    }
}
