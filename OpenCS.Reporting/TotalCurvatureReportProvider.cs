using System.Text.Json;
using CScore;

namespace OpenCS.Reporting;

/// <summary>Поставщик отчёта по полной кривизне нормального сечения.</summary>
public sealed class TotalCurvatureReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    /// <inheritdoc/>
    public string TaskKind => "total_curvature";

    /// <inheritdoc/>
    public IReadOnlyCollection<string> SupportedKinds => [TaskKind];

    /// <inheritdoc/>
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind, StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyList<ReportImageRequest> DescribeImages(CalcTask task, CalcResult result)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(result);
        var data = TotalCurvatureReportData.Parse(result.DataJson);
        var requests = new List<ReportImageRequest>();
        AddImageRequest(requests, "stage1", L("Map1"), data.Stage1);
        AddImageRequest(requests, "stage2", L("Map2"), data.Stage2);
        AddImageRequest(requests, "stage3", L("Map3"), data.Stage3);
        return requests;
    }

    /// <inheritdoc/>
    public ReportDocument Build(ReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CanHandle(context.Task))
            throw new ArgumentException("Поставщик не поддерживает данный тип задачи.", nameof(context));

        var data = TotalCurvatureReportData.Parse(context.Result.DataJson);
        var document = new ReportDocument(L("CurveTitle") + (string.IsNullOrWhiteSpace(context.Task.Tag) ? "" : $" — {context.Task.Tag}"), localize);
        using var snapshot = System.Text.Json.JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        string V(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number
            ? F(value.GetDouble()) : "—";

        var summary = new NormalSectionSummary(document, context, localize);
        if (summary.HasError()) return document;
        summary.Write(data);
        SectionReportSections.Identification(document, context,
            ReportStrings.Get("NormalReport_CurveUnits", localize), localize);

        string forcesMode = ReadForcesMode(context.Task.ParamsJson);
        document
            .Add(new ReportHeading(1, L("Input")))
            .Add(new ReportKeyValueTable(
            [
                ("N", V("N") + " " + L("Force")),
                (L("MxLoads"), $"{V("Mx_long")} / {V("Mx_total")} {L("Moment")}"),
                (L("MyLoads"), $"{V("My_long")} / {V("My_total")} {L("Moment")}"),
                (L("ModeForces"), forcesMode)
            ], L("Parameter"), L("Value")))
            .Add(new ReportHeading(1, L("Presence")))
            .Add(new ReportKeyValueTable(
            [
                (L("Segment"), data.Cracked ? L("Cracked") : L("Uncracked")),
                ("Mcrc", $"{V("Mcrc")} {L("Moment")}"),
                ("Mx_crc / My_crc", $"{V("Mx_crc")} / {V("My_crc")} {L("Moment")}"),
                (L("CrcStatus"), data.CrcConverged ? L("Reached") : L("Unreached"))
            ], L("Parameter"), L("Value")));
        if (new[] { "N", "Mx_long", "My_long", "Mx_total", "My_total" }.All(k => V(k) != "—"))
            summary.SectionEquations(data);
        AddStageTables(document, data, summary);
        if (data.AllConverged && V("k_full") != "—")
            document.Add(new ReportTable(
                [L("Final"), L("Value"), L("Unit")],
                [
                    (IReadOnlyList<string>)["ky_full", V("ky_full"), L("Inverse")],
                    (IReadOnlyList<string>)["kz_full", V("kz_full"), L("Inverse")],
                    (IReadOnlyList<string>)["k_full", V("k_full"), L("Inverse")]
                ]));

        AddImages(document, context.Images);
        var first = new[] { data.Stage1, data.Stage2, data.Stage3 }.FirstOrDefault(
            stage => stage is { Converged: true, E0: not null, Ky: not null, Kz: not null });
        var plane = StagePlane(first);
        if (context.Section is { } section)
        {
            SectionReportSections.Geometry(document, section, plane, localize);
            SectionReportSections.MaterialsAndDiagrams(document, section, CalcType.N, plane, localize);
            if (first != null) SectionReportSections.Rebar(document, section, plane, CalcTypeFor(first.CalcType), localize);
            SectionReportSections.Prestress(document, data.Prestress, localize);
        }
        else
            SectionReportSections.SectionMissingWarning(document, localize);

        if (!data.AllConverged)
            document.Add(new ReportWarning(L("StageProblem")));
        AddStageWarnings(document, data.Stage1, "stage1");
        AddStageWarnings(document, data.Stage2, "stage2");
        AddStageWarnings(document, data.Stage3, "stage3");
        return document;
    }

    void AddStageTables(ReportDocument document, TotalCurvatureReportData data, NormalSectionSummary summary)
    {
        document.Add(new ReportHeading(1, L("Stages")))
            .Add(new ReportParagraph(L("StageGuide")));
        AddStageTable(document, summary, "stage1", L("Title1"), data.Stage1);
        AddStageTable(document, summary, "stage2", L("Title2"), data.Stage2);
        AddStageTable(document, summary, "stage3", L("Title3"), data.Stage3);
    }

    void AddStageTable(ReportDocument document, NormalSectionSummary summary, string key, string title, TotalCurvatureStageData? stage)
    {
        if (stage == null)
        {
            document.Add(new ReportParagraph(title + " — " + L("StageMissing")));
            return;
        }
        document.Add(new ReportHeading(2, title))
            .Add(new ReportKeyValueTable(
            [
                ("Mx / My", $"{SectionReportSections.F(stage.Mx)} / {SectionReportSections.F(stage.My)} {L("Moment")}"),
                ("ε₀", SectionReportSections.F(stage.E0)),
                ("κy / κz", $"{SectionReportSections.F(stage.Ky)} / {SectionReportSections.F(stage.Kz)} {L("Inverse")}"),
                (L("Calc"), CalcTypeTitle(stage.CalcType)),
                (L("TensionConcrete"), stage.ConcreteTension ? L("Included") : L("Excluded")),
                (L("Convergence"), stage.Converged ? L("Reached") : L("Unreached"))
            ], L("Parameter"), L("Value")))
            .Add(new ReportTable(
                ["№", L("Xm"), L("Ym"), "ψs", L("Included")],
                stage.PsiSByRebar.Select(row => (IReadOnlyList<string>)[
                    row.Num?.ToString() ?? "—", SectionReportSections.F(row.X), SectionReportSections.F(row.Y),
                    SectionReportSections.F(row.PsiS), row.Applicable ? L("Yes") : L("No")]).ToList()));
        summary.StageTrace(key, stage);
    }

    void AddImages(ReportDocument document, IReadOnlyDictionary<string, string> images)
    {
        AddImage(document, images, "stage1", L("Map1"));
        AddImage(document, images, "stage2", L("Map2"));
        AddImage(document, images, "stage3", L("Map3"));
    }

    static void AddImage(ReportDocument document, IReadOnlyDictionary<string, string> images,
        string key, string title)
    {
        if (images.TryGetValue(key, out var svg))
            document.Add(new ReportImage(title, svg));
    }

    static void AddImageRequest(List<ReportImageRequest> requests, string key, string title,
        TotalCurvatureStageData? stage)
    {
        if (stage is not { Converged: true, E0: not null, Ky: not null, Kz: not null }) return;
        requests.Add(new ReportImageRequest(key, title, StagePlane(stage), CalcTypeFor(stage.CalcType), ReportImageMode.Strain));
    }

    static Kurvature StagePlane(TotalCurvatureStageData? stage) => new()
    {
        e0 = stage?.E0 ?? 0,
        ky = stage?.Ky ?? 0,
        kz = stage?.Kz ?? 0
    };

    static CalcType CalcTypeFor(string? value)
        => string.Equals(value, "NL", StringComparison.OrdinalIgnoreCase) ? CalcType.NL : CalcType.N;

    string CalcTypeTitle(string? value)
        => CalcTypeFor(value) == CalcType.NL ? L("MatNL") : L("MatN");

    string ReadForcesMode(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return L("Unset");
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("ForcesMode", out var mode))
                return mode.GetString() ?? L("Unset");
        }
        catch (JsonException)
        {
            return L("ParseFailed");
        }
        return L("Unset");
    }

    void AddStageWarnings(ReportDocument document, TotalCurvatureStageData? stage, string key)
    {
        if (stage is { Converged: false })
            document.Add(new ReportWarning(key + " — " + L("StageFailed")));
    }

    string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);

    static string F(double value) => SectionReportSections.F(value);
    static string F(double? value) => SectionReportSections.F(value);
}
