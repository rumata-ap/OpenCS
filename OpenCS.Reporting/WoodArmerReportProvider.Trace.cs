using CScore;
using CScore.ShellSimpl;
using static CScore.ShellSimplSolver;

namespace OpenCS.Reporting;

public abstract partial class ShellSimplReportProvider
{
    static string B(double x) => x < 0 ? $"({F(x)})" : F(x);

    void Step(ReportDocument doc, string id, string title, string formula, string numbers,
        string result, string clause = "", bool? pass = null)
    {
        doc.Add(new ReportCalculationStep
        {
            StepId = (Capra ? "cm-" : "wa-") + id, DisplayMath = true, Title = title,
            Reference = clause == "" ? "" : S("Code") + " · " + clause,
            Formula = ReportMathExpression.Latex(formula),
            Substitution = ReportMathExpression.Latex(numbers),
            Result = ReportMathExpression.Plain(result),
            StatusText = pass.HasValue ? Verdict(pass.Value) : null,
            Status = pass switch { true => ReportCalculationStatus.Passed, false => ReportCalculationStatus.Failed,
                _ => ReportCalculationStatus.Informational }
        });
    }

    void Trace(ReportDocument doc, SolveResult d, bool sls, int worst, double[] ratios)
    {
        var p = d.Forces;
        doc.Add(new ReportHeading(1, S("Transform"))).Add(new ReportParagraph(S("Method")));
        Pair(doc, "top", S("Top"), "M", p.Mx, p.My, p.Mxy);
        Pair(doc, "bottom", S("Bottom"), "M", -p.Mx, -p.My, p.Mxy);
        Pair(doc, "membrane", S("Membrane"), "N", p.Nx, p.Ny, p.Nxy);
        if (d.Report is { } a)
        {
            doc.Add(new ReportParagraph(S(sls ? "CandidatesS" : "CandidatesU")));
            doc.Add(new ReportParagraph($"Nx = {string.Join(" / ", a.NxCandidates.Select(F))}    ·    Ny = {string.Join(" / ", a.NyCandidates.Select(F))} {S("N")}"));
        }
        if (d.WaStrips!.Any(r => r.M_des < 0)) doc.Add(new ReportParagraph(S("Relief")));
        if (d.Shear is { } q) Shear(doc, q);
        doc.Add(new ReportPageBreak()).Add(new ReportHeading(1, S("Strips")));
        int position = 0;
        bool previousLong = false;
        foreach (int i in Enumerable.Range(0,4).OrderByDescending(j => ratios[j]))
        {
            var r = d.WaStrips![i];
            bool longStrip = sls && r.Cracked && r.CrackedSection != null && r.Acrc_mm < Unbounded;
            if (position > 0 && (previousLong || longStrip || !sls && position == 2 && d.Report != null && p.Model == StripModel.Formulas))
                doc.Add(new ReportPageBreak());
            previousLong = longStrip;
            position++;
            string id = $"s{i}-";
            doc.Add(new ReportHeading(2, Face(i) + (i == worst ? " · " + S("Worst") : "")));
            StripTrace(doc, id, r, d, sls, ratios[i]);
        }
    }

