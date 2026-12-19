using System.Globalization;
using System.Text.Json;

namespace OpenCS.Reporting;

/// <summary>Печать сохранённой траектории двухплоскостного изгиба.</summary>
public sealed partial class BiaxialCurveReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    public string TaskKind => "moment_curvature_biaxial";
    public IReadOnlyCollection<string> SupportedKinds => [TaskKind];

    string L(string key) => ReportStrings.Get("BiaxReport_" + key, localize);
    string Moment => L("Force") + "·" + L("Length");
    string Curvature => "1/" + L("Length");
    static string F(double x) => Math.Abs(x) < 1e-10 ? "0" :
        x.ToString(Math.Abs(x) < 1e-4 ? "0.##########" : "G6", CultureInfo.InvariantCulture);
    static string V(double? x) => x is double value ? F(value) : "—";

    static JsonElement Get(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
    static double? Num(JsonElement e, string key) =>
        Get(e, key) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double x) && double.IsFinite(x) ? x : null;
    static bool Is(JsonElement e, string key) => Get(e, key).ValueKind == JsonValueKind.True;
    static double Norm(double a, double b) => double.Hypot(a, b);

    sealed record Point(double N, double X, double Y, double E, double Ky, double Kz, double Segment, bool Flag)
    {
        public double M => Norm(X, Y);
        public double K => Norm(Ky, Kz);
        public static Point? Read(JsonElement p) =>
            Is(p, "converged") && Num(p, "n") is double n && Num(p, "mx") is double x &&
            Num(p, "my") is double y && Num(p, "e0") is double e && Num(p, "ky") is double ky &&
            Num(p, "kz") is double kz ? new(n, x, y, e, ky, kz, Num(p, "segment") ?? 0, Is(p, "non_physical")) : null;
    }

    public ReportDocument Build(ReportContext context)
    {
        var doc = new ReportDocument(L("Title"));
        try
        {
            using var json = JsonDocument.Parse(context.Result.DataJson ?? "{}");
            return Compose(doc, context, json.RootElement);
        }
        catch (JsonException) { return doc.Add(new ReportWarning(L("Missing"))); }
    }

    ReportDocument Compose(ReportDocument d, ReportContext c, JsonElement r)
    {
        var t = Get(r, "trace");
        string identity = string.Join("   ·   ", new[] { c.Result.TaskTag, c.Result.Created }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        if (identity.Length > 0) d.Add(new ReportParagraph(identity));
        bool psi = Is(r, "use_psi");
        var raw = Get(r, "points");
        var rows = raw.ValueKind == JsonValueKind.Array ? raw.EnumerateArray().ToArray() : [];
        var path = rows.Select(Point.Read).Where(p => !psi || p?.Segment != 2).ToArray();
        Point? start = path.FirstOrDefault();
        var crack = Point.Read(Get(r, "cracking"));
        var post = Point.Read(Get(r, "crack_transition"));
        var yield = Point.Read(Get(r, "yield_point"));
        var end = Point.Read(Get(r, "ultimate"));
        var reference = Point.Read(Get(r, "ultimate_reference"));
        var status = Get(r, "status").ToString();
        if (status == "") status = c.Result.Status;
        if (status == "error" || Get(r, "error").ValueKind == JsonValueKind.String)
        {
            d.Add(new ReportWarning(L("Error")));
            if (Get(r, "error").ValueKind == JsonValueKind.String) d.Add(new ReportParagraph(Get(r, "error").GetString()!));
            if (Get(r, "has_mx").ValueKind == JsonValueKind.False && Get(r, "has_my").ValueKind == JsonValueKind.False)
                d.Add(new ReportWarning(L("NoDirection")));
            if (rows.Length == 0) return d;
        }

        bool complete = status == "ok" && end != null && start != null && !path.Contains(null)
            && !Is(t, "fallback") && !Is(t, "axial_start");
        string summary = L(status == "error" ? "Error" : complete ? "Ok" : "Partial");
        d.Add(new ReportHeading(1, summary));
        if (end != null)
        {
            string values = $"|M₄| = {F(end.M)} {Moment}   ·   |κ₄| = {F(end.K)} {Curvature}";
            d.Add(new ReportParagraph(values));
            summary += "   " + values;
        }
        if (rows.Length == 0 || path.Contains(null) || (status == "ok" && end == null))
            d.Add(new ReportWarning(L(rows.Any(p => Get(p, "converged").ValueKind == JsonValueKind.False) ? "Unconfirmed" : "Missing")));
        if (Is(t, "axial_start")) d.Add(new ReportWarning(L("Axial")));
        if (Is(t, "fallback")) d.Add(new ReportWarning(L("Fallback")));
        if (Is(r, "cracked_at_zero_load")) d.Add(new ReportWarning(L("Zero")));
        if (path.Any(p => p?.Flag == true) || end?.Flag == true) d.Add(new ReportWarning(L("Flag")));
        if (status == "partial" && crack != null && end == null)
            d.Add(new ReportWarning(L(post == null ? "NoTransition" : "NoLimit")));

        var stages = new (string Name, Point? P)[] {
            ("0 · " + L("Start"), start), ("1 · " + L("Crack"), crack), ("2 · " + L("Transition"), post),
            ("3 · " + L("Yield"), yield), ("4 · " + L("Ultimate"), end), ("R · " + L("Ref"), reference)
        };
        var valid = stages.Where(s => s.P != null).Select(s => (s.Name, P: s.P!)).ToArray();
        if (valid.Length > 0)
            d.Add(new ReportTable([L("Stage"), $"N, {L("Force")}", $"Mx, {Moment}", $"My, {Moment}", "ε₀, ‰", $"κy, {Curvature}", $"κz, {Curvature}"],
                valid.Select(s => (IReadOnlyList<string>)[s.Name + (s.P.Flag ? " *" : ""), F(s.P.N), F(s.P.X), F(s.P.Y),
                    F(1000 * s.P.E), F(s.P.Ky), F(s.P.Kz)]).ToArray()));

        if (crack == null && end?.Segment == 1) d.Add(new ReportParagraph(L("NoCrack")));
        if (post != null)
        {
            d.Add(new ReportParagraph(L(psi ? "Psi" : "Loop")));
            if (yield == null && end != null) d.Add(new ReportParagraph(L("NoYield")));
        }
        var mode = Get(r, "n_mode").ToString();
        string law = mode switch { "constant" => "N = N₀", "proportional" => "N = λN₀", _ => "—" };
        var bx = Num(r, "b0x");
        var by = Num(r, "b0y");
        if (Num(t, "n0") is double n && Num(t, "mx0") is double x && Num(t, "my0") is double y)
        {
            d.Add(new ReportHeading(2, L("Input")));
            d.Add(new ReportParagraph($"N₀ = {F(n)} {L("Force")}   ·   Mx₀ = {F(x)} {Moment}   ·   My₀ = {F(y)} {Moment}"));
            string calc = Get(t,"calc").ToString();
            if (calc is "C" or "CL" or "N" or "NL")
                d.Add(new ReportParagraph($"{L("Diagram")} {L(calc)}   ·   {L("Base")} {L(Is(t,"bare") ? "Bare" : "Full")}"));
        }
        else d.Add(new ReportParagraph(L("Legacy")));
        d.Add(new ReportParagraph($"{L("Mode")}   {law}   ·   {L("Count")}   {path.Count(p => p != null)}"));
        d.Add(new ReportParagraph($"EA₀ = {V(Num(r,"ea0"))} {L("Force")}   ·   B₀x = {V(bx)} {Moment}²   ·   B₀y = {V(by)} {Moment}²"));
        d.Add(new ReportParagraph(L("Axes")));
        var axes = new[] { true, false }.Where(a => Is(r, a ? "has_mx" : "has_my")).ToArray();
        if (path.OfType<Point>().Any() && axes.Length > 0)
        {
            d.Add(new ReportImage(L("Curve"), Chart(path, axes, null, null, valid.Where(s => s.Name[0] != 'R' && (!psi || s.Name[0] != '2')).ToArray())));
        }
        if (c.Section != null)
            d.Add(new ReportImage(L("Section"), new CrossSectionReportSvgRenderer { Localize = localize }.Render(c.Section, L("Section"))));

        if (valid.Length == 0) return d;
        d.Add(new ReportHeading(1, L("Trace")));
        if (end != null) Resultant(d, end, r, mode, post, reference, psi);
        Criteria(d, t, crack, post, yield);
        if (start != null)
        {
            var active = axes.Where(a => (a ? bx : by) is double b && b != 0 &&
                path.OfType<Point>().Any(p => Ratio(p, start, a, b) != null)).ToArray();
            if (active.Length > 0)
            {
                d.Add(new ReportHeading(1, L("Stiff")));
                d.Add(new ReportParagraph(L("Origin")));
                d.Add(new ReportImage(L("Stiff"), Chart(path, active, bx, by, [])));
                foreach (bool a in active)
                    Stiffness(d, start, end ?? path.OfType<Point>().Last(), a, (a ? bx : by)!.Value);
            }
        }
        if (path.Length > 1)
        {
            d.Add(new ReportHeading(2, L("Path")));
            string Beta(Point p, bool x) => start != null && axes.Contains(x) && (x ? bx : by) is double b
                ? V(Ratio(p, start, x, b)) : "—";
            var history = new List<IReadOnlyList<string>>();
            for (int i = 0; i < path.Length; i++)
                if (path[i] is Point p)
                    history.Add([$"{i}" + (p.Flag ? "*" : ""), F(p.Segment), F(p.N), F(p.X), F(p.Y),
                        F(1000*p.Ky), F(1000*p.Kz), Beta(p,true), Beta(p,false)]);
            if (history.Count > 0)
            {
                d.Add(new ReportTable(["№", L("Segment"), $"N, {L("Force")}", $"Mx, {Moment}", $"My, {Moment}",
                    $"κy, 10⁻³ {Curvature}", $"κz, 10⁻³ {Curvature}", "βx", "βy"], history));
                if (path.Any(p => p?.Flag == true)) d.Add(new ReportParagraph(L("Scale")));
            }
        }
        d.Add(new ReportHeading(2, L("Conclusion")));
        d.Add(new ReportParagraph(summary));
        if (end?.Flag == true) d.Add(new ReportWarning(L("Flag")));
        return d;
    }

    static void Step(ReportDocument d, string id, string title, string formula, string sub, double value,
        string unit = "", string reference = "", string? note = null) =>
        d.Add(new ReportCalculationStep
        {
            StepId = "biax-" + id, DisplayMath = true, Title = title, Reference = reference,
            Formula = ReportMathExpression.Latex(formula), Substitution = ReportMathExpression.Latex(sub),
            Result = ReportMathExpression.Plain(F(value)), Unit = unit, Note = note,
            Status = ReportCalculationStatus.Informational
        });

    static string Root(double x, double y) => $@"\sqrt{{({F(x)})^2+({F(y)})^2}}";
    static string Div(string a, string b) => $@"\frac{{{a}}}{{{b}}}";
    static string Diff(double a, double b) => $"{F(a)}-({F(b)})";

    void Resultant(ReportDocument d, Point p, JsonElement r, string mode, Point? post, Point? reference, bool psi)
    {
        var t = Get(r, "trace");
        Step(d, "moment", L("Moment"), @"M_4=\sqrt{M_{x4}^2+M_{y4}^2}", Root(p.X, p.Y), p.M, Moment);
        Step(d, "kappa", L("Kappa"), @"κ_4=\sqrt{κ_{y4}^2+κ_{z4}^2}", Root(p.Ky, p.Kz), p.K, Curvature);
        if (Num(t,"mx0") is double x && Num(t,"my0") is double y && Norm(x,y) > 0)
        {
            bool after = post != null && p.Segment == 4;
            if (after)
            {
                x = Is(r,"has_mx") ? post!.X : 0;
                y = Is(r,"has_my") ? post!.Y : 0;
            }
            if (Norm(x,y) > 0)
            {
                double scale = p.M / Norm(x,y);
                Step(d, "ray", L("Ray"), after ? @"|λ_4|=\frac{M_4}{\sqrt{M_{x2}^2+M_{y2}^2}}"
                    : @"|λ_4|=\frac{M_4}{\sqrt{M_{x0}^2+M_{y0}^2}}",
                    Div(F(p.M), Root(x,y)), scale, note: after ? L("PostRay") : null);
                if (Num(t,"n0") is double n && mode is "constant" or "proportional")
                {
                    bool prop = mode == "proportional";
                    if (prop && after) n = post!.N;
                    double lambda = Math.CopySign(scale, x*p.X + y*p.Y);
                    Step(d, "load", L("Load"), prop ? (after ? "N=λ_4 N_2" : "N=λ_4 N_0") : "N=N_0",
                        prop ? $@"{F(lambda)}\cdot({F(n)})" : F(n), prop ? lambda*n : n, L("Force"),
                        note: $"N₄ = {F(p.N)} {L("Force")}");
                }
            }
        }
        if (reference is { M: > 0 } && p.Segment != 1)
        {
            Step(d, "reference", L("Check"), @"ρ=\frac{M_4}{M_R}", Div(F(p.M), F(reference.M)),
                p.M / reference.M, note: $"Mᵣ = {F(reference.M)} {Moment}");
            if (psi && !Is(t, "fallback"))
                Step(d, "margin", L("Margin"), @"M_{lim}=1.01\cdot M_R",
                    $@"1.01\cdot {F(reference.M)}", 1.01 * reference.M, Moment,
                    note: $"M₄ = {F(p.M)} {Moment} {(p.M > 1.01*reference.M ? ">" : "≤")} {F(1.01*reference.M)} {Moment}");
        }
    }

    void Criteria(ReportDocument d, JsonElement t, Point? crack, Point? post, Point? yield)
    {
        if (crack != null && Num(t,"et") is double et && Num(t,"ecr") is double ec)
            Step(d, "crack", L("Tension"), "Δε=ε_{bt,max}-ε_{bt,lim}", Diff(ec, et), ec-et);
        if (crack != null && post != null)
            foreach (bool isY in new[] {true, false})
            {
                string a = isY ? "y" : "z";
                double first = isY ? crack.Ky : crack.Kz, second = isY ? post.Ky : post.Kz;
                Step(d, "jump-" + a, L("Jump") + " · κ" + a, $"Δκ_{a}=κ_{{{a}2}}-κ_{{{a}1}}",
                    Diff(second, first), second-first, Curvature);
            }
        if (yield != null && Num(t,"ey") is double ey && Num(t,"es") is double es)
            Step(d, "yield", L("Steel"), @"ε_{s,max} ≥ ε_y = min\frac{f_t}{E_s}",
                $"{F(es)} {(es >= ey ? "≥" : "<")} {F(ey)}", es*1000, "‰");

        var b = Get(t, "bar");
        if (Num(b,"eps") is not double eps || eps <= 0 || Num(b,"crc") is not double crc ||
            Num(b,"psi") is not double psi || psi <= 0 || Num(b,"ep") is not double ep ||
            Num(b,"x") is not double x || Num(b,"y") is not double y || Num(b,"ky") is not double ky ||
            Num(b,"kz") is not double kz || Num(b,"e0") is not double e) return;
        Step(d, "plane", L("Plane") + " · " + L(Num(b,"stage") == 3 ? "Yield" : "Ultimate"),
            @"ε_s=ε_0+κ_y y+κ_z x", $@"{F(e)}+({F(ky)})\cdot({F(y)})+({F(kz)})\cdot({F(x)})",
            eps, note: $"x = {F(x)} {L("Length")}   ·   y = {F(y)} {L("Length")}");
        Step(d, "psi", L("Correction"), @"ψ_s=\frac{1}{1+0.8\cdot\frac{|ε_{s,cr}|}{ε_s}}",
            Div("1", @"1+0.8\cdot" + Div(F(Math.Abs(crc)), F(eps))), psi, "", L("SP") + " (8.161)",
            $"εs,cr = {F(crc)}");
        Step(d, "bar", L("Strain"), @"ε=ε_p+\frac{ε_s}{ψ_s}",
            F(ep) + "+" + Div(F(eps), F(psi)), ep+eps/psi, "", L("SP"));
    }

    static double? Ratio(Point p, Point start, bool x, double b)
    {
        double delta = x ? p.Ky-start.Ky : p.Kz-start.Kz;
        return Math.Abs(delta) > 1e-12 && b != 0
            ? Math.Abs((x ? p.X-start.X : p.Y-start.Y)/delta/b) : null;
    }

    void Stiffness(ReportDocument d, Point start, Point p, bool x, double b)
    {
        if (Ratio(p,start,x,b) is not double ratio) return;
        string a = x ? "x" : "y", k = x ? "y" : "z";
        double m = x ? p.X : p.Y, m0 = x ? start.X : start.Y;
        double v = x ? p.Ky : p.Kz, v0 = x ? start.Ky : start.Kz;
        Step(d, "secant-" + a, L("Stiff") + " · M" + a,
            $"β_{a}=|" + Div($"M_{a}-M_{{{a},s}}", $"B_{{0{a}}}(κ_{k}-κ_{{{k},s}})") + "|",
            "|" + Div(Diff(m,m0), $@"{F(b)}\cdot({Diff(v,v0)})") + "|", ratio);
    }
}
