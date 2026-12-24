using CScore;

namespace OpenCS.Reporting;

/// <summary>Поставщик отчёта по раскрытию нормальных трещин.</summary>
public sealed class CrackWidthReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    /// <inheritdoc/>
    public string TaskKind => "crack_width";

    /// <inheritdoc/>
    public IReadOnlyCollection<string> SupportedKinds => [TaskKind];

    /// <inheritdoc/>
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind, StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyList<ReportImageRequest> DescribeImages(CalcTask task, CalcResult result)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(result);
        var data = CrackWidthReportData.Parse(result.DataJson);
        if (!data.Cracked || !data.PlaneConverged || data.E0 == null || data.Ky == null || data.Kz == null) return [];
        var plane = new Kurvature { e0 = data.E0 ?? 0, ky = data.Ky ?? 0, kz = data.Kz ?? 0 };
        return [new("strain", L(data.PlaneIsTotal ? "FullMap" : "LongMap"),
            plane, CalcType.N, ReportImageMode.Strain)];
    }

    /// <inheritdoc/>
    public ReportDocument Build(ReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!CanHandle(context.Task))
            throw new ArgumentException("Поставщик не поддерживает данный тип задачи.", nameof(context));

        var data = CrackWidthReportData.Parse(context.Result.DataJson);
        var document = new ReportDocument(L("WidthTitle") + (string.IsNullOrWhiteSpace(context.Task.Tag) ? "" : $" — {context.Task.Tag}"), localize);
        using var snapshot = System.Text.Json.JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        string V(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number
            ? F(value.GetDouble()) : "—";

        var summary = new NormalSectionSummary(document, context, localize);
        if (summary.HasError()) return document;
        bool complete = summary.Write(data);
        SectionReportSections.Identification(document, context,
            ReportStrings.Get("NormalReport_WidthUnits", localize), localize);

        document
            .Add(new ReportHeading(1, L("Input")))
            .Add(new ReportKeyValueTable(
            [
                ("N", V("N") + " " + L("Force")),
                (L("MxLoads"), $"{V("Mx_long")} / {V("Mx_total")} {L("Moment")}"),
                (L("MyLoads"), $"{V("My_long")} / {V("My_total")} {L("Moment")}"),
                (L("MxInitial"), $"{V("Mx_long_input")} / {V("Mx_total_input")} {L("Moment")}"),
                (L("MyInitial"), $"{V("My_long_input")} / {V("My_total_input")} {L("Moment")}"),
                (L("WidthLimits"), $"{V("acrc_ult_long")} / {V("acrc_ult_short")} {L("Mm")}")
            ], L("Parameter"), L("Value")))
            .Add(new ReportHeading(1, L("Formation")));

        if (!complete) return document;
        if (data.CentralTension)
        {
            // Центральное растяжение: Mcrc при заданной N вырожден — проверка по продольной силе.
            bool found = data.NCrc is > 0;
            document
                .Add(new ReportKeyValueTable(
                [
                    (L("Cracks"), data.Cracked ? L("Form") : L("NoForm")),
                    ("Ncrc", found ? $"{F(data.NCrc!.Value)} {L("Force")}" : L("NotFound")),
                    ("N / Ncrc", found && V("N") != "—" ? F(data.N / data.NCrc!.Value) : "—")
                ], L("Parameter"), L("Value")));
            if (found && V("N") != "—") summary.AxialCrack(data.N, data.NCrc!.Value);
        }
        else
        {
            document.Add(new ReportKeyValueTable(
            [
                (L("Cracks"), data.Cracked ? L("Form") : L("NoForm")),
                ("Mcrc", $"{V("Mcrc")} {L("Moment")}"),
                ("Mx_crc / My_crc", $"{V("Mx_crc")} / {V("My_crc")} {L("Moment")}"),
                ("εmax,t / εt,ult", $"{V("eps_max_tension")} / {V("eps_tension_limit")}")
            ], L("Parameter"), L("Value")));
        }

        if (!data.Cracked)
        {
            document.Add(new ReportParagraph(L("NoCheck")));
            AddCommonSections(document, context, data);
            return document;
        }

        if (!data.PlaneConverged)
        {
            document.Add(new ReportWarning(
                L("NoPlane")));
            return document;
        }

        document.Add(new ReportHeading(1, ReportStrings.Get("NormalReport_Opening", localize)));
        summary.WidthTrace(data);
        document
            .Add(new ReportTable(
                [L("Component"), L("Explanation"), L("WidthMm")],
                [
                    (IReadOnlyList<string>)["acrc1", L("Sustained"), V("acrc1")],
                    (IReadOnlyList<string>)["acrc2", L("Entire"), V("acrc2")],
                    (IReadOnlyList<string>)["acrc3", L("Brief"), V("acrc3")],
                    (IReadOnlyList<string>)["acrc,long", "acrc1", V("acrc_long")],
                    (IReadOnlyList<string>)["acrc,short", "acrc1 + acrc2 − acrc3", V("acrc_short")]
                ]));

        if (data.PlaneIsTotal)
            document.Add(new ReportParagraph(L("TotalOnly")));
        if (data.OnsetByAxialForce)
            document.Add(new ReportParagraph(L("Onset") + " " + SectionReportSections.F(data.NCrc) + " " + L("Force")));
        var intermediate = new List<(string Key, string Value)>
        {
            ("h0", $"{V("h0")} {L("Mm")}"),
            data.XtEff is double xtEff
                ? (L("HeightEff"), $"{SectionReportSections.F(data.H)} / {(data.Xt is double xt ? F(xt) : L("FullTension"))} / {F(xtEff)} {L("Mm")}")
                : (L("Height"), $"{SectionReportSections.F(data.H)} / {(data.Xt is double xtOld ? F(xtOld) : L("FullTension"))} {L("Mm")}")
        };
        if (data.A is double aVal && data.H is double hVal)
            intermediate.Add((L("AbtBounds"), $"{F(aVal)} / {F(2.0 * aVal)} / {F(0.5 * hVal)} {L("Mm")}"));
        intermediate.AddRange([
            (L("ConcreteUtil"), SectionReportSections.F(data.UtilConcrete)),
            ("σs,total / Rs,ser", $"{V("sigma_s_total")} / {V("rs_ser")} {L("MPa")}"),
            ("σs / σs,cr / σs,cr2", $"{V("sigma_s")} / {V("sigma_s_crc")} / {V("sigma_s_crc2")} {L("MPa")}"),
            ("As,tens / Abt", $"{V("As_tens")} / {V("Abt")} {L("Cm2")}"),
            ("ls / ds,eq", $"{V("ls")} / {V("ds_eq")} {L("Mm")}")
        ]);
        document
            .Add(new ReportParagraph(L("PerBar")))
            .Add(new ReportTable(
                [L("Xmm"), L("Ymm"), "ψs", L("Along"), "ψs2", L("Ashort")],
                data.AcrcByRebar.Select(row => (IReadOnlyList<string>)[
                    F(row.X), F(row.Y), F(row.PsiS), F(row.AcrcLongMm), F(row.PsiS2), F(row.AcrcShortMm)]).ToList()))
            .Add(new ReportHeading(1, L("Intermediate")))
            .Add(new ReportKeyValueTable(intermediate, L("Parameter"), L("Value")));

        AddCommonSections(document, context, data);
        if (!data.PassedLong)
            document.Add(new ReportWarning(L("LongFail")));
        if (!data.PassedShort)
            document.Add(new ReportWarning(L("ShortFail")));
        if (data.PassedSteel == false)
            document.Add(new ReportWarning(L("SteelFail")));
        if (!data.CrcConverged)
            document.Add(new ReportWarning(L("CrcFail")));
        if (!data.PlaneConverged)
            document.Add(new ReportWarning(L("LongPlaneFail")));
        return document;
    }

    void AddCommonSections(ReportDocument document, ReportContext context, CrackWidthReportData data)
    {
        SectionReportSections.Eta(document, data.Eta, localize);
        if (context.Images.TryGetValue("strain", out var strain))
            document.Add(new ReportImage(L(data.PlaneIsTotal ? "FullMap" : "LongMap"), strain));
        var plane = new Kurvature { e0 = data.E0 ?? 0, ky = data.Ky ?? 0, kz = data.Kz ?? 0 };
        if (context.Section is { } section)
        {
            SectionReportSections.Geometry(document, section, plane, localize);
            SectionReportSections.MaterialsAndDiagrams(document, section, CalcType.N, plane, localize);
            if (data.PlaneConverged && data.E0.HasValue && data.Ky.HasValue && data.Kz.HasValue)
                SectionReportSections.Rebar(document, section, plane, CalcType.N, localize);
            SectionReportSections.Prestress(document, data.Prestress, localize);
        }
        else
            SectionReportSections.SectionMissingWarning(document, localize);
    }

    string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);

    static string F(double value) => SectionReportSections.F(value);
}
