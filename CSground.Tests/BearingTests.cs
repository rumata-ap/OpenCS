using CSground.Domain;
using CSground.Calculations.Sp22;
using Xunit;

namespace CSground.Tests;

public class BearingTests
{
    readonly BearingStudy study = new() { Members = [7], Stages = [new() { Stage = "A" }] };
    BearingLine Row() => Assert.Single(BearingReview.Check(study));

    [Fact]
    public void Empty_is_open_and_category_three_survives_gaps()
    {
        Assert.Equal(Need.Open, Row().Bearing);
        Assert.Equal(Need.Open, Row().Sliding);
        study.Category = 3;
        Assert.Equal(Need.Required, Row().Bearing);
        Assert.NotEmpty(Row().Gaps);
        Assert.Equal(Need.Required, Row().Deformation);
    }

    [Theory]
    [InlineData(99.98, Need.Clear)]
    [InlineData(100, Need.Required)]
    [InlineData(100.02, Need.Required)]
    [InlineData(0, Need.Clear)]
    public void Strict_boundary(double h, Need expected)
    {
        var stage = study.Stages[0];
        stage.Source = "S";
        stage.Weak = stage.Unstable = stage.Seismic = Answer.No;
        study.Cases.Add(new() { Stage="A",Case="1",Combination=Combination.Basic,Source="R",Axes="X",
            Point="base",Duration="short",Factors="I",Composition="design",
            FootWeight=Inclusion.Included, SoilWeight=Inclusion.Included, Uplift=Inclusion.Absent,
            Active=Inclusion.Absent, Passive=Inclusion.Absent, Links=Inclusion.Absent });
        study.Loads.Add(new() { Stage="A", Member=7, Case="1", N=200, Qx=h, Qy=0,
            Horizontal=h==0 ? Answer.No : Answer.Yes, Phi=30, Source="I", Complete=Answer.Yes });
        Assert.Equal(expected, Row().Sliding);
        study.Loads[0].Phi = null;
        stage.Weak = Answer.Yes;
        if (h>0) Assert.Equal(Need.Required, Row().Sliding);
    }

    [Fact]
    public void Waiver_requires_structure_evidence_and_all_negative_answers_need_sources()
    {
        study.Category=2;
        study.CategorySource="G";
        study.UseException=study.AllPressures=Answer.Yes;
        study.Basis=ExceptionBasis.Table511;
        var s=study.Stages[0];
        s.Significant=s.Slope=s.NearbyPit=s.SlowLayer=s.Rock=s.Reconstruction=s.BeforeFill=s.Seismic=Answer.No;
        Assert.Equal(Need.Open,Row().Bearing);
        Assert.Equal(Need.Required,Row().Deformation);
        s.Source="A";
        study.Proof="P";
        Assert.Equal(Need.Exception,Row().Deformation);
        Assert.Equal(Need.Clear,Row().Bearing);
        study.Category=3;
        Assert.Equal(Need.Required,Row().Deformation);
        Assert.Equal(Need.Required,Row().Bearing);
    }

    [Fact]
    public void Group_inheritance_conflicts_and_missing_special()
    {
        study.Members.Add(8);
        var s=study.Stages[0];
        s.Slope=Answer.Yes;
        s.Rock=Answer.No;
        s.Special=Answer.Yes;
        study.Overrides.Add(new() { Stage="A",Member=8,Slope=Answer.No,Source="plan" });
        study.Soils.Add(new() { Stage="A",Member=8,Kind=SoilFamily.Rock });
        var rows=BearingReview.Check(study).OrderBy(x=>x.Member).ToArray();
        Assert.Contains("5.1.9б",rows[0].Reasons);
        Assert.DoesNotContain("5.1.9б",rows[1].Reasons);
        Assert.Contains("Conflict",rows[1].Gaps);
        Assert.Contains("5.1.9д",rows[1].Reasons);
        Assert.All(rows,r=>Assert.Contains("SpecialCase",r.Gaps));
    }