    void StripTrace(ReportDocument doc, string id, ShellSimplStripResult r, SolveResult d, bool sls, double k)
    {
        var p = d.Forces;
        doc.Add(new ReportParagraph($"N = {F(r.N_des)} {S("N")}   ·   M = {F(r.M_des)} {S("M")}   ·   h₀ = {F(r.H0)}   ·   a′ = {F(r.A_prime)} {Common("LengthUnit")}"))
            .Add(new ReportParagraph($"As = {F(r.As_t*1e4)}   ·   A′s = {F(r.As_c*1e4)} {S("Area")}"));
        if (r.Opposite) doc.Add(new ReportParagraph(S("Opposite") +
            (r.StateMoment is double m ? $" M = {F(m)} {S("M")}" : "")));
        if (r.NoRebar)
            doc.Add(new ReportParagraph($"{S(r.Cracked ? "Bare" : "Plain")} · Mcrc = {F(r.Mcrc)} {S("M")}"));
        else if (r.Model == "ndm")
            doc.Add(new ReportParagraph($"εb = {F(r.EpsB)}   ·   εs = {F(r.EpsS_t)}   ·   ε′s = {F(r.EpsS_c)}   ·   σs = {F(r.Sigma_s_MPa)} {S("MPa")}"));

        if (r.Plane is { } plane)
            Step(doc, id+"plane", S(plane.Ultimate ? "Ultimate" : "Actual"),
                @"\varepsilon_s=\varepsilon_0+\kappa z_s",
                $@"\varepsilon_s={F(plane.Eps0)}+{B(plane.Kappa)}\cdot {B(plane.Z)}",
                $"εs = {F(r.EpsS_t)}", sls ? "8.2.14–8.2.18" : "8.1.30");
        bool combined = sls
            ? Crack(doc, id, r, d.Report, p, k)
            : Strength(doc, id, r, d.Report);
        if (combined || k >= Unbounded) return;
        if (sls)
            Step(doc, id+"limit", S("Width"), @"\eta_a=\frac{a_{crc}}{a_{crc,ult}}",
                $@"\eta_a=\frac{{{F(r.Acrc_mm)}}}{{{F(p.AcrcLimMm)}}}",
                $"{F(r.Acrc_mm)} {(k > 1 ? ">" : "≤")} {F(p.AcrcLimMm)} {S("Mm")} · η = {K(k)}", "8.2.6 (8.118)", k <= 1);
        else if (r.Model == "ndm" && !r.NoRebar)
        {
            if (r.Lambda > 0)
                Step(doc, id+"factor", S("Factor") + " · " + r.Pivot,
                    @"(N_u,M_u)=\lambda(N,M),\quad\eta=1/\lambda",
                    $@"\eta=1/{F(r.Lambda)}", $"η = {K(k)}{Compare(k)}", "8.1.30", k <= 1);
            else doc.Add(new ReportParagraph($"η = {K(k)} · {Verdict(k <= 1)}"));
        }
        else if (r.M_ult > 0)
            Step(doc, id+"limit", S("Strength"), @"\eta=D/M_{ult}", $@"\eta=\frac{{{F(r.Demand)}}}{{{F(r.M_ult)}}}",
                $"{F(r.Demand)} {(k > 1 ? ">" : "≤")} {F(r.M_ult)} {S("M")} · η = {K(k)}", "", k <= 1);
    }

    void Pair(ReportDocument doc, string id, string title, string symbol, double x, double y, double t)
    {
        double u = x + Math.Abs(t), v = y + Math.Abs(t);
        Step(doc, id, title + " · " + symbol, $@"{symbol}_i^*={symbol}_i+|{symbol}_{{xy}}|",
            $@"{symbol}_x^*={F(x)}+|{F(t)}|,\quad {symbol}_y^*={F(y)}+|{F(t)}|",
            $"X = {F(u)}   ·   Y = {F(v)} {S(symbol)}", symbol == "M" ? "8.1.54 (8.100)" : "8.1.57");
        if (u >= 0 && v >= 0) return;
        bool dropX = u < 0;
        double other = dropX ? y : x, denom = Math.Abs(dropX ? x : y);
        if (denom <= 1e-12) return;
        string i = dropX ? "x" : "y", j = dropX ? "y" : "x";
        Step(doc, id+"-reduce", S("Reduce"),
            $@"{symbol}_{i}^d=0,\quad {symbol}_{j}^d=\max(0,{symbol}_{j}+{symbol}_{{xy}}^2/|{symbol}_{i}|)",
            $@"{symbol}_{j}^d=\max(0,{F(other)}+{B(t)}^2/{F(denom)})",
            $"{symbol}{j} = {F(Math.Max(0,other+t*t/denom))} {S(symbol)}");
    }

