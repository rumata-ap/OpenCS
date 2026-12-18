using System.Security;
using System.Text;
using CScore.ShellSimpl;
using static CScore.ShellSimplSolver;

namespace OpenCS.Reporting;

public abstract partial class ShellSimplReportProvider
{
    static StringBuilder Canvas(int h) => new StringBuilder()
        .Append($"<svg xmlns='http://www.w3.org/2000/svg' width='960' height='{h}' viewBox='0 0 960 {h}'>")
        .Append("<rect width='100%' height='100%' fill='#f3f7fa'/><g font-family='Arial' font-size='22' fill='#18354a'>");

    string Chart(double[] ratios, PlateShearResult? shear)
    {
        var values = ratios.Select((v,i) => (Label: Face(i), Value: v)).ToList();
        if (shear != null)
        {
            values.Add(("Q · (8.55)", shear.EtaStrip));
            values.Add(("Q · (8.60)", shear.EtaConcrete));
        }
        int h = 62 + values.Count*43;
        double scale = 575 / Math.Max(1.1, values.Max(v => v.Value >= Unbounded ? 0 : v.Value));
        var svg = Canvas(h);
        int y = 52;
        foreach (var (label, v) in values)
        {
            string color = v > 1 ? "#be462d" : "#097574";
            svg.Append($"<text x='25' y='{y+18}'>{SecurityElement.Escape(label)}</text>")
                .Append($"<rect x='200' y='{y}' width='575' height='21' rx='4' fill='#dee8ee'/>");
            if (v < Unbounded)
                svg.Append($"<rect x='200' y='{y}' width='{F(v*scale)}' height='21' rx='4' fill='{color}'/>");
            svg.Append($"<text x='930' text-anchor='end' y='{y+18}' fill='{color}' font-weight='bold'>{K(v)}</text>");
            y += 43;
        }
        string limit = F(200+scale);
        return svg.Append($"<path d='M{limit} 35V{h-16}' stroke='#18354a' stroke-width='2' stroke-dasharray='6 4'/>")
            .Append($"<text x='{limit}' text-anchor='middle' y='26'>η = 1</text></g></svg>").ToString();
    }

    string Scheme(WaSnapshot a)
    {
        var svg = Canvas(306);
        svg.Append("<rect x='80' y='60' width='205' height='205' fill='#dce7ee' stroke='#385974' stroke-width='2'/>");
        for (int j = 0; j < 6; j++)
            svg.Append($"<path d='M90 {80+j*33}h185' stroke='#087874' stroke-width='5'/><path d='M{100+j*33} 70v185' stroke='#366aa3' stroke-width='5'/>");
        svg.Append("<path d='M50 267V44l-7 12m7 -12 7 12M78 285H310l-12 -7m12 7 -12 7M363 255V44l-7 12m7 -12 7 12' fill='none' stroke='#18354a' stroke-width='3'/>")
            .Append("<text x='42' y='33'>Y</text><text x='316' y='293'>X</text><text x='348' y='33'>+Z</text>")
            .Append("<rect x='390' y='60' width='270' height='205' fill='#dce7ee' stroke='#385974' stroke-width='2'/>")
            .Append("<path d='M380 162H675' stroke='#738d9c' stroke-dasharray='8 5' stroke-width='2'/>")
            .Append($"<text x='400' y='40'>h = {F(a.H*1000)} {S("Mm")}</text>");
        for (int j = 0; j < 2; j++)
        {
            double cover = j == 0 ? a.CoverTop : a.CoverBot;
            double y = j == 0 ? 60+205*cover/a.H : 265-205*cover/a.H;
            if (a.Areas[j] > 0) svg.Append($"<path d='M400 {F(y)}h250' stroke='#087874' stroke-width='7'/>");
            if (a.Areas[j+2] > 0)
                for (int k = 0; k < 6; k++)
                    svg.Append($"<circle cx='{415+k*44}' cy='{F(y)}' r='8' fill='#366aa3' stroke='white' stroke-width='2'/>");
            int t = 51+j*137;
            svg.Append($"<text x='690' y='{t}' font-weight='bold'>{SecurityElement.Escape(S(j == 0 ? "Top" : "Bottom"))} · a = {F(cover*1000)}</text>")
                .Append($"<text x='690' y='{t+33}' fill='#087874'>X   {F(a.Areas[j]*1e4)} {S("Area")}</text>")
                .Append($"<text x='690' y='{t+66}' fill='#366aa3'>Y   {F(a.Areas[j+2]*1e4)} {S("Area")}</text>");
        }
        return svg.Append("</g></svg>").ToString();
    }
}