    [Fact]
    public void Diagonal_action_missing_and_duplicate_rows_are_independent()
    {
        study.Cases.Add(new() { Stage="A",Case="B",Combination=Combination.Basic });
        study.Loads.Add(new() { Stage="A",Case="Q",Member=7,N=200,Qx=80,Qy=-80,Phi=30,
            Complete=Answer.Yes,Source="I" });
        study.Loads.Add(new() { Stage="A",Case="Q",Member=7,N=-1,Qx=1,Qy=0 });
        var rows=BearingReview.Check(study).ToArray();
        Assert.Contains("Missing",rows.Single(r=>r.Case=="B").Gaps);
        var diagonal=rows.Single(r=>r.H>100);
        Assert.Equal(Need.Required,diagonal.Sliding);
        Assert.Contains("Duplicate",diagonal.Gaps);
        Assert.Contains("Undeclared",diagonal.Gaps);
        Assert.Null(rows.Single(r=>r.H==1).Ratio);
    }

    [Fact]
    public void Seismic_and_unstable_require_even_without_angle()
    {
        study.Stages[0].Unstable=Answer.Yes;
        study.Cases.Add(new() { Stage="A",Case="E",Combination=Combination.Earthquake });
        study.Loads.Add(new() { Stage="A",Case="E",Member=7,Horizontal=Answer.Yes });
        Assert.Contains("5.7.14",Row().Triggers);
        Assert.Contains("6.13",Row().Triggers);
        Assert.Equal(Need.Required,Row().Bearing);
        Assert.Contains("Phi",Row().Gaps);
    }

    [Fact]
    public void Complete_vertical_case_still_requires_capacity_for_category_three()
    {
        study.Category=3;
        study.CategorySource="G1";
        study.Edition="22.13330.2016";
        var s=study.Stages[0];
        s.Kind=StageKind.Service;
        s.Source="Report";
        s.Natural=Answer.Yes;
        s.Water=s.Works=s.Interaction=s.Contact="Report §1";
        s.Significant=s.Slope=s.NearbyPit=s.SlowLayer=s.Rock=s.Reconstruction=s.BeforeFill=
            s.Special=s.Seismic=s.Weak=s.Unstable=Answer.No;
        study.Soils.Add(new() { Stage="A",Kind=SoilFamily.Other,Layer="S",Top=0,Bottom=-8,State="dry",
            Gamma=18,Phi=30,C=0,Bound="min",Source="G1" });
        study.Cases.Add(new() { Stage="A",Case="B",Combination=Combination.Basic,Source="R",Axes="X",
            Point="base",Duration="short",Factors="I",Composition="design",
            FootWeight=Inclusion.Included, SoilWeight=Inclusion.Included, Uplift=Inclusion.Absent,
            Active=Inclusion.Absent, Passive=Inclusion.Absent, Links=Inclusion.Absent });
        study.Loads.Add(new() { Stage="A",Case="B",Member=7,N=300,Qx=0,Qy=0,Mx=0,My=0,Mz=0,
            Horizontal=Answer.No,Complete=Answer.Yes,Source="R" });
        var result=Row();
        Assert.Empty(result.Gaps);
        Assert.Equal(Need.Required,result.Bearing);
        Assert.Equal(Need.Clear,result.Sliding);
        study.Loads[0].Qx=null;
        Assert.Equal(Need.Open,Row().Sliding);
        study.Loads[0].Qx=0;
        study.Cases[0].Uplift=Inclusion.Separate;
        Assert.Equal(Need.Open,Row().Sliding);
        Assert.Contains("Separate",Row().Gaps);
    }

    [Fact]
    public void Slow_layer_and_missing_construction_stage()
    {
        study.Stages[0].BeforeFill = Answer.Yes;
        study.Soils.Add(new() { Stage="A", Kind=SoilFamily.Clay, Sr=.85, Cv=1e7,
            Saturated=Answer.Yes, Slow=Answer.Yes });
        Assert.Contains("5.7.5", Row().Reasons);
        Assert.Contains("Construction", Row().Gaps);
        study.Soils[0].Cv++;
        Assert.DoesNotContain("5.7.5", Row().Reasons);
    }
}
