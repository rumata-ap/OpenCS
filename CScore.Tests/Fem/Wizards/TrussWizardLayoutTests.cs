using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

public class TrussWizardLayoutTests
{
    static TrussWizardParams P(TrussOutline o, TrussLattice l, int n = 6) =>
        new() { Outline = o, Lattice = l, Panels = n, Span = 12, Height = 2, RidgeHeight = 3 };

    [Theory]
    [InlineData(TrussOutline.Parallel, TrussLattice.Diagonal, 6, 14, 25)]
    [InlineData(TrussOutline.Parallel, TrussLattice.TriangularPosts, 6, 14, 25)]
    [InlineData(TrussOutline.Parallel, TrussLattice.Triangular, 6, 7, 11)]
    [InlineData(TrussOutline.Mono, TrussLattice.Diagonal, 5, 12, 21)]
    [InlineData(TrussOutline.Gable, TrussLattice.Diagonal, 6, 14, 25)]
    [InlineData(TrussOutline.Gable, TrussLattice.Triangular, 6, 7, 11)]
    [InlineData(TrussOutline.Triangular, TrussLattice.Diagonal, 6, 12, 21)]
    [InlineData(TrussOutline.Triangular, TrussLattice.TriangularPosts, 6, 12, 21)]
    [InlineData(TrussOutline.Triangular, TrussLattice.Triangular, 6, 7, 11)]
    [InlineData(TrussOutline.Triangular, TrussLattice.Diagonal, 2, 4, 5)]
    public void Counts_StaticallyDeterminate_NoDuplicates(TrussOutline o, TrussLattice l, int n, int nodes, int bars)
    {
        var t = TrussWizard.Layout(P(o, l, n));
        Assert.Equal(nodes, t.Nodes.Count);
        Assert.Equal(bars, t.Bars.Count);
        Assert.Equal(2 * nodes - 3, bars);
        Assert.Equal(bars, t.Bars.Select(b => (Math.Min(b.A, b.B), Math.Max(b.A, b.B))).Distinct().Count());
        Assert.All(t.Bars, b => Assert.NotEqual(b.A, b.B));
    }

    [Fact]
    public void Parallel_Diagonal_NodesAndDiagonalsDescendToMiddle()
    {
        var t = TrussWizard.Layout(P(TrussOutline.Parallel, TrussLattice.Diagonal));
        Assert.Equal(Enumerable.Range(0, 7).Select(j => (2.0 * j, 0.0)), t.Bottom.Select(i => (t.Nodes[i].X, t.Nodes[i].Z)));
        Assert.Equal(Enumerable.Range(0, 7).Select(j => (2.0 * j, 2.0)), t.Top.Select(i => (t.Nodes[i].X, t.Nodes[i].Z)));
        var diagonals = t.Bars.Where(b => b.Kind == TrussBarKind.Web && t.Nodes[b.A].X != t.Nodes[b.B].X).ToList();
        Assert.Equal(6, diagonals.Count);
        // Верхний конец раскоса ближе к опоре, чем нижний.
        foreach (var d in diagonals)
        {
            var (hi, lo) = t.Nodes[d.A].Z > t.Nodes[d.B].Z ? (t.Nodes[d.A], t.Nodes[d.B]) : (t.Nodes[d.B], t.Nodes[d.A]);
            Assert.True(Math.Abs(hi.X - 6) > Math.Abs(lo.X - 6));
        }
    }

    [Fact]
    public void Triangular_EndsShared_HeightsLinear()
    {
        var t = TrussWizard.Layout(P(TrussOutline.Triangular, TrussLattice.Diagonal));
        Assert.Equal(t.Bottom[0], t.Top[0]);
        Assert.Equal(t.Bottom[^1], t.Top[^1]);
        Assert.Equal([0.0, 1, 2, 3, 2, 1, 0], t.Top.Select(i => Math.Round(t.Nodes[i].Z, 9)));
    }

    [Fact]
    public void Warren_BottomEven_TopOdd()
    {
        var t = TrussWizard.Layout(P(TrussOutline.Parallel, TrussLattice.Triangular));
        Assert.Equal([0.0, 4, 8, 12], t.Bottom.Select(i => t.Nodes[i].X));
        Assert.Equal([2.0, 6, 10], t.Top.Select(i => t.Nodes[i].X));
        Assert.DoesNotContain(t.Bars, b => b.Kind == TrussBarKind.Web && t.Nodes[b.A].X == t.Nodes[b.B].X);
    }

    [Fact]
    public void Molodechno_TopChordToSupports_BottomShorter()
    {
        var p = new TrussWizardParams
        {
            Outline = TrussOutline.Gable, Lattice = TrussLattice.Triangular, Supports = TrussChord.Top,
            Span = 18, Panels = 12, Height = 1.04, RidgeHeight = 1.94,
        };
        var t = TrussWizard.Layout(p);
        Assert.Equal([0.0, 3, 6, 9, 12, 15, 18], t.Top.Select(i => t.Nodes[i].X));
        Assert.Equal([1.5, 4.5, 7.5, 10.5, 13.5, 16.5], t.Bottom.Select(i => t.Nodes[i].X));
        Assert.Equal(1.94, t.Nodes[t.Top[3]].Z, 12);                   // узел конька
        Assert.Equal(23, t.Bars.Count);                                // 2·13 − 3
        Assert.Equal((t.Top[0], t.Top[^1]), TrussWizard.SupportNodes(t, p));
    }

    [Fact]
    public void Mono_HeightFromLeftToRight()
    {
        var p = P(TrussOutline.Mono, TrussLattice.Diagonal, 4);
        Assert.Equal([2.0, 2.25, 2.5, 2.75, 3], Enumerable.Range(0, 5).Select(j => TrussWizard.HeightAt(p, j)));
    }

    [Fact]
    public void Targets_AndSupports()
    {
        var p = P(TrussOutline.Parallel, TrussLattice.Diagonal);
        var t = TrussWizard.Layout(p);
        Assert.Equal(7, TrussWizard.NodeTargets(t, TrussChord.Top, "all").Count);
        Assert.Equal([t.Top[2]], TrussWizard.NodeTargets(t, TrussChord.Top, "3"));
        Assert.Empty(TrussWizard.NodeTargets(t, TrussChord.Bottom, "8"));
        Assert.Equal((t.Bottom[0], t.Bottom[^1]), TrussWizard.SupportNodes(t, p));
        p.Supports = TrussChord.Top;
        Assert.Equal((t.Top[0], t.Top[^1]), TrussWizard.SupportNodes(t, p));
        var tags = TrussWizard.BarTags(t);
        Assert.Equal(["BC1", "BC6", "TC1", "W1", "W13"], new[] { 0, 5, 6, 12, 24 }.Select(i => tags[i]));
    }
}
