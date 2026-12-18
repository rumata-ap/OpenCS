using System.Globalization;
using System.Text.Json;
using CScore;
using CScore.Batch;
using static CScore.ShellSimplSolver;

namespace OpenCS.Reporting;

/// <summary>Проверка четырёх полос по сохранённому результату Вуда–Армера.</summary>
public sealed class WoodArmerReportProvider(Func<string, string>? localize = null) : ShellSimplReportProvider(localize)
{
    public override string TaskKind => "shell_simpl_wa_uls";
    public override IReadOnlyCollection<string> SupportedKinds { get; } = ["shell_simpl_wa_uls", "shell_simpl_wa_sls"];
    public static bool IsBatch(string kind) => kind is "shell_simpl_wa_uls_batch" or "shell_simpl_wa_sls_batch";
}

/// <summary>Общая печать сохранённых проверок полос плиты.</summary>
public abstract partial class ShellSimplReportProvider(Func<string, string>? localize) : IReportProvider
{
    public abstract string TaskKind { get; }
    public abstract IReadOnlyCollection<string> SupportedKinds { get; }
    bool Capra => this is CapraMauryReportProvider;
    string T(string key) => ReportStrings.Get(key, localize);
    string S(string key) => T("WaReport" + key);
    string Common(string key) => T("SteelReport" + key);
    string Verdict(bool ok) => Common(ok ? "OK" : "Fail");
    string Face(int i) => (i < 2 ? "X · " : "Y · ") + S(i % 2 == 0 ? "Top" : "Bottom");
    static string F(double x) => x.ToString("0.######", CultureInfo.InvariantCulture);
    static string K(double x) => x >= Unbounded ? "—" : ReportNumberFormatter.FormatUtilization(x);
    static string V(double x) => x >= Unbounded ? "—" : F(x);
    static string Compare(double x) => x > 1 ? " > 1" : " ≤ 1";
    ReportDocument Start(ReportContext c) => new(T("CalcTaskKind_" + c.Task.Kind) +
        (c.Task.Num > 0 ? $" · № {c.Task.Num}" : "") + (string.IsNullOrWhiteSpace(c.Task.Tag) ? "" : " · " + c.Task.Tag));
    ReportDocument Invalid(ReportDocument doc) => doc.Add(new ReportWarning(Common("Incomplete")));

