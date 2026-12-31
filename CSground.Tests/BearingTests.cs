using CSground.Domain;
using CSground.Calculations.Sp22;
using Xunit;

namespace CSground.Tests;

public class BearingTests
{
    readonly BearingStudy study = new() { Members = [7], Stages = [new() { Stage = "A" }] };
    BearingLine Row() => Assert.Single(BearingReview.Check(study));

    [Fact]
    public void Water_EquivalentResultantAtOffsetPreservesContactAndFriction()
    {
        var (s, _, c, l) = Example();
        c.OffsetX = .05;
        c.Uplift = Inclusion.Separate;
        l.WaterPressure = 10;
        var separate = Calculate(s).Check!;
        Assert.Equal(40, separate.UpliftForce);
        Assert.Equal(260, separate.Vertical);
        Assert.Equal(70, separate.MomentY);
        Assert.Equal(12.5, separate.Minimum);
        Assert.Equal(104, separate.Friction);

        c.Uplift = Inclusion.Included;
        Assert.Contains("WaterData", Calculate(s).Gaps);
        Assert.Null(Calculate(s).Check);
        l.WaterPressure = null;
        l.N = 260;
        l.My = 2; // При переносе центрального противодавления к точке задания 40 × 0,05.
        Assert.Equal(separate with { UpliftForce = 0 }, Calculate(s).Check);
    }

    [Fact]
    public void RevokingConfirmationNotifiesBoundTables()
    {
        var row=new BearingLoad { Complete=Answer.Yes };
        study.UseException=Answer.Yes;
        Assert.PropertyChanged(row,nameof(row.Complete),()=>row.Complete=Answer.Unknown);
        Assert.PropertyChanged(study,nameof(study.UseException),()=>study.UseException=Answer.Unknown);
    }

    [Theory]
    [InlineData(90, 0, 110)]
    [InlineData(30, 95.26279441628826, 55)]
    [InlineData(-90, 0, -110)]
    public void Rotated_rectangle_axial_offset_has_no_twist(double angle, double qx, double qy)
    {
        var (s,_,c,l)=Example();
        c.Frame=LoadFrame.GlobalActions;
        c.OffsetX=.05;
        l.Qx=qx;
        l.Qy=qy;
        BearingLine Run() => BearingReview.Check(s,(_,_)=>new BearingFoot(2,4,angle)).Single();
        var check=Assert.IsType<SlidingCheck>(Run().Check);
        Assert.Equal(70,check.MomentY,10);
        Assert.Equal(11.25,check.Minimum,10);
        Assert.Equal(110,check.Demand,10);
        l.Mz=1e-8;
        Assert.Contains("Twist",Run().Gaps);
        l.Mz=0;
        c.OffsetY=.001;
        Assert.Contains("Twist",Run().Gaps);
    }

    [Theory]
    [InlineData(2, 4, 90, Motion.PlusX, 300, 110, 30, 10.375, 14.875)]
    [InlineData(4, 2, 180, Motion.MinusY, 400, 130, 15, 19.125, 21.375)]
    public void Rotated_rectangle_global_actions_and_reactions(double b,double length,double angle,
        Motion direction,double n,double q,double passive,double initial,double final)
    {
        var (s,_,c,l)=Example();
        c.Active=c.Passive=c.Uplift=Inclusion.Separate;
        l.SideSource="AP";
        l.Direction=direction;
        l.ActiveForce=10;
        l.PassiveForce=passive;
        l.ActiveHeight=l.PassiveHeight=.4;
        l.WaterPressure=5;
        l.Qx=0;
        foreach (int sign in new[]{1,-1})
        {
            c.Frame=sign==1 ? LoadFrame.GlobalActions : LoadFrame.GlobalReactions;
            l.N=sign*n;
            l.Qy=sign*q;
            var line=BearingReview.Check(s,(_,_)=>new BearingFoot(b,length,angle)).Single();
            var f=Assert.IsType<SlidingCheck>(line.Check);
            Assert.Equal(initial,f.Minimum,10);
            Assert.Equal(final,f.MinimumPassive,10);
            Assert.Equal((q+10)/(n-40),line.Ratio!.Value,10);
            Assert.Equal((.4*(n-40)+passive)/1.15,f.Capacity,10);
            Assert.False(f.Passed);
        }
    }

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
            Frame=LoadFrame.LocalActions,Point="base",Duration="short",Factors="I",Composition="design",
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
        s.Kind=StageKind.Service;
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
        Assert.Equal(Need.Open,diagonal.Sliding);
        Assert.Null(diagonal.Ratio);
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
            Frame=LoadFrame.LocalActions,Point="base",Duration="short",Factors="I",Composition="design",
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
        Assert.Contains("WaterData",Row().Gaps);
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

