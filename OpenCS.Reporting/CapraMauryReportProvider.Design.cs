using CScore.ShellSimpl;
using System.Text.Json;

namespace OpenCS.Reporting;

public abstract partial class ShellSimplReportProvider
{
    ReportDocument DesignReport(ReportDocument doc, JsonElement root, bool batch)
    {
        bool excluded = root.TryGetProperty(batch ? "IgnoreShear" : "ignore_shear", out var flag) && flag.GetBoolean();
        if (batch) return DesignBatch(doc, root, excluded);
        var loads = root.GetProperty("forces");
        var d = root.GetProperty("design").Deserialize<CapraMauryDesignResult>();
        if (d is not { Limit: "uls", Top: not null, Bottom: not null, Facets.Count: > 0 } ||
            d.Facets.Any(f => f == null || !Enum.IsDefined(f.Status)) ||
            !Has(root, "h", "z_top", "z_bot") || !Has(loads, "nx", "ny", "nxy", "mx", "my", "mxy"))
            return Invalid(doc);

        double Load(string k) => loads.TryGetProperty(k, out var v) ? v.GetDouble() : 0;
        var q = root.TryGetProperty("shear", out var raw) ? raw.Deserialize<PlateShearResult>() : null;
        double qx = Load("qx"), qy = Load("qy");
        if ((!excluded && Math.Sqrt(qx*qx+qy*qy) > PlateShearCheck.ZeroShear) != (q != null) ||
            q != null && (q.Qx != qx || q.Qy != qy || !Has(raw, "QStrip", "Qb1", "EtaStrip", "EtaConcrete")))
            return Invalid(doc);
        bool ok = d.Feasible && q is not { EtaStrip: > 1 };
        doc.Add(new ReportHeading(1, Verdict(ok)));
        if (excluded) doc.Add(new ReportWarning(C("IgnoreShear")));
        if (!d.Feasible) doc.Add(new ReportWarning(C("DesignFailed")));
        if (q?.EtaStrip > 1) doc.Add(new ReportWarning(S("Thicker")));
        if (q?.StirrupsRequired == true)
            doc.Add(new ReportParagraph($"{T("PlateShearAswComponent")} · {F(q.AswPerSw*1e4)}"));
        doc.Add(new ReportHeading(2, C("Mesh")))
            .Add(new ReportTable([S("Strip"), "As,x", "As,y", "Σ As · "+S("Area")],
                new[] { d.Top, d.Bottom }.Select((m,i) => new[] { Side(i == 0), F(m.Asx*1e4), F(m.Asy*1e4),
                    F((m.Asx+m.Asy)*1e4) }).ToArray()));

        var points = new List<Point>();
        for (int i = 0; i < d.Facets.Count; i++)
        {
            var f = d.Facets[i];
            var facet = new CapraMauryConstraintFacet(f.ThetaDeg, f.N, f.M, f.AsTop, f.AsBot, f.AsNTop, f.AsNBot, f.Status);
            points.Add(new(i, f.ThetaDeg, true, facet.EtaTop));
            points.Add(new(i, f.ThetaDeg, false, facet.EtaBot));
        }
        var peaks = points.GroupBy(t => t.Top).Select(g => g.MaxBy(t => t.Ratio)!).ToArray();
        doc.Add(new ReportImage(C("MeshChart"), Envelope(points, peaks, true)))
            .Add(new ReportHeading(2, Common("Inputs")))
            .Add(new ReportParagraph($"{S("Signs")}   Δα = {F(d.StepDeg)}°"))
            .Add(new ReportParagraph($"h = {F(1000*LoadLength("h"))}   ·   z₁ = {F(1000*LoadLength("z_top"))}   ·   z₂ = {F(1000*LoadLength("z_bot"))} {S("Mm")}"))
            .Add(new ReportTable(["Nx", "Ny", "Nxy", "Mx", "My", "Mxy", "Qx", "Qy"],
                [new[] { "nx", "ny", "nxy", "mx", "my", "mxy", "qx", "qy" }.Select(k => F(Load(k))).ToArray()]))
            .Add(new ReportParagraph(C("Rotation")))
            .Add(new ReportParagraph($"N, Q · {S("N")}    M · {S("M")}    As, r · {S("Area")}"));
        double LoadLength(string k) => root.GetProperty(k).GetDouble();

        doc.Add(new ReportPageBreak()).Add(new ReportHeading(1, C("MeshLimit")))
            .Add(new ReportTable(["α°", "N", "M", "r₁", "As,n₁", "r₂", "As,n₂", "η", S("Result")],
                d.Facets.Select(f => new[] { F(f.ThetaDeg), F(f.N), F(f.M), F(f.AsTop*1e4), F(f.AsNTop*1e4),
                    F(f.AsBot*1e4), F(f.AsNBot*1e4), K(f.Eta), T("CapriDesignStatus"+f.Status) }).ToArray()));
        foreach (var t in peaks)
        {
            var f = d.Facets[t.Index];
            var mesh = t.Top ? d.Top : d.Bottom;
            double r = t.Top ? f.AsTop : f.AsBot, area = t.Top ? f.AsNTop : f.AsNBot;
            double a = t.Angle*Math.PI/180;
            Step(doc, t.Top ? "top" : "bottom", Label(t),
                @"A_{s,n}=A_{s,x}\cos^2\alpha+A_{s,y}\sin^2\alpha\ge r",
                $@"{F(mesh.Asx*1e4)}\cdot {F(Math.Pow(Math.Cos(a),2))}+{F(mesh.Asy*1e4)}\cdot {F(Math.Pow(Math.Sin(a),2))}",
                $"As,n = {F(area*1e4)} {(area+1e-12 >= r ? "≥" : "<")} {F(r*1e4)} {S("Area")}");
        }
        if (q != null)
        {
            doc.Add(new ReportPageBreak());
            Shear(doc, q);
        }
        return doc.Add(new ReportParagraph($"{Common("Conclusion")} · {Verdict(ok)}"));
    }

