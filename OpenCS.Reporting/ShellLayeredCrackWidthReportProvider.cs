using CScore.Fem;
using System.Text.Json;

namespace OpenCS.Reporting;

/// <summary>Проверка раскрытия трещин с общей для слоистых плит трассировкой НДС.</summary>
public sealed class ShellLayeredCrackWidthReportProvider(Func<string,string>? localize = null)
    : ShellLayeredReportProvider(localize)
{
    public override string TaskKind => "shell_layered_sls";
    public override IReadOnlyCollection<string> SupportedKinds => [TaskKind];
}

public partial class ShellLayeredReportProvider
{
    bool Cracks(ReportDocument d, JsonElement e, double? expected)
    {
        double max = Num(e,"AcrcMaxMm"), lim = Num(e,"AcrcLimMm"), u = Num(e,"Utilization");
        bool ok = e.GetProperty("Passed").GetBoolean();
        var strips = e.GetProperty("Strips").EnumerateArray().ToArray();
        int index = e.GetProperty("GoverningIndex").GetInt32();
        if (!e.GetProperty("Converged").GetBoolean() || lim<=1e-12 || max<0 || Math.Abs(u-max/lim)>1e-6 ||
            ok != (u<=1) || expected.HasValue && expected != Math.Round(u,4) ||
            index < -1 || index>=strips.Length) return false;
        int best = -1;
        for (int i=0; i<strips.Length; i++)
        {
            var r=strips[i];
            if (r.GetProperty("Direction").GetString() is not ("x" or "y" or "X" or "Y") ||
                !Has(r,"IsTop") || Num(r,"AcrcMm")<0 || !Has(r,"Mcrc") || !Has(r,"CrackAngleDeg")) return false;
            if (!r.GetProperty("Cracked").GetBoolean()) continue;
            if (best<0 || Num(r,"AcrcMm")>Num(strips[best],"AcrcMm")) best=i;
            if (new[]{"SigmaS","SigmaSCrc","PsiS","LsM","Phi1","Phi2","Phi3"}.Any(k=>!Has(r,k))) return false;
        }
        if (index!=best) return false;
        if (Has(e,"Combination"))
        {
            var c=e.GetProperty("Combination");
            bool one=Has(c,"Acrc1Mm"), two=Has(c,"Acrc2Mm"), three=Has(c,"Acrc3Mm");
            if (!one && !two || three != (one && two) || Math.Abs(max -
                ((one?Num(c,"Acrc1Mm"):0)+(two?Num(c,"Acrc2Mm"):0)-(three?Num(c,"Acrc3Mm"):0)))>1e-6) return false;
        }
        else if (Math.Abs(max-(best<0?0:Num(strips[best],"AcrcMm")))>1e-6) return false;
        d.Add(new ReportHeading(1,Verdict(ok)+" · "+Compare(u)))
            .Add(new ReportKeyValueTable([(L("Verdict"),Verdict(ok)),("a_crc",F(max)+" "+Mm),("a_crc,lim",F(lim)+" "+Mm)],
                L("Parameter"),L("Value")));
        if (index>=0) d.Add(new ReportParagraph(L("Strip")+" · "+Name(strips[index].Deserialize<ShellCrackStripResult>()!)));
        else d.Add(new ReportParagraph(L("NoCrack")));
        return true;
    }

    string Name(ShellCrackStripResult x) => $"{x.LayerName} · {Side(x.IsTop)} · {x.Direction}";