    [Fact]
    public void Incomplete_force_inventory_cannot_decide_the_angle()
    {
        Strict_boundary(100,Need.Required);
        var l=study.Loads.Single();
        l.Phi=30;
        study.Cases[0].Active=Inclusion.Unknown;
        Assert.Null(Row().Ratio);
        Assert.Contains("5.7.13",Row().Triggers);
        study.Cases[0].Active=Inclusion.Absent;
        study.Cases[0].Passive=Inclusion.Separate;
        Assert.Contains("(5.35)",Row().Triggers);
        l.Qy=null;
        Assert.Contains("5.7.13",Row().Triggers);
    }

    [Fact]
    public void Construction_requires_confirmed_actions_and_sources()
    {
        var s=study.Stages.Single();
        s.BeforeFill=Answer.Yes;
        s.Kind=StageKind.OpenPit;
        study.Cases.Add(new(){ Stage="A", Case="B", Combination=Combination.Basic });
        study.Loads.Add(new(){ Stage="A", Case="B",Member=7,N=300,Qx=0,Qy=0 });
        Assert.Contains("Construction",Row().Gaps);
    }

    [Fact]
    public void Unsourced_override_cannot_cancel_requirement()
    {
        study.Stages.Single().Slope=Answer.Yes;
        study.Overrides.Add(new(){ Stage="A",Member=7,Slope=Answer.No });
        Assert.Contains("5.1.9б",Row().Reasons);
    }

    static (BearingStudy study,BearingStage stage,BearingCase combination,BearingLoad row) Example()
    {
        BearingStage s=new(){Stage="S",Kind=StageKind.Service,Source="R",Material=BearingMaterial.Sand,
            Weak=Answer.No,Unstable=Answer.No,Seismic=Answer.No,Natural=Answer.Yes,Mu=.4,
            Contact="C",Water="W",Interaction="I",Works="G"};
        BearingCase c=new(){Stage="S",Case="B",Combination=Combination.Basic,Source="R",Axes="X",
            Point="top",Duration="short",Factors="I",Composition="design",StaticScheme=Answer.Yes,
            Frame=LoadFrame.LocalActions,OffsetX=0,OffsetY=0,Height=.5,
            FootWeight=Inclusion.Included, SoilWeight=Inclusion.Included,Uplift=Inclusion.Absent,
            Active=Inclusion.Absent, Passive=Inclusion.Absent, Links=Inclusion.Absent};
        BearingLoad l=new(){Stage="S",Member=7,Case="B",N=300,Qx=110,Qy=0,Mx=0,My=0,Mz=0,
            Horizontal=Answer.Yes,Complete=Answer.Yes,Source="R",Phi=30};
        return (new(){Category=2,CategorySource="G",Edition="22",Members=[7],Stages=[s],Cases=[c],Loads=[l]},s,c,l);
    }