    ReportDocument DesignBatch(ReportDocument doc, JsonElement root, bool excluded)
    {
        var rows = root.GetProperty("Rows").EnumerateArray().ToArray();
        if (rows.Length == 0 || root.GetProperty("Limit").GetString() != "uls" ||
            rows.Length != root.GetProperty("Total").GetInt32() ||
            rows.Any(r => !Has(r, "Num", "TopAsx", "TopAsy", "BotAsx", "BotAsy"))) return Invalid(doc);
        int count = rows.Count(r => r.GetProperty("Feasible").GetBoolean());
        doc.Add(new ReportHeading(1, Verdict(count == rows.Length)))
            .Add(new ReportParagraph(string.Format(T("CapriDesignBatchSummary"), rows.Length, count, rows.Length-count)));
        if (excluded) doc.Add(new ReportWarning(C("IgnoreShear")));
        string Area(JsonElement r, string k) => F(r.GetProperty(k).GetDouble()*1e4);
        if (count > 0)
        {
            var envelope = root.GetProperty("Envelope").EnumerateArray().Select(e => new[] {
                T("CapriDesign"+(e.GetProperty("Component").GetString() switch {
                    "top_x" => "TopX", "top_y" => "TopY", "bot_x" => "BotX", "bot_y" => "BotY", _ => throw new JsonException() })),
                Area(e,"As"), e.GetProperty("Num").ToString() }).ToList();
            doc.Add(new ReportHeading(2, T("CapriDesignEnvelope")))
                .Add(new ReportTable([T("CapriDesignColComponent"), T("CapriDesignColAs"), "№"], envelope));
            if (!excluded && root.TryGetProperty("EnvelopeAsw", out var sw) && sw.ValueKind == JsonValueKind.Object)
                doc.Add(new ReportParagraph($"{T("PlateShearAswComponent")} · {Area(sw,"As")} · № {sw.GetProperty("Num")}"));
        }
        bool showQ = !excluded && rows.Any(r => r.TryGetProperty("EtaQStrip", out var eta) && eta.GetDouble() > 0);
        string[] columns = ["№", "X₁", "Y₁", "X₂", "Y₂", .. (showQ ? new[] { "ηQ (8.55)", "Asw/sw" } : Array.Empty<string>()), S("Result")];
        doc.Add(new ReportHeading(2, C("Mesh")+" · "+S("Area")))
            .Add(new ReportParagraph($"1 · {Side(true)}    2 · {Side(false)}"+(showQ ? "    "+T("PlateShearAswComponent") : "")))
            .Add(new ReportTable(columns, rows.Select(r =>
            {
                var cells = new List<string> { r.GetProperty("Num").ToString(), Area(r,"TopAsx"), Area(r,"TopAsy"), Area(r,"BotAsx"), Area(r,"BotAsy") };
                if (showQ) cells.AddRange([K(r.GetProperty("EtaQStrip").GetDouble()), Area(r,"AswPerSw")]);
                cells.Add(Verdict(r.GetProperty("Feasible").GetBoolean()));
                return cells.ToArray();
            }).ToArray()));
        return doc;
    }
}
