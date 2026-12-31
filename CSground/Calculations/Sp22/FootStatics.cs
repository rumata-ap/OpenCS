using CSground.Domain;

namespace CSground.Calculations.Sp22;

/// <summary>Равнодействующая в центре подошвы без пассивного отпора. Моменты правые, z вверх, N вниз.</summary>
public sealed record FootStatics(double Vertical, double UpliftForce, double X, double Y,
    double HorizontalX, double HorizontalY, double MomentX, double MomentY,
    double Ex, double Ey, double EffectiveB, double EffectiveL, double Minimum, double Maximum)
{
    internal static FootStatics? Resolve(BearingCase c, BearingLoad row, BearingFoot? foot,
        List<string> gaps, out double? h, out double? v)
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
        bool verticalOnly=h==0 && row.Horizontal==Answer.No && !side;
        if (verticalOnly && row.Mz is not null and not 0) gaps.Add("Twist");
        if (foot==null && (!verticalOnly || c.StaticScheme==Answer.Yes)) gaps.Add("Shape");
        bool scheme=c.Frame!=LoadFrame.Unknown && c.StaticScheme==Answer.Yes &&
            c.OffsetX!=null && c.OffsetY!=null && c.Height>=0 && c.Links!=Inclusion.Separate;
        if (!scheme && (!verticalOnly || foot!=null)) gaps.Add("Scheme");
        if (!scheme || foot==null || h==null || v is not >0 ||
            gaps.Any(g=>g is "CaseData" or "Composition" or "LoadData" or "Side" or "Separate" or
                "Duplicate" or "Undeclared" or "Passive" or "Twist" or "Stage" or "Variant")) return null;

        double b=foot.B, l=foot.L, vertical=v.Value;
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
        double mean=vertical/(b*l);
        double minimum=mean-6*Math.Abs(my)/(l*b*b)-6*Math.Abs(mx)/(b*l*l);
        double maximum=mean+6*Math.Abs(my)/(l*b*b)+6*Math.Abs(mx)/(b*l*l);
        double ex=my/vertical, ey=-mx/vertical;
        double eb=b-2*Math.Abs(ex), el=l-2*Math.Abs(ey);
        if (b<=0 || l<=0 || !double.IsFinite(maximum+Math.Abs(eb)+Math.Abs(el)+h.Value+water+Math.Abs(mz)))
        { gaps.Add("Scheme"); return null; }
        if (minimum<=mean*2e-15)
        { gaps.Add(minimum < -mean*2e-15 ? "Lift" : "Edge"); return null; }
        // Поворот и смена знака реакции могут оставить −0 в ведомости.
        static double Clean(double value) => value==0 ? 0 : value;
        return new(vertical,water,Clean(qx),Clean(qy),Clean(qx+a*tx),Clean(qy+a*ty),
            Clean(mx),Clean(my),Clean(ex),Clean(ey),eb,el,minimum,maximum);
    }
}
