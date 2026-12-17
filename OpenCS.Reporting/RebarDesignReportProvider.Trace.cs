namespace OpenCS.Reporting;

public sealed partial class RebarDesignReportProvider
{
    void AppendTrace(ReportDocument doc, Zone[] zones, Snapshot? input, Row? worst)
    {
        void Step(string id, string title, string formula, string substitution, string result,
            string reference = "", bool? passed = null)
        {
            doc.Add(new ReportCalculationStep
            {
                StepId = "ndm-" + id, DisplayMath = true, Title = title, Reference = reference,
                Formula = ReportMathExpression.Latex(formula),
                Substitution = ReportMathExpression.Latex(substitution),
                Result = ReportMathExpression.Plain(result),
                Status = passed switch { true => ReportCalculationStatus.Passed, false => ReportCalculationStatus.Failed,
                    _ => ReportCalculationStatus.Informational },
                StatusText = passed == null ? null : T(passed.Value ? "SteelReportOK" : "SteelReportFail")
            });
        }

        doc.Add(new ReportHeading(1, S("Areas")));
        double sum = zones.Sum(z => z.AreaM2) * 1e4;
        foreach (var (z,i) in zones.Select((z,i) => (z,i+1)))
        {
            if (z.DiameterMm <= 0 || z.AreaM2 <= 0) continue;
            Step($"area-{i}", $"{i}. {ZoneName(z)} · {S("Row")} {F(z.Row)}",
                @"A_{si}=\frac{n_i\cdot\pi\cdot d_i^2}{400}",
                $@"A_{{s{i}}}=\frac{{{z.Count}\cdot\pi\cdot {z.DiameterMm}^2}}{{400}}",
                $"As{i} = {F(z.AreaM2 * 1e4)} {S("Area")}");
        }
        if (zones.Length is > 1 and <= 6)
            Step("total", S("Total"), @"A_s=\sum A_{si}",
                "A_s=" + string.Join("+", zones.Select(z => F(z.AreaM2 * 1e4))),
                $"As = {F(sum)} {S("Area")}");
        if (input is { ConcreteAreaM2: > 0 })
        {
            double ac = input.ConcreteAreaM2 * 1e4;
            Step("percent", S("Percent"), @"\mu=\frac{A_s}{A_c}\cdot100",
                $@"\mu=\frac{{{F(sum)}}}{{{F(ac)}}}\cdot100",
                $"μ = {F(sum / ac * 100)} %");
        }
        if (sum > 0)
            Step("mass", S("Mass"), @"m=A_s\cdot10^{-4}\cdot\rho",
                $@"m={F(sum)}\cdot10^{{-4}}\cdot7850", $"m = {F(sum * .785)} {R("Mass")}");

        foreach (var c in input?.MinimumChecks ?? [])
        {
            if (c == null || c.RequiredM2 <= 0) continue;
            bool total = c.Face == null;
            string title = total ? S("Total") : R("Zone" + (c.Face == "EdgeTop" ? "EdgeTop" : "EdgeBottom"));
            Step("minimum-" + c.Face, S("Minimum") + " · " + title,
                total ? @"A_{s,min}=2\cdot\frac{\mu_{min}}{100}\cdot A_c"
                    : @"A_{s,min}=\frac{\mu_{min}}{100}\cdot b\cdot h_0",
                total ? $@"A_{{s,min}}=2\cdot\frac{{{F(c.Percent)}}}{{100}}\cdot {F(input!.ConcreteAreaM2*1e4)}"
                    : $@"A_{{s,min}}=\frac{{{F(c.Percent)}}}{{100}}\cdot {F(c.WidthM*100)}\cdot {F(c.EffectiveDepthM*100)}",
                $"As = {F(c.ActualM2*1e4)} {(c.Passed ? "≥" : "<")} {F(c.RequiredM2*1e4)} {S("Area")}",
                S("MinRef"), c.Passed);
        }

        doc.Add(new ReportHeading(1, S("Strength")));
        if (input?.Trace is not { } t || t.Index != worst?.Index)
        {
            doc.Add(new ReportWarning(S("NoTrace")));
            return;
        }
        doc.Add(new ReportParagraph(string.Format(R("GoverningSummary"), t.Index + 1)))
            .Add(Table((S("Iterations"), F(t.Iterations)), (S("Residual"), $"{F(t.Residual)} / {F(input.SolverTol)}"),
                (S("Plane"), $"{F(t.E0 * 1000)} / {F(t.Ky * 1000)} / {F(t.Kz * 1000)}")));
        if (input.EtaEnabled)
            doc.Add(new ReportParagraph($"{S("Moments")} · Mx = {F(t.InitialMx)} → {F(worst.Mx)}, My = {F(t.InitialMy)} → {F(worst.My)} {T("SteelReportMomentUnit")}"));
        doc.Add(new ReportParagraph(S("Strains")));
        // Координаты показываем только при совпадении с сохранённым экстремумом.
        void Extreme(string id, IEnumerable<Point> points, double saved, bool compression)
        {
            double Strain(Point p) => t.E0 + t.Ky*p.Y + t.Kz*p.X;
            var point = compression ? points.MinBy(Strain) : points.MaxBy(Strain);
            if (point == null || Math.Abs(Strain(point) - saved) > 1e-12) return;
            Step("plane-" + id, S(compression ? "ConcretePoint" : "SteelPoint"),
                @"\epsilon=\epsilon_0+κ_y\cdot y+κ_z\cdot x",
                $@"\epsilon={F(t.E0*1000)}+({F(t.Ky*1000)})\cdot({F(point.Y)})+({F(t.Kz*1000)})\cdot({F(point.X)})",
                $"ε = {F(saved*1000)} ‰");
        }
        Extreme("b", (input.Contours ?? []).SelectMany(c => c ?? []).OfType<Point>(), t.EpsConcreteCompression, true);
        Extreme("s", zones.SelectMany(z => z.Positions ?? []).OfType<Point>(), t.EpsRebarTension, false);
        double b = Math.Max(0, -t.EpsConcreteCompression) * 1000, bu = Math.Abs(t.EpsConcreteUlt) * 1000;
        double s = Math.Max(0, t.EpsRebarTension) * 1000, su = t.EpsRebarUlt * 1000;
        if (bu <= 1e-9 || su <= 1e-9)
        {
            doc.Add(new ReportWarning(S("NoTrace")));
            return;
        }
        void Ratio(string id, string name, double value, double limit, bool passed, string number)
        {
            Step(id, name, $@"K_{id}=\frac{{\epsilon_{{{id},max}}}}{{\epsilon_{{{id},ult}}}}",
                $@"K_{id}=\frac{{{F(value)}}}{{{F(limit)}}}",
                $"{F(value)} {(value <= limit ? "≤" : ">")} {F(limit)} ‰    ·    K{id} = {K(value/limit)}",
                $"{S("Norm")} (8.{number})", passed);
        }
        Ratio("b", R("GoverningConcrete"), b, bu, t.ConcreteOk, "37");
        Ratio("s", R("GoverningRebar"), s, su, t.RebarOk, "38");
        Step("max", S("Envelope"), @"K=\max(K_b,K_s)", $@"K=\max({F(b/bu)}, {F(s/su)})",
            $"K = {K(worst.Utilization)}", passed: worst.Passed);
    }
}
