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

    public void Write(CrackingReportData d)
    {
        if (d.CentralTension)
        {
            if (!Ready(d.NCrc is > 0, "N", "N_crc")) return;
            double n = d.NCrc!.Value;
            Step("axial", "Axial", "(8.117)", @"N\le N_{crc}",
                F(d.N) + (d.N <= n ? @"\le " : ">") + F(n), "N_{crc}=" + F(n), "Force", d.N <= n);
            return;
        }
        if (!Ready(d.Converged, "converged", "Mx_crc", "My_crc", "Mcrc")) return;
        Step("cracking", "Crack", "8.2.14", @"M_{crc}=\sqrt{M_{x,crc}^2+M_{y,crc}^2}",
            $@"\sqrt{{({F(d.MxCrc)})^2+({F(d.MyCrc)})^2}}", "M_{crc}=" + F(d.Mcrc), "Moment");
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
                $"a_{{crc}}={F(a)},\\quad a_{{crc,ult}}={F(limit)}", "a_{crc}=" + F(a), "Width", passed);
    }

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
