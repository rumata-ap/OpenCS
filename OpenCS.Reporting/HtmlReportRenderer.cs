using System.Net;
using System.Text;
using OpenCS.Reporting.Formula;

namespace OpenCS.Reporting;

/// <summary>Автономный HTML-рендерер отчёта для просмотра в браузере и fallback-экспорта.</summary>
public sealed class HtmlReportRenderer
{
    /// <summary>Преобразует нейтральный документ в самодостаточный HTML5.</summary>
    public string Render(ReportDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var html = new StringBuilder();
        html.AppendLine("<!doctype html>");
        html.Append("<html lang=\"").Append(document.Language).AppendLine("\"><head><meta charset=\"utf-8\">");
        html.Append("<title>").Append(E(document.Title)).AppendLine("</title>");
        html.AppendLine("<style>");
        html.AppendLine(Css);
        if (document.HasDisplayMath)
            html.AppendLine(MathCss);
        html.AppendLine("</style></head><body><main class=\"report\">");
        html.Append("<header class=\"report-header\"><h1>").Append(E(document.Title));
        html.AppendLine("</h1></header>");

        foreach (var block in document.Blocks)
            RenderBlock(html, block);

        html.AppendLine("</main></body></html>");
        return html.ToString();
    }

    static void RenderBlock(StringBuilder html, ReportBlock block)
    {
        switch (block)
        {
            case ReportHeading heading:
                int level = Math.Clamp(heading.Level, 1, 6);
                html.Append("<h").Append(level).Append('>')
                    .Append(E(heading.Text)).Append("</h").Append(level).AppendLine(">");
                break;
            case ReportParagraph paragraph:
                html.Append("<p>").Append(E(paragraph.Text)).AppendLine("</p>");
                break;
            case ReportKeyValueTable table:
                html.AppendLine("<table class=\"key-values\">");
                html.Append("<thead><tr><th>").Append(E(table.KeyHeader))
                    .Append("</th><th>").Append(E(table.ValueHeader)).AppendLine("</th></tr></thead>");
                html.AppendLine("<tbody>");
                foreach (var (key, value) in table.Rows)
                    html.Append("<tr><th>").Append(E(key)).Append("</th><td>")
                        .Append(E(value)).AppendLine("</td></tr>");
                html.AppendLine("</tbody></table>");
                break;
            case ReportTable table:
                RenderTable(html, table);
                break;
            case ReportFormula formula:
                // Formula/Substitution/Result проходят через FormulaMarkup: разрешены ровно
                // <sub>/<sup>, остальной текст экранируется посегментно (Inline).
                // Каждая строка формулы — отдельный <p>: блок печатается в PDF как единый
                // абзац с инлайн-индексами, а не рассыпается на строки-контейнеры.
                html.AppendLine("<section class=\"formula\">");
                html.Append("<p class=\"formula-ref\">").Append(E(formula.Reference)).AppendLine("</p>");
                html.Append("<p class=\"formula-expression\">").Append(Inline(formula.Formula)).AppendLine("</p>");
                html.Append("<p class=\"formula-substitution\">").Append(Inline(formula.Substitution)).AppendLine("</p>");
                html.Append("<p class=\"formula-result\">").Append(Inline(formula.Result)).AppendLine("</p>");
                html.AppendLine("</section>");
                break;
            case ReportCalculationStep step:
                html.AppendLine("<section class=\"formula calculation-step\">");
                html.Append("<h4 class=\"formula-title\">").Append(E(step.Title));
                if (!string.IsNullOrWhiteSpace(step.Reference))
                    html.Append(" <span class=\"formula-ref\">").Append(E(step.Reference)).Append("</span>");
                html.AppendLine("</h4>");
                html.Append("<p class=\"formula-expression\">").Append(RenderMath(step.Formula)).AppendLine("</p>");
                html.Append("<p class=\"formula-substitution\">").Append(RenderMath(step.Substitution)).AppendLine("</p>");
                html.Append("<p class=\"formula-result\">").Append(RenderMath(step.Result));
                if (!string.IsNullOrWhiteSpace(step.Unit))
                    html.Append(" ").Append(E(step.Unit));
                html.AppendLine("</p>");
                if (!string.IsNullOrWhiteSpace(step.Note))
                    html.Append("<p class=\"formula-note\">").Append(E(step.Note)).AppendLine("</p>");
                if (!string.IsNullOrWhiteSpace(step.StatusText))
                    html.Append("<p class=\"formula-status status-")
                        .Append(step.Status.ToString().ToLowerInvariant()).Append("\">")
                        .Append(E(step.StatusText)).AppendLine("</p>");
                html.AppendLine("</section>");
                break;
            case ReportImage image:
                html.AppendLine("<figure class=\"report-image\">");
                if (SvgSizing.LooksLikeSvg(image.Svg))
                {
                    var size = SvgSizing.ScaleToMaxWidth(SvgSizing.Resolve(image.Svg));
                    string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(image.Svg));
                    string alt = string.IsNullOrWhiteSpace(image.Name) ? "report.svg" : image.Name + ".svg";
                    html.Append("<img src=\"data:image/svg+xml;base64,").Append(encoded)
                        .Append("\" alt=\"").Append(E(alt)).Append("\" width=\"")
                        .Append(Number(Math.Max(1, Math.Round(size.Width)))).Append("\" height=\"")
                        .Append(Number(Math.Max(1, Math.Round(size.Height)))).AppendLine("\"/>");
                }
                else
                    html.Append("<pre>").Append(E(image.Svg)).AppendLine("</pre>");
                html.Append("<figcaption>").Append(E(image.Name)).AppendLine("</figcaption></figure>");
                break;
            case ReportWarning warning:
                html.Append("<aside class=\"warning\">").Append(E(warning.Text)).AppendLine("</aside>");
                break;
            case ReportPageBreak:
                html.AppendLine("<div class=\"page-break\"></div>");
                break;
        }
    }

    // Пересобирает inline-разметку формулы из проверенных сегментов: HTML больше не
    // доверяет строке провайдера целиком, каждый Plain-сегмент экранируется отдельно.
    static string Inline(string? value)
    {
        var html = new StringBuilder();
        foreach (var segment in FormulaMarkup.Parse(value))
        {
            switch (segment.Kind)
            {
                case FormulaSegmentKind.Subscript:
                    html.Append("<sub>").Append(E(segment.Text)).Append("</sub>"); break;
                case FormulaSegmentKind.Superscript:
                    html.Append("<sup>").Append(E(segment.Text)).Append("</sup>"); break;
                default:
                    html.Append(E(segment.Text)); break;
            }
        }
        return html.ToString();
    }

    static string RenderMath(ReportMathExpression expression)
        => expression.SourceKind switch
        {
            MathSourceKind.Latex => MathHtmlRenderer.Render(expression.ToMathNode()),
            MathSourceKind.InlineMarkup => Inline(expression.Source),
            _ => E(expression.FallbackText ?? expression.Source)
        };

    static string Number(double value)
        => value.ToString("G8", System.Globalization.CultureInfo.InvariantCulture);

    static void RenderTable(StringBuilder html, ReportTable table)
    {
        string cssClass = table.Headers.Count >= 6 ? "report-table compact" : "report-table";
        html.Append("<table class=\"").Append(cssClass).AppendLine("\"><thead><tr>");
        foreach (var header in table.Headers)
            html.Append("<th>").Append(E(header)).AppendLine("</th>");
        html.AppendLine("</tr></thead><tbody>");
        foreach (var row in table.Rows)
        {
            html.AppendLine("<tr>");
            foreach (var cell in row)
                html.Append("<td>").Append(E(cell)).AppendLine("</td>");
            html.AppendLine("</tr>");
        }
        html.AppendLine("</tbody></table>");
    }

    static string E(string? value) => WebUtility.HtmlEncode(value ?? "");

    const string MathCss = """
        :root { --ink:#172e42; --line:#d6e1e7; --muted:#455f72; --accent:#08786f; --soft:#f3f8fa; }
        .report { counter-reset:section; font-variant-numeric:tabular-nums; max-width:100%; }
        .report-header { border-top:5px solid var(--accent); padding-top:16px; }
        .report-header h1 { font-size:26px; font-weight:650; letter-spacing:-.02em; text-wrap:balance; }
        .report > h1 { font-size:19px; margin:30px 0 12px; padding-bottom:7px; border-bottom:1px solid var(--line); }
        .report > h1::before { counter-increment:section; content:counter(section,decimal-leading-zero); margin-right:12px; font-size:15px; color:var(--accent); }
        .report h2 { font-size:16px; }
        .report h1,.report h2,.report h3,thead { break-after:avoid; }
        th,td { border-width:0 0 1px; padding:7px 10px; }
        .report-table thead th { background:#173850; color:#fff; font-weight:600; }
        .report-table tbody tr:nth-child(even) { background:#f3f7fa; }
        .report-table.compact { font-size:12px; }
        .key-values tbody th { color:#405c6b; font-weight:500; }
        .report-header + .report-table td { background:#e9f4f3; font-weight:600; vertical-align:middle; }
        .report-header + .report-table td:nth-child(2) { font-size:22px; color:#133951; }
        .report-table:not(.compact) tr > :first-child { white-space:nowrap; }
        .calculation-step { padding:15px 18px; border-radius:0 5px 5px 0; margin:22px 0 8px; }
        .formula-title { font-size:16px; line-height:1.35; }
        .formula-title .formula-ref { display:block; float:none; margin:4px 0 12px; font-size:12px; font-weight:500; }
        .formula-expression,.formula-substitution { font-family:"Cambria Math",Georgia,serif; padding:6px 0; overflow-wrap:anywhere; }
        .formula-expression { font-size:18px; }
        .math-script { display:inline; }
        .math-script sub { vertical-align:sub; }
        .math-script sup { vertical-align:super; }
        .formula-substitution { font-size:15px; }
        .formula-result { margin:13px 0 5px; font-size:16px; }
        .calculation-step:has(.status-failed) { border-color:#af3329; background:#fff5f1; }
        .calculation-step:has(.status-failed) .formula-result { color:#a83226; }
        .calculation-step + .key-values { margin-top:0; font-size:13px; }
        .calculation-step + .key-values :is(th,td) { padding:4px 10px; }
        .report > h1 + p:last-child { padding:13px 16px; border-left:4px solid var(--accent); background:#e9f4f3; }
        @media print {
            @page { size:A4; margin:15mm; }
            .report { width:100%; padding:0; print-color-adjust:exact; }
            table { break-inside:auto; page-break-inside:auto; }
            table:not(:has(tbody > tr:nth-child(9))) { break-inside:avoid; }
            h1, h2, h3, thead { break-after:avoid; }
            tr { break-inside:avoid; }
            .formula-substitution { font-size:10pt; }
        }
        """;

    const string Css = """
        :root { color-scheme: light; --ink:#1f2937; --muted:#64748b; --line:#d9e1ea; --accent:#1769aa; --soft:#f5f8fb; }
        * { box-sizing:border-box; }
        body { margin:0; background:#e9eef4; color:var(--ink); font:14px/1.5 Segoe UI, Arial, sans-serif; }
        .report { width:210mm; min-height:297mm; margin:18px auto; padding:18mm 16mm; background:white; box-shadow:0 5px 24px #33415535; }
        .report-header { border-bottom:2px solid var(--accent); margin-bottom:24px; padding-bottom:12px; }
        h1,h2,h3,h4 { color:#16324f; line-height:1.2; margin:1.4em 0 .55em; }
        h1 { margin-top:0; font-size:25px; } h2 { font-size:20px; } h3 { font-size:16px; }
        .report-meta { color:var(--muted); font-size:12px; }
        p { margin:8px 0 12px; } table { width:100%; max-width:100%; table-layout:fixed; border-collapse:collapse; margin:12px 0 20px; page-break-inside:avoid; }
        th,td { border:1px solid var(--line); padding:7px 9px; text-align:left; vertical-align:top; overflow-wrap:anywhere; word-break:break-word; white-space:normal; }
        .report-table.compact { font-size:11px; } .key-values { table-layout:auto; }
        thead th { background:#eaf2f9; color:#16324f; } .key-values th { width:34%; background:var(--soft); }
        .formula { margin:13px 0; padding:11px 14px; border-left:4px solid var(--accent); background:var(--soft); page-break-inside:avoid; }
        .formula-ref { float:right; margin:0; color:var(--muted); font-weight:600; } .formula-title { margin:0 0 7px; font-size:14px; }
        .formula-expression { font:16px Georgia, serif; margin:0 0 7px; }
        .formula-expression sub, .formula-substitution sub, .formula-result sub,
        .formula-expression sup, .formula-substitution sup, .formula-result sup { font-size:.72em; }
        .formula-substitution { margin:0; color:#475569; } .formula-result { margin:4px 0 0; color:#075985; font-weight:700; }
        .formula-note { margin:5px 0 0; color:var(--muted); font-size:12px; } .formula-status { margin:5px 0 0; font-weight:600; }
        .status-failed, .status-error { color:#b42318; } .status-passed { color:#16704a; }
        .math-fraction { display:inline-flex; flex-direction:column; vertical-align:middle; text-align:center; line-height:1.05; margin:0 .15em; }
        .math-numerator { border-bottom:1px solid currentColor; padding:0 .18em .08em; } .math-denominator { padding:.08em .18em 0; }
        .math-radical { display:inline-flex; align-items:flex-start; } .math-radical > span { border-top:1px solid currentColor; padding-left:.08em; }
        .math-script { display:inline-flex; align-items:flex-start; } .math-script sub, .math-script sup { line-height:1; }
        .report-image { max-width:100%; margin:18px 0; text-align:center; page-break-inside:avoid; overflow:hidden; } .report-image img { display:block; max-width:100%; height:auto; max-height:115mm; margin:0 auto; }
        figcaption { color:var(--muted); font-size:12px; margin-top:4px; } .warning { padding:10px 12px; border:1px solid #f2c36b; background:#fff7df; color:#7c4a03; margin:12px 0; }
        .page-break { break-before:page; page-break-before:always; }
        @media print { body { background:white; } .report { margin:0; box-shadow:none; } @page { size:A4; margin:0; } }
        """;
}