    bool Strength(ReportDocument doc, string id, ShellSimplStripResult r, WaSnapshot? a)
    {
        if (r.NoRebar || r.Model == "ndm") return false;
        double x = r.Xm, n = r.N_des, m = Math.Abs(r.M_des), z = r.H0-r.A_prime;
        doc.Add(new ReportParagraph($"{S(n < -0.001 ? "Compression" : n > 0.001 ? "Tension" : "Bending")}   ·   x = {F(x)} {Common("LengthUnit")}   ·   ξ = {F(r.Xi)}   ·   ξR = {F(r.Xi_R)}"));
        if (a == null || r.CapacityBranch == null || r.Eta >= Unbounded) return false;
        string result = $"D = {F(r.Demand)} {(r.Eta > 1 ? ">" : "≤")} Mult = {F(r.M_ult)} {S("M")}   ·   η = {F(r.Demand)} / {F(r.M_ult)} = {K(r.Eta)}";
        string branch = r.CapacityBranch;
        if (branch == "symmetric" && a.Rb > 0)
            Step(doc, id+"depth", S("Depth"), @"x_0=R_s A_s/(R_b b)",
                $@"x_0={F(a.Rs)}\cdot {F(r.As_t)}/{F(a.Rb)}",
                $"x₀ = {F(a.Rs*r.As_t/a.Rb)} {Common("LengthUnit")}", "8.1.13");
        if (branch == "block" && r.CompressionAreaUsed is double used && a.Rb > 0)
        {
            double force = Math.Abs(n) <= 0.001 ? 0 : n;
            double initial = (a.Rs*r.As_t-a.Rsc*used-force)/a.Rb;
            Step(doc, id+"depth", S("Depth"), @"x_0=(R_s A_s-R_{sc}A'_s-N)/(R_b b)",
                $@"x_0=({F(a.Rs)}\cdot {F(r.As_t)}-{F(a.Rsc)}\cdot {F(used)}-{B(force)})/{F(a.Rb)}",
                $"x₀ = {F(initial)} {Common("LengthUnit")}   ·   ξR h₀ = {F(r.Xi_R*r.H0)} {Common("LengthUnit")}");
            if (force < 0 && initial/r.H0 > r.Xi_R)
                Step(doc, id+"high", S("Compression"),
                    @"x=\frac{|N|+R_sA_s(1+\xi_R)/(1-\xi_R)-R_{sc}A'_s}{R_b b+2R_s A_s/[h_0(1-\xi_R)]}\le h_0",
                    $@"\frac{{{F(-force)}+{F(a.Rs*r.As_t)}(1+{F(r.Xi_R)})/(1-{F(r.Xi_R)})-{F(a.Rsc*used)}}}{{{F(a.Rb)}+{F(2*a.Rs*r.As_t)}/[{F(r.H0)}(1-{F(r.Xi_R)})]}}",
                    $"x = {F(x)} {Common("LengthUnit")}", "8.1.14");
        }
        if (Math.Abs(n) > 0.001)
        {
            string arm = branch switch
            {
                "central" => "z/2", "opposite" => "z/2-e_0", "short" => "e_0+z/2+a'-x/2",
                "block" when n > 0 => "e_0-z/2", _ => "e_0+z/2"
            };
            double e0 = n < 0 && m < 0.001 ? 0 : m/Math.Abs(n);
            string sub = arm.Replace("e_0", F(e0)).Replace("z", F(z)).Replace("a'", F(r.A_prime)).Replace("x", F(x));
            Step(doc, id+"-ecc", S("Demand"), $@"z=h_0-a',\quad e_0=|M/N|,\quad D=|N|({arm})",
                $@"D={F(Math.Abs(n))}\cdot({sub})", $"D = {F(r.Demand)} {S("M")}", n < 0 ? "8.1.14" : branch == "central" ? "8.1.18" : "8.1.19");
        }
        if (branch == "block" && r.CompressionAreaUsed is double ac)
        {
            if (ac == 0 && r.As_c > 0) doc.Add(new ReportParagraph(S("Excluded")));
            Step(doc, id+"-block", S("Capacity"), @"M_{ult}=R_b b x(h_0-x/2)+R_{sc}A'_s(h_0-a')",
                $@"{F(a.Rb)}\cdot {F(x)}({F(r.H0)}-{F(x)}/2)+{F(a.Rsc)}\cdot {F(ac)}\cdot {F(z)}",
                result, n < -0.001 ? "8.1.14" : n > 0.001 ? "8.1.19" : "8.1.8", r.Eta <= 1);
        }
        else
        {
            double area = branch == "opposite" ? r.As_c : r.As_t;
            string steel = branch == "opposite" ? "A'_s" : "A_s";
            string lever = branch switch { "symmetric" => @"h_0-\min(a',x_0/2)", "short" => "h_0-x/2", _ => "h_0-a'" };
            double depth = branch switch { "symmetric" => r.H0-Math.Min(r.A_prime,a.Rs*area/a.Rb/2),
                "short" => r.H0-x/2, _ => z };
            Step(doc, id+"-steel", S("Capacity"), $@"M_{{ult}}=R_s {steel}({lever})",
                $@"{F(a.Rs)}\cdot {F(area)}\cdot {F(depth)}", result,
                branch == "symmetric" ? "8.1.13 (8.9)" : branch == "central" ? "8.1.18" : "8.1.19", r.Eta <= 1);
        }
        return true;
    }