    internal ReportDocument BuildBatch(ReportContext c)
    {
        var doc = Start(c);
        try
        {
            using var json = JsonDocument.Parse(c.Result.DataJson ?? "");
            var root = json.RootElement;
            var data = BatchReportData.Parse(c.Task.Kind, root.GetRawText());
            if (data.Error.Length > 0) return doc.Add(new ReportWarning(data.Error));
            if (data.Rows.Count == 0 || c.Result.Status == "error" || data.Rows.Any(r => r.Verdict.Util < 0)) return Invalid(doc);
            int? saved = root.TryGetProperty("governing_num", out var n) && n.ValueKind == JsonValueKind.Number &&
                n.TryGetInt32(out int number) ? number : null;
            var worst = data.Rows.FirstOrDefault(r => r.Num == (saved ?? data.GoverningNum));
            if (saved != null && worst?.Verdict.Util != data.Rows.Max(r => r.Verdict.Util)) return Invalid(doc);
            doc.Add(new ReportHeading(1, Common("Summary")))
                .Add(new ReportParagraph($"{S("PassedRows")} · {data.Count(BatchRowStatus.Ok)} / {data.Rows.Count}"));
            if (Capra && root.TryGetProperty("ignore_shear", out var skip) && skip.ValueKind == JsonValueKind.True)
                doc.Add(new ReportWarning(C("IgnoreShear")));
            if (worst != null)
                doc.Add(new ReportParagraph($"{Common("Governs")} · № {worst.Num} · {worst.Label}".TrimEnd(' ', '·')));
            var rows = data.Rows.AsEnumerable();
            if (data.Rows.Count > BatchReportProvider.FullTableLimit)
            {
                rows = rows.Where(r => !r.Verdict.IsPassed).Union(data.Rows.OrderByDescending(r => r.Verdict.Util)
                    .Take(BatchReportProvider.TopRows));
                doc.Add(new ReportParagraph(S("Short")));
            }
            doc.Add(new ReportTable(["№", Common("Load"), S("Reason"), "η", S("Result")],
                rows.Select(r => new[] { r.Num.ToString(), r.Label,
                    r.Verdict.Code switch { "eta_m" when Capra => C("Directional"), "eta_m" => S("Flexure"), "eta_q" => S("Shear"), "acrc" => S("Width"), _ => "—" },
                    r.Verdict.Util is double u ? K(u) : "—",
                    r.Verdict.Status switch { BatchRowStatus.Ok => Verdict(true), BatchRowStatus.NotPassed => Verdict(false),
                        _ => Common("Failure") } }).ToArray()));
            if (worst == null || saved is not int num || num != worst.Num || !root.TryGetProperty("governing_detail", out var d)
                || d.ValueKind != JsonValueKind.Object)
                return doc.Add(new ReportWarning(S("LegacyBatch")));
            doc.Add(new ReportPageBreak()).Add(new ReportHeading(1, $"{Common("Details")} · № {num}"));
            return Append(doc, d, c.Task.Kind[..^6], c.Result.Created, worst.Verdict.Util);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        { return Invalid(doc); }
    }

    public ReportDocument Build(ReportContext c)
    {
        var doc = Start(c);
        try
        {
            using var json = JsonDocument.Parse(c.Result.DataJson ?? "");
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Invalid(doc);
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                return doc.Add(new ReportWarning(err.GetString()!));
            if (CapraMauryReportProvider.IsDesign(c.Task.Kind))
                return DesignReport(doc, root, c.Task.Kind.EndsWith("_batch", StringComparison.Ordinal));
            return c.Result.Status is null or "" or "ok"
                ? Append(doc, root, c.Task.Kind, c.Result.Created) : Invalid(doc);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return Invalid(doc); }
    }

    static bool Has(JsonElement obj, params string[] keys) => obj.ValueKind == JsonValueKind.Object &&
        keys.All(k => obj.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && double.IsFinite(v.GetDouble()));

    static bool ValidStrip(ShellSimplStripResult? r, bool sls, StripModel model)
    {
        if (r == null || r.H0 <= 0 || r.As_t < 0 || r.As_c < 0 || r.Eta < 0 || r.Acrc_mm < 0 ||
            r.Model != (model == StripModel.Ndm ? "ndm" : "formulas") || r.NoRebar != (r.As_t < 1e-12))
            return false;
        if (r.NoRebar && r.Cracked) return (sls ? r.Acrc_mm : r.Eta) >= Unbounded;
        if (sls) return r.Acrc_mm == 0 || r.Acrc_mm >= Unbounded ||
            r.Cracked && r.Sigma_s_MPa > 0 && r.Ls_m > 0 && r.Psi_s > 0;
        if (r.Eta >= Unbounded) return true;
        if (model == StripModel.Ndm && !r.NoRebar)
            return r.Lambda > 0 ? Math.Abs(r.Lambda*r.Eta-1) < 1e-7 :
                r.Eta == 0 && Math.Abs(r.M_des) < 1e-9 && Math.Abs(r.N_des) < 1e-9;
        return r.Demand >= 0 && r.M_ult > 0 && Math.Abs(r.Demand/r.M_ult-r.Eta) < 1e-7;
    }

    ReportDocument Append(ReportDocument doc, JsonElement root, string kind, string created, double? expected = null)
    {
        bool sls = kind.EndsWith("_sls", StringComparison.Ordinal);
        var d = root.Deserialize<SolveResult>();
        if (Capra) return AppendCapra(doc, root, d, kind, created, expected);
        if (d is not { Method: "wa", WaStrips: { Count: 4 } strips, Forces: { } p } ||
            p.Kind != kind || d.CalcType != (sls ? "sls" : "uls") ||
            !Has(root.GetProperty("Forces"), "Mx", "My", "Mxy", "Nx", "Ny", "Nxy") ||
            sls && (!Has(root.GetProperty("Forces"), "AcrcLimMm", "Phi1", "Phi2") || p.AcrcLimMm <= 0) ||
            !Enum.IsDefined(p.Model) || strips.Any(r => !ValidStrip(r, sls, p.Model)) ||
            root.GetProperty("WaStrips").EnumerateArray().Any(r =>
                !Has(r, "H0", "A_prime", "As_t", "As_c", "M_des", "N_des") ||
                !(sls ? Has(r, "Acrc_mm", "Mcrc", "Sigma_s_MPa", "Ls_m", "Psi_s") : Has(r, "Eta", "Demand", "M_ult"))))
            return Invalid(doc);

        var q = d.Shear;
        if (!sls && (Math.Sqrt(p.Qx*p.Qx + p.Qy*p.Qy) > CScore.ShellSimpl.PlateShearCheck.ZeroShear) != (q != null)
            || q != null && (sls || q.Qx != p.Qx || q.Qy != p.Qy || q.H0 <= 0 ||
                !Has(root.GetProperty("Shear"), "Q0", "EtaStrip", "EtaConcrete", "QStrip", "Qb1", "PhiN")))
            return Invalid(doc);
        double[] ratios = strips.Select(r => sls ? r.Acrc_mm / p.AcrcLimMm : r.Eta).ToArray();
        int i = Array.IndexOf(ratios, ratios.Max());
        bool shear = q != null && q.Eta >= ratios[i];
        double max = shear ? q!.Eta : ratios[i];
        if (!double.IsFinite(max) || !sls && d.EtaMax != max || expected is double u && u != Math.Round(max, 4))
            return Invalid(doc);

        var a = d.Report;
        if (a != null && (a.H <= 0 || a.Es <= 0 || a.Rb <= 0 || a.Rs <= 0 ||
            !Has(root.GetProperty("Report"), "H", "Rb", "Rbt", "Rs", "Rsc", "Es", "Eb", "CoverTop", "CoverBot") ||
            a.Areas is not { Length: 4 } || a.Areas.Any(v => !double.IsFinite(v) || v < 0) ||
            a.NxCandidates is not { Length: > 0 } || a.NyCandidates is not { Length: > 0 })) return Invalid(doc);
        string governing = shear ? S(q!.EtaStrip >= q.EtaConcrete ? "QStrip" : "QConcrete") : Face(i);
        string check = sls && max < Unbounded
            ? $"a_crc = {F(strips[i].Acrc_mm)} {(max > 1 ? ">" : "≤")} {F(p.AcrcLimMm)} {S("Mm")}"
            : max >= Unbounded ? S("Undefined") : $"η = {K(max)}{Compare(max)}";
        string summary = $"{governing}   ·   {check}";
        doc.Add(new ReportHeading(1, Verdict(max <= 1)))
            .Add(new ReportParagraph($"{Common("Governs")} · {summary}"))
            .Add(new ReportParagraph($"{a?.Tag}   ·   {created}   ·   {S(p.Model == StripModel.Ndm ? "Ndm" : "Formula")}".Trim(' ', '·')));
        if (a == null) doc.Add(new ReportWarning(S("Legacy")));
        if (q?.EtaStrip > 1) doc.Add(new ReportWarning(S("Thicker")));
        if (q?.EtaConcrete > 1) doc.Add(new ReportWarning(S("Stirrups")));
        for (int j = 0; j < 4; j++)
            if (ratios[j] >= Unbounded)
                doc.Add(new ReportWarning(Face(j) + " · " + (strips[j].NoRebar ? S("Bare") :
                    sls ? T("NdmReportDiverged") : S("Undefined"))));

        doc.Add(new ReportImage(S("Chart"), Chart(ratios, q)))
            .Add(new ReportHeading(2, Common("Summary")))
            .Add(new ReportTable([S("Strip"), "N", "M", "h₀", "As", sls ? "σs" : "D", sls ? "a_crc" : "Mult", "η"],
                strips.Select((r,j) => new[] { Face(j), F(r.N_des), F(r.M_des), F(1000*r.H0), F(1e4*r.As_t),
                    F(sls ? r.Sigma_s_MPa : r.Demand), V(sls ? r.Acrc_mm : r.M_ult), K(ratios[j]) }).ToArray()))
            .Add(new ReportParagraph(S(sls ? "UnitsS" : "UnitsU")));
        Inputs(doc, p, a, sls);
        Trace(doc, d, sls, i, ratios);
        return doc.Add(new ReportHeading(1, Common("Conclusion"))).Add(new ReportParagraph($"{Verdict(max <= 1)} · {summary}"));
    }

    void Inputs(ReportDocument doc, SolveParams p, WaSnapshot? a, bool sls)
    {
        doc.Add(new ReportHeading(1, Common("Inputs")))
            .Add(new ReportParagraph(S("Signs")))
            .Add(new ReportTable(["Nx", "Ny", "Nxy", "Mx", "My", "Mxy", "Qx", "Qy"],
                [[F(p.Nx), F(p.Ny), F(p.Nxy), F(p.Mx), F(p.My), F(p.Mxy), F(p.Qx), F(p.Qy)]]));
        if (a != null)
        {
            doc.Add(new ReportImage(S("Scheme"), Scheme(a)))
                .Add(new ReportParagraph($"{a.Concrete} / {a.Steel}   ·   Rb = {F(a.Rb)}   ·   Rbt = {F(a.Rbt)}   ·   Rs = {F(a.Rs)}   ·   Rsc = {F(a.Rsc)} {Common("StressUnit")}"))
                .Add(new ReportParagraph($"Eb = {F(a.Eb/1000)}   ·   Es = {F(a.Es/1000)} {S("MPa")}"));
        }
        if (sls) doc.Add(new ReportParagraph($"φ₁ = {F(p.Phi1)}   ·   φ₂ = {F(p.Phi2)}   ·   a_crc,ult = {F(p.AcrcLimMm)} {S("Mm")}"));
    }
}