    [Fact]
    public void ContactContradictionBlocksFrictionButPreservesSlidingTrigger()
    {
        var (s,stage,_,row)=Example();
        row.Phi=10;
        s.Soils.Add(new(){ Stage="S",Kind=SoilFamily.Clay,Top=0,Bottom=-2 });
        var line=Calculate(s);
        Assert.Contains("LayerConflict",line.Gaps);
        Assert.Null(line.Check);
        Assert.Contains("(5.35)",line.Triggers);
        stage.Material=BearingMaterial.StableClay;
        Assert.NotNull(Calculate(s).Check);
        stage.Material=BearingMaterial.Sand;
        s.Soils[0].Member=8;
        Assert.NotNull(Calculate(s).Check);
    }

    [Fact]
    public void ContactSeparatesDeepRockAndIdentifiesLocalInputRows()
    {
        var (s,_,_,_)=Example();
        s.Soils.Add(new(){ Stage="S",Kind=SoilFamily.Rock,Top=-5,Bottom=-8 });
        var line=Calculate(s);
        Assert.Contains("5.1.9д",line.Reasons);
        Assert.Contains("LayerRange",line.Gaps);
        Assert.NotNull(line.Check);
        s.Soils.Add(new(){ Stage="S",Member=7,Kind=SoilFamily.Organic,Top=0,Bottom=-5 });
        s.Loads.Add(new(){ Stage="S",Member=7,Case="B" });
        var lines=BearingReview.Check(s,(_,_)=>new(2,2,0,0)).ToArray();
        Assert.Equal(new int?[]{0,1},lines.Select(x=>x.LoadRow));
        Assert.All(lines,x=>Assert.Equal(1,x.SoilRows!["LayerConflict"]));
    }