    bool Crack(ReportDocument doc, string id, ShellSimplStripResult r, WaSnapshot? a, SolveParams p, double k)
    {
        if (r.NoRebar) return false;
        if (a != null && r.Ared is > 0 && r.Wred is double w)
            Step(doc, id+"crc", S("Cracking"), @"M_{crc}=\max(0,R_{bt}\gamma W_{red}-N W_{red}/A_{red})",
                $@"\max(0,{F(a.Rbt)}\cdot {F(r.Gamma)}\cdot {F(w)}-{B(r.N_des)}\cdot {F(w)}/{F(r.Ared.Value)})",
                $"Mcrc = {F(r.Mcrc)} {S("M")}", "8.2.11 (8.121)");
        else doc.Add(new ReportParagraph($"Mcrc = {F(r.Mcrc)} {S("M")}"));
        if (!r.Cracked || r.Sigma_s_MPa <= 0 || r.Acrc_mm >= Unbounded) return false;
        if (a != null && r.CrackedSection is { Inertia: > 0, Area: > 0 } c)
        {
            Step(doc, id+"transfer", S("Demand"), @"M_c=M+N(h/2-y_c)",
                $@"M_c={F(r.M_des)}+{B(r.N_des)}({F(a.H)}/2-{F(c.Yc)})",
                $"Mc = {F(c.Moment)} {S("M")}", "8.2.16");
            Step(doc, id+"stress", S("Stress"),
                @"\sigma_s=\min(R_s,\alpha_{s1}[M_c(h_0-y_c)/I_c+N/A_c])",
                $@"{F(c.Alpha)}\left[\frac{{{B(c.Moment)}({F(r.H0)}-{F(c.Yc)})}}{{{c.Inertia.ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture)}}}+\frac{{{F(r.N_des)}}}{{{F(c.Area)}}}\right]/1000",
                $"σs = {F(r.Sigma_s_MPa)} {S("MPa")}", "8.2.16 (8.134)");
        }
        if (r.HBt is > 0 && r.As_t > 0)
            Step(doc, id+"spacing", S("Spacing"), @"l_{s,0}=0.5 b h_{bt} d_s/A_s",
                $@"l_{{s,0}}=0.5\cdot {F(r.HBt.Value)}\cdot {F(r.Ds*1000)}/{F(r.As_t)}",
                $"{F(Math.Max(100,10000*r.Ds))} ≤ ls = {F(r.Ls_m*1000)} ≤ {F(Math.Min(400,40000*r.Ds))} {S("Mm")}", "8.2.17 (8.136)");
        Step(doc, id+"psi", S("Psi"), @"\psi_s=1-0.8\,\sigma_{s,crc}/\sigma_s",
            $@"\psi_s=1-0.8\cdot {F(r.Sigma_s_crc_MPa)}/{F(r.Sigma_s_MPa)}", $"ψs = {F(r.Psi_s)}", "8.2.18");
        if (a != null)
            Step(doc, id+"width", S("Width"), @"a_{crc}=\varphi_1\varphi_2\varphi_3\psi_s\frac{\sigma_s}{E_s}l_s",
                $@"{F(p.Phi1)}\cdot {F(p.Phi2)}\cdot {F(r.N_des > 0.001 ? 1.2 : 1)}\cdot {F(r.Psi_s)}\cdot\frac{{{F(r.Sigma_s_MPa)}}}{{{F(a.Es/1000)}}}\cdot {F(r.Ls_m*1000)}",
                $"a_crc = {F(r.Acrc_mm)} {(k > 1 ? ">" : "≤")} {F(p.AcrcLimMm)} {S("Mm")}   ·   η = {F(r.Acrc_mm)} / {F(p.AcrcLimMm)} = {K(k)}",
                "8.2.15 (8.128), 8.2.6 (8.118)", k <= 1);
        return a != null;
    }

