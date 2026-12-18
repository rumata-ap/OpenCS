using CScore.ShellSimpl;
using System.Security;
using System.Text.Json;

namespace OpenCS.Reporting;

public abstract partial class ShellSimplReportProvider
{
    ReportDocument DesignReport(ReportDocument doc, JsonElement root, string kind)
    {
        bool batch = kind.EndsWith("_batch", StringComparison.Ordinal);
        bool sls = kind.Contains("_design_sls", StringComparison.Ordinal);
        bool excluded = !sls && root.TryGetProperty(batch ? "IgnoreShear" : "ignore_shear", out var flag) &&
                        flag.ValueKind == JsonValueKind.True;
        return batch ? DesignBatch(doc, root, sls, excluded) : DesignSingle(doc, root, sls, excluded, embedded: false);
    }

    ReportDocument DesignSingle(ReportDocument doc, JsonElement root, bool sls, bool excluded, bool embedded)
    {
        if (!root.TryGetProperty("forces", out var loads) || !root.TryGetProperty("design", out var designEl))
            return Invalid(doc);
        var d = designEl.Deserialize<CapraMauryDesignResult>();
        string expectedLimit = sls ? "sls" : "uls";
        if (d is not { Top: not null, Bottom: not null, Facets.Count: > 0 } ||
            d.Limit != expectedLimit ||
            d.Facets.Any(f => f == null || !Enum.IsDefined(f.Status)) ||
            sls && d.AcrcLimMm <= 0 ||
            !Has(root, "h", "z_top", "z_bot") ||
            !Has(loads, "nx", "ny", "nxy", "mx", "my", "mxy"))
            return Invalid(doc);

        double Load(string k) => loads.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        double? OptNum(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number &&
                                    double.IsFinite(v.GetDouble()) ? v.GetDouble() : null;
        bool? OptBool(string k) => root.TryGetProperty(k, out var v) &&
                                   v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        var q = root.TryGetProperty("shear", out var raw) && raw.ValueKind == JsonValueKind.Object
            ? raw.Deserialize<PlateShearResult>() : null;
        double qx = Load("qx"), qy = Load("qy");
        if (!sls)
        {
            if ((!excluded && Math.Sqrt(qx * qx + qy * qy) > PlateShearCheck.ZeroShear) != (q != null) ||
                q != null && (q.Qx != qx || q.Qy != qy || !Has(raw, "QStrip", "Qb1", "EtaStrip", "EtaConcrete")))
                return Invalid(doc);
        }

        double? phi1 = sls ? OptNum("phi1") : null;
        double? phi2 = sls ? OptNum("phi2") : null;
        double? dsM = sls ? OptNum("ds_m") : null;
        bool? withUls = sls ? OptBool("with_uls") : null;
        bool legacySls = sls && (phi1 == null || phi2 == null || dsM == null);

        bool ok = d.Feasible && (sls || q is not { EtaStrip: > 1 });
        int h1 = embedded ? 2 : 1, h2 = embedded ? 3 : 2;
        doc.Add(new ReportHeading(h1, Verdict(ok)));
        doc.Add(new ReportParagraph(sls
            ? string.Format(T("CapriDesignModelNoteSls"), d.AcrcLimMm)
            : T("CapriDesignModelNote")));
        if (excluded) doc.Add(new ReportWarning(C("IgnoreShear")));
        if (!d.Feasible)
            doc.Add(new ReportWarning(sls ? T("CapriDesignImpossibleSls") : C("DesignFailed")));
        if (legacySls) doc.Add(new ReportWarning(C("LegacySls")));
        if (!sls && q?.EtaStrip > 1) doc.Add(new ReportWarning(S("Thicker")));
        if (!sls && q?.StirrupsRequired == true)
            doc.Add(new ReportParagraph($"{T("PlateShearAswComponent")} · {F(q.AswPerSw * 1e4)}"));
        if (d.Diagnostics is { Count: > 0 })
        {
            doc.Add(new ReportHeading(h2, T("CapriDesignDiagnostics")));
            foreach (var msg in d.Diagnostics)
                doc.Add(new ReportWarning(msg));
        }

        static string ActiveList(CapraMauryMesh mesh) =>
            mesh.ActiveThetas is { Count: > 0 } a ? string.Join("°, ", a.Select(F)) + "°" : "—";

        doc.Add(new ReportHeading(h2, C("Mesh")))
            .Add(new ReportTable(
                [S("Strip"), "As,x", "As,y", "Σ As · " + S("Area"), T("CapriDesignActive")],
                new[] { d.Top, d.Bottom }.Select((m, i) => new[]
                {
                    Side(i == 0), F(m.Asx * 1e4), F(m.Asy * 1e4), F((m.Asx + m.Asy) * 1e4), ActiveList(m)
                }).ToArray()));

        var points = new List<Point>();
        for (int i = 0; i < d.Facets.Count; i++)
        {
            var f = d.Facets[i];
            var facet = new CapraMauryConstraintFacet(f.ThetaDeg, f.N, f.M, f.AsTop, f.AsBot, f.AsNTop, f.AsNBot, f.Status);
            points.Add(new(i, f.ThetaDeg, true, facet.EtaTop));
            points.Add(new(i, f.ThetaDeg, false, facet.EtaBot));
        }
        var peaks = points.GroupBy(t => t.Top).Select(g => g.MaxBy(t => t.Ratio)!).ToArray();

        doc.Add(new ReportImage(T("CapriDesignChartHint"), MeshAreaChart(d)))
            .Add(new ReportImage(C("MeshChart"), Envelope(points, peaks, true)))
            .Add(new ReportHeading(h2, Common("Inputs")))
            .Add(new ReportParagraph($"{S("Signs")}   Δα = {F(d.StepDeg)}°"))
            .Add(new ReportParagraph($"h = {F(1000 * LoadLength("h"))}   ·   z₁ = {F(1000 * LoadLength("z_top"))}   ·   z₂ = {F(1000 * LoadLength("z_bot"))} {S("Mm")}"));
        if (sls)
        {
            var parts = new List<string> { $"a_crc,ult = {F(d.AcrcLimMm)} {S("Mm")}" };
            if (phi1 != null) parts.Add($"φ₁ = {F(phi1.Value)}");
            if (phi2 != null) parts.Add($"φ₂ = {F(phi2.Value)}");
            if (dsM != null) parts.Add($"d_s = {F(dsM.Value * 1000)} {S("Mm")}");
            if (withUls != null) parts.Add(C(withUls.Value ? "SlsWithUls" : "SlsNoUls"));
            doc.Add(new ReportParagraph(string.Join("   ·   ", parts)));
        }
        doc.Add(new ReportTable(["Nx", "Ny", "Nxy", "Mx", "My", "Mxy", "Qx", "Qy"],
                [new[] { "nx", "ny", "nxy", "mx", "my", "mxy", "qx", "qy" }.Select(k => F(Load(k))).ToArray()]))
            .Add(new ReportParagraph(C("Rotation")))
            .Add(new ReportParagraph($"N, Q · {S("N")}    M · {S("M")}    As, r · {S("Area")}" +
                                     (sls ? $"    a_crc · {S("Mm")}" : "")));
        double LoadLength(string k) => root.GetProperty(k).GetDouble();

        doc.Add(new ReportPageBreak()).Add(new ReportHeading(h1, C("MeshLimit")));
        if (sls)
            doc.Add(new ReportTable(
                ["α°", "N", "M", "r₁", "As,n₁", "r₂", "As,n₂", "As,c (ПС1)", "a_crc", S("Result")],
                d.Facets.Select(f => new[]
                {
                    F(f.ThetaDeg), F(f.N), F(f.M), F(f.AsTop * 1e4), F(f.AsNTop * 1e4),
                    F(f.AsBot * 1e4), F(f.AsNBot * 1e4), F(f.AsCUls * 1e4), V(f.AcrcMm),
                    T("CapriDesignStatus" + f.Status)
                }).ToArray()));
        else
            doc.Add(new ReportTable(
                ["α°", "N", "M", "r₁", "As,n₁", "r₂", "As,n₂", "η", S("Result")],
                d.Facets.Select(f => new[]
                {
                    F(f.ThetaDeg), F(f.N), F(f.M), F(f.AsTop * 1e4), F(f.AsNTop * 1e4),
                    F(f.AsBot * 1e4), F(f.AsNBot * 1e4), K(f.Eta), T("CapriDesignStatus" + f.Status)
                }).ToArray()));

        double nx = Load("nx"), ny = Load("ny"), nxy = Load("nxy");
        double mx = Load("mx"), my = Load("my"), mxy = Load("mxy");
        // Трассировки: критические фасетки граней + первая отказавшая фасетка (если есть и ещё не включена).
        var tracePoints = peaks.ToList();
        for (int i = 0; i < d.Facets.Count; i++)
        {
            var f = d.Facets[i];
            if (f.Status == StripNdmDesignStatus.Impossible && tracePoints.All(t => t.Index != i))
            {
                tracePoints.Add(new(i, f.ThetaDeg, f.M >= 0, f.AsTop > f.AsBot ? 1e9 : 0));
                break;
            }
        }
        var projectedIndices = new HashSet<int>();
        foreach (var t in tracePoints)
        {
            var f = d.Facets[t.Index];
            var mesh = t.Top ? d.Top : d.Bottom;
            double r = t.Top ? f.AsTop : f.AsBot, area = t.Top ? f.AsNTop : f.AsNBot;
            double a = t.Angle * Math.PI / 180.0, c = Math.Cos(a), s = Math.Sin(a);
            string id = (t.Top ? "top" : "bottom") + $"-{t.Index}";
            if (projectedIndices.Add(t.Index))
            {
                doc.Add(new ReportHeading(h2, $"α = {F(t.Angle)}°"));
                Step(doc, id + "-N", C("Projection") + " · N",
                    @"N_n=N_x c^2+N_y s^2+2N_{xy}cs",
                    $@"{B(nx)}\cdot {F(c * c)}+{B(ny)}\cdot {F(s * s)}+{B(nxy)}\cdot {B(2 * c * s)}",
                    $"N_n = {F(f.N)} {S("N")}");
                Step(doc, id + "-M", C("Projection") + " · M",
                    @"M_n=M_x c^2+M_y s^2+2M_{xy}cs",
                    $@"{B(mx)}\cdot {F(c * c)}+{B(my)}\cdot {F(s * s)}+{B(mxy)}\cdot {B(2 * c * s)}",
                    $"M_n = {F(f.M)} {S("M")}");
                if (sls && f.Status != StripNdmDesignStatus.NotRequired)
                {
                    bool acrcOk = f.Status != StripNdmDesignStatus.Impossible && f.AcrcMm <= d.AcrcLimMm + 1e-9;
                    Step(doc, id + "-acrc", C("SlsCriterion"),
                        @"a_{crc}(\alpha)\le a_{crc,ult}",
                        $@"{V(f.AcrcMm)}\ {(acrcOk ? @"\le" : ">")}\ {F(d.AcrcLimMm)}",
                        $"a_crc = {V(f.AcrcMm)} {(acrcOk ? "≤" : ">")} {F(d.AcrcLimMm)} {S("Mm")}" +
                        (f.AsCUls > 0 ? $"   ·   As,c (ПС1) = {F(f.AsCUls * 1e4)} {S("Area")}" : ""),
                        "8.2.6 (8.118), 8.2.14–8.2.18", acrcOk);
                }
                else if (!sls && f.Status != StripNdmDesignStatus.NotRequired)
                {
                    bool etaOk = f.Status != StripNdmDesignStatus.Impossible && f.Eta <= 1.0 + 1e-9;
                    Step(doc, id + "-eta", C("UlsCriterion"),
                        @"\eta_{strip}(\alpha)\le 1",
                        $@"{K(f.Eta)}\ {(etaOk ? @"\le" : ">")}\ 1",
                        $"η = {K(f.Eta)} {(etaOk ? "≤" : ">")} 1",
                        "8.1.20–8.1.30", etaOk);
                }
            }
            bool areaOk = area + 1e-12 >= r && f.Status != StripNdmDesignStatus.Impossible;
            Step(doc, t.Top ? "top" : "bottom", Label(t),
                @"A_{s,n}=A_{s,x}\cos^2\alpha+A_{s,y}\sin^2\alpha\ge r",
                $@"{F(mesh.Asx * 1e4)}\cdot {F(c * c)}+{F(mesh.Asy * 1e4)}\cdot {F(s * s)}",
                $"As,n = {F(area * 1e4)} {(area + 1e-12 >= r ? "≥" : "<")} {F(r * 1e4)} {S("Area")}",
                pass: areaOk);
        }

        if (!sls && q != null)
        {
            doc.Add(new ReportPageBreak());
            Shear(doc, q);
        }
        return doc.Add(new ReportParagraph($"{Common("Conclusion")} · {Verdict(ok)}"));
    }

    ReportDocument DesignBatch(ReportDocument doc, JsonElement root, bool sls, bool excluded)
    {
        string expectedLimit = sls ? "sls" : "uls";
        if (!root.TryGetProperty("Rows", out var rowsEl) || rowsEl.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("Limit", out var limitEl) || limitEl.GetString() != expectedLimit ||
            !root.TryGetProperty("Total", out var totalEl) || totalEl.ValueKind != JsonValueKind.Number)
            return Invalid(doc);
        var rows = rowsEl.EnumerateArray().ToArray();
        if (rows.Length == 0 || rows.Length != totalEl.GetInt32() ||
            rows.Any(r => !Has(r, "Num", "TopAsx", "TopAsy", "BotAsx", "BotAsy")))
            return Invalid(doc);

        int count = rows.Count(r => r.GetProperty("Feasible").GetBoolean());
        bool allOk = count == rows.Length;
        double acrcLim = sls && root.TryGetProperty("AcrcLimMm", out var limEl) && limEl.ValueKind == JsonValueKind.Number
            ? limEl.GetDouble() : 0;
        int? govNum = root.TryGetProperty("GoverningNum", out var gnEl) && gnEl.ValueKind == JsonValueKind.Number &&
                      gnEl.TryGetInt32(out int gn) ? gn : null;
        string? govReason = root.TryGetProperty("GoverningReason", out var grEl) && grEl.ValueKind == JsonValueKind.String
            ? grEl.GetString() : null;

        doc.Add(new ReportHeading(1, Verdict(allOk)))
            .Add(new ReportParagraph(string.Format(T("CapriDesignBatchSummary"), rows.Length, count, rows.Length - count)));
        if (sls && acrcLim > 0)
            doc.Add(new ReportParagraph($"a_crc,ult = {F(acrcLim)} {S("Mm")}" +
                                        (root.TryGetProperty("StepDeg", out var sdEl) && sdEl.ValueKind == JsonValueKind.Number
                                            ? $"   ·   Δα = {F(sdEl.GetDouble())}°" : "")));
        if (excluded) doc.Add(new ReportWarning(C("IgnoreShear")));
        if (govNum != null)
        {
            string reasonText = govReason switch
            {
                "shear_fail" => C("GovShearFail"),
                "infeasible" => C("GovInfeasible"),
                "max_area" => C("GovMaxArea"),
                _ => ""
            };
            doc.Add(new ReportParagraph($"{Common("Governs")} · № {govNum}" +
                                        (reasonText.Length > 0 ? $"   ·   {reasonText}" : "")));
        }

        string Area(JsonElement r, string k) => F(r.GetProperty(k).GetDouble() * 1e4);
        if (count > 0 && root.TryGetProperty("Envelope", out var envEl) && envEl.ValueKind == JsonValueKind.Array)
        {
            var envelope = envEl.EnumerateArray().Select(e => new[]
            {
                T("CapriDesign" + (e.GetProperty("Component").GetString() switch
                {
                    "top_x" => "TopX", "top_y" => "TopY", "bot_x" => "BotX", "bot_y" => "BotY",
                    _ => throw new JsonException()
                })),
                Area(e, "As"),
                e.GetProperty("Num").ToString(),
                e.TryGetProperty("Label", out var lbl) && lbl.ValueKind == JsonValueKind.String ? lbl.GetString() ?? "" : ""
            }).ToList();
            doc.Add(new ReportHeading(2, T("CapriDesignEnvelope")))
                .Add(new ReportTable([T("CapriDesignColComponent"), T("CapriDesignColAs"), "№", T("CapriDesignColLabel")], envelope));
            if (!sls && !excluded && root.TryGetProperty("EnvelopeAsw", out var sw) && sw.ValueKind == JsonValueKind.Object)
                doc.Add(new ReportParagraph($"{T("PlateShearAswComponent")} · {Area(sw, "As")} · № {sw.GetProperty("Num")}"));
        }

        bool showQ = !sls && !excluded && rows.Any(r => r.TryGetProperty("EtaQStrip", out var eta) && eta.GetDouble() > 0);
        bool showDiag = rows.Any(r => r.TryGetProperty("Diagnostics", out var dg) &&
                                      dg.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(dg.GetString()));
        var displayRows = rows.AsEnumerable();
        if (rows.Length > BatchReportProvider.FullTableLimit)
        {
            displayRows = rows.Where(r => !r.GetProperty("Feasible").GetBoolean() ||
                                          govNum != null && r.GetProperty("Num").GetInt32() == govNum)
                .Union(rows.OrderByDescending(r =>
                        r.GetProperty("TopAsx").GetDouble() + r.GetProperty("TopAsy").GetDouble() +
                        r.GetProperty("BotAsx").GetDouble() + r.GetProperty("BotAsy").GetDouble())
                    .Take(BatchReportProvider.TopRows));
            doc.Add(new ReportParagraph(S("Short")));
        }

        string[] columns =
        [
            "№", "X₁", "Y₁", "X₂", "Y₂",
            .. (showQ ? new[] { "ηQ (8.55)", "Asw/sw" } : Array.Empty<string>()),
            S("Result"),
            .. (showDiag ? new[] { T("CapriDesignDiagnostics") } : Array.Empty<string>())
        ];
        doc.Add(new ReportHeading(2, C("Mesh") + " · " + S("Area")))
            .Add(new ReportParagraph($"1 · {Side(true)}    2 · {Side(false)}" +
                                     (showQ ? "    " + T("PlateShearAswComponent") : "")))
            .Add(new ReportTable(columns, displayRows.Select(r =>
            {
                int num = r.GetProperty("Num").GetInt32();
                string numCell = govNum == num ? $"★ {num}" : num.ToString();
                var cells = new List<string>
                {
                    numCell, Area(r, "TopAsx"), Area(r, "TopAsy"), Area(r, "BotAsx"), Area(r, "BotAsy")
                };
                if (showQ) cells.AddRange([K(r.GetProperty("EtaQStrip").GetDouble()), Area(r, "AswPerSw")]);
                cells.Add(Verdict(r.GetProperty("Feasible").GetBoolean()));
                if (showDiag)
                    cells.Add(r.TryGetProperty("Diagnostics", out var dg) && dg.ValueKind == JsonValueKind.String
                        ? dg.GetString() ?? "" : "");
                return cells.ToArray();
            }).ToArray()));

        if (govNum is int g && root.TryGetProperty("GoverningDetail", out var detail) &&
            detail.ValueKind == JsonValueKind.Object)
        {
            doc.Add(new ReportPageBreak())
                .Add(new ReportHeading(1, $"{Common("Details")} · № {g}"));
            return DesignSingle(doc, detail, sls, excluded, embedded: true);
        }
        return doc.Add(new ReportWarning(S("LegacyBatch")));
    }

    /// <summary>
    /// Двухпанельный SVG-график «r(θ) vs As,n(θ)» для верхней и нижней сеток (см²/м).
    /// Красные кольца отмечают активные ограничения ЛП (ActiveThetas), треугольники — невыполнимые фасетки.
    /// </summary>
    string MeshAreaChart(CapraMauryDesignResult d)
    {
        var svg = Canvas(392);
        double maxArea = Math.Max(1.0, d.Facets.SelectMany(f => new[]
        {
            f.AsTop, f.AsBot, f.AsNTop, f.AsNBot
        }).Where(double.IsFinite).DefaultIfEmpty(0).Max() * 1e4 * 1.15);

        void Panel(bool top, double x0, double w)
        {
            var mesh = top ? d.Top : d.Bottom;
            var active = mesh.ActiveThetas?.ToHashSet() ?? [];
            double x1 = x0 + w;
            double X(double deg) => x0 + deg * w / 180.0;
            double Y(double cm2) => 315.0 - 235.0 * Math.Max(0, cm2) / maxArea;

            svg.Append($"<text x='{F(x0)}' y='26' font-weight='bold' fill='#1c3442'>{SecurityElement.Escape(T(top ? "CapriDesignTop" : "CapriDesignBottom"))}</text>");
            svg.Append($"<text x='{F(x0)}' y='50' fill='#4e6675' font-size='20'>As,x = {F(Math.Round(mesh.Asx * 1e4, 2))} · As,y = {F(Math.Round(mesh.Asy * 1e4, 2))} {SecurityElement.Escape(S("Area"))}</text>");

            // Сетка
            for (int deg = 0; deg <= 180; deg += 45)
                svg.Append($"<path d='M{F(X(deg))} 70V315' stroke='#dbe6ea'/><text x='{F(X(deg))}' y='338' text-anchor='middle' fill='#4e6675'>{deg}°</text>");
            for (int k = 0; k <= 4; k++)
            {
                double val = maxArea * k / 4.0;
                double y = Y(val);
                svg.Append($"<path d='M{F(x0)} {F(y)}H{F(x1)}' stroke='#dbe6ea'/>");
                svg.Append($"<text x='{F(x0 - 8)}' y='{F(y + 4)}' text-anchor='end' fill='#4e6675'>{F(Math.Round(val, 2))}</text>");
            }
            svg.Append($"<path d='M{F(x0)} 70V315H{F(x1)}' fill='none' stroke='#647e8e' stroke-width='2'/>");

            // Обеспечиваемая сеткой кривая As,n(θ) = Asx·cos²θ + Asy·sin²θ
            var provPts = Enumerable.Range(0, 73).Select(i =>
            {
                double deg = i * 2.5, a = deg * Math.PI / 180.0;
                double cm2 = (mesh.Asx * Math.Cos(a) * Math.Cos(a) + mesh.Asy * Math.Sin(a) * Math.Sin(a)) * 1e4;
                return $"{F(X(deg))},{F(Y(cm2))}";
            });
            svg.Append($"<polyline points='{string.Join(" ", provPts)}' fill='none' stroke='#d97706' stroke-width='3'/>");

            // Требование r(θ)
            var reqPts = d.Facets.Select(f =>
            {
                double r = (top ? f.AsTop : f.AsBot) * 1e4;
                return $"{F(X(f.ThetaDeg))},{F(Y(Math.Min(r, maxArea)))}";
            });
            svg.Append($"<polyline points='{string.Join(" ", reqPts)}' fill='none' stroke='#1d6fa5' stroke-width='2.5'/>");

            foreach (var f in d.Facets)
            {
                double r = (top ? f.AsTop : f.AsBot) * 1e4;
                double px = X(f.ThetaDeg), py = Y(Math.Min(r, maxArea));
                if (f.Status == StripNdmDesignStatus.Impossible)
                    svg.Append($"<path d='M{F(px)} {F(py - 7)}l-7 12h14Z' fill='#be462d'/>");
                else
                    svg.Append($"<circle cx='{F(px)}' cy='{F(py)}' r='3.5' fill='#1d6fa5'/>");
                if (active.Any(th => Math.Abs(th - f.ThetaDeg) < 1e-6))
                    svg.Append($"<circle cx='{F(px)}' cy='{F(py)}' r='8.5' fill='none' stroke='#be462d' stroke-width='2.5'/>");
            }
        }

        Panel(true, 70, 385);
        Panel(false, 525, 385);
        svg.Append($"<line x1='70' y1='368' x2='100' y2='368' stroke='#1d6fa5' stroke-width='2.5'/>" +
                   $"<text x='108' y='373' fill='#1c3442'>r(θ) · {SecurityElement.Escape(S("Area"))}</text>" +
                   $"<line x1='290' y1='368' x2='320' y2='368' stroke='#d97706' stroke-width='3'/>" +
                   $"<text x='328' y='373' fill='#1c3442'>As,n(θ) · {SecurityElement.Escape(S("Area"))}</text>" +
                   $"<circle cx='535' cy='368' r='6.5' fill='none' stroke='#be462d' stroke-width='2.2'/>" +
                   $"<text x='549' y='373' fill='#1c3442'>{SecurityElement.Escape(T("CapriDesignActive"))}</text>");
        return svg.Append("</g></svg>").ToString();
    }
}
