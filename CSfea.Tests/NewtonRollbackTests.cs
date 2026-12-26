using CSfea.Core;

namespace CSfea.Tests;

public class NewtonRollbackTests
{
    [Fact]
    public void ConvexSearchRejectsEnergyIncrease()
    {
        // s = −Π′, Π выпукла. В нуле касательная 1, поправка Ньютона 1.
        // При α=1 работа уменьшилась по модулю вдвое, но Π(1)−Π(0)=0.4776.
        double[] u = [0], r = [0];
        double Evaluate(bool tangent)
        {
            double x = u[0];
            r[0] = x <= .01 ? 1-x : x < .02 ? .99-149*(x-.01) : -.5;
            return Math.Abs(r[0]);
        }
        var result = NewtonStep.Run(u,[0],new double[1],Evaluate,()=>[1],1e-10,2,
            true,15,(_,_,_)=>{},workResidual:r);
        Assert.Equal(NewtonStatus.IterationLimit,result);
        Assert.Equal(1.0/64,u[0]);
    }

    [Fact]
    public void ConvexSearchCertifiesOvershootAndRestoresFullCandidate()
    {
        double[] u = [0], r = [0];
        int probes = 0;
        double Evaluate(bool tangent)
        {
            if (!tangent) probes++;
            return Math.Abs(r[0] = 1-u[0]-.1*u[0]*u[0]);
        }
        var result = NewtonStep.Run(u,[0],new double[1],Evaluate,()=>[1],1e-10,2,
            true,2,(_,_,_)=>{},workResidual:r);
        Assert.Equal(NewtonStatus.IterationLimit,result);
        Assert.Equal(2,probes);
        Assert.Equal(1,u[0]);
        Assert.Equal(-.1,r[0],14);
    }

    [Fact]
    public void ConvexSearchRejectsNonDescent()
    {
        double[] u = [0], r = [1];
        var result = NewtonStep.Run(u,[0],new double[1],_=>1,()=>[-1],1e-10,2,
            true,15,(_,_,_)=>{},workResidual:r);
        Assert.Equal(NewtonStatus.LinearFailure,result);
        Assert.Equal(0,u[0]);
    }

    // Неверный знак жёсткости намеренно задаёт направление роста невязки.
    private sealed class Probe : SpringModelBase
    {
        public int Commits;
        public int Calls;
        public override double Force(double u) { Calls++; return 1e12*u; }
        public override double Stiffness(double u) => -1e12;
        public override void Commit(double u) => Commits++;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectedSearchNeverCommits(bool structural)
    {
        var (nodes, elements, _) = PlateBuilder.Build(2,1);
        var section = new LinearLaminateResponse(PlateBuilder.Plate(210e9,.3,.01));
        var shells = new ShellMesh(nodes,elements,section);
        var mixed = new StructuralMesh(nodes,elements.Select(e => new StructuralShell(e,section)).ToArray(),null);
        var probe = new Probe();
        int d = 6*4+2;
        var bc = BoundaryConditions.FromArrays(structural ? mixed : shells,
            Enumerable.Range(0,shells.NDof).Where(i => i != d).ToArray()).SpringNonlinear(4,2,probe);
        var f = new double[shells.NDof];
        f[d] = 100;
        var (u,h) = structural ? mixed.SolveNonlinear(f,bc,maxLsSteps:3,corotational:false)
            : shells.SolveNonlinear(f,bc,maxLsSteps:3);
        Assert.Equal(1,h.FirstFailedStep());
        Assert.Single(h);
        Assert.True(probe.Calls >= 4);
        Assert.Equal(0,probe.Commits);
        Assert.All(u,x => Assert.Equal(0,x));
        if (structural) Assert.Equal(0,Assert.Single(mixed.LastNewtonTrace!).Alpha);
    }
}
