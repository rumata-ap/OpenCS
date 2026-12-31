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
}
