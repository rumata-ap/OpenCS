using System.Globalization;
using System.Text.Json;
using CScore;
using CScore.Sp16;

namespace OpenCS.Reporting;

/// <summary>Проверки стального элемента по сохранённому результату СП 16.</summary>
public sealed partial class SteelReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    public string TaskKind => "steel_check";
    public IReadOnlyCollection<string> SupportedKinds { get; } =
        Enum.GetValues<Sp16TaskKind>().Select(Sp16Checker.KindCode).ToArray();

    static readonly Lazy<Dictionary<string, string>> Russian = new(() =>
    {
        const string name = "OpenCS.Reporting.Strings.xaml";
        using var stream = typeof(SteelReportProvider).Assembly.GetManifestResourceStream(name)!;
        return Utilites.XamlStringDictionaryReader.Read(stream, name);
    });

    string Text(string key)
    {
        var value = localize?.Invoke(key);
        return value == null || value == key ? Russian.Value[key] : value;
    }

    string S(string key) => Text("SteelReport" + key);

    string Label(string key)
    {
        string? unit = key switch
        {
            "N" or "Q" or "Qx" or "Qy" or "F" => S("ForceUnit"),
            "M" or "Mx" or "My" or "T" => S("MomentUnit"),
            "b" or "h" or "x" or "y" or "tw" or "tf" or "t" or "lef" or "hef" or "bef"
                or "i" or "imin" or "lef,x" or "lef,y" or "lef,b" => S("LengthUnit"),
            "A" or "An" or "Af" or "Aw" => S("LengthUnit") + "²",
            "Wcx" or "Wcy" or "Wc" or "Wn,min" or "Wxn,min" or "Wyn,min" or "S" => S("LengthUnit") + "³",
            "I" or "Ix" or "Iy" or "Ixy" => S("LengthUnit") + "⁴",
            "R" or "Ry" or "Rs" or "Ru" or "E" or "σ" or "σx" or "σy" or "σmax" or "σloc"
                or "τ" or "τxy" or "τcr" or "σcr" => S("StressUnit"),
            _ => null
        };
        return unit == null ? key : $"{key}, {unit}";
    }

    sealed record Input(double? LefX, double? LefY, double? LefB, double? GammaC);
    sealed record Properties(double Area, double InertiaX, double InertiaY, double InertiaXY,
        double Width, double Height, double Ry, double? Ru, double Rs, double E);
    sealed record Forces(string? Name, double? N, double? Mx, double? My, double? Qx, double? Qy, double? T);
    sealed record Check(string? NormRef, string? Clause, string? Formula, string? Description,
        double? Applied, double? Allowable, double? Ratio, string? Status,
        Dictionary<string, double?>? Variables, string[]? Notes)
    {
        public string Reference => $"{NormRef ?? Clause} {Formula}".Trim();
        public bool Applicable => Status is "Ok" or "Fail";
        public string RatioText => Applicable && Ratio is double r
            ? ReportNumberFormatter.FormatUtilization(Status == "Ok" && r > 1 && r <= 1 + 1e-12 ? 1 : r)
            : "—";
    }
    sealed record Data(string? Error, string? SectionTag, string? SteelTag, string? EffectiveKind,
        Input? Context, Forces? Forces, Check[]? Details, string[]? Notes, bool? Passed, double? Utilization,
        Properties? Properties);

    static string Number(double? x) => x?.ToString("G9", CultureInfo.InvariantCulture) ?? "—";

    string Status(Check check) => check.Status switch
    {
        "Ok" => S("OK"),
        "Fail" => S("Fail"),
        "NotApplicable" => Text("Sp16NotApplicable"),
        _ => "—"
    };

    public ReportDocument Build(ReportContext context)
    {
        var task = context.Task;
        var result = context.Result;
        var tag = $"№ {task.Num} {task.Tag}".TrimEnd();
        var doc = new ReportDocument($"{Text("CalcTaskKind_" + task.Kind)} — {tag}");
        doc.Add(new ReportHeading(1, S("Id")))
            .Add(new ReportKeyValueTable([(S("Task"), tag), (S("Date"), result.Created ?? "—")], S("Key"), S("Value")))
            .Add(new ReportParagraph(S("Units")));

        Data? data;
        try { data = JsonSerializer.Deserialize<Data>(result.DataJson ?? "", JsonSerializerOptions.Web); }
        catch (JsonException) { data = null; }
        if (result.Status == "error" || !string.IsNullOrWhiteSpace(data?.Error))
            return doc.Add(new ReportWarning($"{S("Failure")} — {data?.Error ?? S("Incomplete")}"));
        if (data?.Details is not { Length: > 0 } checks || checks.Any(c => c == null))
            return doc.Add(new ReportWarning(S("Incomplete")));

        var p = data.Context;
        var f = data.Forces;
        var active = checks.Where(c => c.Applicable).ToArray();
        var governing = active.MaxBy(c => c.Ratio);
        bool failed = active.Any(c => c.Status == "Fail");
        bool complete = governing != null && checks.All(c => c.Applicable || c.Status == "NotApplicable")
            && active.All(c => c.Ratio is >= 0 and < double.PositiveInfinity && (c.Ratio <= 1 + 1e-12) == (c.Status == "Ok"))
            && data.Utilization == governing.Ratio && data.Passed == !failed
            && result.Status == (failed ? "not_passed" : "ok")
            && p is { LefX: > 0, LefY: > 0, LefB: not null, GammaC: > 0 }
            && f is { N: not null, Mx: not null, My: not null, Qx: not null, Qy: not null, T: not null };
        if (complete && governing != null)
            doc.Blocks.Insert(0, new ReportTable(
                [Text("SteelCheckColResult"), S("Ratio") + " max", S("Governs")],
                [[Status(governing), governing.RatioText, $"№ {Array.IndexOf(checks, governing) + 1} · {governing.Reference}"]]));
        doc.Add(new ReportHeading(1, S("Inputs")))
            .Add(new ReportKeyValueTable([
                (S("Type"), Text("CalcTaskKind_" + (SupportedKinds.Contains(data.EffectiveKind) ? data.EffectiveKind : task.Kind))),
                (S("Section"), data.SectionTag ?? "—"), (S("Steel"), data.SteelTag ?? "—"),
                (S("Load"), f?.Name ?? "—"), (Label("lef,x"), Number(p?.LefX)), (Label("lef,y"), Number(p?.LefY)),
                (Label("lef,b"), Number(p?.LefB)), ("γc", Number(p?.GammaC))
            ], S("Key"), S("Value")))
            .Add(new ReportTable([Label("N"), Label("Mx"), Label("My"), Label("Qx"), Label("Qy"), Label("T")],
                [[Number(f?.N), Number(f?.Mx), Number(f?.My), Number(f?.Qx), Number(f?.Qy), Number(f?.T)]]));
        if (data.Notes is { Length: > 0 })
        {
            doc.Add(new ReportHeading(2, S("Notes")));
            foreach (var note in data.Notes) doc.Add(new ReportParagraph(note));
        }
        if (data.Properties is { } props)
        {
            doc.Add(new ReportHeading(2, S("Properties")))
                .Add(new ReportTable([Label("b"), Label("h"), Label("A"), Label("Ix"), Label("Iy"), Label("Ixy")],
                    [[Number(props.Width), Number(props.Height), Number(props.Area),
                      Number(props.InertiaX), Number(props.InertiaY), Number(props.InertiaXY)]]))
                .Add(new ReportTable([Label("Ry"), Label("Ru"), Label("Rs"), Label("E")],
                    [[Number(props.Ry), Number(props.Ru), Number(props.Rs), Number(props.E)]]));
        }
        if (context.Section is { Areas.Count: > 0 } section)
            doc.Add(new ReportHeading(1, S("Scheme")))
                .Add(new ReportImage(S("Scheme"), new CrossSectionReportSvgRenderer().Render(section, S("Scheme"))));

        doc.Add(new ReportHeading(1, S("Summary")))
            .Add(new ReportTable(["№", Text("SteelCheckColCheck"), S("Ratio"), Text("SteelCheckColResult")],
                checks.Select((c, i) => (IReadOnlyList<string>)[(i + 1).ToString(), c.Description ?? c.Reference,
                    c.RatioText, Status(c)]).ToArray()));
        AppendChart(doc, checks);
        doc.Add(new ReportHeading(1, S("Details")));
        for (int i = 0; i < checks.Length; i++)
            AppendCheck(doc, checks[i], i + 1, data.Properties);

        doc.Add(new ReportHeading(1, S("Conclusion")));
        if (checks.All(c => c.Status == "NotApplicable") && result.Status == "not_applicable")
            return doc.Add(new ReportWarning(Text("Sp16NotApplicable")));

        if (!complete || governing == null)
            return doc.Add(new ReportWarning(S("Incomplete")));

        string verdict = $"{Status(governing)}. {S("Governs")} № {Array.IndexOf(checks, governing) + 1} — " +
            $"{governing.Description} {governing.Reference}, {S("Ratio")} = {governing.RatioText}";
        return doc.Add(failed ? new ReportWarning(verdict) : new ReportParagraph(verdict));
    }

    void AppendCheck(ReportDocument doc, Check c, int index, Properties? properties)
    {
        var status = c.Status switch
        {
            "Ok" => ReportCalculationStatus.Passed,
            "Fail" => ReportCalculationStatus.Failed,
            "NotApplicable" => ReportCalculationStatus.NotApplicable,
            _ => ReportCalculationStatus.Error
        };
        var rows = new List<(string, string)>();
        if (c.Applied != null) rows.Add((Text("SteelCheckColApplied"), Number(c.Applied)));
        if (c.Allowable != null) rows.Add((Text("SteelCheckColAllowable"), Number(c.Allowable)));
        if (c.Variables != null)
            rows.AddRange(c.Variables.Select(v => (Label(v.Key), Number(v.Value))));
        var expression = Trace(c, properties);
        string comparison = c.Ratio <= 1 + 1e-12 ? "≤" : ">";
        string ratio = c.Applicable && c.Ratio != null ? $"{S("Ratio")} = {c.RatioText} {comparison} 1" : "";
        doc.Add(new ReportCalculationStep
        {
            StepId = $"steel-{index}", Title = $"{index}. {c.Description}", Reference = c.Reference,
            Formula = expression != null ? ReportMathExpression.Latex("K = " + expression.Symbols)
                : ReportMathExpression.Plain(c.Applicable ? $"{S("Ratio")} ≤ 1" : ""),
            Substitution = expression != null ? ReportMathExpression.Latex("K = " + expression.Values)
                : ReportMathExpression.Plain(""),
            Result = ReportMathExpression.Plain(ratio),
            Status = status, StatusText = Status(c), Note = string.Join(" · ", c.Notes ?? [])
        });
        if (c.Applicable && expression == null)
            doc.Add(new ReportWarning(S("TraceUnavailable")));
        if (rows.Count > 0)
            doc.Add(new ReportKeyValueTable(rows, S("Key"), S("Value")));
    }
}