    void Width(ReportDocument d, JsonElement e)
    {
        var strips=e.GetProperty("Strips").Deserialize<ShellCrackStripResult[]>()!;
        double max=Num(e,"AcrcMaxMm"), lim=Num(e,"AcrcLimMm");
        d.Add(new ReportHeading(1,L("Strips"))).Add(new ReportParagraph(L("StripUnits")));
        if (strips.Length>0)
        {
            d.Add(new ReportTable([L("Layer"),L("Face"),"X/Y","M","Mcrc","kcrc","α, °","a, "+Mm],
                strips.Select(x=>(IReadOnlyList<string>)[x.LayerName,Side(x.IsTop),x.Direction,F(x.MDes),F(x.Mcrc),
                    x.Kcrc is double k ? F(k) : "—",F(x.CrackAngleDeg),F(x.AcrcMm)]).ToList()));
            d.Add(new ReportTable([L("Layer"),"σs","σs,crc","ψs","φ1","φ2","φ3","ls"],
                strips.Select(x=>(IReadOnlyList<string>)[Name(x),F(x.SigmaS/1000),F(x.SigmaSCrc/1000),
                    F(x.PsiS),F(x.Phi1),F(x.Phi2),F(x.Phi3),F(x.LsM*1000)]).ToList()));
        }
        int i=e.GetProperty("GoverningIndex").GetInt32();
        if (i>=0 && strips[i] is {} r)
        {
            d.Add(new ReportHeading(2,L("Strip")+" · "+Name(r)));
            if (r.Kcrc is double k)
                Step(d,"mcrc",L("Cracking"),@"M_{crc}=k_{crc}|M|",$@"{F(k)}\cdot {F(Math.Abs(r.MDes))}",
                    $"Mcrc = {F(r.Mcrc)} {L("Moment")} · kcrc = {F(k)} < 1","8.2.14");
            else if (r.Wpl>0)
                Step(d,"mcrc",L("FormulaCrack"),@"M_{crc}=\max(0,R_{bt,ser}W_{pl}-Ne_x)",
                    $@"\max(0,{F(r.Rbt)}\cdot {F(r.Wpl)}-({F(r.NDes)})\cdot {F(r.Ex)})",
                    $"Mcrc = {F(r.Mcrc)} {L("Moment")}","8.2.10 (8.121)");
            if (Has(e,"Trace"))
            {
                var st=CScore.ShellStrainState.FromArray(e.GetProperty("Trace").GetProperty("State").Deserialize<double[]>()!);
                double x=st.EpsX(r.Z)*1000, y=st.EpsY(r.Z)*1000, g=st.GammaXY(r.Z)*1000;
                if (Math.Abs(g)+Math.Abs(x-y)>1e-6)
                    Step(d,"angle",L("Angle")+" · z = "+F(r.Z*1000)+" "+Mm,
                        @"\alpha=90°+\frac{1}{2}\mathrm{atan2}(\gamma_{xy},\varepsilon_x-\varepsilon_y)",
                        $@"90°+0.5\cdot\mathrm{{atan2}}({F(g)},{F(x-y)})",
                        $"α = {F(r.CrackAngleDeg)}° · −90° < α ≤ 90°");
                if (r.Es>0 && r.RsSer>0 && r.SigmaS>0)
                    Step(d,"sigma",L("Sigma"),@"\sigma_s=\min(E_s\varepsilon_s,R_{s,ser})",
                        $@"\min({F(r.Es/1000)}\cdot {F(r.Direction=="x"?x:y)}\cdot 10^{{-3}},{F(r.RsSer/1000)})",
                        F(r.SigmaS/1000)+" "+L("MPa"));
            }
            if (r.SigmaS>1e-3)
                Step(d,"psi",L("Psi"),@"\psi_s=1-0.8\frac{\sigma_{s,crc}}{\sigma_s}",
                    $@"1-0.8\cdot\frac{{{F(r.SigmaSCrc/1000)}}}{{{F(r.SigmaS/1000)}}}",
                    $"ψs = {F(r.PsiS)} · 0.1 ≤ ψs ≤ 1","8.2.18 (8.137)");
            if (r.Hbt>0 && r.Area>0 && r.Diameter>0)
            {
                double ds=r.Diameter*1000;
                Step(d,"spacing",L("Spacing"),@"l_{s,0}=0.5\frac{A_{bt}}{A_s}d_s",
                    $@"0.5\cdot\frac{{{F(r.Hbt*1e6)}}}{{{F(r.Area*1e6)}}}\cdot {F(ds)}",
                    $"ls,0 = {F(0.5*r.Hbt/r.Area*ds)} · {F(Math.Max(10*ds,100))} ≤ ls = {F(r.LsM*1000)} ≤ {F(Math.Min(40*ds,400))} {Mm}","8.2.17 (8.136)");
            }
            if (r.Es>0 && r.SigmaS>0)
                Step(d,"width",L("Strip"),@"a_{crc}=\varphi_1\varphi_2\varphi_3\psi_s\frac{\sigma_s}{E_s}l_s",
                    $@"{F(r.Phi1)}\cdot {F(r.Phi2)}\cdot {F(r.Phi3)}\cdot {F(r.PsiS)}\cdot\frac{{{F(r.SigmaS/1000)}}}{{{F(r.Es/1000)}}}\cdot {F(r.LsM*1000)}",
                    F(r.AcrcMm)+" "+Mm,"8.2.15 (8.128)");
        }
        if (Has(e,"Combination"))
        {
            var c=e.GetProperty("Combination");
            if (Has(c,"Acrc3Mm"))
            {
                d.Add(new ReportParagraph(c.GetProperty("LongSource").GetString()=="share" ?
                    L("Share")+" "+F(100*Num(c,"LtFraction"))+" %" : L("LongRow")));
                d.Add(new ReportParagraph(L("Parts")));
                Step(d,"sum",L("Combination"),"a_{crc}=a_1+a_2-a_3",
                    $"{F(Num(c,"Acrc1Mm"))}+{F(Num(c,"Acrc2Mm"))}-{F(Num(c,"Acrc3Mm"))}",F(max)+" "+Mm,"8.2.7 (8.120)");
            }
            else d.Add(new ReportParagraph((Has(c,"Acrc1Mm")?L("Long"):L("Short"))+" · "+F(max)+" "+Mm));
        }
        Step(d,"sls",L("Verdict"),@"\eta=\frac{a_{crc}}{a_{crc,lim}}",
            $@"\frac{{{F(max)}}}{{{F(lim)}}}",Compare(max/lim),"8.2.6 (8.118)",max<=lim);
    }
}
