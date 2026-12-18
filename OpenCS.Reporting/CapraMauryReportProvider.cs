using CScore;
using CScore.ShellSimpl;
using System.Text.Json;
using static CScore.ShellSimplSolver;

namespace OpenCS.Reporting;

/// <summary>Проверки Капра–Мори по сохранённому угловому перебору.</summary>
public sealed class CapraMauryReportProvider(Func<string, string>? localize = null) : ShellSimplReportProvider(localize)
{
    const string Uls = "shell_simpl_capri_uls", Sls = "shell_simpl_capri_sls";
    public override string TaskKind => Uls;
    public override IReadOnlyCollection<string> SupportedKinds { get; } =
        [Uls, Sls, "shell_simpl_capri_design_uls", "shell_simpl_capri_design_sls"];
    public static bool IsDesign(string kind) => kind is
        "shell_simpl_capri_design_uls" or "shell_simpl_capri_design_uls_batch" or
        "shell_simpl_capri_design_sls" or "shell_simpl_capri_design_sls_batch";
    public static bool IsCheck(string kind) => kind is Uls or Sls or Uls + "_batch" or Sls + "_batch";
}

public abstract partial class ShellSimplReportProvider
{
    string C(string key) => T("CmReport" + key);
    string Side(bool top) => S(top ? "Top" : "Bottom");
    sealed record Point(int Index, double Angle, bool Top, double Ratio);
    string Label(Point pt) => $"α = {F(pt.Angle)}° · {Side(pt.Top)}";

