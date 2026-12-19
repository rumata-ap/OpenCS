using CScore;

namespace OpenCS.Reporting;

/// <summary>Поставщик отчёта по образованию трещин в нормальном сечении.</summary>
public sealed class CrackingReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    /// <inheritdoc/>
    public string TaskKind => "cracking";

    /// <inheritdoc/>
    public IReadOnlyCollection<string> SupportedKinds => [TaskKind];

    /// <inheritdoc/>
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind, StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyList<ReportImageRequest> DescribeImages(CalcTask task, CalcResult result)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(result);
        var data = CrackingReportData.Parse(result.DataJson);
        if (result.Status is "error" or "not_converged" || !data.Converged || !data.PlaneConverged || !NormalSectionSummary.HasPlane(result.DataJson)) return [];
        var plane = new Kurvature { e0 = data.E0 ?? 0, ky = data.Ky ?? 0, kz = data.Kz ?? 0 };
        return [new("strain", L("CrackMap"),
            plane, task.CalcType, ReportImageMode.Strain)];
    }

    /// <inheritdoc/>
    public ReportDocument Build(ReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CanHandle(context.Task))
            throw new ArgumentException("Поставщик не поддерживает данный тип задачи.", nameof(context));

        var data = CrackingReportData.Parse(context.Result.DataJson);
        var document = new ReportDocument(L("CrackingTitle") + (string.IsNullOrWhiteSpace(context.Task.Tag) ? "" : $" — {context.Task.Tag}"), localize);
        var summary = new NormalSectionSummary(document, context, localize);
        if (summary.HasError()) return document;
        summary.Write(data);
        SectionReportSections.Identification(document, context, L("Units"), localize);
        if (!data.Converged || context.Result.Status == "not_converged")
            document.Add(new ReportWarning(L("MomentFailure")));
        if (!data.PlaneConverged)
            document.Add(new ReportWarning(L("PlaneFailure")));
        if (!data.Converged || context.Result.Status == "not_converged" || !data.PlaneConverged) return document;
        if (data.E0 is not double e0 || data.Ky is not double ky || data.Kz is not double kz)
            return document.Add(new ReportWarning(L("Missing")));

        using var json = System.Text.Json.JsonDocument.Parse(context.Result.DataJson);
        string Value(string key) => json.RootElement.TryGetProperty(key, out var v) ? SectionReportSections.F(v.GetDouble()) : "—";
        document.Add(new ReportHeading(1, L("CrackingTitle")))
            .Add(new ReportTable([L("Quantity"), L("Value"), L("Unit")],
            [
                (IReadOnlyList<string>)["N", Value("N"), L("Force")],
                ["Mx,crc", Value("Mx_crc"), L("Moment")],
                ["My,crc", Value("My_crc"), L("Moment")],
                ["Mcrc", Value("Mcrc"), L("Moment")]
            ]));
        summary.CrackStrain(data);
        summary.SectionTrace(e0, ky, kz, true);
        if (context.Images.TryGetValue("strain", out var strain))
            document.Add(new ReportImage(L("CrackMap"), strain));
        if (context.Section is { } section)
        {
            var plane = new Kurvature { e0 = e0, ky = ky, kz = kz };
            SectionReportSections.Geometry(document, section, plane, localize);
            SectionReportSections.MaterialsAndDiagrams(document, section, context.Task.CalcType, plane, localize);
            SectionReportSections.Rebar(document, section, plane, context.Task.CalcType, localize);
            SectionReportSections.Prestress(document, data.Prestress, localize);
        }
        else
            SectionReportSections.SectionMissingWarning(document, localize);

        return document;
    }

    string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
}
