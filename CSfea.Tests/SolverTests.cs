using CSfea.Core;
using CSfea.Sparse;
using CSfea.Sparse.CSparseBackend;

namespace CSfea.Tests;

/// <summary>Кросс-валидация разреженных решателей на реальной FEM-матрице.</summary>
[HarnessChecks]
public class SolverTests
{
    [Fact]
    public void FailedRefactorizationInvalidatesPreviousFactors()
    {
        using var lu = new SparseLuSolver();
        var a = new CscMatrix(2,2,[0,2,4],[0,1,0,1],[0,2,1,3]);
        lu.Factorize(a);
        Assert.Equal(new double[] {1,2}, lu.Solve([2,8]));
        a.Values[2] = 0;
        Assert.Throws<InvalidOperationException>(() => lu.Factorize(a));
        Assert.Throws<InvalidOperationException>(() => lu.Solve([2,8]));
        a.Values[2] = 1;
        lu.Factorize(a);
        Assert.Equal(new double[] {1,2}, lu.Solve([2,8]));
        a.Values[2] = double.NaN;
        Assert.Throws<InvalidOperationException>(() => lu.Factorize(a));
        Assert.Equal(0,lu.FactorEntries);
        // После отказа в первом столбце не должно остаться ложной диагонали.
        a.Values[0] = 100;
        a.Values[1] = double.NaN;
        Assert.Throws<InvalidOperationException>(() => lu.Factorize(a));
        lu.Factorize(new CscMatrix(2,2,[0,1,2],[1,0],[1,1]));
        var x = new double[2];
        double[] b = [2,3];
        var swap = new CscMatrix(2,2,[0,1,2],[1,0],[1,1]);
        lu.SolveInto(b,x);
        Assert.Equal(new double[] {3,2},x);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0;i<100;i++)
        {
            lu.Factorize(swap);
            lu.SolveInto(b,x);
        }
        Assert.Equal(start,GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void IndefiniteCholeskyCannotSolve()
    {
        var a = new CscMatrix(2,2,[0,2,4],[0,1,0,1],[2,1,1,2]);
        var chol = new SupernodalCholeskySolver();
        chol.AnalyzePattern(a);
        chol.Factorize(a);
        Assert.True(chol.LastFactorizationSpd);
        a.Values[3] = -2;
        chol.Factorize(a);
        Assert.False(chol.LastFactorizationSpd);
        Assert.Throws<InvalidOperationException>(() => chol.Solve([1,1]));
        Assert.Equal(new double[] {1,2},SparseLuSolver.SolveOnce(a,[4,-3]));
        a.Values[3] = double.NaN;
        chol.Factorize(a);
        Assert.False(chol.LastFactorizationSpd);
    }

    [Fact]
    public void ReuseWithDifferentPatternsAndPivots()
    {
        using var lu = new SparseLuSolver();
        var random = new Random(217);
        foreach (int n in new[] {5,53,53,53,7})
        {
            var coo = new CooMatrix(n,n);
            int shift = random.Next(n);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                    if (i == (j+shift)%n) coo.Add(i,j,n);
                    else if (random.Next(5) == 0) coo.Add(i,j,random.NextDouble()-.5);
            var a = coo.ToCsc();
            lu.Factorize(a);
            var x = new double[n];
            for (int k = 0; k < 3; k++)
            {
                var exact = Enumerable.Range(0,n).Select(_ => random.NextDouble()).ToArray();
                var b = a.Multiply(exact);
                lu.SolveInto(b,x);
                Assert.InRange(MaxDiff(x,exact),0,1e-13);
                Assert.InRange(a.BackwardError(b,x,new double[n],new double[n]),0,1e-13);
                Assert.Throws<ArgumentException>(() => lu.SolveInto(b,b));
            }
        }
    }

    [Fact]
    public void ComponentwiseErrorDetectsSmallRow()
    {
        var a = new CscMatrix(3,3,[0,1,2,2],[0,1],[1e20,1e-20]);
        var r = new double[3];
        Assert.Equal(1.0/3,a.BackwardError([1e20,1e-20,0],[1,2,0],r,new double[3]),14);
        Assert.Equal(-1e-20,r[1]);
        Assert.Equal(double.PositiveInfinity,a.BackwardError([1,1,0],[1,double.NaN,0],r,new double[3]));
    }

    [Fact]
    public static void RunCrossValidation()
    {
        TestHarness.Section("Решатели: SparseLU vs CSparse vs CG на K пластины");
        int nn = 10;
        double l = 1.0;
        var (nodes, elements, ni) = PlateBuilder.Build(nn, l);
        var mesh = new ShellMesh(nodes, elements, PlateBuilder.Plate(210e9, 0.3, 0.01));
        var fixedDofs = PlateBuilder.ClampedBoundary(mesh, l);

        var f = new double[mesh.NDof];
        f[6 * ni(nn / 2, nn / 2) + 2] = -1.0;

        var k = mesh.AssembleK();
        var reduced = DirichletReducer.Reduce(k, f, fixedDofs, null);
        var kff = reduced.Kff;
        var rhs = reduced.Fmod;

        var xLu = SparseLuSolver.SolveOnce(kff, rhs);
        var xCs = CSparseSolver.SolveOnce(kff, rhs);
        var cg = ConjugateGradient.Solve(kff, rhs, rtol: 1e-12);

        double scale = Math.Max(Dense.MaxAbs(xLu), 1e-30);
        TestHarness.Check("SparseLU ↔ CSparse", MaxDiff(xLu, xCs) / scale < 1e-8,
            $"reldiff={MaxDiff(xLu, xCs) / scale:e2}");
        TestHarness.Check("SparseLU ↔ CG", cg.Converged && MaxDiff(xLu, cg.X) / scale < 1e-6,
            $"reldiff={MaxDiff(xLu, cg.X) / scale:e2}, cg_iter={cg.Iterations}");

        // Невязка прямого решения.
        var resid = Dense.SubV(kff.Multiply(xLu), rhs);
        double residNorm = Dense.Norm(resid) / Math.Max(Dense.Norm(rhs), 1e-30);
        TestHarness.Check("Невязка SparseLU", residNorm < 1e-10, $"||Kx−b||/||b||={residNorm:e2}");
    }

    private static double MaxDiff(double[] a, double[] b)
    {
        double m = 0.0;
        for (int i = 0; i < a.Length; i++) m = Math.Max(m, Math.Abs(a[i] - b[i]));
        return m;
    }
}
