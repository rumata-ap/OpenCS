using CSground.Domain;

namespace CSground.Calculations.Sp22;

public sealed record BearingFoot(double B, double L, double Rotation, double? Fl=null,
    int? ContactIge=null, int? ContactType=null, bool SectionError=false,
    bool Incomplete=false, ContactSample? Difference=null, ContactSample? Fallback=null,
    CSground.Interpolation.ContactIssue? Issue=null);

/// <summary>Контрольная вертикаль с установленным ИГЭ сразу под подошвой.</summary>
public sealed record ContactSample(double X, double Y, int Ige, int Type);
public sealed record SlidingCheck(double B, double L, double Rotation, double X, double Y,
    double Vertical, double UpliftForce, double MomentX, double MomentY, double Minimum,
    double GammaC, double GammaN, double Friction, double Passive, double Demand, double Capacity,
    double AlongX, double AlongY, double FinalX, double FinalY, double MinimumPassive, double Margin, double? Utilization, double RequiredPassive, bool Passed);

/// <summary>Плоский сдвиг с отдельной проверкой контакта при мобилизации отпора.</summary>
internal static class Sliding
{
    internal static SlidingCheck? Evaluate(BearingStudy study, BearingStage s, BearingCase c, BearingLoad row,
        BearingFoot? foot, Answer unstable, List<string> gaps, FootStatics? forces, double? h)
    {
        if (h==0 && row.Horizontal==Answer.No && c.Active!=Inclusion.Separate && c.Passive!=Inclusion.Separate)
            return null;
        if (unstable!=Answer.No || c.Combination==Combination.Earthquake) gaps.Add("Scheme");
        double gc=s.Material switch
        {
            BearingMaterial.Sand or BearingMaterial.SoundRock=>1,
            BearingMaterial.SiltySand or BearingMaterial.StableClay or BearingMaterial.WeatheredRock=>.9,
            BearingMaterial.HighlyWeatheredRock=>.8,
            _=>0
        };
        double gn=study.Category switch { 1=>1.10, 2=>1.15, 3=>1.20, _=>0 };
        if (gc==0) gaps.Add("Material");
        if (foot==null || h is not >0 || forces==null || gc==0 || gn==0 || s.Mu is not >=0 ||
            row.Horizontal!=Answer.Yes || gaps.Any(g=>g is "Stage" or "Works" or "Variant" or "Members" or
            "MaterialConflict" or "LayerConflict" or "SectionConflict" or "SectionMixed" or "SectionError" or "Scheme" or "Category" or "Edition" or "Override" or "CaseData" or "Composition" or "LoadData" or
            "Side" or "Separate" or "Duplicate" or "Undeclared" or "Passive" or "Mu")) return null;

        double b=foot.B, l=foot.L, vertical=forces.Vertical, demand=h.Value;
        double mx=forces.MomentX, my=forces.MomentY, minimum=forces.Minimum;
        double p=row.PassiveForce??0;
        double arm=p*(row.PassiveHeight??0);
        double finalX=mx+(row.Direction switch { Motion.PlusY=>arm, Motion.MinusY=>-arm, _=>0 });
        double finalY=my+(row.Direction switch { Motion.PlusX=>-arm, Motion.MinusX=>arm, _=>0 });
        double mean=vertical/(b*l);
        double atP=mean-6*Math.Abs(finalY)/(l*b*b)-6*Math.Abs(finalX)/(b*l*l);
        double worst=Math.Min(minimum,atP);
        if (worst<=mean*2e-15)
        { gaps.Add(worst < -mean*2e-15 ? "Lift" : "Edge"); return null; }
        double friction=s.Mu.Value*vertical;
        double capacity=gc*(friction+p)/gn;
        double margin=capacity-demand;
        double required=Math.Max(0,gn*demand/gc-friction);
        double? utilization=capacity>0 ? demand/capacity : null;
        if (!double.IsFinite(atP+minimum+capacity+demand+required+(utilization??0)))
        { gaps.Add("Scheme"); return null; }
        bool passed=demand<=Math.BitIncrement(capacity);
        return new(b,l,foot.Rotation,forces.X,forces.Y,vertical,forces.UpliftForce,mx,my,minimum,gc,gn,friction,p,demand,capacity,
            forces.HorizontalX/demand,forces.HorizontalY/demand,finalX,finalY,atP,margin,utilization,required,passed);
    }
}
