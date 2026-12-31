namespace CSfea.Core;

/// <summary>Узлы по строкам y=0…1, в строке x=0…1−y. Единичный симплекс.</summary>
internal sealed class TriangleRule
{
    internal static readonly TriangleRule P2 = new(2);
    internal static readonly TriangleRule P4 = new(4);
    internal readonly int Degree;
    internal readonly (int A, int B, int C)[] Nodes;
    internal readonly (double X, double Y, double W)[] Points;
    private readonly (double X, double Y, double W)[] composite;

    internal (double X, double Y, double W)[] Quadrature(bool subdivide)
        => subdivide ? composite : Points;

    private TriangleRule(int p)
    {
        Degree = p;
        Nodes = (from j in Enumerable.Range(0,p+1)
                 from i in Enumerable.Range(0,p+1-j)
                 select (p-i-j,i,j)).ToArray();
        var points = new List<(double,double,double)>();
        void Orbit(double a, double b, double w)
        {
            double c = 1-a-b;
            points.Add((a,b,w/2));
            points.Add((b,c,w/2));
            points.Add((c,a,w/2));
        }
        if (p == 2) Orbit(1d/6,1d/6,1d/3);
        else
        {
            Orbit(.2492867451709104,.2492867451709104,.1167862757263794);
            Orbit(.06308901449150223,.06308901449150223,.05084490637020682);
            Orbit(.3103524510337844,.6365024991213986,.08285107561837358);
            Orbit(.6365024991213986,.3103524510337844,.08285107561837358);
        }
        Points = points.ToArray();
        // Четыре подобных треугольника. Центральный получен поворотом на π.
        composite = new (double,double,double)[4*Points.Length];
        int iPoint = 0;
        foreach (var (x,y,w) in Points)
        {
            composite[iPoint++] = (x/2,y/2,w/4);
            composite[iPoint++] = ((1+x)/2,y/2,w/4);
            composite[iPoint++] = (x/2,(1+y)/2,w/4);
            composite[iPoint++] = ((1-x)/2,(1-y)/2,w/4);
        }
    }

    // Производная произведения без деления на множитель, который может быть нулём.
    private (double N,double D) Factor(double t, int count)
    {
        double n = 1, d = 0;
        for (int i = 0; i < count; i++)
        {
            double f = Degree*t-i;
            d = (d*f+n*Degree)/(i+1);
            n *= f/(i+1);
        }
        return (n,d);
    }

    internal (double N,double X,double Y) Shape(int i, double x, double y)
    {
        var (a,b,c) = Nodes[i];
        var (u,du) = Factor(1-x-y,a);
        var (v,dv) = Factor(x,b);
        var (w,dw) = Factor(y,c);
        return (u*v*w,(u*dv-du*v)*w,(u*dw-du*w)*v);
    }
}
