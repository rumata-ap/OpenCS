using System.Security;
using System.Text;

namespace OpenCS.Reporting;

public sealed partial class RebarDesignReportProvider
{
    static StringBuilder Canvas(int h) => new StringBuilder()
        .Append($"<svg xmlns='http://www.w3.org/2000/svg' width='960' height='{h}' viewBox='0 0 960 {h}'>")
        .Append("<rect width='100%' height='100%' fill='#f5f8fa'/><g font-family='Arial' font-size='21' fill='#18354a'>");

    ReportImage? Section(Zone[] zones, Point[][]? contours, Point[][]? holes)
    {
        if (zones.Length == 0 || zones.Any(z => z.Positions?.Length != z.Count || z.Positions.Any(p => p == null)))
            return null;
        var hulls = contours?.Where(c => c is { Length: >= 3 } && c.All(p => p != null)).ToArray() ?? [];
        var points = zones.SelectMany(z => z.Positions!).Concat(hulls.SelectMany(c => c)).ToArray();
        double left = points.Min(p => p.X), right = points.Max(p => p.X);
        double bottom = points.Min(p => p.Y), top = points.Max(p => p.Y);
        double w = right-left, h = top-bottom;
        double scale = Math.Min(460 / Math.Max(.001,w), 320 / Math.Max(.001,h));
        string X(double x) => F(295 + (x-(right+left)/2)*scale);
        string Y(double y) => F(205 - (y-(top+bottom)/2)*scale);
        var svg = Canvas(Math.Max(430, 120 + 36*zones.Length));
        if (hulls.Length > 0)
        {
            foreach (var hull in hulls)
                svg.Append($"<polygon points='{string.Join(" ", hull.Select(p => $"{X(p.X)},{Y(p.Y)}"))}' fill='#dae6ed' stroke='#254963' stroke-width='2'/>");
            foreach (var hole in holes ?? [])
                if (hole is { Length: >= 3 } && hole.All(p => p != null))
                    svg.Append($"<polygon points='{string.Join(" ", hole.Select(p => $"{X(p.X)},{Y(p.Y)}"))}' fill='#f5f8fa' stroke='#254963' stroke-width='2'/>");
            svg.Append($"<text x='295' y='400' text-anchor='middle'>{F(w*1000)}</text>")
                .Append($"<text transform='translate(34 205) rotate(-90)' text-anchor='middle'>{F(h*1000)}</text>");
        }
        svg.Append("<path d='M552 85v-40l-5 8m5 -8 5 8m-5 32h40l-8 -5m8 5 -8 5' stroke='#254963' stroke-width='2' fill='none'/>")
            .Append("<text x='545' y='34'>y</text><text x='601' y='92'>x</text>");
        string[] colors = ["#086b68","#b75021","#29569a","#743f84","#977117"];
        int i = 0;
        foreach (var z in zones)
        {
            string color = colors[i % colors.Length];
            foreach (var p in z.Positions!)
                svg.Append($"<circle cx='{X(p.X)}' cy='{Y(p.Y)}' r='{F(Math.Clamp(z.DiameterMm*scale/2000,3,18))}' fill='{color}'/>");
            int y = 124 + i++ * 36;
            svg.Append($"<circle cx='626' cy='{y-7}' r='8' fill='{color}'/>")
                .Append($"<text x='646' y='{y}'>{SecurityElement.Escape(ZoneName(z))} {F(z.Row)}</text>")
                .Append($"<text x='942' y='{y}' text-anchor='end' font-weight='bold'>{z.Count}Ø{z.DiameterMm}</text>");
        }
        return new ReportImage(S(hulls.Length > 0 ? "Section" : "Positions"), svg.Append("</g></svg>").ToString());
    }

    ReportImage? Chart(Row[] rows)
    {
        var top = rows.Where(r => r.Utilization is >= 0 and < double.MaxValue)
            .OrderByDescending(r => r.Utilization).Take(10).ToArray();
        if (top.Length == 0) return null;
        double max = Math.Max(1.12, top[0].Utilization!.Value);
        int Width(double x) => (int)Math.Round(x/max*680);
        int limit = 94 + Width(1), height = 66 + top.Length * 40;
        var svg = Canvas(height);
        svg.Append($"<text x='22' y='30'>№</text><text x='{limit}' y='30' text-anchor='middle'>K = 1</text>");
        int y = 46;
        foreach (var row in top)
        {
            string color = row.Passed == false ? "#ae392f" : y == 46 ? "#184b70" : "#097669";
            svg.Append($"<text x='18' y='{y+20}'>{F(row.Index+1)}</text>")
                .Append($"<rect x='94' y='{y}' width='680' height='25' fill='#dfe8ee'/>")
                .Append($"<rect x='94' y='{y}' width='{Width(row.Utilization!.Value)}' height='25' fill='{color}'/>")
                .Append($"<text x='938' y='{y+20}' text-anchor='end'>{K(row.Utilization)}</text>");
            y += 40;
        }
        svg.Append($"<path d='M{limit} 36V{y}' stroke='#a63b34' stroke-dasharray='6 4' stroke-width='2'/></g></svg>");
        return new ReportImage(S("Chart"), svg.ToString());
    }
}
