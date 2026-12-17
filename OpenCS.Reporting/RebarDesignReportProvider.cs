using System.Globalization;
using System.Text.Json;

namespace OpenCS.Reporting;

/// <summary>Одиночный и пакетный подбор по сохранённой раскладке и проверкам НДМ.</summary>
public sealed partial class RebarDesignReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    public string TaskKind => "rebar_design";
    public IReadOnlyCollection<string> SupportedKinds { get; } = ["rebar_design", "rebar_design_batch"];

    sealed record Point(double X, double Y);
    sealed record Zone(string? Kind, int? Row, int Count, int DiameterMm, double AreaM2,
        double? CenterCoordinateM, double? ClearSpacingM, double? RowGapM, Point[]? Positions);
    sealed record Row(int? Index, string? Label, double? N, double? Mx, double? My,
        bool? Passed, double? Utilization, string? Governing);
    sealed record Trace(int Index, double InitialMx, double InitialMy, int Iterations, double Residual,
        double EpsConcreteCompression, double EpsConcreteUlt, double EpsRebarTension, double EpsRebarUlt,
        bool ConcreteOk, bool RebarOk, double E0, double Ky, double Kz);
    sealed record Snapshot(string? Tag, double ConcreteAreaM2, string[]? Concrete, string[]? Steel,
        string? Objective, double? MinPercentOverride, Row[]? UncheckedLoads,
        CScore.Design.RebarDesignResult.MinimumCheck[]? MinimumChecks,
        Point[][]? Holes, Point[][]? Contours, int[]? DiametersMm, int MaxRows, double MinSpacingM, double VerticalSpacingMm,
        double? SurfaceCoverMm, double StirrupMm, double MaxPercent, bool EtaEnabled, bool Ten,
        double SolverTol, bool Exact, int Budget, string? Symmetry, string? CalcType, Trace? Trace);
    sealed record Variant(Zone[]? Zones, double? TotalAreaM2, double? MassKgM, double? DeltaPercent,
        double? Utilization, int? WorstCombinationIndex);
    sealed record Data(string? Status, string? Reason, string? Error, Zone[]? Zones, Row[]? Rows,
        Row[]? Combinations, Variant[]? Alternatives, Snapshot? Report, double? TotalAreaM2, double? Percent,
        double? Utilization, int? WorstCombinationIndex, bool? Optimal, bool BudgetExhausted,
        int? VariantsChecked, int? Unresolved, int? GeometryRejected, int? BoundRejected);

    string T(string key) => ReportStrings.Get(key, localize);
    string S(string key) => T("NdmReport" + key);
    string R(string key) => T("RebarDesign" + key);
    static string F(double? x) => x?.ToString("0.######", CultureInfo.InvariantCulture) ?? "—";
    static string K(double? x) => x is >= 0 and < double.MaxValue
        ? ReportNumberFormatter.FormatUtilization(x.Value) : "—";
    string ZoneName(Zone z) => z.Kind switch
    {
        "corner" when z.Count >= 7 => R("Polar"),
        "corner" => R("ZoneCorner"),
        "edgeTop" => R("ZoneEdgeTop"),
        "edgeBottom" => R("ZoneEdgeBottom"),
        "edgeLeft" => R("ZoneEdgeLeft"),
        "edgeRight" => R("ZoneEdgeRight"),
        _ => "—"
    };
    string Criterion(Row row) => row.Governing switch
    {
        "concrete" => R("GoverningConcrete"),
        "rebar" => R("GoverningRebar"),
        "stability" => R("GoverningStability"),
        "none" when row.Passed == false => S("Diverged"),
        _ => "—"
    };
    ReportKeyValueTable Table(params (string, string)[] rows) =>
        new(rows, T("SteelReportKey"), T("SteelReportValue"));

    public ReportDocument Build(ReportContext context)
    {
        var task = context.Task;
        var result = context.Result;
        string tag = task.Num > 0 ? $"№ {task.Num} {task.Tag}".TrimEnd() : task.Tag;
        var doc = new ReportDocument(T("CalcTaskKind_" + task.Kind) +
            (string.IsNullOrWhiteSpace(tag) ? "" : " · " + tag));
        Data? d;
        try { d = JsonSerializer.Deserialize<Data>(result.DataJson ?? "", JsonSerializerOptions.Web); }
        catch (JsonException) { d = null; }
        if (d == null || result.Status == "error" || d.Error != null)
            return doc.Add(new ReportWarning(d?.Error ?? S("Incomplete")));

        var rows = d.Rows ?? d.Combinations ?? [];
        if (rows.Length == 0) rows = d.Report?.UncheckedLoads ?? [];
        var zones = d.Zones ?? [];
        if (rows.Any(r => r == null) || zones.Any(z => z == null))
            return doc.Add(new ReportWarning(S("Incomplete")));
        var worst = rows.FirstOrDefault(r => r.Index != null && r.Index == d.WorstCombinationIndex);
        var input = d.Report;
        double? area = zones.Length > 0 ? zones.Sum(z => z.AreaM2) : null;
        bool ok = (d.Status ?? result.Status) == "ok" && result.Status is null or "" or "ok";
        bool complete = zones.Any(z => z.Count > 0) && zones.All(z => z.Count >= 0 &&
            (z.Count == 0 || z is { DiameterMm: > 0, AreaM2: > 0 })) &&
            d.TotalAreaM2 > 0 && Math.Abs(area.GetValueOrDefault() - d.TotalAreaM2.Value) <= 5.01e-9 &&
            d.Percent > 0 && worst != null && d.Utilization is >= 0 and <= 1.001 &&
            input?.MinimumChecks?.Any(c => c is not { Passed: true }) != true &&
            input?.Trace is not { ConcreteOk: false } and not { RebarOk: false } &&
            rows.Select(r => r.Index).Distinct().Count() == rows.Length &&
            rows.All(r => r is { Passed: true, Index: >= 0, N: not null, Mx: not null, My: not null,
                Utilization: >= 0 and < double.MaxValue, Governing: "concrete" or "rebar" }) && worst.Utilization == d.Utilization &&
            rows.Max(r => r.Utilization) == d.Utilization;
        bool accepted = ok && complete;
        doc.Add(new ReportHeading(1, S(accepted ? "Accepted" : ok ? "Incomplete" : "Rejected")));
        if (!string.IsNullOrWhiteSpace(d.Reason)) doc.Add(new ReportWarning(d.Reason));
        if (ok && !complete) doc.Add(new ReportWarning(S("Incomplete")));
        if (!accepted && zones.Length > 0) doc.Add(new ReportWarning(R("ReviewOnly")));
        if (!string.IsNullOrWhiteSpace(input?.Tag) || !string.IsNullOrWhiteSpace(result.Created))
            doc.Add(new ReportParagraph($"{input?.Tag} · {result.Created}".Trim(' ', '·')));
        if (zones.Length > 0)
            doc.Add(new ReportParagraph($"As = {F(area * 1e4)} {S("Area")}    ·    μ = {F(d.Percent)} %    ·    K = {K(d.Utilization)}"));
        if (worst != null)
        {
            string label = string.IsNullOrWhiteSpace(worst.Label) ? "" : $" · {worst.Label}";
            doc.Add(new ReportParagraph(string.Format(R("GoverningSummary"), worst.Index + 1) +
                $"{label} · {Criterion(worst)}"));
        }
        if (accepted && d.Optimal != null) doc.Add(new ReportParagraph(R(d.Optimal.Value ? "Optimal" : "Best")));
        if (d.BudgetExhausted && d.Reason != R("BudgetHit")) doc.Add(new ReportWarning(R("BudgetHit")));
        if (zones.Length > 0)
        {
            zones = zones.Where(z => z.Count > 0).ToArray();
            if (Section(zones, input?.Contours, input?.Holes) is { } image) doc.Add(image);
            doc.Add(new ReportHeading(2, R("RowsLabel")))
                .Add(new ReportTable([S("Zone"), S("Row"), "n × Ø", "As, " + S("Area"), S(zones.Any(z => z.Kind == "corner" && z.Count >= 7) ? "Radius" : "Axis"), S("Clear"), S("Gap")],
                    zones.Select(z => (IReadOnlyList<string>)[ZoneName(z), F(z.Row), $"{z.Count} × {z.DiameterMm}",
                        F(z.AreaM2 * 1e4), F(z.CenterCoordinateM * 1000), F(z.ClearSpacingM * 1000), F(z.RowGapM * 1000)]).ToArray()))
                .Add(new ReportParagraph(S("Coordinates")));
        }
        if (input is { ConcreteAreaM2: > 0, MaxRows: > 0 })
        {
            doc.Add(new ReportHeading(1, S("Input")))
                .Add(Table((S("Materials"), string.Join(" / ", (input.Concrete ?? []).Concat(input.Steel ?? []))),
                    (R("Objective"), input.Objective is "area" or "count" or "diameters" or "practical" or "combined"
                        ? R(input.Objective) : "—"),
                    (R("MinPercentLabel"), F(input.MinPercentOverride)),
                    (R("DiametersLabel"), string.Join(", ", input.DiametersMm ?? [])),
                    (R("SymmetryLabel"), input.Symmetry is "Both" or "Mx" or "My" or "None" ? R("Symmetry" + input.Symmetry) : "—"),
                    (S("Limits"), $"{input.MaxRows} / {F(input.MaxPercent)} %"),
                    (S("Spacing"), $"{F(input.MinSpacingM * 1000)} / {F(input.VerticalSpacingMm)}"),
                    (S("Cover"), $"{F(input.SurfaceCoverMm)} / {F(input.StirrupMm)}"),
                    (S("Model"), $"{input.CalcType} / {S(input.Ten ? "Yes" : "No")} / {S(input.EtaEnabled ? "Yes" : "No")}"),
                    (S("Search"), input.Exact ? S("Exact") : $"{S("Budget")} {input.Budget}")));
        }
        if (d.VariantsChecked != null && d.Unresolved != null && d.GeometryRejected != null && d.BoundRejected != null)
            doc.Add(new ReportParagraph(string.Format(R("Stats"), d.VariantsChecked, d.Unresolved) + " " +
                string.Format(R("RejectCounts"), d.GeometryRejected, d.BoundRejected)));
        if (d.Alternatives is { Length: > 1 } variants && variants.All(v => v?.Zones?.All(z => z != null) == true))
            doc.Add(new ReportHeading(2, S("Variants")))
                .Add(new ReportTable(["№", S("Bars"), "As, " + S("Area"), R("Mass"), R("Delta"), "K", R("Worst")],
                    variants.Select((v,i) => (IReadOnlyList<string>)[F(i+1),
                        string.Join(" + ", v.Zones!.Where(z => z.Count > 0).GroupBy(z => z.DiameterMm)
                            .Select(g => $"{g.Sum(z => z.Count)}Ø{g.Key}")),
                        F(v.TotalAreaM2 * 1e4), F(v.MassKgM), F(v.DeltaPercent), K(v.Utilization), F(v.WorstCombinationIndex+1)]).ToArray()));
        if (rows.Length > 0)
        {
            string m = T("SteelReportMomentUnit");
            doc.Add(new ReportHeading(1, S("Loads"))).Add(new ReportParagraph(S("Signs")));
            if (Chart(rows) is { } chart) doc.Add(chart);
            doc.Add(new ReportTable(["№", R("Worst"), "N, " + T("SteelReportForceUnit"), "Mx, " + m, "My, " + m, "K", S("Criterion"), S("Check")],
                rows.Select(r => (IReadOnlyList<string>)[F(r.Index+1) + (r == worst ? " *" : ""), r.Label ?? "—",
                    F(r.N), F(r.Mx), F(r.My), K(r.Utilization), Criterion(r), r.Passed == null ? "—" : S(r.Passed.Value ? "Yes" : "No")]).ToArray()));
        }
        if (zones.Length > 0 && area > 0) AppendTrace(doc, zones, input, worst);
        doc.Add(new ReportHeading(1, S("Conclusion")));
        if (accepted) doc.Add(new ReportParagraph($"{S("Accepted")} · As = {F(area * 1e4)} {S("Area")} · K = {K(d.Utilization)}"))
            .Add(new ReportParagraph(R("Limits")));
        else doc.Add(new ReportWarning(ok ? S("Incomplete") : d.Reason ?? S("Rejected")));
        return doc;
    }
}
