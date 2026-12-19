using System.Globalization;
using System.Net;
using System.Text;

namespace OpenCS.Reporting;

public sealed partial class BiaxialCurveReportProvider
{
    // Координаты со знаком, обход в порядке расчёта сохраняет возвратные участки.
    string Chart(Point?[] path, bool[] axes, double? bx, double? by, (string Name, Point P)[] marks)
    {
        bool stiffness = bx != null || by != null;
        int width = axes.Length == 1 ? 760 : 1040;
        int panel = width / axes.Length;
        const int top = 60, bottom = 350;
        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"420\" viewBox=\"0 0 {width} 420\">");
        svg.Append("<rect width=\"100%\" height=\"100%\" fill=\"white\"/><g font-family=\"Segoe UI,Arial,sans-serif\" font-size=\"16\" fill=\"#334155\">");
        static string S(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);
        static string Tick(double x) => Math.Abs(x) < 1e-10 ? "0" : x.ToString("G3", CultureInfo.InvariantCulture);
        void Text(double x, double y, string value, string anchor = "middle", int size = 16) =>
            svg.Append($"<text x=\"{S(x)}\" y=\"{S(y)}\" text-anchor=\"{anchor}\" font-size=\"{size}\">{WebUtility.HtmlEncode(value)}</text>");
        void Line(double x, double y, double u, double v, string color, int weight = 1) =>
            svg.Append($"<line x1=\"{S(x)}\" y1=\"{S(y)}\" x2=\"{S(u)}\" y2=\"{S(v)}\" stroke=\"{color}\" stroke-width=\"{weight}\"/>");

        for (int i = 0; i < axes.Length; i++)
        {
            bool x = axes[i];
            int left = panel*i+88, right = panel*(i+1)-38;
            string color = x ? "#12618a" : "#b44d21";
            string axis = x ? "x" : "y";
            double U(Point p) => stiffness ? (x ? p.X : p.Y) : 1000*(x ? p.Ky : p.Kz);
            double? V(Point p) => stiffness ? Ratio(p,path[0]!,x,(x ? bx : by)!.Value) : x ? p.X : p.Y;
            var data = path.OfType<Point>().Where(p => V(p) != null).ToArray();
            if (data.Length == 0) continue;
            double lo = Math.Min(0,data.Min(U)), hi = Math.Max(0,data.Max(U));
            double min = Math.Min(0,data.Min(p => V(p)!.Value)), max = Math.Max(0,data.Max(p => V(p)!.Value));
            if (lo == hi) hi = 1;
            if (min == max) max = 1;
            double X(double u) => left + (right-left)*(u-lo)/(hi-lo);
            double Y(double v) => bottom - (bottom-top)*(v-min)/(max-min);
            Text(left, 31, stiffness ? "β" + axis + " = |B / B₀|" : $"M{axis}, {Moment}", "start", 21);
            Text((left+right)/2, 407, stiffness ? $"M{axis}, {Moment}" : $"κ{(x ? "y" : "z")}, 10⁻³ {Curvature}", size:19);
            for (int j = 0; j <= 4; j++)
            {
                double u = lo + (hi-lo)*j/4, v = min + (max-min)*j/4;
                Line(X(u),top,X(u),bottom,"#dbe5ed");
                Line(left,Y(v),right,Y(v),"#dbe5ed");
                Text(X(u),bottom+25,Tick(u));
                Text(left-10,Y(v)+5,Tick(v),"end");
            }
            Line(left,Y(0),right,Y(0),"#8396a6");
            Line(X(0),top,X(0),bottom,"#8396a6");
            Point? previous = null;
            foreach (var p in path)
            {
                if (p == null || V(p) is not double v) { previous = null; continue; }
                double px = X(U(p)), py = Y(v);
                string ink = p.Flag ? "#929ca7" : color;
                if (previous != null)
                    Line(X(U(previous)),Y(V(previous)!.Value),px,py,previous.Flag ? "#929ca7" : ink,3);
                svg.Append($"<circle cx=\"{S(px)}\" cy=\"{S(py)}\" r=\"3.5\" fill=\"{ink}\"/>");
                previous = p;
            }
            var labels = new List<(double X,double Y)>();
            foreach (var (name,p) in marks)
            {
                if (!data.Contains(p)) continue;
                double px = X(U(p)), py = Y(V(p)!.Value);
                double tx = Math.Clamp(px+16,left+12,right-12), ty = Math.Clamp(py-21,top+9,bottom-12);
                while (labels.Any(q => Math.Abs(q.X-tx)<25 && Math.Abs(q.Y-ty)<25))
                    ty = ty + 26 > bottom-10 ? top+9 : ty+26;
                labels.Add((tx,ty));
                Line(px,py,tx,ty,"#526679");
                svg.Append($"<circle cx=\"{S(px)}\" cy=\"{S(py)}\" r=\"5\" fill=\"white\" stroke=\"{(p.Flag ? "#929ca7" : color)}\" stroke-width=\"3\"/>");
                svg.Append($"<circle cx=\"{S(tx)}\" cy=\"{S(ty)}\" r=\"11\" fill=\"#eef4f8\" stroke=\"#526679\"/>");
                Text(tx,ty+5,name[..1]);
            }
        }
        return svg.Append("</g></svg>").ToString();
    }
}
