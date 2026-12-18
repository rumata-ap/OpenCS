using CScore;
using System.Security;
using static CScore.ShellSimplSolver;

namespace OpenCS.Reporting;

public abstract partial class ShellSimplReportProvider
{
    void AngleTable(ReportDocument doc, List<ShellSimplDirectionResult> dirs, List<Point> points, bool constraints)
    {
        int half = (dirs.Count+1)/2;
        string[] columns = ["α°", "η · "+Side(true), "η · "+Side(false)];
        string[] Row(int i)
        {
            if (i >= dirs.Count) return ["", "", ""];
            var v = dirs[i];
            return [F(v.Alpha_deg),
                constraints ? K(points[2*i].Ratio) : v.Top ? K(points[i].Ratio) : "—",
                constraints ? K(points[2*i+1].Ratio) : v.Top ? "—" : K(points[i].Ratio)];
        }
        doc.Add(new ReportHeading(2, C("Angles")))
            .Add(new ReportTable([.. columns, .. columns], Enumerable.Range(0, half)
                .Select(i => Row(i).Concat(Row(i+half)).ToArray()).ToArray()));
    }

    void DirectionTrace(ReportDocument doc, SolveResult d, Point t)
    {
        var p = d.Forces;
        var v = d.CapriDirs![t.Index];
        var f = d.CapriConstraints?[t.Index];
        string id = $"a{t.Index}-";
        double angle = t.Angle*Math.PI/180, c = Math.Cos(angle), s = Math.Sin(angle);
        doc.Add(new ReportParagraph($"c = cos α = {F(c)}    ·    s = sin α = {F(s)}    ·    2cs = {F(2*c*s)}"));
        void Project(string symbol, double x, double y, double xy, double value)
        {
            Step(doc, id+symbol, C("Projection")+" · "+symbol,
                $@"{symbol}_n={symbol}_x c^2+{symbol}_y s^2+2{symbol}_{{xy}}cs",
                $@"{B(x)}\cdot {F(c*c)}+{B(y)}\cdot {F(s*s)}+{B(xy)}\cdot {B(2*c*s)}",
                $"{symbol}n = {F(value)} {S(symbol)}");
        }
        Project("N", p.Nx, p.Ny, p.Nxy, v.N_n);
        Project("M", p.Mx, p.My, p.Mxy, v.M_n);
        bool sameMesh = d.Report?.Areas is { } mesh && mesh[0] == mesh[1] && mesh[2] == mesh[3];
        foreach (bool top in new[] { true, false })
        {
            int j = top ? 0 : 1;
            double area = 1e4*(f != null ? top ? f.AsNTop : f.AsNBot : top == v.Top ? v.Strip.As_t : v.Strip.As_c);
            if (d.Report is { } a && (top || !sameMesh))
                Step(doc, id+"area"+j, C("Provided")+" · "+(sameMesh ? Side(true)+" / "+Side(false) : Side(top)),
                    @"A_{s,n}=A_{s,x}c^2+A_{s,y}s^2",
                    $@"{F(1e4*a.Areas[j])}\cdot {F(c*c)}+{F(1e4*a.Areas[j+2])}\cdot {F(s*s)}",
                    $"As,n = {F(area)} {S("Area")}");
            if (f == null) continue;
            double demand = 1e4*(top ? f.RTop : f.RBot), k = top ? f.EtaTop : f.EtaBot;
            Step(doc, id+"ratio"+j, C("Demand")+" · "+Side(top),
                area <= 1e-8 ? @"r\le A_{s,n}" : @"\eta=r/A_{s,n}\le 1",
                area <= 1e-8 ? $"{F(demand)} {(k > 1 ? ">" : @"\le")} {F(area)}" : $@"\eta=\frac{{{F(demand)}}}{{{F(area)}}}",
                $"r = {F(demand)} {(k > 1 ? ">" : "≤")} {F(area)} {S("Area")}   ·   η = {K(k)}",
                pass: k <= 1);
        }
        if (f != null)
        {
            if (f.Design is { } design)
            {
                bool sls = d.CalcType == "sls";
                double limit = sls ? p.AcrcLimMm : 1;
                string symbol = sls ? "a_{crc}" : @"\eta";
                Step(doc, id+"ndm", C("Target"),
                    $@"{symbol}(A_{{s,t}},A_{{s,c}})\le {(sls ? "a_{crc,ult}" : "1")}",
                    $@"{symbol}({F(design.AsTension*1e4)}, {F(design.AsCompression*1e4)})={V(design.Value)}",
                    $"{Side(design.TensionTop)} · As,t = {F(design.AsTension*1e4)}   ·   As,c = {F(design.AsCompression*1e4)} {S("Area")}   ·   " +
                    $"{(sls ? "a_crc" : "η")} = {V(design.Value)} {(design.Value > limit ? ">" : "≤")} {F(limit)}{(sls ? " "+S("Mm") : "")}",
                    sls ? "8.2.6 (8.118)" : "8.1.30");
            }
            doc.Add(new ReportParagraph($"{C(f.Status.ToString())}   ·   η = max({K(f.EtaTop)}, {K(f.EtaBot)}) = {K(f.Eta)}"));
        }
    }

    string Envelope(List<Point> points, Point[] peaks, bool constraints)
    {
        var svg = Canvas(356);
        double ceiling = Math.Max(1.12, points.Where(p => p.Ratio < Unbounded).Select(p => p.Ratio*1.12).DefaultIfEmpty().Max());
        string X(double angle) => F(85 + angle*840/180);
        string Y(double k) => F(k >= Unbounded ? 46 : 295 - 246*k/ceiling);
        string Color(bool top) => top ? "#087874" : "#366aa3";
        string XY(Point p) => X(p.Angle)+","+Y(p.Ratio);
        for (int i = 0; i <= 180; i += 30)
            svg.Append($"<path d='M{X(i)} 48V295' stroke='#cad9df'/><text x='{X(i)}' y='330' text-anchor='middle'>{i}°</text>");
        svg.Append("<path d='M85 48V295H925' fill='none' stroke='#647e8e' stroke-width='2'/><text x='39' y='302'>0</text>")
            .Append($"<path d='M85 {Y(1)}H925' stroke='#be462d' stroke-width='3' stroke-dasharray='9 6'/><text x='14' y='{Y(1)}' fill='#be462d'>η = 1</text>");
        if (!constraints)
            svg.Append($"<polyline points='{string.Join(" ",points.Select(XY))}' fill='none' stroke='#89a2ad' stroke-width='3'/>");
        foreach (var peak in peaks)
        {
            var series = points.Where(p => p.Top == peak.Top);
            string color = Color(peak.Top);
            if (constraints)
                svg.Append($"<polyline points='{string.Join(" ",series.Select(XY))}' fill='none' stroke='{color}' stroke-width='3'/>");
            svg.Append($"<text x='{(peak.Top ? 85 : 510)}' y='29' fill='{color}' font-weight='bold'>{SecurityElement.Escape(Label(peak))} · η = {K(peak.Ratio)}</text>");
            foreach (var p in series)
            {
                string x = X(p.Angle), y = Y(p.Ratio);
                if (p == peak) svg.Append($"<circle cx='{x}' cy='{y}' r='12' fill='none' stroke='{color}' stroke-width='3'/>");
                if (p.Ratio >= Unbounded) svg.Append($"<path d='M{x} {y}l-9 13h18Z' fill='#be462d'/>");
                else svg.Append($"<circle cx='{x}' cy='{y}' r='5' fill='{color}'/>");
            }
        }
        return svg.Append("</g></svg>").ToString();
    }
}
