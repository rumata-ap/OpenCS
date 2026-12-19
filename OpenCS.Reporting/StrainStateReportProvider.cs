using System.Text.Json;
using System.Globalization;
using CScore;

namespace OpenCS.Reporting;

/// <summary>Поставщик расчётного отчёта одиночной задачи strain_state.</summary>
public sealed class StrainStateReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    /// <inheritdoc/>
    public string TaskKind => "strain_state";

    /// <inheritdoc/>
    public IReadOnlyCollection<string> SupportedKinds => [TaskKind];

    /// <inheritdoc/>
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind, StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyList<ReportImageRequest> DescribeImages(CalcTask task, CalcResult result)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(result);
        var data = StrainStateReportData.Parse(result.DataJson);
        if (result.Status is "error" or "not_converged" || !data.Converged || !NormalSectionSummary.HasPlane(result.DataJson)) return [];
        var plane = new Kurvature { e0 = data.E0, ky = data.Ky, kz = data.Kz };
        return
        [
            new("strain", L("Strain"), plane, task.CalcType, ReportImageMode.Strain),
            new("stress", L("Stress"), plane, task.CalcType, ReportImageMode.Stress)
        ];
    }

    /// <inheritdoc/>
    public ReportDocument Build(ReportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!SupportedKinds.Contains(context.Task.Kind, StringComparer.Ordinal))
            throw new ArgumentException("Поставщик не поддерживает данный тип задачи.", nameof(context));

        var task = context.Task;
        var data = StrainStateReportData.Parse(context.Result.DataJson);
        var doc = new ReportDocument(L("Title") + (string.IsNullOrWhiteSpace(task.Tag) ? "" : $" — {task.Tag}"), localize);
        var summary = new NormalSectionSummary(doc, context, localize);
        if (summary.HasError()) return doc;
        summary.Write(data);
        using var snapshot = JsonDocument.Parse(context.Result.DataJson);
        var root = snapshot.RootElement;
        SectionReportSections.Identification(doc, context, L("Units"), localize);
        doc.Add(new ReportHeading(1, L("Input")))
            .Add(new ReportKeyValueTable(
            [
                (L("Iterations"), V(root, "iterations")),
                (L("Residual"), V(root, "residual")),
                (L("Version"), SectionReportSections.ValueOrDash(data.FormulaVersion))
            ], L("Parameter"), L("Value")))
            .Add(new ReportTable([L("Quantity"), L("Target"), L("Result")],
                new[] { "N", "Mx", "My" }.Select(s => (IReadOnlyList<string>)[
                    s + ", " + L(s == "N" ? "Force" : "Moment"),
                    V(root, s + "_target"), V(root, s + "_result")]).ToList()));
        if (!data.Converged || context.Result.Status == "not_converged") return doc;

        bool planeKnown = NormalSectionSummary.HasPlane(context.Result.DataJson);
        if (planeKnown)
        {
            doc.Add(new ReportHeading(1, L("PlaneTitle"))).Add(new ReportParagraph(L("Axes")));
            foreach (var request in DescribeImages(task, context.Result))
                if (context.Images.TryGetValue(request.Key, out var svg))
                    doc.Add(new ReportImage(request.Title, svg));
        }
        if (root.TryGetProperty("extrema", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            doc.Add(new ReportTable([L("Material"), "ε min", "ε max"],
            [
                (IReadOnlyList<string>)[L("Concrete"), V(e, "eps_b_min"), V(e, "eps_b_max")],
                [L("Steel"), V(e, "eps_s_min"), V(e, "eps_s_max")]
            ])).Add(new ReportParagraph(L("Limits")));
        }
        AddBars(doc, root, data, planeKnown);
        AddEquilibrium(doc, root, data, planeKnown);
        var j = data.Jacobian;
        if (j?.Values is { Length: 3 } && j.Columns is { Length: 3 } && j.Rows is { Length: 3 }
            && j.Values.All(row => row?.Length == 3))
            doc.Add(new ReportHeading(1, L("Jacobian")))
                .Add(new ReportParagraph(L("JacobianNote") + $" {j.Scheme}, h = {V(root.GetProperty("jacobian"), "h")}"))
                .Add(new ReportTable(["", .. j.Columns.Select(Column)], j.Values.Select((row, i) =>
                    (IReadOnlyList<string>)[j.Rows[i], .. row.Select(F)]).ToList()));
        SectionReportSections.Eta(doc, data.Eta, localize);
        SectionReportSections.Prestress(doc, data.Prestress, localize);
        if (context.Section is { } section && planeKnown)
        {
            var plane = new Kurvature { e0 = data.E0, ky = data.Ky, kz = data.Kz };
            doc.Add(new ReportParagraph(L("Current")));
            SectionReportSections.Stiffness(doc, section, plane, task.CalcType, localize);
            SectionReportSections.Geometry(doc, section, plane, localize);
            SectionReportSections.MaterialsAndDiagrams(doc, section, task.CalcType, plane, localize);
        }
        else if (context.Section == null) doc.Add(new ReportWarning(L("NoSection")));
        return doc;
    }

    static string Column(string key) => key switch
    {
        "e0" => "ε₀",
        "ky" => "κy",
        "kz" => "κz",
        _ => key
    };

    string L(string key) => ReportStrings.Get("NormalReport_" + key, localize);
    static string F(double value) => SectionReportSections.F(value);
    static string V(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.Number ? F(v.GetDouble()) : "—";

    void Step(ReportDocument doc, int n, string label, string formula,
        string substitution, string result, string unit = "")
        => doc.Add(new ReportCalculationStep
        {
            StepId = "strain-" + n, Title = L(label), DisplayMath = true,
            Reference = L("Code") + " " + (n switch
            {
                30 => "(8.29)–(8.30)",
                36 => "(8.31)–(8.32), (8.35)–(8.36)",
                _ => $"(8.{n})"
            }),
            Unit = unit, Formula = ReportMathExpression.Latex(formula),
            Substitution = ReportMathExpression.Latex(substitution),
            Result = ReportMathExpression.Latex(result)
        });

    void AddBars(ReportDocument doc, JsonElement root, StrainStateReportData data, bool planeKnown)
    {
        if (!root.TryGetProperty("rebar", out var bars) || bars.ValueKind != JsonValueKind.Array || bars.GetArrayLength() == 0) return;
        var positions = new List<IReadOnlyList<string>>();
        var states = new List<IReadOnlyList<string>>();
        StrainStateRebarData? sample = null;
        for (int i = 0; i < bars.GetArrayLength(); i++)
        {
            var b = bars[i];
            var bar = data.Rebar[i];
            if (bar == null) continue;
            positions.Add([V(b, "num"), bar.Group, bar.Material, V(b, "x_mm"), V(b, "y_mm"), V(b, "diameter_mm")]);
            states.Add([V(b, "num"), bar.Group, V(b, "area_mm2"), V(b, "eps"), V(b, "sigma_mpa"), V(b, "e_sec_mpa")]);
            if (new[] { "num", "x_mm", "y_mm", "eps", "sigma_mpa" }.All(k => V(b, k) != "—")
                && Math.Abs(bar.Eps) > Math.Abs(sample?.Eps ?? 0)) sample = bar;
        }
        doc.Add(new ReportHeading(1, L("Bars")))
            .Add(new ReportTable(["№", L("Group"), L("Material"), L("Xmm"), L("Ymm"), L("Dmm")], positions))
            .Add(new ReportTable(["№", L("Group"), L("Area"), "ε", L("StressUnit"), L("SecantUnit")], states));
        if (sample is not { } r) return;
        doc.Add(new ReportParagraph(L("BarNote") + " " + r.Num));
        if (planeKnown)
        {
            double x = r.Xmm / 1000, y = r.Ymm / 1000;
            Step(doc, 30, "PlaneTitle", @"\varepsilon(x,y)=\varepsilon_0+\kappa_y y+\kappa_z x",
                $@"{F(data.E0)}+({F(data.Ky)})\cdot({F(y)})+({F(data.Kz)})\cdot({F(x)})",
                $@"\varepsilon(x,y)={F(data.E0 + data.Ky*y + data.Kz*x)}");
        }
        Step(doc, 36, "SecantBar", @"E_{s,sec}=E_s\nu_s=\frac{\sigma_s}{\varepsilon_s}",
            $@"E_{{s,sec}}=\frac{{{F(r.SigmaMpa)}}}{{{F(r.Eps)}}}",
            $@"E_{{s,sec}}={F(r.SigmaMpa/r.Eps)}", L("MPa"));
    }

    void AddEquilibrium(ReportDocument doc, JsonElement root, StrainStateReportData data, bool planeKnown)
    {
        root.TryGetProperty("equilibrium", out var eq);
        if (eq.ValueKind == JsonValueKind.Object)
        {
            doc.Add(new ReportHeading(1, L("Integral"))).Add(new ReportParagraph(L("IntegralNote")));
            Integral("M_x", "mx", "Mx_target", "y_i", 26);
            Integral("M_y", "my", "My_target", "x_i", 27);
            Integral("N", "n", "N_target", "", 28);
        }

        void Integral(string symbol, string key, string target, string arm, int n)
        {
            if (V(eq, key) == "—" || V(root, target) == "—") return;
            double actual = eq.GetProperty(key).GetDouble(), load = root.GetProperty(target).GetDouble();
            Step(doc, n, "Integral", $@"{symbol}=\sum_i \sigma_i A_i {arm}",
                $@"\Delta {symbol}={F(actual)}-({F(load)})", $@"\Delta {symbol}={F(actual-load)}",
                L(n == 28 ? "Force" : "Moment"));
        }

        if (!root.TryGetProperty("stiffness", out var d) || d.ValueKind != JsonValueKind.Object) return;
        doc.Add(new ReportHeading(1, L("Matrix")))
            .Add(new ReportParagraph(L("MatrixNote") + " " + data.Stiffness.Source));
        Coefficient("11", "y_i^2", 42, "EI");
        Coefficient("22", "x_i^2", 43, "EI");
        Coefficient("12", "x_i y_i", 44, "EI");
        Coefficient("13", "y_i", 45, "Moment");
        Coefficient("23", "x_i", 46, "Moment");
        Coefficient("33", "", 47, "Force");
        if (!planeKnown) return;
        doc.Add(new ReportParagraph(L("ProductNote")));
        Product("M_x", "mx", "11", "12", "13", 39);
        Product("M_y", "my", "12", "22", "23", 40);
        Product("N", "n", "13", "23", "33", 41);

        void Coefficient(string index, string arm, int n, string unit)
        {
            string v = V(d, "d" + index);
            if (v == "—") return;
            Step(doc, n, "Coefficient", $@"D_{{{index}}}=\sum_i E_i\nu_i A_i {arm}",
                @"E_i\nu_i=E_{i,sec}", $"D_{{{index}}}={v}", L(unit));
        }

        void Product(string symbol, string key, string a, string b, string c, int n)
        {
            if (new[] { a, b, c }.Any(i => V(d, "d" + i) == "—")) return;
            double D(string i) => d.GetProperty("d" + i).GetDouble();
            double u = D(a) * data.Ky, v = D(b) * data.Kz, w = D(c) * data.E0;
            string terms = $@"{F(D(a))}\cdot({F(data.Ky)})+{F(D(b))}\cdot({F(data.Kz)})+{F(D(c))}\cdot({F(data.E0)})";
            // Для косого изгиба длинное произведение не помещается на листе.
            if (terms.Length > 78) terms = $"{F(u)}+({F(v)})+({F(w)})";
            string delta = V(eq, key) == "—" ? "" :
                $@",\quad \Delta_{{int}}={F(u+v+w-eq.GetProperty(key).GetDouble())}";
            Step(doc, n, "Product",
                $@"{symbol}^D=D_{{{a}}}\kappa_y+D_{{{b}}}\kappa_z+D_{{{c}}}\varepsilon_0",
                $@"{symbol}^D={terms}", $@"{symbol}^D={F(u+v+w)}{delta}",
                L(n == 41 ? "Force" : "Moment"));
        }
    }
}