    [Theory]
    [InlineData(1,true)]
    [InlineData(2,true)]
    [InlineData(3,false)]
    [InlineData(4,false)]
    [InlineData(5,true)]
    [InlineData(6,false)]
    public void SectionMismatchBlocksOnlyConflictingMember(int type,bool compatible)
    {
        var (s,_,_,_)=Example();
        var line=BearingReview.Check(s,(_,_)=>new(2,2,0,0,9,type)).Single();
        Assert.Equal(compatible,line.Check!=null);
        Assert.Equal(!compatible,line.Gaps.Contains("SectionConflict"));
        Assert.Equal(type is 1 or 5,line.Gaps.Contains("SectionAmbiguous"));
        Assert.Equal(BearingMaterial.Sand,s.Stages[0].Material);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void MixedUnitsBlockEvenWithSameTableType(int type)
    {
        var (s,stage,_,row)=Example();
        row.Phi=10;
        stage.Material=BearingMaterial.StableClay;
        var foot=new BearingFoot(2,2,0,0,1,type);
        BearingLine Review()=>BearingReview.Check(s,(_,_)=>foot).Single();
        var uniform=Review();
        Assert.Contains("SectionAmbiguous",uniform.Gaps);
        Assert.NotNull(uniform.Check);
        foot=foot with { Difference=new(.5,.2,2,type) };
        var mixed=Review();
        Assert.Contains("SectionMixed",mixed.Gaps);
        Assert.Contains("(5.35)",mixed.Triggers);
        Assert.Null(mixed.Check);
        foot=foot with { ContactIge=null,ContactType=null,Difference=null,Fallback=new(.5,.2,2,2) };
        var incomplete=Review();
        Assert.Contains("SectionUnknown",incomplete.Gaps);
        Assert.Contains("SectionConflict",incomplete.Gaps);
        Assert.Null(incomplete.Check);
    }

    [Fact]
    public void MissingSectionAloneAllowsManualJustificationButFailedContactBlocksSliding()
    {
        var (s,_,_,row)=Example();
        row.Phi=10;
        var foot=new BearingFoot(2,2,0,0,Incomplete:true);
        BearingLine Review()=>BearingReview.Check(s,(_,_)=>foot).Single();
        var unknown=Review();
        Assert.Contains("SectionUnknown",unknown.Gaps);
        Assert.NotNull(unknown.Check);
        foot=foot with { SectionError=true };
        var invalid=Review();
        Assert.Contains("SectionError",invalid.Gaps);
        Assert.Contains("(5.35)",invalid.Triggers);
        Assert.Null(invalid.Check);
    }

    [Theory]
    [InlineData(Answer.No)]
    [InlineData(Answer.Unknown)]
    public void ConsolidationNumbersCannotBeVetoed(Answer slow)
    {
        var (s,a,_,_)=Example();
        a.Significant=a.Slope=a.NearbyPit=a.SlowLayer=a.Rock=a.Reconstruction=a.BeforeFill=Answer.No;
        var t=new BearingSoil { Stage="S",Kind=SoilFamily.Clay,Sr=.85,Cv=1e7,
            Saturated=Answer.Yes,Slow=slow,Top=-2,Bottom=-4 };
        s.Soils.Add(t);
        var r=Calculate(s);
        Assert.Equal(Need.Required,r.Bearing);
        Assert.Contains("5.7.5",r.Reasons);
        Assert.Contains(slow==Answer.No ? "SlowConflict" : "Consolidation",r.Gaps);
        Assert.DoesNotContain("5.7.14",r.Triggers);
        t.Cv=null;
        Assert.Equal(Need.Open,Calculate(s).Bearing);
        t.Cv=1e7+1;
        t.Slow=Answer.No;
        Assert.Equal(Need.Clear,Calculate(s).Bearing);
        t.Slow=Answer.Yes;
        Assert.Equal(Need.Open,Calculate(s).Bearing);
        t.Saturated=Answer.No;
        t.Cv=1e7;
        Assert.Equal(Need.Required,Calculate(s).Bearing);
    }

    [Fact]
    public void UnjustifiedContactAngleCannotClearSliding()
    {
        var (s,a,_,l)=Example();
        l.N=200; l.Qx=60;
        s.Soils.Add(new(){ Stage="S",Top=0,Bottom=-2,Kind=SoilFamily.Other,Phi=15 });
        var r=Calculate(s);
        Assert.Equal(Need.Open,r.Sliding);
        Assert.Null(r.Limit);
        Assert.Contains("PhiConflict",r.Gaps);
        Assert.NotNull(r.Check);
        a.Weak=Answer.Yes;
        Assert.Equal(Need.Required,Calculate(s).Sliding);
        a.Weak=Answer.No;
        l.Phi=15;
        Assert.Contains("(5.35)",Calculate(s).Triggers);
        l.Phi=30;
        l.PhiSource="G1";
        Assert.Null(Calculate(s).EffectivePhi);
        l.PhiReason="RGE";
        Assert.Equal(30,Calculate(s).EffectivePhi);
        Assert.Equal(Need.Clear,Calculate(s).Sliding);
        l.PhiReason="";
        s.Soils[0].Top=-1;
        Assert.Equal(Need.Clear,Calculate(s).Sliding);
    }

    [Fact]
    public void VerticalStaticsWithoutFrictionRetainsEccentricityAndWater()
    {
        var (s,a,c,l)=Example();
        a.Mu=null;
        l.Horizontal=Answer.No;
        l.Qx=0;
        c.OffsetX=.1; c.OffsetY=-.05;
        c.Uplift=Inclusion.Separate;
        l.WaterPressure=15;
        var line=Calculate(s);
        Assert.Null(line.Check);
        var f=Assert.IsType<FootStatics>(line.Statics);
        Assert.Equal(240,f.Vertical);
        Assert.Equal(30,f.MomentY);
        Assert.Equal(15,f.MomentX);
        Assert.Equal(.125,f.Ex);
        Assert.Equal(-.0625,f.Ey);
        Assert.Equal(1.75,f.EffectiveB);
        Assert.Equal(1.875,f.EffectiveL);
        Assert.Equal(26.25,f.Minimum);
        Assert.Equal(93.75,f.Maximum);
        c.Frame=LoadFrame.GlobalActions;
        l.Direction=Motion.MinusY;
        var rotated=Calculate(s,180).Statics!;
        Assert.False(double.IsNegative(rotated.HorizontalY));
        c.StaticScheme=Answer.Unknown;
        Assert.Contains("Scheme",Calculate(s).Gaps);
        Assert.Null(Calculate(s).Statics);
        c.StaticScheme=Answer.Yes;
        c.OffsetX=1;
        Assert.Contains("Lift",Calculate(s).Gaps);
        l.Mz=1;
        Assert.Contains("Twist",Calculate(s).Gaps);
    }

    [Fact]
    public void PassiveResistanceIsExcludedFromBaseStatics()
    {
        var (s,a,c,l)=Example();
        c.Active=c.Passive=Inclusion.Separate;
        l.SideSource="G"; l.Direction=Motion.PlusX;
        l.ActiveForce=10; l.ActiveHeight=.4;
        l.PassiveForce=20; l.PassiveHeight=.3;
        var r=Calculate(s);
        Assert.Equal(120,r.Statics!.HorizontalX);
        Assert.Equal(59,r.Statics.MomentY);
        Assert.Equal(53,r.Check!.FinalY);
        a.Mu=null;
        Assert.Equal(r.Statics,Calculate(s).Statics);
        Assert.Null(Calculate(s).Check);
    }

    static BearingLine Calculate(BearingStudy s,double rotation=0) =>
        BearingReview.Check(s,(_,_)=>new BearingFoot(2,2,rotation,0)).Single();

    [Fact]
    public void Friction_only_rotation_diagonal_and_uplift()
    {
        var (s,_,c,l)=Example();
        var result=Calculate(s);
        Assert.Equal(Need.Clear,result.Sliding);
        var f=Assert.IsType<SlidingCheck>(result.Check);
        Assert.False(f.Passed);
        Assert.Equal(120/1.15,f.Capacity,9);
        Assert.Equal(33.75,f.Minimum,9);
        Assert.Equal(6.5,f.RequiredPassive,9);
        c.Frame=LoadFrame.GlobalReactions;
        l.N=-300;l.Qx=0;l.Qy=-110;
        Assert.Equal(f.Minimum,Calculate(s,90).Check!.Minimum,8);
        c.Frame=LoadFrame.LocalActions;
        l.N=300;l.Qx=l.Qy=80;c.Height=0;
        Assert.Equal(Math.Sqrt(12800),Calculate(s).Check!.Demand,9);
        Assert.False(Calculate(s).Check!.Passed);
        c.Uplift=Inclusion.Separate;l.WaterPressure=10;
        var water=Calculate(s).Check!;
        Assert.Equal(260,water.Vertical);
        c.Uplift=Inclusion.Included;
        Assert.Null(Calculate(s).Check);
        l.WaterPressure=null;l.N=260;
        Assert.Equal(water.Capacity,Calculate(s).Check!.Capacity);
    }

    [Fact]
    public void Equality_and_contact_limits()
    {
        var (s,stage,c,l)=Example();
        stage.Mu=.5;l.N=230;l.Qx=100;
        Assert.True(Calculate(s).Check!.Passed);
        l.Qx=100.01;
        Assert.False(Calculate(s).Check!.Passed);
        l.Qx=100;l.N=300;c.Height=1;
        Assert.Contains("Edge",Calculate(s).Gaps);
        Assert.Null(Calculate(s).Check);
        c.Height=1.1;
        Assert.Contains("Lift",Calculate(s).Gaps);
        c.Height=0;c.OffsetY=.1;
        Assert.Contains("Twist",Calculate(s).Gaps);
        l.Mz=10;
        Assert.Equal(52.5,Calculate(s).Check!.Minimum,8);
        l.N=0;
        Assert.Null(Calculate(s).Check);
    }

    [Theory]
    [InlineData(0,30.75,39.75,150,true)]
    [InlineData(10,20.75,29.75,134,false)]
    public void Side_forces_have_separate_arms(double u,double p0,double p1,double resistance,bool pass)
    {
        var (s,_,c,l)=Example();
        c.Active=c.Passive=c.Uplift=Inclusion.Separate;
        l.SideSource="A/P";l.Direction=Motion.PlusX;
        l.ActiveForce=10;l.PassiveForce=30;l.ActiveHeight=l.PassiveHeight=.4;
        l.WaterPressure=u;
        var line=Calculate(s);
        var f=line.Check!;
        Assert.Equal(120/(300-u*4),line.Ratio!.Value,9);
        Assert.Equal(resistance/1.15,f.Capacity,9);
        Assert.Equal(p0,f.Minimum,9);
        Assert.Equal(p1,f.MinimumPassive,9);
        Assert.Equal(pass,f.Passed);
        Assert.Equal(59,f.MomentY,9);
        Assert.Equal(47,f.FinalY,9);
        if (!pass) Assert.Equal(34,f.RequiredPassive,9);
        l.Qx=-110;
        Assert.Null(Calculate(s).Check);
        l.Direction=Motion.MinusX;
        Assert.Equal(-47,Calculate(s).Check!.FinalY,9);
        l.Qy=.01;
        Assert.Null(Calculate(s).Check);
    }

    [Fact]
    public void Passive_on_right_only_and_both_contact_endpoints()
    {
        var (s,stage,c,l)=Example();
        c.Passive=Inclusion.Separate;l.SideSource="P";l.Direction=Motion.MinusY;
        l.Qx=0;l.Qy=-114;l.PassiveForce=10;l.PassiveHeight=.4;
        Assert.False(Calculate(s).Check!.Passed);
        l.PassiveHeight=16;
        Assert.Contains("Lift",Calculate(s).Gaps);
        l.PassiveHeight=.4;
        stage.Kind=StageKind.OpenPit;
        Assert.Null(Calculate(s).Check);
        stage.Kind=StageKind.Service;
        c.Height=.9;
        Assert.Contains("Lift",Calculate(s).Gaps);
    }

    [Fact]
    public void Missing_arm_keeps_angle_and_contradiction_cannot_grant_a_pass()
    {
        var (s,stage,c,l)=Example();
        c.Active=Inclusion.Separate;
        l.Direction=Motion.PlusX;
        l.ActiveForce=40;
        l.SideSource="A";
        var line=Calculate(s);
        Assert.Contains("(5.35)",line.Triggers);
        Assert.Contains("Side",line.Gaps);
        Assert.Null(line.Check);
        l.ActiveHeight=0;
        l.Phi=null;
        Assert.False(Calculate(s).Check!.Passed);
        stage.Rock=Answer.No;
        stage.Material=BearingMaterial.SoundRock;
        line=Calculate(s);
        Assert.Contains("5.1.9д",line.Reasons);
        Assert.Contains("MaterialConflict",line.Gaps);
        Assert.Null(line.Check);
        stage.Material=BearingMaterial.Sand;
        c.Frame=LoadFrame.Unknown;
        Assert.Null(Calculate(s).Check);
        Assert.Null(Calculate(s).Ratio);
    }

    [Fact]
    public void Method_limits_and_zero_friction()
    {
        var (s,stage,c,l)=Example();
        stage.Mu=0;
        var check=Calculate(s).Check!;
        Assert.False(check.Passed);
        Assert.Null(check.Utilization);
        stage.Material=BearingMaterial.StableClay;
        stage.Mu=.4;
        Assert.Equal(108/1.15,Calculate(s).Check!.Capacity,9);
        stage.Unstable=Answer.Yes;
        Assert.Null(Calculate(s).Check);
        Assert.Contains("5.7.14",Calculate(s).Triggers);
        stage.Unstable=Answer.No;
        c.Combination=Combination.Earthquake;
        Assert.Null(Calculate(s).Check);
        Assert.Contains("6.13",Calculate(s).Triggers);
        c.Combination=Combination.Basic;
        c.Uplift=Inclusion.Separate;
        l.WaterPressure=75;
        Assert.Contains("Compression",Calculate(s).Gaps);
        Assert.Null(Calculate(s).Check);
    }
}
