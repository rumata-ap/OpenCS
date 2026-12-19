using System.Text.Json;

namespace OpenCS.Reporting;

public sealed partial class FireReportProvider
{
    void History(ReportDocument d, JsonElement e)
    {
        var rows = Rows(e);
        var points = rows.Select(x => new Point(N(x, "time_min"), B(x, "converged") ? N(x, "factor") : null)).ToArray();
        var usable = points.Where(p => p.Y.HasValue).ToArray();
        bool bound = B(e, "limit_not_reached"), initial = B(e, "failed_at_start");
        double? r = Has(e, "r_min") ? N(e, "r_min") : null;
        Require(points[0].X >= 0 && points.Zip(points.Skip(1)).All(pair => pair.First.X < pair.Second.X));
        Require(bound || r.HasValue || usable.Length == 0);
        Require(!r.HasValue || (r >= 0 && usable.Any(p => p.Y < 1)));
        Require(!bound || (r == null && usable.Length > 0 && usable.All(p => p.Y >= 1) && N(e, "r_min_lower_bound") == usable[^1].X));
        Require(!initial || (r == 0 && points[0].Y < 1));
        string result = bound ? "R ≥ " + F(N(e, "r_min_lower_bound")) + " " + Min :
            r.HasValue ? "R = " + F(r.Value) + " " + Min : L("Uncertain");
        Intro(d, e, e, result);
        d.Add(new ReportParagraph($"N = {F(N(e, "N_target"))} {Force}    Mx = {F(N(e, "Mx_target"))} {Moment}    My = {F(N(e, "My_target"))} {Moment}"));
        if (initial) d.Add(new ReportWarning(T("FireRTime_FailedAtStart")));
        if (Flag(e, "non_monotone")) d.Add(new ReportWarning(T("FireRTime_NonMonotone")));
        if (points.Zip(points.Skip(1)).Any(pair => pair.First.Y == null && pair.Second.Y == null))
            d.Add(new ReportWarning(L("Partial")));
        if (usable.Length < points.Length)
            d.Add(new ReportWarning(string.Format(T("FireRTime_Unreliable"),
                string.Join(", ", rows.Where(x => !B(x, "converged")).Select(x => S(x, "snapshot_index"))))));
        d.Add(new ReportImage(T("FireRTime_ColFactor"), Plot(points, T("FireRTime_ColTime"), "λ", crossing: r)));
        d.Add(new ReportParagraph(T("FireRTime_MapNote")));
        if (usable.Length > 0)
        {
            var p = bound ? usable[^1] : usable.FirstOrDefault(x => x.Y < 1, usable[^1]);
            Step(d, "threshold", L("Check"), @"\lambda(t)\geq 1",
                $@"\lambda({F(p.X)})={F(p.Y!.Value)}", F(p.Y.Value) + (p.Y >= 1 ? " ≥ 1" : " < 1"), "8.5 (8.1)", p.Y >= 1);
        }
        if (bound) d.Add(new ReportParagraph(string.Format(T("FireRTime_NotReached"), usable[^1].X)));
        else if (r.HasValue && !initial && S(e, "refinement") == "linear_between_snapshots")
        {
            double u = N(e, "refinement_bracket_min"), v = N(e, "refinement_bracket_max");
            double a = usable.Single(p => p.X == u).Y!.Value, b = usable.Single(p => p.X == v).Y!.Value;
            Require(a >= 1 && b < 1 && v > u && Math.Abs(u + (a - 1) / (a - b) * (v - u) - r.Value) <= 0.05000001);
            d.Add(new ReportParagraph(L("Interpolation")));
            Step(d, "interval", L("Bracket"), @"\lambda(t_1)\geq 1>\lambda(t_2)",
                $@"{F(a)}\geq 1>{F(b)}", $"{F(u)} ≤ R ≤ {F(v)} {Min}");
            Step(d, "time", T("FireRTime_Refinement"), @"R=t_1+\frac{\lambda_1-1}{\lambda_1-\lambda_2}(t_2-t_1)",
                $@"{F(u)}+\frac{{{F(a)}-1}}{{{F(a)}-{F(b)}}}({F(v)}-{F(u)})", result);
        }
        d.Add(new ReportHeading(2, L("History"))).Add(new ReportTable(["№", T("FireRTime_ColTime"), "λ", "λ − 1", T("FireRCheck_Governing"), L("Check")],
            rows.Select((x, i) => (IReadOnlyList<string>)[S(x,"snapshot_index"),F(points[i].X),
                points[i].Y is double k?F(k):"—",points[i].Y is double m?F(m-1):"—",Governs(x),
                points[i].Y is double f?Verdict(f>=1):"—"]).ToArray()));
    }

