using CSfea.Core;

namespace CSfea.Tests;

public class NewtonRollbackTests
{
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
