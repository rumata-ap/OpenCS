using CScore;

namespace OpenCS.Reporting;

/// <summary>Поставщик отчёта по прочности нормального сечения для трёх limit_* видов.</summary>
public sealed class LimitForceReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    /// <inheritdoc/>
    public string TaskKind => "limit_moment";

    /// <inheritdoc/>
    public IReadOnlyCollection<string> SupportedKinds => ["limit_force", "limit_moment", "limit_axial"];

    /// <inheritdoc/>
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind, StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyList<ReportImageRequest> DescribeImages(CalcTask task, CalcResult result)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(result);
        var data = LimitForceReportData.Parse(result.DataJson);
        if (result.Status is "error" or "not_converged" || !data.Converged || !NormalSectionSummary.HasPlane(result.DataJson)) return [];
        var plane = new Kurvature { e0 = data.E0, ky = data.Ky, kz = data.Kz };
        return
        [
            new("strain", L("LimitMap"), plane, task.CalcType, ReportImageMode.Strain),
            new("stress", L("LimitStress"), plane, task.CalcType, ReportImageMode.Stress)
        ];
    }

    /// <inheritdoc/>
    public ReportDocument Build(ReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!SupportedKinds.Contains(context.Task.Kind, StringComparer.Ordinal))
            throw new ArgumentException("Поставщик не поддерживает данный тип задачи.", nameof(context));

        var data = LimitForceReportData.Parse(context.Result.DataJson);
        var document = new ReportDocument(L("LimitTitle") + (string.IsNullOrWhiteSpace(context.Task.Tag) ? "" : $" — {context.Task.Tag}"), localize);
        var summary = new NormalSectionSummary(document, context, localize);
        if (summary.HasError()) return document;
        summary.Write(data);
        foreach (var warning in data.Warnings)
            document.Add(new ReportWarning(warning));
        SectionReportSections.Identification(document, context, L("Units"), localize);
        using var snapshot = System.Text.Json.JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        string Value(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number
            ? SectionReportSections.F(v.GetDouble()) : "—";

        document.Add(new ReportHeading(1, L("Input")))
            .Add(new ReportKeyValueTable(
            [
                (L("Method"), SectionReportSections.ValueOrDash(data.SolverMethod)),
                (L("Count"), Value("iterations")),
                (L("Iterations"), Value("newton_iterations")),
                (L("Capacity"), Value("factor")),
                (L("Util"), Value("utilization")),
                (L("Governing"), Governing(data.Governing))
            ], L("Parameter"), L("Value")));
        if (root.TryGetProperty("utilization", out var util) && util.ValueKind == System.Text.Json.JsonValueKind.Null && data.Factor == 0)
            document.Add(new ReportWarning(L("Fixed")));
        if (!data.Converged || context.Result.Status == "not_converged") return document;

        document.Add(new ReportHeading(1, L("LimitLoad")))
            .Add(new ReportTable([L("Quantity"), L("Target"), L("Limit"), L("Result")],
                new[] { "N", "Mx", "My" }.Select(key => (IReadOnlyList<string>)[
                    L(key), Value(key + "_target"), Value(key + "_limit"), Value(key + "_result")]).ToList()));
        summary.StrainLimits(data);
        SectionReportSections.Eta(document, data.Eta, localize);
        SectionReportSections.Prestress(document, data.Prestress, localize);
        if (!NormalSectionSummary.HasPlane(context.Result.DataJson))
            return document.Add(new ReportWarning(L("Missing")));
        summary.SectionTrace(data.E0, data.Ky, data.Kz, false);
        foreach (var request in DescribeImages(context.Task, context.Result))
            if (context.Images.TryGetValue(request.Key, out var svg))
                document.Add(new ReportImage(request.Title, svg));
        if (context.Section is { } section)
        {
            var plane = new Kurvature { e0 = data.E0, ky = data.Ky, kz = data.Kz };
            SectionReportSections.Geometry(document, section, plane, localize);
            SectionReportSections.MaterialsAndDiagrams(document, section, context.Task.CalcType, plane, localize);
            SectionReportSections.Rebar(document, section, plane, context.Task.CalcType, localize);
        }
        else SectionReportSections.SectionMissingWarning(document, localize);
        return document;
    }

    string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);

    string Governing(string value) => value switch
    {
        "concrete" => L("CompressionLimit"),
        "rebar" => L("SteelLimit"),
        "both" => L("Both"),
        "concrete_tension" => L("ConcreteTension"),
        _ => SectionReportSections.ValueOrDash(value)
    };
}
