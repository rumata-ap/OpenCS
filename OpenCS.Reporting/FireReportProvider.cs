using CScore;
using System.Globalization;
using System.Text.Json;

namespace OpenCS.Reporting;

/// <summary>Печать сохранённого теплового и механического расчёта без обращения к текущей модели.</summary>
public sealed partial class FireReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    const string Single = "fire_r_check", Time = "fire_r_time", Curve = "fire_thermal_curvature";
    public const string Batch = Single + "_batch";
    public string TaskKind => Single;
    public IReadOnlyCollection<string> SupportedKinds => [Single, Time, Curve];
    public static bool Supports(string kind) => kind is Single or Time or Curve or Batch;
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind);
    string T(string key) => ReportStrings.Get(key, localize);
    string L(string key) => T("FireReport" + key);
    string Verdict(bool ok) => T(ok ? "SteelReportOK" : "SteelReportFail");
    string Min => L("Min");
    string Force => T("SteelReportForceUnit");
    string Moment => Force + "·" + L("M");
    static string F(double v) => v.ToString(
        v != 1 && Math.Abs(v - 1) < 1e-8 ? "R" : "0.#########", CultureInfo.InvariantCulture);
    static string K(double v) => v != 1 && Math.Abs(v - 1) < 0.0001 ? F(v) : ReportNumberFormatter.FormatUtilization(v);
    static bool Has(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null;
    static double N(JsonElement e, string k) => e.GetProperty(k).GetDouble() is double v && double.IsFinite(v) ? v : throw new JsonException();
    static bool B(JsonElement e, string k) => e.GetProperty(k).GetBoolean();
    static bool Flag(JsonElement e, string k) => Has(e, k) && B(e, k);
    static string S(JsonElement e, string k) => Has(e, k) ? e.GetProperty(k).ToString() : "";
    static void Require(bool valid) { if (!valid) throw new JsonException(); }
    static JsonElement[] Rows(JsonElement e, string k = "rows")
    {
        var rows = e.GetProperty(k).EnumerateArray().ToArray();
        Require(rows.Length > 0);
        return rows;
    }
    string Governs(JsonElement e) => S(e, "governing") switch
    {
        "concrete" => T("FireRCheck_GovConcrete"),
        "rebar" => T("FireRCheck_GovRebar"),
        "both" => T("FireRCheck_GovBoth"),
        "concrete_tension" => T("FireRCheck_GovConcreteTension"),
        "" or "none" => "—",
        var g => g
    };

    public ReportDocument Build(ReportContext context)
    {
        var kind = context.Task.Kind;
        if (!Supports(kind)) throw new ArgumentException(nameof(context));
        var title = T("CalcTaskKind_" + kind) + (string.IsNullOrWhiteSpace(context.Task.Tag) ? "" : " · " + context.Task.Tag);
        var d = new ReportDocument(title);
        try
        {
            using var json = JsonDocument.Parse(context.Result.DataJson ?? "");
            var e = json.RootElement;
            if (Has(e, "error")) return d.Add(new ReportWarning(S(e, "error")));
            if (context.Result.Status == "error" && kind != Time) throw new JsonException();
            switch (kind)
            {
                case Curve: Curvature(d, e); break;
                case Time: History(d, e); break;
                case Batch: Package(d, e); break;
                default:
                    var a = e.GetProperty("details");
                    Require(B(e, "passed") == (N(a, "factor") >= 1) && Math.Abs(N(e, "margin") - (N(a, "factor") - 1)) <= 0.00000051);
                    Check(d, e, a);
                    break;
            }
            if (Has(e, "thermal_result_id")) d.Add(new ReportParagraph(L("Source") + " № " + S(e, "thermal_result_id")));
            return d.Add(new ReportParagraph(T("FireSection_Norm48Note")));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            return new ReportDocument(title).Add(new ReportWarning(T("SteelReportIncomplete")));
        }
    }

    void Intro(ReportDocument d, JsonElement e, JsonElement a, string summary)
    {
        d.Add(new ReportHeading(1, summary));
        var info = new List<string> { L("Code"), S(a, "fire_section_name"), S(a, "fire_curve"), S(a, "method") };
        foreach (string k in new[] { "critical_time_min", "time_min" })
            if (Has(a, k)) info.Add("t = " + F(N(a, k)) + " " + Min);
        d.Add(new ReportParagraph(string.Join("   ·   ", info.Where(x => x.Length > 0))));
        if (S(e, "mesh_warning").Length > 0) d.Add(new ReportWarning(S(e, "mesh_warning")));
    }

    void Step(ReportDocument d, string id, string title, string formula, string sub, string value, string clause = "", bool? pass = null)
        => d.Add(new ReportCalculationStep
        {
            StepId = "fire-" + id,
            Title = title,
            DisplayMath = true,
            Reference = clause == "" ? "" : L("Code") + " · " + clause,
            Formula = ReportMathExpression.Latex(formula),
            Substitution = ReportMathExpression.Latex(sub),
            Result = ReportMathExpression.Plain(value),
            StatusText = pass.HasValue ? Verdict(pass.Value) : null,
            Status = pass switch { true => ReportCalculationStatus.Passed, false => ReportCalculationStatus.Failed, _ => ReportCalculationStatus.Informational }
        });

    void Package(ReportDocument d, JsonElement e)
    {
        var rows = Rows(e);
        int i = Enumerable.Range(0, rows.Length).MinBy(j => N(rows[j], "margin"));
        var r = rows[i];
        Require(N(e, "worst_margin") == N(r, "margin") && B(e, "passed") == rows.All(x => B(x, "passed")));
        bool reliable = rows.All(x => !Has(x, "converged") || B(x, "converged"));
        var table = new List<IReadOnlyList<string>>();
        foreach (var x in rows)
        {
            double k = N(x, "factor");
            Require(B(x, "passed") == (k >= 1) && Math.Abs(N(x, "margin") - (k - 1)) < 1e-9);
            table.Add([S(x,"num"),S(x,"label"),F(k),F(N(x,"margin")),Governs(x),
                Has(x,"converged") && !B(x,"converged") ? "—" : Verdict(k>=1)]);
        }
        d.Add(new ReportHeading(1, (reliable ? Verdict(B(e, "passed")) : L("Uncertain")) + " · " + T("SteelReportGoverns") + " № " + S(r, "num")))
            .Add(new ReportParagraph(L("Package") + " · " + rows.Count(x => !B(x, "passed")) + " / " + rows.Length))
            .Add(new ReportImage(L("Capacity"), Plot(rows.Select((x, j) => new Point(j + 1, N(x, "factor"))).ToArray(), L("Index"), "λ", true)))
            .Add(new ReportTable(["№", T("LayerReportLabel"), "λ", "λ − 1", T("FireRCheck_Governing"), L("Check")], table));
        if (!Has(e, "governing_detail"))
        {
            d.Add(new ReportWarning(L("Legacy")));
            if (S(e, "mesh_warning").Length > 0) d.Add(new ReportWarning(S(e, "mesh_warning")));
            return;
        }
        var a = e.GetProperty("governing_detail");
        Require(N(e, "governing_index") == i && N(a, "factor") == N(r, "factor") && B(a, "converged") == B(r, "converged"));
        foreach (var key in new[] { "N_target", "Mx_target", "My_target" }) Require(N(a, key) == N(r, key));
        d.Add(new ReportPageBreak()).Add(new ReportHeading(2, T("SteelReportGoverns") + " № " + S(r, "num") + " · " + S(r, "label")));
        Check(d, e, a);
    }

    void Check(ReportDocument d, JsonElement e, JsonElement a)
    {
        double k = N(a, "factor");
        bool valid = B(a, "converged");
        Require(k >= 0);
        Intro(d, e, a, (valid ? Verdict(k >= 1) : L("Uncertain")) + " · λ = " + F(k) + " · " + Governs(a));
        if (!valid) d.Add(new ReportWarning(L("Uncertain")));
        if (Flag(a, "non_normative") || S(a, "method") == "mvp") d.Add(new ReportWarning(L("Diagnostic")));
        if (Has(a, "unsupported_concrete_class")) d.Add(new ReportWarning(L("Class") + " B" + S(a, "unsupported_concrete_class")));
        if (Has(a, "aggregate_fallback") || Flag(a, "rebar_class_fallback")) d.Add(new ReportWarning(L("Fallback")));
        var forces = new List<IReadOnlyList<string>>();
        foreach (string key in new[] { "N", "Mx", "My" })
        {
            double target = N(a, key + "_target"), limit = N(a, key + "_limit");
            if (valid) Require(Math.Abs(k * target - limit) <= 1e-8 * Math.Max(1, Math.Abs(limit)));
            forces.Add([key + ", " + (key == "N" ? Force : Moment), F(target), F(limit)]);
        }
        d.Add(new ReportTable(["", T("LayerReportTarget"), L("Limit")], forces));
        if (Has(e, "field")) d.Add(new ReportImage(L("Field"), Map(e.GetProperty("field"))));
        if (Has(a, "gamma_bt_avg"))
            d.Add(new ReportTable(["γbt,min", "γbt,avg", "γbt,max", "γst,min", "nb", "ns"],
                [[F(N(a,"gamma_bt_min")),F(N(a,"gamma_bt_avg")),F(N(a,"gamma_bt_max")),F(N(a,"gamma_st_min")),
                S(a,"n_concrete_elements"),S(a,"n_rebar_elements")]]));
        else if (Has(a, "gamma_bt")) d.Add(new ReportParagraph("γbt = " + S(a, "gamma_bt") + "   γst,min = " + S(a, "gamma_st_min")));
        if (!valid) return;
        if (Has(a, "eps0"))
        {
            Step(d, "plane", L("Plane"), @"\varepsilon(x,y)=\varepsilon_0+k_y y+k_z x",
                $@"{F(N(a, "eps0"))}+({F(N(a, "ky"))})y+({F(N(a, "kz"))})x",
                "ε₀ = " + F(1000 * N(a, "eps0")) + " ‰");
        }
        if (Has(a, "N_result"))
        {
            var balance = new List<IReadOnlyList<string>>();
            foreach (string key in new[] { "N", "Mx", "My" })
            {
                double limit = N(a, key + "_limit"), actual = N(a, key + "_result");
                balance.Add([key + ", " + (key == "N" ? Force : Moment), F(limit), F(actual), F(actual - limit)]);
            }
            d.Add(new ReportHeading(2, L("Balance"))).Add(new ReportTable(["", L("Limit"), L("Integral"), "Δ"], balance));
        }
        if (Has(e, "field")) d.Add(new ReportPageBreak());
        d.Add(new ReportHeading(1, L("Capacity"))).Add(new ReportParagraph(L("Ray") + "   " + T("FireRCheck_NewtonIter") + " · " + S(a, "newton_iterations")));
        foreach (var (key, sym) in new[] { ("N", "N"), ("Mx", "M_x"), ("My", "M_y") })
            Step(d, key, L("Limit") + " · " + key, sym + @"^{ult}=\lambda " + sym,
                $@"{F(k)}\cdot({F(N(a, key + "_target"))})", F(N(a, key + "_limit")) + " " + (key == "N" ? Force : Moment));
        if (Has(a, "eps_cu") && Has(a, "eps_su"))
            d.Add(new ReportTable(["ε, ‰", L("State"), L("StrainLimit")],
                [[T("FireRCheck_GovConcrete"),F(N(a,"eps_contour_min")*1000),F(N(a,"eps_cu")*1000)],
                 [T("FireRCheck_GovRebar"),F(N(a,"eps_rebar_max")*1000),F(N(a,"eps_su")*1000)]]));
        Step(d, "margin", L("Margin"), @"\Delta=\lambda-1", F(k) + "-1", F(k - 1));
        if (k > 0) Step(d, "eta", L("Check"), @"\eta=1/\lambda\leq 1", @"1/" + F(k), K(1 / k) + (k >= 1 ? " ≤ 1" : " > 1"), "8.5 (8.1)", k >= 1);
        d.Add(new ReportHeading(2, Verdict(k >= 1) + " · λ = " + F(k) + (k >= 1 ? " ≥ 1" : " < 1")));
    }
}
