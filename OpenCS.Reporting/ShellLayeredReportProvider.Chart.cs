using CScore;
using System.Text;
using System.Security;

namespace OpenCS.Reporting;

public partial class ShellLayeredReportProvider
{
    string Profile(ShellSectionTrace t, bool stress)
    {
        const string ink="#18334b", grid="#cbd8e3", blue="#006d85", amber="#b44b25";
        var svg=new StringBuilder("<svg xmlns='http://www.w3.org/2000/svg' width='960' height='322' viewBox='0 0 960 322'>");
        void Text(double x,double y,string label,string color=ink,string anchor="middle")
            => svg.Append($"<text x='{F(x)}' y='{F(y)}' font-size='16' font-family='Arial' fill='{color}' text-anchor='{anchor}'>{SecurityElement.Escape(label)}</text>");
        void Line(double x,double y,double x2,double y2,string color,double w=1)
            => svg.Append($"<line x1='{F(x)}' y1='{F(y)}' x2='{F(x2)}' y2='{F(y2)}' stroke='{color}' stroke-width='{F(w)}'/>");
        double Y(double z) => 156-200*z/t.H;
        svg.Append("<rect width='960' height='322' fill='#f6f9fc' rx='12'/>");
        Text(120,30,$"z, {Mm}   ↑ +Z");
        Text(40,61,"+"+F(t.H*500));
        Text(40,161,"0");
        Text(40,261,F(-t.H*500));
        svg.Append("<rect x='82' y='56' width='152' height='200' fill='#dfe8ef' stroke='#6d889e'/>");
        if (t.Model=="layered" && t.Layers is >0 and <=50)
            for (int i=1;i<t.Layers;i++) Line(82,56+200.0*i/t.Layers,234,56+200.0*i/t.Layers,grid);
        Line(69,156,246,156,ink);
        foreach (var b in t.Bars)
        {
            if (b.Asx>0) Line(91,Y(b.Zsx),225,Y(b.Zsx),blue,4);
            if (b.Asy>0)
                for (int j=0;j<5;j++) svg.Append($"<circle cx='{102+28*j}' cy='{F(Y(b.Zsy))}' r='5' stroke='white' fill='{amber}'/>");
        }
        Line(86,287,125,287,blue,4);
        Text(139,292,"X",blue);
        svg.Append("<circle cx='180' cy='287' r='5' fill='#b44b25'/>");
        Text(199,292,"Y",amber);
        for (int i=0;i<3;i++)
        {
            int cx=366+230*i;
            string name=(stress ? new[]{"σx","σy","τxy"} : new[]{"εx","εy","γxy"})[i];
            Text(cx,30,name+", "+(stress?L("MPa"):"‰"));
            var v=stress ? new[]{t.SigX,t.SigY,t.TauXY}[i].Select(x=>x/1000).ToArray()
                : Enumerable.Range(0,41).Select(j=>(t.State[i]+t.State[i+3]*t.H*(j/40.0-0.5))*1000).ToArray();
            if (v.All(x=>Math.Abs(x)<0.0000005)) Array.Clear(v);
            double extent=Math.Max(1e-10,v.Max(x=>Math.Abs(x)));
            double X(double x) => cx+89*x/extent;
            for (int j=0;j<=4;j++) Line(cx-91,56+50*j,cx+91,56+50*j,grid);
            Line(cx,53,cx,259,ink);
            for (int j=0;j<v.Length;j++)
            {
                double y=256-5*j;
                Line(cx,y,X(v[j]),y,v[j]<0?"#efc8b7":"#b3dfe2",4);
                if (j>0) Line(X(v[j-1]),y+5,X(v[j]),y,v[j]<0?amber:blue,2.6);
            }
            Text(cx,49,F(v[^1]),v[^1]<0?amber:blue);
            Text(cx,277,F(v[0]),v[0]<0?amber:blue);
            Text(cx-98,306,F(-extent),amber,"start");
            Text(cx,306,"0");
            Text(cx+98,306,F(extent),blue,"end");
        }
        return svg.Append("</svg>").ToString();
    }
}