    void Curvature(ReportDocument d, JsonElement e)
    {
        string C(string key) => T("FireCurvature_" + key);
        double V(string key) => N(e, key);
        string Num(string key) => F(V(key));
        double h = V("h0"), area = V("A_s"), ts = V("t_rebar"), tb = V("t_cold_concrete"), hot = V("t_hot_concrete");
        bool heated = B(e, "tension_rebar_at_heated_face"), uniform = B(e, "uniform_heating");
        Require(h > 0 && area > 0 && V("height_m") > 0);
        string chi = Num("chi_t") + " " + L("M") + "⁻¹", eps = F(1000 * V("eps_t")) + " ‰";
        Intro(d, e, e, "χt = " + chi + "   ·   εt = " + eps);
        foreach (var (key, text) in new[]{("uniform_heating","Uniform"),("axis_from_inertia","AxisFromInertia"),
            ("rebar_both_faces","RebarBothFaces"),("x_t_method_fallback","XtFallback"),
            ("eps_b2_out_of_range","EpsB2OutOfRange"),("aggregate_not_silicate","AggregateNotSilicate")})
            if (Flag(e, key)) d.Add(new ReportWarning(C(text)));
        if (Flag(e, "axis_from_inertia") && !Has(e, "bc_preset")) d.Add(new ReportWarning(L("OldAxis")));
        if (!Has(e, "D")) d.Add(new ReportWarning(S(e, "d_unsupported") switch
        {
            "FireCurvature_WidthUndefined" or "FireCurvature_H0Undefined" or "FireCurvature_ConcreteUndefined" => T(S(e, "d_unsupported")),
            _ => L("NoD")
        }));
        d.Add(new ReportParagraph(C("Axis") + " · (" + Num("axis_x") + ", " + Num("axis_y") + ")   ·   " + L(heated ? "Hot" : "Cold")))
            .Add(new ReportTable(["h, " + L("M"), C("H0"), "T(0), °C", "T(h), °C", "Ts, °C", "R, " + Min],
                [[Num("height_m"), F(h), F(hot), F(tb), F(ts), Num("normalized_limit_min")]]));
        var profile = Rows(e, "profile").Select(x => new Point(N(x, "s"), N(x, "t_actual"), N(x, "t_linear"))).ToArray();
        d.Add(new ReportImage(C("Profile"), Plot(profile, C("ChartAxisX"), "°C")));
        var p = profile.MaxBy(x => Math.Abs(x.Y!.Value - x.Linear!.Value));
        Step(d, "profile", C("ProfileQuality"), @"\Delta T_{max}=\max_s |T(s)-T_{lin}(s)|",
            $@"s={F(p.X)},\quad |{F(p.Y!.Value)}-{F(p.Linear!.Value)}|", Num("profile_quality") + " °C", "8.44а");
        var bars = Rows(e, "rebar_details");
        string Source(JsonElement b) => S(b, "class_source") switch
        {
            "class" => C("SourceClass"),
            "tag" => C("SourceTag"),
            "explicit" => C("SourceExplicit"),
            "fallback" => C("SourceFallback"),
            var value => value
        };
        d.Add(new ReportHeading(2, C("RebarDetails"))).Add(new ReportTable([C("RebarClass"), C("RebarTemperature"), C("RebarArea"), "γst", "γstᴱ"],
            bars.Select(b => (IReadOnlyList<string>)[S(b,"class_group")+" · "+Source(b),F(N(b,"temperature_c")),
                F(N(b,"area_m2")),F(N(b,"gamma_st")),F(N(b,"gamma_st_e"))]).ToArray()));
        d.Add(new ReportPageBreak()).Add(new ReportHeading(1, L("Heat")));
        Require(Math.Abs(bars.Sum(b => N(b, "area_m2")) - area) < 1e-10);
        double sum = bars.Sum(b => N(b, "temperature_c") * N(b, "area_m2"));
        Require(Math.Abs(sum / area - ts) < 1e-6);
        Step(d, "mean", C("RebarTemperature"), @"t_s=\frac{\sum A_i t_i}{\sum A_i}", $@"\frac{{{F(sum)}}}{{{F(area)}}}", F(ts) + " °C");
        double steel = V("alpha_st") * ts, concrete = V("alpha_bt") * tb;
        Require(Math.Abs((steel + concrete) / 2 - V("eps_t")) < 1e-9);
        Require(Math.Abs((uniform ? 0 : (heated ? steel - concrete : concrete - steel) / h) - V("chi_t")) < 1e-9);
        foreach (var (index, temp, val) in new[] { ("s", ts, steel), ("b", tb, concrete) })
            Step(d, index, L("ThermalStrain") + " · " + index, @"\varepsilon_{" + index + @"}=\alpha_{" + index + "t}t_" + index,
                $@"{Num("alpha_" + index + "t")}\cdot {F(temp)}", F(1000 * val) + " ‰", "8.44б");
        if (!uniform)
            Step(d, "chi", C("ChiT"), heated ? @"\chi_t=\frac{\varepsilon_s-\varepsilon_b}{h_0}" : @"\chi_t=\frac{\varepsilon_b-\varepsilon_s}{h_0}",
                $@"\frac{{{F(heated ? steel : concrete)}-{F(heated ? concrete : steel)}}}{{{F(h)}}}", chi, heated ? "8.41а" : "8.41б");
        else d.Add(new ReportParagraph(C("Uniform") + " · χt = " + chi));
        Step(d, "eps", C("EpsT"), @"\varepsilon_t=\frac{\varepsilon_b+\varepsilon_s}{2}", $@"\frac{{{F(concrete)}+{F(steel)}}}{{2}}", eps, "8.41д");
        if (!Has(e, "D")) return;
        double xt = V("x_t"), xi = V("xi_r"), limit = V("normalized_limit_min");
        Require(xt >= 0 && xt <= xi * h + 1e-10);
        if (Has(e, "R_snt"))
        {
            double rs = V("R_snt") / 1e6, es = V("E_st") / 1e6;
            if (es > 0) Step(d, "sel", L("Yield"), @"\varepsilon_{s,el}=R_{snt}/E_{s,t}",
                $@"{F(rs)}/{F(es)}", F(V("eps_sel") * 1000) + " ‰");
        }
        d.Add(new ReportPageBreak()).Add(new ReportHeading(1, C("D"))).Add(new ReportParagraph(C("XtMethod") + " · " + C(S(e, "x_t_method") == "sp468_8_11" ? "XtMethodFormula" : "XtMethodFiber")));
        if (Has(e, "R_snt"))
        {
            double rs = V("R_snt") / 1e6;
            Step(d, "xi", C("XiR"), @"\xi_R=\frac{0.8}{1+\varepsilon_{s,el}/\varepsilon_{b2}}",
                $@"\frac{{0.8}}{{1+{Num("eps_sel")}/{Num("eps_b2")}}}", F(xi));
            if (Has(e, "b_t"))
            {
                double rb = V("R_bnt") / 1e6, width = V("b_t");
                Require(rb > 0 && width > 0);
                Step(d, "depth", L("Depth"), @"x_{t,0}=\frac{R_{snt} A_s}{R_{bnt} b_t}",
                    $@"\frac{{{F(rs)}\cdot {F(area)}}}{{{F(rb)}\cdot {F(width)}}}", F(rs * area / (rb * width)) + " " + L("M"), "8.11 · 8.44б");
            }
            else Step(d, "tension", L("Tension"), @"F_s=R_{snt} A_s",
                $@"{F(rs)}\cdot 10^3\cdot {F(area)}", F(rs * area * 1000) + " " + Force);
        }
        Step(d, "zone", C("Xt"), @"x_t\leq\xi_R h_0", $@"{F(xt)}\leq {F(xi)}\cdot {F(h)}",
            F(xt) + (Flag(e, "xi_capped") ? " = " : " ≤ ") + F(xi * h) + " " + L("M"), "8.44б");
        Step(d, "lever", L("Lever"), @"z=h_0-x_t/3", F(h) + "-" + F(xt) + "/3", Num("z") + " " + L("M"), "8.41г");
        Step(d, "phi", L("Phi"), @"\varphi_1(120)=0.5,\quad\varphi_1(180)=0.4,\quad\varphi_1(240)=0.3",
            limit <= 120 || limit >= 240 ? "R=" + F(limit) : $@"0.5-0.1\frac{{{F(limit)}-120}}{{60}}", Num("phi1"), "8.44б");
        Step(d, "D", C("D"), @"D=\varphi_1 E_{s,t}A_s z(h_0-x_t)",
            $@"{Num("phi1")}\cdot {F(V("E_st") / 1e9)}\cdot 10^9\cdot {F(area)}\cdot {Num("z")}({F(h)}-{F(xt)})",
            Num("D") + " " + L("Newton") + "·" + L("M") + "²", "8.41в");
    }
}
