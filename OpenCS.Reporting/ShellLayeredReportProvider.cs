using CScore;
using CScore.Batch;
using CScore.Fem;
using System.Globalization;
using System.Text.Json;

namespace OpenCS.Reporting;

/// <summary>Отчёты слоистого сечения по снимку расчёта.</summary>
public partial class ShellLayeredReportProvider(Func<string, string>? localize = null) : IReportProvider
{
    const string Uls = "shell_layered_uls", State = "shell_strain_state", Sls = "shell_layered_sls";
    public virtual string TaskKind => Uls;
    public virtual IReadOnlyCollection<string> SupportedKinds => [Uls, State];
    public static bool Supports(string kind) => kind is Uls or State or Sls or Uls+"_batch" or State+"_batch" or Sls+"_batch";
    public bool CanHandle(CalcTask task) => SupportedKinds.Contains(task.Kind);
    string T(string key) => ReportStrings.Get(key, localize);
    string L(string key) => T("LayerReport" + key);
    string Verdict(bool ok) => T(ok ? "SteelReportOK" : "SteelReportFail");
    string Side(bool top) => T(top ? "WaReportTop" : "WaReportBottom");
    string Mm => T("WaReportMm");
    static string F(double x) => Math.Abs(x) < 0.0000005 ? "0" : x.ToString("0.######", CultureInfo.InvariantCulture);
    static string K(double x) => ReportNumberFormatter.FormatUtilization(x);
    static double Num(JsonElement e, string key) => e.GetProperty(key).GetDouble() is double v && double.IsFinite(v)
        ? v : throw new JsonException();
    static bool Has(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null;
    ReportDocument Invalid(ReportDocument d) => d.Add(new ReportWarning(T("SteelReportIncomplete")));

    public ReportDocument Build(ReportContext c)
    {
        if (!CanHandle(c.Task)) throw new ArgumentException(nameof(c));
        return Read(c, false);
    }

    internal ReportDocument Read(ReportContext c, bool batch)
    {
        string kind = c.Task.Kind;
        var d = new ReportDocument(T("CalcTaskKind_" + kind) + (string.IsNullOrWhiteSpace(c.Task.Tag) ? "" : " · " + c.Task.Tag));
        try
        {
            using var json = JsonDocument.Parse(c.Result.DataJson ?? "");
            var e = json.RootElement;
            if (c.Result.Status == "error" || Has(e, "error")) return Invalid(d);
            double? expected = null;
            if (batch)
            {
                kind = kind[..^6];
                var rows = e.GetProperty("rows").EnumerateArray().ToArray();
                if (rows.Length == 0 || Has(e,"total") && Num(e,"total") != rows.Length) return Invalid(d);
                var table = new List<IReadOnlyList<string>>();
                int? num = Has(e,"governing_num") ? e.GetProperty("governing_num").GetInt32() : null;
                int failed = 0, missing = 0, matches = 0;
                foreach (var row in rows)
                {
                    int n = row.GetProperty("num").GetInt32();
                    string? status = row.GetProperty("status").GetString();
                    if (status == "not_passed") failed++;
                    else if (status != "ok") missing++;
                    double? u = BatchRowVerdict.TryRead(row)?.Util;
                    if (n == num) { matches++; expected = u; }
                    table.Add([n.ToString(), row.TryGetProperty("label", out var label) ? label.ToString() : "",
                        status is "ok" or "not_passed" ? kind == State ? L("Solved") : Verdict(status == "ok") : L("Diverged"),
                        Has(row,"residual") ? F(Num(row,"residual")) : Has(row,"acrc_mm") ? F(Num(row,"acrc_mm")) : "—",
                        u.HasValue ? K(u.Value) : "—"]);
                }
                d.Add(new ReportHeading(1, missing > 0 ? L("Partial") : kind == State ? L("Solved") : Verdict(failed == 0)))
                    .Add(new ReportParagraph($"{L("Rows")} {rows.Length}  ·  {L("Failed")} {failed}  ·  {L("Missing")} {missing}"))
                    .Add(new ReportTable(["№", L("Label"), L("Verdict"), kind == Sls ? "a_crc, "+Mm : "‖Δ‖", "η"], table));
                var omitted = rows.Where(r => Has(r,"compression_omitted") && r.GetProperty("compression_omitted").GetBoolean())
                    .Select(r => r.GetProperty("num").GetInt32()).ToList();
                if (omitted.Count > 0) d.Add(new ReportWarning(L("Omitted") + " № " + string.Join(", ", omitted)));
                if (!Has(e,"governing_detail")) return d.Add(new ReportWarning(T("WaReportLegacyBatch")));
                if (matches != 1) return Invalid(d);
                d.Add(new ReportHeading(1, $"{L(kind == State ? "ResidualRow" : "Worst")} № {num}"));
                e = e.GetProperty("governing_detail");
            }
            if (Has(e,"converged") && !e.GetProperty("converged").GetBoolean() ||
                Has(e,"Converged") && !e.GetProperty("Converged").GetBoolean() || c.Result.Status == "not_converged")
                return Diagnostic(d, e);
            var t = Has(e,"Trace") ? e.GetProperty("Trace").Deserialize<ShellSectionTrace>() : null;
            if (t is { Converged: false }) return Diagnostic(d, e);
            if (t != null && (!Valid(t) || kind == Uls && t.Limits == null)) return Invalid(d);
            if (batch && t == null) return Invalid(d);
            if (t == null && kind != Sls &&
                (!Has(e,"converged") || !Has(e,"section_h") || Components.Any(x => !Has(e,x+"_target") || !Has(e,x+"_result")) ||
                 new[]{"eps0x","eps0y","gamma0xy","kx","ky","kxy"}.Any(x=>!Has(e,x)))) return Invalid(d);
            if (kind == Sls)
            {
                if (!Cracks(d, e, expected)) return Invalid(d);
            }
            else if (kind == Uls)
            {
                var check = e.GetProperty("check");
                double u = Num(check,"utilization");
                bool ok = check.GetProperty("passed").GetBoolean();
                var a = t?.Limits;
                if (a != null)
                {
                    double exact = Math.Max(a.Concrete, a.Steel);
                    if (a.BUlt <= 0 || a.SUlt <= 0 || Math.Abs(u-exact) > 0.00000051 ||
                        ok != (exact <= 1) || expected.HasValue && expected != Math.Round(exact,4)) return Invalid(d);
                    u = exact;
                }
                d.Add(new ReportHeading(1, Verdict(ok) + " · η = " + K(u)));
                if (a is { CompressionOmitted: true } && !batch) d.Add(new ReportWarning(L("Omitted")));
                if (a != null) d.Add(new ReportParagraph(T("SteelReportGoverns") + " · " +
                    L(a.Concrete >= a.Steel ? "Concrete" : "Steel") + $"   ηb = {K(a.Concrete)}   ηs = {K(a.Steel)}"));
                else if (Has(check,"note")) d.Add(new ReportParagraph(check.GetProperty("note").ToString()));
            }
            else if (t != null || e.GetProperty("converged").GetBoolean()) d.Add(new ReportHeading(1,L("Solved")));
            if (t != null) Section(d,t,c.Result.Created,kind);
            else
            {
                d.Add(new ReportWarning(L("Legacy")));
                if (kind != Sls) Legacy(d,e);
            }
            if (kind == Sls) Width(d,e);
            return d;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            return Invalid(d);
        }
    }

    ReportDocument Diagnostic(ReportDocument d, JsonElement e)
    {
        if (Has(e,"Trace")) e = e.GetProperty("Trace");
        d.Add(new ReportWarning(L("Diverged")));
        string key = Has(e,"Residual") ? "Residual" : "residual";
        if (Has(e,key)) d.Add(new ReportParagraph($"‖Δ‖ = {F(Num(e,key))} · {L("Iterations")} {Num(e,key == "Residual" ? "Iterations" : "iterations")}"));
        return d;
    }

    static bool Valid(ShellSectionTrace t) => t is { H: > 0, State.Length: 6, Target.Length: 6, Result.Length: 6,
        ConcreteForces.Length: 6, SteelForces.Length: 6, Secant: not null, Bars: not null,
        SigX.Length: 41, SigY.Length: 41, TauXY.Length: 41 } && t.Bars.All(x => x != null)
        && t.State.Concat(t.Target).Concat(t.Result).Concat(t.SigX).Concat(t.SigY).Concat(t.TauXY).All(double.IsFinite);

    static readonly string[] Components = ["Nx","Ny","Nxy","Mx","My","Mxy"];
    void Legacy(ReportDocument d, JsonElement e)
    {
        var rows = Components.Select(x => (IReadOnlyList<string>)[x,F(Num(e,x+"_target")),F(Num(e,x+"_result"))]).ToList();
        d.Add(new ReportParagraph(L("Units"))).Add(new ReportTable(["S",L("Target"),"R"], rows));
        Kinematics(d, Num(e,"section_h"), new[]{"eps0x","eps0y","gamma0xy","kx","ky","kxy"}.Select(x=>Num(e,x)).ToArray());
    }

    void Step(ReportDocument d, string id, string title, string formula, string numbers, string value,
        string reference = "", bool? pass = null)
    {
        d.Add(new ReportCalculationStep
        {
            StepId = "layer-" + id, DisplayMath = true, Title = title,
            Reference = reference == "" ? "" : T("WaReportCode") + " · " + reference,
            Formula = ReportMathExpression.Latex(formula), Substitution = ReportMathExpression.Latex(numbers),
            Result = ReportMathExpression.Plain(value), StatusText = pass.HasValue ? Verdict(pass.Value) : null,
            Status = pass switch { true => ReportCalculationStatus.Passed, false => ReportCalculationStatus.Failed,
                _ => ReportCalculationStatus.Informational }
        });
    }

    void Section(ReportDocument d, ShellSectionTrace t, string created, string kind)
    {
        d.Add(new ReportParagraph($"{t.Tag}  ·  {created}  ·  h = {F(t.H*1000)} {Mm}  ·  {(t.Model=="layered" ? L("Model") : t.Model)}" +
            (t.Model == "layered" ? $"  ·  n = {t.Layers}" : "")))
            .Add(new ReportParagraph($"{L("Concrete")} {t.Concrete}  ·  {L(t.Tension ? "Tension" : "NoTension")}  ·  {L("Steel")} {t.Steel}"))
            .Add(new ReportParagraph(L("Signs")))
            .Add(new ReportImage(L("Profile"), Profile(t,false)))
            .Add(new ReportImage(L("Stress"), Profile(t,true)));
        var s = ShellStrainState.FromArray(t.State);
        Kinematics(d,t.H,t.State);
        if (t.Bars.Length > 0)
        {
            d.Add(new ReportHeading(2,L("Steel"))).Add(new ReportTable(
                [L("Layer"),"Asx","Asy","zx","zy","εsx, ‰","εsy, ‰"],
                t.Bars.Select((b,i) => (IReadOnlyList<string>)[string.IsNullOrEmpty(b.Name) ? $"#{i+1}" : b.Name,
                    F(b.Asx*1e6),F(b.Asy*1e6),F(b.Zsx*1000),F(b.Zsy*1000),
                    F(s.EpsX(b.Zsx)*1000),F(s.EpsY(b.Zsy)*1000)]).ToList()))
                .Add(new ReportParagraph(L("BarUnits")));
        }
        d.Add(new ReportHeading(1,L("Balance"))).Add(new ReportParagraph(L("Units")))
            .Add(new ReportTable(["S",L("Target"),L("Concrete"),L("Steel"),"R","R − S"],
                Components.Select((x,i) => (IReadOnlyList<string>)[x,F(t.Target[i]),F(t.ConcreteForces[i]),
                    F(t.SteelForces[i]),F(t.Result[i]),F(t.Result[i]-t.Target[i])]).ToList()));
        int j = Enumerable.Range(0,6).MaxBy(i => Math.Abs(t.Target[i]));
        Step(d,"balance",L("Balance")+" · "+Components[j],@"\Delta_i=R_{b,i}+R_{s,i}-S_i",
            $@"{F(t.ConcreteForces[j])}+({F(t.SteelForces[j])})-({F(t.Target[j])})",
            $"Δ = {F(t.Result[j]-t.Target[j])} {L(j<3 ? "Force" : "Moment")}");
        d.Add(new ReportParagraph($"{L("Iterations")} {t.Iterations}  ·  ‖R − S‖ = {t.Residual.ToString("G5",CultureInfo.InvariantCulture)}"));
        var a = t.Secant;
        d.Add(new ReportHeading(2,L("Stiffness"))).Add(new ReportParagraph(L("StiffUnits")))
            .Add(new ReportTable(["","EA","zc","EIc","φEA","φEI"],
            [
                ["X · "+L("Elastic"),F(a.EAxEl),F(a.ZcxElMm),F(a.EIxcEl),"—","—"],
                ["X · "+L("Secant"),F(a.EAx),F(a.ZcxMm),F(a.EIxc),F(a.PhiEAx),F(a.PhiEIxc)],
                ["Y · "+L("Elastic"),F(a.EAyEl),F(a.ZcyElMm),F(a.EIycEl),"—","—"],
                ["Y · "+L("Secant"),F(a.EAy),F(a.ZcyMm),F(a.EIyc),F(a.PhiEAy),F(a.PhiEIyc)]
            ]));
        foreach (var (axis, sec, el, phi) in new[]{("x",a.EIxc,a.EIxcEl,a.PhiEIxc),("y",a.EIyc,a.EIycEl,a.PhiEIyc)})
            if (Math.Abs(el)>1e-9) Step(d,"ei-"+axis,L("Stiffness")+" · EI"+axis,
                @"\varphi_{EI}=\frac{EI_{sec}}{EI_{el}}",$@"\frac{{{F(sec)}}}{{{F(el)}}}","φ = "+F(phi));
        if (t.Limits is {} limits) Strength(d,t,s,limits);
        else if (kind == State)
            d.Add(new ReportHeading(2,L("Solved"))).Add(new ReportParagraph(L("StateOnly")));
    }

    void Kinematics(ReportDocument d, double h, double[] state)
    {
        var s = ShellStrainState.FromArray(state);
        d.Add(new ReportHeading(1,L("Plane"))).Add(new ReportTable(["z, "+Mm,"εx, ‰","εy, ‰","γxy, ‰","εmin, ‰"],
            new[]{h/2,0,-h/2}.Select(z => (IReadOnlyList<string>)[F(z*1000),F(s.EpsX(z)*1000),
                F(s.EpsY(z)*1000),F(s.GammaXY(z)*1000),F(Min(s,z)*1000)]).ToList()));
        string[] names = [@"\varepsilon_x",@"\varepsilon_y",@"\gamma_{xy}"];
        for (int i=0; i<3; i++)
        {
            double e = state[i]*1000, k = state[i+3];
            string axis = new[]{"x","y","xy"}[i];
            Step(d,"plane-"+axis,L("Plane")+" · "+axis+" (+Z)",names[i]+@"(z)=e_0+\kappa z",
                $@"{F(e)}+({F(k*1e6)})\cdot 10^{{-6}}\cdot {F(h*500)}",
                $"{F(e+k*h*500)} ‰   ·   κ = {F(k*1e6)} × 10⁻⁶ {L("Curvature")}");
        }
        foreach (var z in new[]{h/2,-h/2})
        {
            double x=s.EpsX(z)*1000, y=s.EpsY(z)*1000, g=s.GammaXY(z)*1000;
            Step(d,z>0?"top":"bottom",L("Principal")+" · "+Side(z>0),
                @"\varepsilon_{min}=\frac{\varepsilon_x+\varepsilon_y-\sqrt{(\varepsilon_x-\varepsilon_y)^2+\gamma_{xy}^2}}{2}",
                $@"\frac{{{F(x)}+({F(y)})-\sqrt{{({F(x-y)})^2+({F(g)})^2}}}}{{2}}",F(Min(s,z)*1000)+" ‰");
        }
    }

    static double Min(ShellStrainState s,double z)
        => ShellLayeredCheck.MinPrincipalStrain(s.EpsX(z),s.EpsY(z),s.GammaXY(z));

    void Strength(ReportDocument d, ShellSectionTrace t, ShellStrainState s, ShellLayeredCheck.Limits a)
    {
        d.Add(new ReportPageBreak()).Add(new ReportHeading(1,L("Strength")))
            .Add(new ReportParagraph(L(a.CompressionOmitted ? "LegacySelection" : "Selection")));
        double b=Min(s,t.H/2)*1000, other=Min(s,-t.H/2)*1000;
        bool top = a.CompressionOmitted ? Math.Abs(b)>=Math.Abs(other) : b<=other;
        if (!top) (b,other)=(other,b);
        bool full = b<0 && other<0;
        Step(d,"limit",L("Limit")+" · "+Side(top),
            full ? @"\varepsilon_{b,ult}=\varepsilon_{b2}-(\varepsilon_{b2}-\varepsilon_{b0})\frac{\varepsilon_1}{\varepsilon_2}"
                : @"\varepsilon_{b,ult}=\varepsilon_{b2}",
            full ? $@"{F(a.B2*1000)}-({F(a.B2*1000)}-{F(a.B0*1000)})\frac{{{F(other)}}}{{{F(b)}}}"
                : $@"\varepsilon_2={F(b)},\quad\varepsilon_1={F(other)}",
            F(a.BUlt*1000)+" ‰",full?"8.1.30 (8.53)":"8.1.30");
        Step(d,"concrete",L("Concrete"),@"\eta_b=\frac{\max(0,-\varepsilon_2)}{\varepsilon_{b,ult}}",
            $@"\frac{{{F(Math.Max(0,-b))}}}{{{F(a.BUlt*1000)}}}",Compare(a.Concrete),"8.1.24 (8.37)",a.Concrete<=1);
        if (t.Bars.Length>0 && a.Steel>0)
        {
            var bar=t.Bars.SelectMany((row,i)=>new[]
            {
                (i,axis:"x",z:row.Zsx,eps:s.EpsX(row.Zsx),e:s.Eps0x,k:s.Kx),
                (i,axis:"y",z:row.Zsy,eps:s.EpsY(row.Zsy),e:s.Eps0y,k:s.Ky)
            }).MaxBy(x=>x.eps);
            Step(d,"bar",L("Layer")+" № "+(bar.i+1)+" · "+bar.axis,
                @"\varepsilon_s=\varepsilon_0+\kappa z_s",
                $@"{F(bar.e*1000)}+({F(bar.k*1e6)})\cdot 10^{{-6}}\cdot ({F(bar.z*1000)})",
                $"εs = {F(bar.eps*1000)} ‰");
        }
        Step(d,"steel",L("Steel"),@"\eta_s=\frac{\max(0,\varepsilon_{sx},\varepsilon_{sy})}{\varepsilon_{s,ult}}",
            $@"\frac{{{F(a.Steel*a.SUlt*1000)}}}{{{F(a.SUlt*1000)}}}",Compare(a.Steel),"8.1.24 (8.38) · 8.1.30",a.Steel<=1);
        double u=Math.Max(a.Concrete,a.Steel);
        Step(d,"check",L("Verdict"),@"\eta=\max(\eta_b,\eta_s)",$@"\max({K(a.Concrete)},{K(a.Steel)})",Compare(u),"8.1.24",u<=1);
    }
    static string Compare(double u) => "η = "+K(u)+(u>1?" > 1":" ≤ 1");
}
