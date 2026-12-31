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

/// <summary>Приведение согласованной системы сил к центру подошвы. Моменты правые, z вверх, N вниз.</summary>
internal static class Sliding
{
    internal static SlidingCheck? Evaluate(BearingStudy study, BearingStage s, BearingCase c, BearingLoad row,
        BearingFoot? foot, Answer unstable, List<string> gaps, out double? h, out double? v)
    {
        bool reaction=c.Frame is LoadFrame.GlobalReactions or LoadFrame.LocalReactions;
        bool global=c.Frame is LoadFrame.GlobalActions or LoadFrame.GlobalReactions;
        double sign=reaction ? -1 : 1;
        double angle=global ? Math.IEEERemainder(foot?.Rotation??0,360)/180 : 0;
        var (sin,cos)=double.SinCosPi(angle);
        double? x=sign*(row.Qx*cos+row.Qy*sin), y=sign*(row.Qy*cos-row.Qx*sin);
        h=x.HasValue && y.HasValue ? double.Hypot(x.Value,y.Value) : null;
        v=sign*row.N;
        double water=0;
        if (c.Uplift==Inclusion.Separate)
        {
            if (foot==null || row.WaterPressure is not >=0) { gaps.Add("WaterData"); v=null; }
            else water=row.WaterPressure.Value*foot.B*foot.L;
        }
        else if (row.WaterPressure!=null) { gaps.Add("WaterData"); v=null; }
        v-=water;
        var (tx,ty)=row.Direction switch
        {
            Motion.PlusX=>(1,0), Motion.MinusX=>(-1,0),
            Motion.PlusY=>(0,1), Motion.MinusY=>(0,-1), _=>(0,0)
        };
        bool active=c.Active==Inclusion.Separate, passive=c.Passive==Inclusion.Separate;
        bool side=active || passive;
        double a=row.ActiveForce??0, p=row.PassiveForce??0;
        if (side && (string.IsNullOrWhiteSpace(row.SideSource) || tx==0 && ty==0 ||
            Math.Abs((x*ty-y*tx)??0)>2e-15*h || x*tx+y*ty<0 || c.Active==Inclusion.Included))
            gaps.Add("Side");
        // Высота влияет на контакт, но не на горизонтальную равнодействующую для (5.35).
        if (active && row.ActiveHeight is not >=0) gaps.Add("Side");
        if (active ? row.ActiveForce is not >=0 :
            row.ActiveForce!=null || row.ActiveHeight!=null)
        { gaps.Add("Side"); h=null; }
        if (passive ? row.PassiveForce is not >=0 || row.PassiveHeight is not >=0 :
            row.PassiveForce!=null || row.PassiveHeight!=null) gaps.Add("Side");
        if (active)
        {
            if (tx==0 && ty==0 || string.IsNullOrWhiteSpace(row.SideSource) || global && foot==null) h=null;
            else if (h!=null) h=double.Hypot(x!.Value+a*tx,y!.Value+a*ty);
        }
        if (h==0 && row.Horizontal==Answer.No && !side)
        {
            if (row.Mz is not null and not 0) gaps.Add("Twist");
            return null;
        }
        if (foot==null) gaps.Add("Shape");
        if (c.Frame==LoadFrame.Unknown || c.StaticScheme!=Answer.Yes ||
            c.OffsetX==null || c.OffsetY==null || c.Height is not >=0 || unstable!=Answer.No ||
            c.Combination==Combination.Earthquake || c.Links==Inclusion.Separate)
            gaps.Add("Scheme");
        double gc=s.Material switch
        {
            BearingMaterial.Sand or BearingMaterial.SoundRock=>1,
            BearingMaterial.SiltySand or BearingMaterial.StableClay or BearingMaterial.WeatheredRock=>.9,
            BearingMaterial.HighlyWeatheredRock=>.8,
            _=>0
        };
        double gn=study.Category switch { 1=>1.10, 2=>1.15, 3=>1.20, _=>0 };
        if (gc==0) gaps.Add("Material");
        if (foot==null || h is not >0 || v is not >0 || gc==0 || gn==0 || s.Mu is not >=0 ||
            row.Horizontal!=Answer.Yes || gaps.Any(g=>g is "Stage" or "Works" or "Variant" or "Members" or
            "MaterialConflict" or "LayerConflict" or "SectionConflict" or "SectionMixed" or "SectionError" or "Scheme" or "Category" or "Edition" or "Override" or "CaseData" or "Composition" or "LoadData" or
            "Side" or "Separate" or "Duplicate" or "Undeclared" or "Passive" or "Mu")) return null;

        double b=foot.B, l=foot.L, vertical=v.Value, demand=h.Value;
        double qx=x!.Value,qy=y!.Value,dx=c.OffsetX!.Value,dy=c.OffsetY!.Value,z=c.Height!.Value;
        double mx=sign*(row.Mx!.Value*cos+row.My!.Value*sin-dy*row.N!.Value)-z*qy;
        double my=sign*(row.My.Value*cos-row.Mx.Value*sin+dx*row.N.Value)+z*qx;
        double mz=sign*row.Mz!.Value+dx*qy-dy*qx;
        // При повороте слагаемые поперечной силы могут почти полностью сократиться.
        // Оцениваем погрешность по исходным произведениям до вычитания.
        double scaleX=Math.Abs(row.Qx!.Value*cos)+Math.Abs(row.Qy!.Value*sin);
        double scaleY=Math.Abs(row.Qy.Value*cos)+Math.Abs(row.Qx.Value*sin);
        double twistScale=Math.Abs(dx)*scaleY+Math.Abs(dy)*scaleX+Math.Abs(row.Mz.Value);
        if (!double.IsFinite(twistScale) || Math.Abs(mz)>2e-15*twistScale)
        { gaps.Add("Twist"); return null; }

        // Боковые равнодействующие проходят через середины граней, плечи от подошвы.
        mx-=ty*a*(row.ActiveHeight??0);
        my+=tx*a*(row.ActiveHeight??0);
        double finalX=mx+ty*p*(row.PassiveHeight??0);
        double finalY=my-tx*p*(row.PassiveHeight??0);
        double mean=vertical/(b*l);
        double minimum=mean-6*Math.Abs(my)/(l*b*b)-6*Math.Abs(mx)/(b*l*l);
        double atP=mean-6*Math.Abs(finalY)/(l*b*b)-6*Math.Abs(finalX)/(b*l*l);
        double worst=Math.Min(minimum,atP);
        if (worst<=mean*2e-15)
        { gaps.Add(worst < -mean*2e-15 ? "Lift" : "Edge"); return null; }
        double friction=s.Mu.Value*vertical;
        double capacity=gc*(friction+p)/gn;
        double margin=capacity-demand;
        double required=Math.Max(0,gn*demand/gc-friction);
        double? utilization=capacity>0 ? demand/capacity : null;
        if (!double.IsFinite(atP+minimum+capacity+demand+required+(utilization??0)+Math.Abs(mz)))
        { gaps.Add("Scheme"); return null; }
        bool passed=demand<=Math.BitIncrement(capacity);
        return new(b,l,foot.Rotation,qx,qy,vertical,water,mx,my,minimum,gc,gn,friction,p,demand,capacity,
            (qx+a*tx)/demand,(qy+a*ty)/demand,finalX,finalY,atP,margin,utilization,required,passed);
    }
}
