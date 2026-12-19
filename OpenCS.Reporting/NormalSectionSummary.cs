using System.Text.Json;

namespace OpenCS.Reporting;

/// <summary>Ключевые проверки нормального сечения по сохранённому результату.</summary>
internal sealed class NormalSectionSummary(ReportDocument document, ReportContext context, Func<string, string>? localize)
{
    string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
    static string F(double x) => SectionReportSections.F(x);

    internal static bool HasPlane(string json)
    {
        using var snapshot = JsonDocument.Parse(json);
        var root = snapshot.RootElement;
        return HasNumber("e0") && HasNumber("ky") && HasNumber("kz");
        bool HasNumber(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number;
    }

    internal bool HasError()
    {
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
        {
            document.Add(new ReportWarning(error.GetString()!));
            return true;
        }
        if (context.Result.Status != "error" && root.EnumerateObject().Any()) return false;
        Missing();
        return true;
    }

    bool Ready(bool converged, params string[] fields)
    {
        document.Add(new ReportHeading(1, L("Summary")));
        using var json = JsonDocument.Parse(context.Result.DataJson);
        var root = json.RootElement;
        if (fields.Any(key => !root.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null))
            return Missing();
        if (converged && context.Result.Status is not ("error" or "not_converged")) return true;
        document.Add(new ReportWarning(L("Failed")));
        return false;
    }

    bool Missing()
    {
        document.Add(new ReportWarning(L("Missing")));
        return false;
    }

    void Step(string id, string label, string reference, string formula, string substitution,
        string result, string unit = "", bool? passed = null)
    {
        document.Add(new ReportCalculationStep
        {
            StepId = "normal-" + id, DisplayMath = true, Title = L(label),
            Reference = reference.Length == 0 ? "" : L("Code") + " " + reference,
            Formula = ReportMathExpression.Latex(formula),
            Substitution = ReportMathExpression.Latex(substitution),
            Result = ReportMathExpression.Latex(result),
            Unit = unit.Length == 0 ? "" : L(unit),
            Status = passed switch
            {
                true => ReportCalculationStatus.Passed,
                false => ReportCalculationStatus.Failed,
                null => ReportCalculationStatus.Informational
            },
            StatusText = passed.HasValue ? L(passed.Value ? "Pass" : "Fail") : null
        });
    }

    public void Write(StrainStateReportData d)
    {
        if (!Ready(d.Converged, "converged", "N_target", "N_result", "Mx_target", "Mx_result", "My_target", "My_result")) return;
        if (HasPlane(context.Result.DataJson))
        {
            Step("plane", "Plane", "(8.29)–(8.30)", @"\varepsilon(x,y)=\varepsilon_0+\kappa_y y+\kappa_z x",
                $@"\varepsilon(x,y)={F(d.E0)}+({F(d.Ky)})y+({F(d.Kz)})x",
                $@"\varepsilon(0,0)={F(d.E0)}");
        }
        else Missing();
        Balance("N", d.ResultN, d.TargetN, "(8.28)", "Force");
        Balance("M_x", d.ResultMx, d.TargetMx, "(8.26)", "Moment");
        Balance("M_y", d.ResultMy, d.TargetMy, "(8.27)", "Moment");

        void Balance(string s, double actual, double target, string reference, string unit) =>
            Step(s, "Balance", reference, $@"\Delta {s}={s}^{{int}}-{s}^{{ext}}",
                $@"\Delta {s}={F(actual)}-({F(target)})", $@"\Delta {s}={F(actual-target)}", unit);
    }

    public void Write(LimitForceReportData d)
    {
        if (!Ready(d.Converged, "converged", "factor")) return;
        double f = d.Factor!.Value;
        if (f > 0 && d.Utilization is double u)
        {
            Step("util", "Util", "", @"K=\frac{1}{\lambda}", $@"K=\frac{{1}}{{{F(f)}}}",
                "K=" + F(u));
        }
        Step("reserve", "Capacity", "", @"\lambda\ge 1", $@"\lambda-1={F(f)}-1",
            $@"\lambda-1={F(f-1)}", passed: f >= 1);
    }

    public void SectionTrace(double e0, double ky, double kz, bool cracking)
    {
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        document.Add(new ReportHeading(1, L("PlaneTitle")))
            .Add(new ReportParagraph(L(cracking ? "CrackModel" : "LimitModel")));
        Step("plane", "Plane", "(8.29)–(8.30)", @"\varepsilon_i=\varepsilon_0+\kappa_y y_i+\kappa_z x_i",
            $@"\varepsilon_i={F(e0)}+({F(ky)})y_i+({F(kz)})x_i",
            $@"\varepsilon(0,0)={F(e0)}");
        Step("stress", "Law", "(8.31)–(8.32)", @"\sigma_i=E_i\nu_i\varepsilon_i",
            $@"\sigma_i=E_{{i,sec}}({F(e0)}+({F(ky)})y_i+({F(kz)})x_i)",
            @"E_{i,sec}=E_i\nu_i");
        document.Add(new ReportHeading(1, L("Integral")));
        Row("Mx", "M_x", "y_i", "(8.26)");
        Row("My", "M_y", "x_i", "(8.27)");
        Row("N", "N", "", "(8.28)");

        if (!cracking)
        {
            document.Add(new ReportHeading(1, L("Matrix")));
            Step("matrix", "Coefficient", "(8.42)–(8.47)",
                @"D_{jk}=\sum_i E_{i,sec} A_i q_{ij} q_{ik}",
                @"q_{i1}=y_i,\quad q_{i2}=x_i,\quad q_{i3}=1",
                @"D_{jk}=D_{kj}");
            Step("product", "Product", "(8.39)–(8.41)",
                @"S_j=D_{j1}\kappa_y+D_{j2}\kappa_z+D_{j3}\varepsilon_0",
                $@"S_j=D_{{j1}}({F(ky)})+D_{{j2}}({F(kz)})+D_{{j3}}({F(e0)})",
                @"S_1=M_x,\quad S_2=M_y,\quad S_3=N");
        }

        void Row(string key, string symbol, string arm, string reference)
        {
            string unit = key == "N" ? "Force" : "Moment";
            string formula = $@"{symbol}=\sum_i \sigma_i A_i {arm}";
            if (cracking)
            {
                if (!root.TryGetProperty(key == "N" ? key : key + "_crc", out var v)) return;
                Step("sum-" + key, "Result", reference, formula,
                    $@"{symbol}=\sum_i E_{{i,sec}}\varepsilon_i A_i {arm}", symbol + "=" + F(v.GetDouble()), unit);
            }
            else if (root.TryGetProperty(key + "_result", out var actual) && root.TryGetProperty(key + "_limit", out var limit))
                Step("sum-" + key, "Balance", reference, formula,
                    $@"\Delta {symbol}={F(actual.GetDouble())}-({F(limit.GetDouble())})",
                    $@"\Delta {symbol}={F(actual.GetDouble()-limit.GetDouble())}", unit);
        }
    }

    public void StrainLimits(LimitForceReportData d)
    {
        if (!d.Converged || context.Result.Status == "not_converged") return;
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        document.Add(new ReportHeading(1, L("Criteria")));
        if (root.TryGetProperty("eps_contour_min", out _) && d.EpsCu != 0)
            Check("b", "Concrete", "(8.37)", Math.Max(0, -d.EpsContourMin), Math.Abs(d.EpsCu));
        else Missing();
        if (d.EpsRebarMax is double strain && d.EpsSu is double limit && limit != 0)
            Check("s", "Steel", "(8.38)", Math.Max(0, strain), Math.Abs(limit));

        void Check(string id, string label, string reference, double actual, double allowed)
        {
            string e = $@"|\varepsilon_{{{id},max}}|";
            string max = $@"\varepsilon_{{{id},ult}}";
            Step("strain-" + id, label, reference, $@"{e}\le {max}",
                F(actual) + (actual <= allowed ? @"\le " : ">") + F(allowed),
                $@"{max}-{e}={F(allowed-actual)}", passed: actual <= allowed);
        }
    }

    public void Write(CrackingReportData d)
    {
        if (d.CentralTension)
        {
            if (!Ready(d.NCrc is > 0 && d.AxialConverged != false, "N", "N_crc")) return;
            double n = d.NCrc!.Value;
            Step("axial", "Axial", "(8.117)", @"N\le N_{crc}",
                F(d.N) + (d.N <= n ? @"\le " : ">") + F(n), "N_{crc}=" + F(n), "Force", d.N <= n);
            return;
        }
        if (!Ready(d.Converged, "converged", "Mx_crc", "My_crc", "Mcrc")) return;
        Step("cracking", "Crack", "8.2.14", @"M_{crc}=\sqrt{M_{x,crc}^2+M_{y,crc}^2}",
            $@"\sqrt{{({F(d.MxCrc)})^2+({F(d.MyCrc)})^2}}", "M_{crc}=" + F(d.Mcrc), "Moment");
    }

    public void CrackStrain(CrackingReportData d)
    {
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        if (!snapshot.RootElement.TryGetProperty("eps_max_tension", out _) || d.EpsTensionLimit <= 0)
        {
            Missing();
            return;
        }
        Step("tension", "TensionLimit", "8.2.14", @"\varepsilon_{bt,max}=\varepsilon_{bt,ult}",
            $@"\Delta\varepsilon={F(d.EpsMaxTension)}-({F(d.EpsTensionLimit)})",
            $@"\Delta\varepsilon={F(d.EpsMaxTension-d.EpsTensionLimit)}");
    }

    public bool Write(CrackWidthReportData d)
    {
        if (!d.Cracked)
        {
            if (d.CentralTension)
            {
                if (!Ready(d.NCrc is > 0, "cracked", "N_crc", "N")) return false;
                if (d.N > d.NCrc) return Missing();
            }
            else
            {
                if (!Ready(d.CrcConverged, "cracked", "crc_converged", "Mx_total", "My_total", "Mcrc")) return false;
                double m = Math.Sqrt(d.MxTotal * d.MxTotal + d.MyTotal * d.MyTotal);
                // Mcrc записан с округлением до 0,0001 кН·м.
                if (m > d.Mcrc + 0.00005)
                {
                    document.Add(new ReportWarning($"M = {F(m)} > Mcrc = {F(d.Mcrc)} {L("Moment")}. " + L("Conflict")));
                    return false;
                }
            }
            document.Add(new ReportParagraph(L("NoCracks")));
            return true;
        }
        if (!Ready(d.PlaneConverged, "plane_converged", "acrc_long", "acrc_short",
            "acrc_ult_long", "acrc_ult_short", "passed_long", "passed_short")) return false;
        Width("Long", d.AcrcLong, d.AcrcUltLong, d.PassedLong);
        if (d.TotalConverged == false)
        {
            document.Add(new ReportWarning(L("TotalFailed")));
            return false;
        }
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        if (new[] { "acrc1", "acrc2", "acrc3" }.All(key =>
            snapshot.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number))
            Step("sum", "Short", "(8.120)", @"a_{crc}=a_{crc,1}+a_{crc,2}-a_{crc,3}",
                $"{F(d.Acrc1)}+{F(d.Acrc2)}-{F(d.Acrc3)}", "a_{crc}=" + F(d.AcrcShort), "Width");
        Width("Short", d.AcrcShort, d.AcrcUltShort, d.PassedShort);
        return true;

        void Width(string id, double a, double limit, bool passed) =>
            Step(id, id, "(8.118)", @"a_{crc}\le a_{crc,ult}",
                F(a) + (a <= limit ? @"\le " : ">") + F(limit),
                "a_{crc,ult}-a_{crc}=" + F(limit-a), "Width", passed);
    }

    public void WidthTrace(CrackWidthReportData d)
    {
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        bool Has(params string[] fields) => fields.All(key =>
            snapshot.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number);
        if (d.AsTens > 0 && d.DsEq > 0 && Has("Abt", "ls"))
        {
            double raw = 0.5 * d.Abt / d.AsTens * d.DsEq;
            Step("spacing", "Spacing", "(8.136)", @"l_{s,0}=0.5\frac{A_{bt}}{A_s}d_s",
                $@"0.5\cdot\frac{{{F(d.Abt)}}}{{{F(d.AsTens)}}}\cdot {F(d.DsEq)}",
                "l_{s,0}=" + F(raw), "Mm");
            Step("bounds", "Bounds", "(8.136)", @"\max(10d_s,100)\le l_s\le\min(40d_s,400)",
                $@"\max({F(10*d.DsEq)},100),\quad\min({F(40*d.DsEq)},400)",
                "l_s=" + F(d.Ls), "Mm");
        }
        else Missing();
        document.Add(new ReportParagraph(L("PsiNote")));
        Candidate("1", d.SigmaS, d.SigmaSCrc, "sigma_s_crc", d.PsiS, "psi_s");
        if (d.SigmaSTotal is double total)
            Candidate("2", total, d.SigmaSCrc2, "sigma_s_crc2", d.PsiS2, "psi_s2");

        void Candidate(string id, double stress, double onset, string onsetKey, double psi, string psiKey)
        {
            if (stress <= 0 || !Has(onsetKey, psiKey)) return;
            Step("psi-" + id, id == "1" ? "PsiLong" : "PsiTotal", "(8.137)",
                @"\psi_{s,\sigma}=1-0.8\frac{\sigma_{s,cr}}{\sigma_s}",
                $@"1-0.8\cdot\frac{{{F(onset)}}}{{{F(stress)}}}",
                $@"\psi_{{s,\sigma}}={F(1-0.8*onset/stress)},\quad\psi_{{s,{id}}}={F(psi)}");
        }

        if (Has("psi_s", "psi_s2"))
            Step("psi-eps", "PsiStrain", "(8.161)",
                @"\psi_{sj}=\frac{1}{1+0.8\frac{\varepsilon_{sj,cr}}{\varepsilon_{sj}}}",
                @"\varepsilon_{sj}=\varepsilon_0+\kappa_y y_j+\kappa_z x_j",
                $@"\psi_{{s,1}}={F(d.PsiS)},\quad\psi_{{s,2}}={F(d.PsiS2)}");

        if (!d.PlaneIsTotal && Has("sigma_s", "psi_s", "ls", "acrc1"))
            Opening("1", d.PsiS, d.SigmaS, d.Acrc1);
        if (d.SigmaSTotal is double full && Has("psi_s2", "ls", "acrc2"))
            Opening("2", d.PsiS2, full, d.Acrc2);

        void Opening(string id, double psi, double sigma, double value) =>
            Step("opening-" + id, id == "1" ? "Long" : "FullWidth", "(8.128)",
                @"a_{crc}=\phi_1\phi_2\phi_3\psi_s\frac{\sigma_s}{E_s}l_s",
                $@"\phi_1\phi_2\phi_3\cdot {F(psi)}\cdot\frac{{{F(sigma)}}}{{E_s}}\cdot {F(d.Ls)}",
                $"a_{{crc,{id}}}={F(value)}", "Mm");

        if (d.PassedSteel is bool passed && d.UtilSteel is double util)
            Step("steel", "Steel", "8.2.16",
                @"K_s=\max_i\frac{\sigma_{s,i}}{R_{s,ser,i}}",
                $"K_s={F(util)}", F(util) + (util <= 1 ? @"\le " : ">") + "1", passed: passed);
    }

    public void SectionEquations(TotalCurvatureReportData d)
    {
        document.Add(new ReportHeading(1, L("Integral")));
        Step("moments", "LoadChange", "(8.26)–(8.27)",
            @"M_x=\sum_i\sigma_i A_i y_i,\quad M_y=\sum_i\sigma_i A_i x_i",
            $@"\Delta M_x={F(d.MxTotal)}-({F(d.MxLong)}),\quad\Delta M_y={F(d.MyTotal)}-({F(d.MyLong)})",
            $@"\Delta M_x={F(d.MxTotal-d.MxLong)},\quad\Delta M_y={F(d.MyTotal-d.MyLong)}", "Moment");
        Step("axial", "Law", "(8.28), (8.31)–(8.32)",
            @"N=\sum_i\sigma_i A_i", @"\sigma_i=E_i\nu_i\varepsilon_i", "N=" + F(d.N), "Force");
    }

    public void StageTrace(string key, TotalCurvatureStageData stage)
    {
        if (!stage.Converged || stage.E0 is not double e || stage.Ky is not double y || stage.Kz is not double z) return;
        Step(key + "-plane", "Plane", "(8.29)–(8.30)",
            @"\varepsilon_i=\varepsilon_0+\kappa_y y_i+\kappa_z x_i",
            $@"\varepsilon_i={F(e)}+({F(y)})y_i+({F(z)})x_i",
            $@"\varepsilon(0,0)={F(e)}");
        var bar = stage.PsiSByRebar.Where(b => b.Applicable && b.PsiS > 0).MinBy(b => b.PsiS);
        if (bar == null) return;
        double strain = e + y * bar.Y + z * bar.X;
        document.Add(new ReportParagraph(L("StageNote")));
        Step(key + "-bar", "PsiStrain", "(8.161)",
            @"\psi_{sj}=\frac{1}{1+0.8\frac{\varepsilon_{sj,cr}}{\varepsilon_{sj}}}",
            $@"x_j={F(bar.X)},\quad y_j={F(bar.Y)},\quad\varepsilon_{{sj}}={F(strain)}",
            $@"\psi_{{sj}}={F(bar.PsiS)}");
        Step(key + "-steel", "Law", "(8.160)",
            @"\sigma_{sj}=E_{sj}\nu_{sj}\frac{\varepsilon_{sj}}{\psi_{sj}}",
            $@"\frac{{{F(strain)}}}{{{F(bar.PsiS)}}}",
            $@"\frac{{\varepsilon_{{sj}}}}{{\psi_{{sj}}}}={F(strain/bar.PsiS)}");
    }

    public void AxialCrack(double load, double limit) =>
        Step("axial", "Axial", "(8.117)", @"N>N_{crc}",
            F(load) + (load > limit ? ">" : @"\le ") + F(limit), $"N-N_{{crc}}={F(load-limit)}", "Force");

    public void Write(TotalCurvatureReportData d)
    {
        if (!Ready(d.AllConverged, "all_converged", "cracked", "ky_full", "kz_full", "k_full")) return;
        Component("y", d.Stage1?.Ky, d.Stage2?.Ky, d.Stage3?.Ky, d.KyFull);
        Component("z", d.Stage1?.Kz, d.Stage2?.Kz, d.Stage3?.Kz, d.KzFull);
        Step("norm", "Curve", "", @"\kappa=\sqrt{\kappa_y^2+\kappa_z^2}",
            $@"\sqrt{{({F(d.KyFull)})^2+({F(d.KzFull)})^2}}", @"\kappa=" + F(d.KFull), "Inverse");

        void Component(string axis, double? a, double? b, double? c, double value)
        {
            if (a == null || b == null || d.Cracked && c == null) { Missing(); return; }
            string k = @"\kappa_" + axis;
            Step(axis, "Curve", d.Cracked ? "(8.141)" : "(8.140)",
                k + (d.Cracked ? @"=\kappa_1-\kappa_2+\kappa_3" : @"=\kappa_1+\kappa_2"),
                F(a.Value) + (d.Cracked ? $"-({F(b.Value)})+({F(c!.Value)})" : $"+({F(b.Value)})"),
                k + "=" + F(value), "Inverse");
        }
    }
}
