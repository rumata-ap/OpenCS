using CSground.Calculations.Sp22;
using Xunit;

namespace CSground.Tests;

public class CollapseTests
{
    static readonly CollapseNode[] Profile = [new(0,20,200,"a"),new(2,60,50,"a"),new(6,140,150,"a")];
    static CollapseResult Run(double b=3,double h=15,double? wet=null,double? extra=null,
        CollapseNode[]? nodes=null,double strain=.02,double max=300,double initial=100) =>
        Collapse.Calculate(b,200,h,6,wet,12,extra,nodes??Profile,[new("a",initial,[(0,strain),(max,strain)])]);

    [Fact]
    public void SeparateZonesAndIncompleteTotal()
    {
        var r=Run();
        Assert.Equal(4d/3,r.Rows[0].Bottom,10);
        Assert.Equal(4,r.Rows.First(x=>x.Zone=="g").Top);
        Assert.Equal(1000*.02*4/3*2,r.LoadMm,9);
        Assert.Equal(40,r.FullGravityMm,10);
        Assert.Null(r.TotalMm);
        Assert.False(r.TypeII);
        Assert.Equal(12+r.LoadMm+40+3,Run(extra:3).TotalMm!.Value,9);
    }

    [Theory]
    [InlineData(3,15,2,1)]
    [InlineData(7.5,17.5,1.5,1.125)]
    [InlineData(12,20,1,1.25)]
    public void CoefficientsAndSmallArea(double b,double h,double kp,double kg)
    {
        var r=Run(b,h,h/2);
        Assert.Equal(kp,r.Rows.First().K);
        Assert.Equal(kg,r.Rows.Last().K);
        Assert.Equal(40*kg*Math.Sqrt(.75),r.GravityMm,9);
        Assert.False(r.TypeII);
        Assert.True(Run(b,h,h/10,strain:.03).TypeII);
        Assert.Equal(r.FullGravityMm,Run(b,h,h).GravityMm);
    }

    [Fact]
    public void JoinedZonesUseDifferentPressures()
    {
        var r=Collapse.Calculate(12,200,6,6,null,0,0,Profile,[new("a",40,[(0,0),(200,.04)])]);
        Assert.Equal(.025,r.Rows[0].Strain,10);
        Assert.Equal(.016,r.Rows[1].Strain,10);
        Assert.Equal(50,r.LoadMm,9);
        Assert.Equal(80,r.GravityMm,9);
        Assert.Equal(130,r.TotalMm!.Value,9);
        Assert.Equal(0,Run(strain:.00999).LoadMm);
        Assert.True(Run(strain:.01).LoadMm>0);
    }

    [Fact]
    public void NoExtrapolationOrAmbiguousZones()
    {
        Assert.Equal("SlRange",Assert.Throws<GroundInputException>(()=>Run(max:130)).Message);
        Assert.Equal("SlDepth",Assert.Throws<GroundInputException>(()=>Run(nodes:Profile[..2])).Message);
        Assert.Equal("SlZones",Assert.Throws<GroundInputException>(()=>Run(nodes:
            [new(0,0,90,"a"),new(2,20,140,"a"),new(6,80,90,"a")])).Message);
    }

    [Fact]
    public void SplitAtLayerAndBothLimits()
    {
        var r=Collapse.Calculate(12,600,6,6,null,0,0,
            [new(0,10,600,"a"),new(2,20,120,"b"),new(6,80,110,"b")],
            [new("a",100,[(0,.02),(600,.02)]),new("b",100,[(0,.01),(600,.01)])]);
        Assert.Equal(5,r.Rows.Length);
        Assert.Equal(80,r.LoadMm,9);
        Assert.Equal(0,r.GravityMm);
    }

    [Fact]
    public void ReversedDepthAfterCutoffCannotHideLayer()
    {
        Assert.Equal("SlDepth",Assert.Throws<GroundInputException>(()=>Run(nodes:
            [new(0,20,200,"a"),new(7,160,50,"a"),new(2,60,50,"b"),new(8,180,150,"a")])).Message);
    }

    [Fact]
    public void GravityThresholdWithinLayerIsIndependentOfExtraNode()
    {
        CollapseResult Solve(CollapseNode[] nodes) => Collapse.Calculate(12,80,6,6,null,0,0,nodes,
            [new("a",100,[(0,0),(200,.02)])]);
        CollapseNode a = new(0,20,80,"a"), b = new(4,90,100,"a"), end = new(6,130,140,"a");
        // σzg = 100 на 4,5 м. Средняя εsl на оставшихся 1,5 м равна 0,0115.
        Assert.Equal(17.25,Solve([a,b,end]).GravityMm,9);
        Assert.Equal(17.25,Solve([a,b,new(4.5,100,110,"a"),end]).GravityMm,9);
    }

    [Fact]
    public void CurveKinkAndRangeAtEdge()
    {
        CollapseResult Solve(double max) => Collapse.Calculate(12,200,2,2,null,0,0,
            [new(0,20,200,"a"),new(2,60,100,"a")],
            [new("a",100,[(100,.01),(150,.03),(max,.03)])]);
        Assert.Equal(50,Solve(200).LoadMm,9);
        Assert.Equal("SlRange",Assert.Throws<GroundInputException>(()=>Solve(199)).Message);
    }

    [Fact]
    public void UnderlyingTermsInMillimetres()
    {
        var (weight,extra) = Collapse.Underlying(2,150,180,40,10,20);
        Assert.Equal(9.6,weight,10);
        Assert.Equal(6.4,extra,10);
        Assert.Throws<GroundInputException>(()=>Collapse.Underlying(2,150,180,40,0,20));
        Assert.Throws<GroundInputException>(()=>Collapse.Underlying(2,150,180,40,10,double.NaN));
    }

    [Fact]
    public void SignedDifferenceUsesActualWettingAndRequiresCompleteSum()
    {
        var r = Run(wet:7.5,extra:3);
        Assert.Equal(12-20 + 160d/3-60 + 40*Math.Sqrt(.75)-40 + 3-4,
            Collapse.Difference(r,20,60,40,4),9);
        Assert.Throws<GroundInputException>(()=>Collapse.Difference(Run(),20,60,40,4));
        Assert.Throws<GroundInputException>(()=>Collapse.Difference(r,20,-60,40,4));
    }

    [Theory]
    [InlineData(.1,1.2,1.1)]
    [InlineData(.5,1.2,1.1)]
    [InlineData(.50001,1.1,1)]
    public void SaturationUsesClayAtLeastAtPlasticityBoundary(double il,double g1,double g2)
    {
        double terms = .51*3*18+3.06*36+5.66*12;
        Assert.Equal(g1*g2*terms,Collapse.SaturatedResistance(3,20,12,il,18,36,1,1.5),9);
        Assert.Equal(g1*terms/1.1,Collapse.SaturatedResistance(3,20,12,il,18,36,1.1,null),9);
        Assert.Throws<GroundInputException>(()=>Collapse.SaturatedResistance(3,20,12,il,18,36,1,0));
    }
}
