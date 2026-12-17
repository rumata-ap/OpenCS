using System.Text;

namespace OpenCS.Reporting;

public sealed partial class SteelReportProvider
{
    /// <summary>Диаграмма по номерам сводки. Для всех страниц используется единая шкала.</summary>
    void AppendChart(ReportDocument doc, Check[] checks)
    {
        var rows = checks.Select((check, i) => (check, number: i + 1))
            .Where(x => x.check.Applicable && x.check.Ratio is >= 0 and < double.PositiveInfinity)
            .ToArray();
        if (rows.Length == 0) return;

        string title = S("Chart");
        doc.Add(new ReportHeading(2, title));
        double governing = rows.Max(x => x.check.Ratio!.Value);
        double max = Math.Max(1.15, governing);
        int Width(double ratio) => (int)Math.Round(ratio / max * 680);
        int limit = 82 + Width(1);
        foreach (var page in rows.Chunk(14))
        {
            int height = 66 + page.Length * 44;
            var svg = new StringBuilder();
            svg.Append($"<svg xmlns='http://www.w3.org/2000/svg' width='960' height='{height}' viewBox='0 0 960 {height}'>")
                .Append("<rect width='100%' height='100%' fill='white'/>")
                .Append("<g font-family='Arial' font-size='20' fill='#18354a'>")
                .Append("<text x='16' y='28'>№</text>")
                .Append($"<text x='{limit}' y='28' text-anchor='middle'>K = 1</text>");
            int y = 44;
            foreach (var (c, number) in page)
            {
                string color = c.Status == "Fail" ? "#b83227" : c.Ratio == governing ? "#164862" : "#097669";
                svg.Append($"<text x='16' y='{y + 21}'>{number}</text>")
                    .Append($"<rect x='82' y='{y}' width='680' height='28' fill='#e9eff4'/>")
                    .Append($"<rect x='82' y='{y}' width='{Width(c.Ratio!.Value)}' height='28' fill='{color}'/>")
                    .Append($"<text x='780' y='{y + 21}' fill='{color}'>{c.RatioText}</text>");
                y += 44;
            }
            svg.Append($"<line x1='{limit}' y1='34' x2='{limit}' y2='{y - 6}' stroke='#18354a' stroke-width='3' stroke-dasharray='6 4'/>")
                .Append("</g></svg>");
            doc.Add(new ReportImage($"{title} № {page[0].number}–{page[^1].number}", svg.ToString()));
        }
    }
}
