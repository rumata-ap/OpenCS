using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;

namespace OpenCS.Reporting;

public sealed partial class FireReportProvider
{
    const string Teal = "#087E82", Rust = "#B6492E", Ink = "#183A55";
    readonly record struct Point(double X, double? Y, double? Linear = null);
    static string P(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    static StringBuilder Canvas() => new("<svg xmlns='http://www.w3.org/2000/svg' width='740' height='322' viewBox='0 0 740 322'><rect width='740' height='322' fill='#F5F8FB'/>");
    static void Label(StringBuilder svg, double x, double y, string text, string anchor = "middle", string color = Ink)
        => svg.Append($"<text x='{P(x)}' y='{P(y)}' font-family='Arial' font-size='15' text-anchor='{anchor}' fill='{color}'>{SecurityElement.Escape(text)}</text>");
    static void Line(StringBuilder svg, double x, double y, double u, double v, string color, double width = 1, bool dash = false)
        => svg.Append($"<line x1='{P(x)}' y1='{P(y)}' x2='{P(u)}' y2='{P(v)}' stroke='{color}' stroke-width='{P(width)}'" + (dash ? " stroke-dasharray='6 4'" : "") + "/>");
    static void Dot(StringBuilder svg, double x, double y, string color, double radius = 4)
        => svg.Append($"<circle cx='{P(x)}' cy='{P(y)}' r='{P(radius)}' fill='{color}' stroke='white'/>");

    string Plot(Point[] points, string axis, string unit, bool bars = false, double? crossing = null)
    {
        var svg = Canvas();
        bool profile = points.Any(p => p.Linear.HasValue);
        double xmax = Math.Max(0.000001, points.Max(p => p.X)) + (bars ? 1 : 0);
        var values = points.SelectMany(p => new[] { p.Y, p.Linear }).OfType<double>().Append(0).Append(1).ToArray();
        double ymin = values.Min(), ymax = values.Max() * 1.08;
        double X(double x) => 80 + 620 * x / xmax;
        double Y(double y) => 256 - 201 * (y - ymin) / (ymax - ymin);
        Label(svg, 28, 30, unit, "start");
        Label(svg, 384, 311, axis);
        for (int i = 0; i <= 4; i++)
        {
            double y = ymin + (ymax - ymin) * i / 4;
            Line(svg, 80, Y(y), 700, Y(y), "#CCD9E3");
            Label(svg, 72, Y(y) + 5, P(y), "end");
        }
        if (!bars)
            for (int i = 0; i <= 5; i++) Label(svg, X(xmax * i / 5), 279, P(xmax * i / 5));
        if (profile)
        {
            Label(svg, 220, 30, T("FireCurvature_ProfileActual"), "middle", Teal);
            Label(svg, 525, 30, T("FireCurvature_ProfileLinear"), "middle", Rust);
            Line(svg, 78, 25, 105, 25, Teal, 3);
            Line(svg, 389, 25, 416, 25, Rust, 3, true);
        }
        else
        {
            Label(svg, 690, 30, "λ = 1", "end", Rust);
            Line(svg, 585, 25, 630, 25, Rust, 2, true);
            if (crossing is double t)
            {
                Line(svg, X(t), 48, X(t), 256, Ink, 1.5, true);
                Label(svg, 320, 30, "R = " + F(t) + " " + Min);
            }
        }
        Point? previous = null;
        foreach (var p in points)
        {
            double x = X(p.X);
            if (p.Y is not double y) { previous = null; Label(svg, x, 48, "×", "middle", Rust); continue; }
            if (bars)
            {
                Line(svg, x, Y(0), x, Y(y), y < 1 ? Rust : Teal, Math.Min(36, 400 / xmax));
                if ((p.X - 1) % Math.Ceiling(points.Length / 12d) == 0) Label(svg, x, 279, F(p.X));
            }
            else
            {
                if (previous is Point q)
                {
                    Line(svg, X(q.X), Y(q.Y!.Value), x, Y(y), Teal, 3);
                    if (q.Linear is double a && p.Linear is double b) Line(svg, X(q.X), Y(a), x, Y(b), Rust, 2, true);
                }
                Dot(svg, x, Y(y), !profile && y < 1 ? Rust : Teal, points.Length > 50 ? 2 : 4);
                previous = p;
            }
        }
        if (!profile) Line(svg, 80, Y(1), 700, Y(1), Rust, 2, true);
        return svg.Append("</svg>").ToString();
    }

    string Map(JsonElement field)
    {
        var svg = Canvas();
        double[] Vector(string key) => Rows(field, key).Select(v => v.GetDouble()).ToArray();
        var x = Vector("x"); var y = Vector("y"); var t = Vector("temperature");
        Require(x.Length == y.Length && y.Length == t.Length && x.Concat(y).Concat(t).All(double.IsFinite));
        double w = x.Max() - x.Min(), h = y.Max() - y.Min(), cx = x.Min() + w / 2, cy = y.Min() + h / 2;
        Require(w > 0 && h > 0);
        double scale = Math.Min(420 / w, 244 / h), lo = t.Min(), hi = t.Max();
        double X(double v) => 292 + (v - cx) * scale;
        double Y(double v) => 146 - (v - cy) * scale;
        string[] palette = ["#224478", "#246BA0", "#3D98AF", "#74BDAA", "#B7D698", "#F5DA79", "#F7AA54", "#E57639", "#C73F2B", "#87263B"];
        foreach (var triangle in Rows(field, "triangles"))
        {
            var ids = triangle.EnumerateArray().Select(v => v.GetInt32()).ToArray();
            Require(ids.Length == 3 && ids.All(i => i >= 0 && i < x.Length));
            double mean = ids.Average(i => t[i]);
            string fill = palette[Math.Clamp((int)(10 * (mean - lo) / Math.Max(hi - lo, 1e-8)), 0, 9)];
            var pts = string.Join(" ", ids.Select(i => P(X(x[i])) + "," + P(Y(y[i]))));
            svg.Append($"<polygon points='{pts}' fill='{fill}' stroke='{fill}' stroke-width='0.5'/>");
        }
        foreach (var b in field.GetProperty("bars").EnumerateArray()) Dot(svg, X(N(b, "x")), Y(N(b, "y")), Ink, 5);
        Label(svg, 608, 24, "T, °C");
        for (int i = 0; i < 10; i++)
            svg.Append($"<rect x='596' y='{40 + 22 * i}' width='24' height='22' fill='{palette[hi == lo ? 0 : 9 - i]}'/>");
        for (int j = 0; j <= 4; j++) Label(svg, 632, 45 + 55 * j, P(hi - (hi - lo) * j / 4), "start");
        Line(svg, 38, 260, 38, 210, Ink, 2);
        Line(svg, 38, 260, 88, 260, Ink, 2);
        Label(svg, 38, 202, "+y"); Label(svg, 103, 265, "+x");
        Label(svg, 292, 302, P(w * 1000) + " × " + P(h * 1000) + " " + T("WaReportMm"));
        Dot(svg, 550, 297, Ink, 5);
        Label(svg, 564, 302, T("FireRCheck_GovRebar"), "start");
        return svg.Append("</svg>").ToString();
    }
}