    void Shear(ReportDocument doc, PlateShearResult q)
    {
        doc.Add(new ReportHeading(1, S("Shear")));
        Step(doc, "q", S("Shear"), @"Q_0=\sqrt{Q_x^2+Q_y^2}",
            $@"Q_0=\sqrt{{{B(q.Qx)}^2+{B(q.Qy)}^2}}", $"Q₀ = {F(q.Q0)} {S("N")}   ·   θ = {F(q.ThetaDeg)}°");
        doc.Add(new ReportParagraph($"Nθ = {F(q.N)} {S("N")}   ·   Mθ = {F(q.M)} {S("M")}   ·   h₀ = {F(q.H0)} {Common("LengthUnit")}   ·   φn = {F(q.PhiN)}"));
        foreach (bool strip in new[] { true, false })
        {
            double cap = strip ? q.QStrip : q.Qb1, eta = strip ? q.EtaStrip : q.EtaConcrete;
            double phi = strip && !q.PhiNToStrip ? 1 : q.PhiN;
            Step(doc, strip ? "q-strip" : "q-b", S(strip ? "QStrip" : "QConcrete"),
                strip ? @"Q_{lim}=0.3 R_b b h_0" + (q.PhiNToStrip ? @"\varphi_n" : "") : @"Q_{b1}=0.5 R_{bt} b h_0\varphi_n",
                $@"{(strip ? "0.3" : "0.5")}\cdot {F(strip ? q.Rb : q.Rbt)}\cdot {F(q.H0)}\cdot {F(phi)}",
                $"{F(q.Q0)} {(eta > 1 ? ">" : "≤")} {F(cap)} {S("N")} · η = {K(eta)}", strip ? "8.1.32 (8.55)" : "8.1.33 (8.60–8.61)", eta <= 1);
        }
        if (q.StirrupsRequired)
        {
            Step(doc, "q-sw", S("Required"), @"q_{sw}=\max((Q_0-Q_{b1})/h_0,0.25R_{bt}b)",
                $@"\max(({F(q.Q0)}-{F(q.Qb1)})/{F(q.H0)},{F(q.QswMin)})",
                $"qsw = {F(q.QswRequired)} {S("QUnit")}", "8.1.33 (8.62)");
            if (q.Rsw > 0)
                Step(doc, "asw", S("Asw"), @"A_{sw}/s_w=q_{sw}/R_{sw}",
                    $@"{F(q.QswRequired)}/{F(q.Rsw)}\cdot 10^4",
                    $"Asw/sw = {F(q.AswPerSw*1e4)} {S("Area")}/{Common("LengthUnit")}", "8.1.33");
        }
    }
}