    ReportDocument AppendCapra(ReportDocument doc, JsonElement root, SolveResult? d, string kind,
        string created, double? expected)
    {
        bool sls = kind.EndsWith("_sls", StringComparison.Ordinal);
        if (d is not { Method: "capri", CapriDirs: { Count: > 0 } dirs, Forces: { } p } ||
            p.Kind != kind || d.CalcType != (sls ? "sls" : "uls") || !Enum.IsDefined(p.Model) ||
            !Enum.IsDefined(p.CapriMode) || p.StepDeg <= 0 ||
            dirs.Count != Math.Max(1, Math.Round(180 / p.StepDeg)) ||
            !Has(root.GetProperty("Forces"), "Mx", "My", "Mxy", "Nx", "Ny", "Nxy", "StepDeg") ||
            sls && (p.AcrcLimMm <= 0 || !Has(root.GetProperty("Forces"), "AcrcLimMm", "Phi1", "Phi2")))
            return Invalid(doc);

        var facets = d.CapriConstraints;
        bool constraints = p.CapriMode == CapriCheckMode.Constraints;
        if (constraints != (facets != null) || facets != null && facets.Count != dirs.Count) return Invalid(doc);
        var points = new List<Point>();
        var raw = root.GetProperty("CapriDirs");
        for (int i = 0; i < dirs.Count; i++)
        {
            var v = dirs[i];
            if (v == null || v.Alpha_deg != i*p.StepDeg || !Has(raw[i], "Alpha_deg", "M_n", "N_n"))
                return Invalid(doc);
            if (facets != null)
            {
                var f = facets[i];
                if (f == null || !Has(root.GetProperty("CapriConstraints")[i],
                    "ThetaDeg", "N", "M", "RTop", "RBot", "AsNTop", "AsNBot", "Status") ||
                    !Enum.IsDefined(f.Status) || f.ThetaDeg != v.Alpha_deg || f.M != v.M_n || f.N != v.N_n ||
                    f.RTop < 0 || f.RBot < 0 || f.AsNTop < 0 || f.AsNBot < 0) return Invalid(doc);
                points.Add(new(i, f.ThetaDeg, true, f.EtaTop));
                points.Add(new(i, f.ThetaDeg, false, f.EtaBot));
            }
            else
            {
                if (!raw[i].TryGetProperty("Top", out _) || !ValidStrip(v.Strip, sls, p.Model) ||
                    !raw[i].TryGetProperty("Strip", out var r) || !Has(r, "H0", "A_prime", "As_t", "As_c", "M_des", "N_des") ||
                    !(sls ? Has(r, "Acrc_mm", "Mcrc", "Sigma_s_MPa", "Ls_m", "Psi_s") : Has(r, "Eta", "Demand", "M_ult")))
                    return Invalid(doc);
                points.Add(new(i, v.Alpha_deg, v.Top, sls ? v.Strip.Acrc_mm / p.AcrcLimMm : v.Strip.Eta));
            }
        }
        var peaks = points.GroupBy(t => t.Top).Select(g => g.MaxBy(t => t.Ratio)!)
            .OrderByDescending(t => t.Ratio).ToArray();
        var worst = peaks[0];
        if (!constraints)
        {
            foreach (var t in peaks)
            {
                var saved = t.Top ? d.CriticalTop : d.CriticalBot;
                if (saved != null && (saved.Top != t.Top || saved.Alpha_deg != t.Angle || saved.Strip == null ||
                    (sls ? saved.Strip.Acrc_mm / p.AcrcLimMm : saved.Strip.Eta) != t.Ratio)) return Invalid(doc);
            }
        }
        var q = d.Shear;
        bool shear = q != null && q.Eta >= worst.Ratio;
        double max = shear ? q!.Eta : worst.Ratio;
        bool width = sls && !constraints;
        if (!double.IsFinite(max) || (!width && d.EtaMax != max) || expected is double u && u != Math.Round(max, 4) ||
            !sls && (!p.IgnoreShear && Math.Sqrt(p.Qx*p.Qx + p.Qy*p.Qy) > PlateShearCheck.ZeroShear) != (q != null) ||
            q != null && (sls || q.Qx != p.Qx || q.Qy != p.Qy || q.H0 <= 0 ||
                !Has(root.GetProperty("Shear"), "Q0", "EtaStrip", "EtaConcrete", "QStrip", "Qb1", "PhiN")))
            return Invalid(doc);
        var a = d.Report;
        if (a != null && (a.H <= 0 || a.Es <= 0 || a.Rb <= 0 || a.Rs <= 0 ||
            !Has(root.GetProperty("Report"), "H", "Rb", "Rbt", "Rs", "Rsc", "Es", "Eb", "CoverTop", "CoverBot") ||
            a.Areas is not { Length: 4 } || a.Areas.Any(v => !double.IsFinite(v) || v < 0))) return Invalid(doc);

        string criterion = shear ? S(q!.EtaStrip >= q.EtaConcrete ? "QStrip" : "QConcrete") : Label(worst);
        string value = max >= Unbounded ? S("Undefined") : width
            ? $"a_crc = {F(dirs[worst.Index].Strip.Acrc_mm)} {(max > 1 ? ">" : "≤")} {F(p.AcrcLimMm)} {S("Mm")}"
            : $"η = {K(max)}{Compare(max)}";
        string summary = $"{criterion}   ·   {value}";
        doc.Add(new ReportHeading(1, Verdict(max <= 1)))
            .Add(new ReportParagraph($"{Common("Governs")} · {summary}"))
            .Add(new ReportParagraph($"{a?.Tag}   ·   {created}   ·   {C(constraints ? "Constraints" : "Direct")}   ·   {S(constraints || p.Model == StripModel.Ndm ? "Ndm" : "Formula")}".Trim(' ', '·')))
            .Add(new ReportParagraph($"Δα = {F(p.StepDeg)}°   ·   n = {dirs.Count}   ·   {C(constraints ? sls ? "DemandS" : "DemandU" : sls ? "Width" : p.IgnoreShear ? "StrengthNoQ" : "Strength")}"));
        if (!sls && p.IgnoreShear) doc.Add(new ReportWarning(C("IgnoreShear")));
        if (a == null) doc.Add(new ReportWarning(S("Legacy")));
        if (q?.EtaStrip > 1) doc.Add(new ReportWarning(S("Thicker")));
        if (q?.EtaConcrete > 1) doc.Add(new ReportWarning(S("Stirrups")));
        if (facets?.FirstOrDefault(f => f.Status == StripNdmDesignStatus.Impossible) is { } impossible)
            doc.Add(new ReportWarning($"α = {F(impossible.ThetaDeg)}° · {C("Impossible")}"));
        foreach (var t in peaks.Where(t => t.Ratio >= Unbounded))
            doc.Add(new ReportWarning(Label(t) + " · " + (constraints ? C("Empty") :
                dirs[t.Index].Strip.NoRebar ? S("Bare") : sls ? T("NdmReportDiverged") : S("Undefined"))));

        doc.Add(new ReportImage(C("Chart"), Envelope(points, peaks, constraints)))
            .Add(new ReportHeading(2, C("Peaks")))
            .Add(new ReportTable([S("Strip"), "α°", "N", "M", "As,n", constraints ? "r" : width ? "a_crc" : "η", S("Result")],
                peaks.Select(t =>
                {
                    var v = dirs[t.Index];
                    var f = facets?[t.Index];
                    double area = f == null ? v.Strip.As_t : t.Top ? f.AsNTop : f.AsNBot;
                    return new[] { Side(t.Top), F(t.Angle), F(v.N_n), F(v.M_n), F(area*1e4),
                        f != null ? F((t.Top ? f.RTop : f.RBot)*1e4) : width ? V(v.Strip.Acrc_mm) : K(t.Ratio), Verdict(t.Ratio <= 1) };
                }).ToArray()))
            .Add(new ReportParagraph($"N, Q · {S("N")}    M · {S("M")}    As,n{(constraints ? ", r" : "")} · {S("Area")}" +
                (width ? $"    a_crc · {S("Mm")}" : "")));
        if (q != null) doc.Add(new ReportParagraph($"ηQ = {K(q.Eta)}{Compare(q.Eta)}"));
        doc.Add(new ReportPageBreak());
        Inputs(doc, p, a, sls);
        doc.Add(new ReportParagraph(C("Rotation")));
        AngleTable(doc, dirs, points, constraints);
        if (q != null)
        {
            doc.Add(new ReportPageBreak());
            Shear(doc, q);
        }
        bool separate = width && peaks.Any(t => dirs[t.Index].Strip.CrackedSection != null);
        if (separate)
        {
            doc.Add(new ReportPageBreak());
            foreach (var t in peaks)
            {
                doc.Add(new ReportHeading(2, Label(t)));
                DirectionTrace(doc, d, t);
            }
        }
        foreach (var t in peaks.DistinctBy(t => t.Index))
        {
            doc.Add(new ReportPageBreak()).Add(new ReportHeading(1, Label(t) + (t == worst && !shear ? " · " + S("Worst") : "")));
            if (!separate) DirectionTrace(doc, d, t);
            if (!constraints)
            {
                var v = dirs[t.Index];
                if (sls && v.Top != (v.M_n >= 0)) doc.Add(new ReportParagraph(C("Other")));
                StripTrace(doc, $"a{t.Index}-", v.Strip, d, sls, t.Ratio);
            }
        }
        return doc.Add(new ReportHeading(1, Common("Conclusion"))).Add(new ReportParagraph($"{Verdict(max <= 1)} · {summary}"));
    }
}
