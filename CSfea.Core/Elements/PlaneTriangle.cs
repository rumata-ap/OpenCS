using CSfea.Materials;

namespace CSfea.Core;

/// <summary>Изопараметрический T6 или T15. Узлы по рядам от ребра AB к C,
/// начиная с A вдоль AB. Вершины A,B,C против часовой стрелки.</summary>
public sealed class PlaneTriangle : PlaneElement
{
    private static TriangleRule Rule(int count) => count switch
    {
        6 => TriangleRule.P2, 15 => TriangleRule.P4, _ => throw new ArgumentException(nameof(count))
    };

    internal static int PointCount(int nodes, bool composite) => Rule(nodes).Quadrature(composite).Length;

    /// <summary>Создать изопараметрический треугольник T6 или T15.
    /// <paramref name="composite"/> задаёт составную квадратуру (12 или 48 независимых точек без добавления узлов:
    /// на каждую исходную точку идут три угловых образа A, B, C и центральный).
    /// <paramref name="bBar"/> — экспериментальная взвешенная проекция следа на P2 для T15
    /// в координатах эталонного треугольника; меняет <c>Total.Zz</c> материала (состояния с обычной T15 несовместимы)
    /// и требует отдельной проверки сходимости/устойчивости перед прикладным применением.</summary>
    public PlaneTriangle(ReadOnlySpan<(double X,double Y)> nodes, bool composite = false, bool bBar = false)
        : base(2*nodes.Length,PointCount(nodes.Length,composite))
    {
        var rule = Rule(nodes.Length);
        var points = rule.Quadrature(composite);
        CheckMapping(rule,nodes);
        for (int q = 0; q < weights.Length; q++)
        {
            var (x,y,w) = points[q];
            var (xx,xy,yx,yy) = Jacobian(rule,nodes,x,y);
            double det = xx*yy-xy*yx;
            if (!(det > 0 && double.IsFinite(det))) throw new ArgumentException(nameof(nodes));
            weights[q] = det*w;
            area += weights[q];
            for (int i = 0; i < nodes.Length; i++)
            {
                var (_,dx,dy) = rule.Shape(i,x,y);
                int k = 2*(nodes.Length*q+i);
                gradients[k] = (yy*dx-yx*dy)/det;
                gradients[k+1] = (xx*dy-xy*dx)/det;
            }
        }
        band = ElementBand.FromTriangle(nodes[0], nodes[rule.Degree], nodes[^1], area, 1.0 / rule.Degree);
        if (bBar)
        {
            if (nodes.Length != 15) throw new NotSupportedException();
            volumeCorrection = ProjectTrace(points);
        }
    }

    // Взвешенная ортогонализация базиса P2 на эталонном треугольнике.
    // Возвращает (Π div − div)/3 для каждой степени свободы и точки.
    private double[] ProjectTrace((double X,double Y,double W)[] points)
    {
        int n = points.Length;
        var basis = new double[6,n];
        var result = new double[gradients.Length];
        for (int i = 0; i < 6; i++)
        {
            for (int q = 0; q < n; q++)
                basis[i,q] = TriangleRule.P2.Shape(i,points[q].X,points[q].Y).N;
            for (int j = 0; j < i; j++)
            {
                double dot = 0;
                for (int q = 0; q < n; q++) dot += weights[q]*basis[i,q]*basis[j,q];
                for (int q = 0; q < n; q++) basis[i,q] -= dot*basis[j,q];
            }
            double norm = 0;
            for (int q = 0; q < n; q++) norm += weights[q]*basis[i,q]*basis[i,q];
            norm = Math.Sqrt(norm);
            for (int q = 0; q < n; q++) basis[i,q] /= norm;
            for (int j = 0; j < 30; j++)
            {
                double dot = 0;
                for (int q = 0; q < n; q++) dot += weights[q]*basis[i,q]*gradients[30*q+j];
                for (int q = 0; q < n; q++) result[30*q+j] += dot*basis[i,q];
            }
        }
        for (int i = 0; i < result.Length; i++) result[i] = (result[i]-gradients[i])/3;
        return result;
    }

    private static (double Xx,double Xy,double Yx,double Yy) Jacobian(TriangleRule rule,
        ReadOnlySpan<(double X,double Y)> nodes, double x, double y)
    {
        double xx = 0, xy = 0, yx = 0, yy = 0;
        for (int i = 1; i < nodes.Length; i++)
        {
            var (_,dx,dy) = rule.Shape(i,x,y);
            double a = nodes[i].X-nodes[0].X, b = nodes[i].Y-nodes[0].Y;
            xx += a*dx;
            xy += a*dy;
            yx += b*dx;
            yy += b*dy;
        }
        return (xx,xy,yx,yy);
    }

    // Столбцы J лежат в выпуклых оболочках своих коэффициентов Бернштейна.
    // Достаточное условие на всей области. Сильно изогнутый элемент может быть отвергнут.
    private static void CheckMapping(TriangleRule rule, ReadOnlySpan<(double X,double Y)> nodes)
    {
        int d = rule.Degree-1, n = d == 1 ? 3 : 10;
        Span<double> coefficients = stackalloc double[4*n];
        int k = 0;
        for (int j = 0; j <= d; j++)
        for (int i = 0; i <= d-j; i++)
        {
            var (a,b,c,e) = Jacobian(rule,nodes,(double)i/d,(double)j/d);
            coefficients[k] = a;
            coefficients[n+k] = b;
            coefficients[2*n+k] = c;
            coefficients[3*n+k++] = e;
        }
        if (d == 3)
            for (int i = 0; i < 4; i++)
            {
                var z = coefficients.Slice(10*i,10);
                Edge(z,0,1,2,3);
                Edge(z,0,4,7,9);
                Edge(z,3,6,8,9);
                z[5] = (27*z[5]-z[0]-z[3]-z[9]-3*(z[1]+z[2]+z[4]+z[6]+z[7]+z[8]))/6;
            }
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
        {
            double det = coefficients[i]*coefficients[3*n+j]-coefficients[2*n+i]*coefficients[n+j];
            if (!(det > 0 && double.IsFinite(det))) throw new ArgumentException(nameof(nodes));
        }

        static void Edge(Span<double> z, int a, int b, int c, int e)
        {
            double u = 27*z[b]-8*z[a]-z[e], v = 27*z[c]-z[a]-8*z[e];
            z[b] = (2*u-v)/18;
            z[c] = (2*v-u)/18;
        }
    }

    /// <summary>Проба из принятых состояний точек интегрирования (3 или 12; при <c>composite:true</c> — 12 или 48).
    /// При отказе выходы недействительны.</summary>
    public Status Evaluate<T>(IMaterial3D<T> material, ReadOnlySpan<double> u, ReadOnlySpan<T> accepted,
        Span<T> trial, Span<Stress6> stress, Span<double> force, Span<double> k, out int failed) where T : unmanaged
        => base.Evaluate(material,u,accepted,trial,stress,force,k,out failed,false,default);

    /// <summary>Постоянное давление внутрь тела. Узлы по ходу ребра, материал слева.</summary>
    public static void AddPressure((double X,double Y)[] nodes, ReadOnlySpan<int> edge, double p, Span<double> f)
    {
        var rule = Rule(edge.Length switch { 3 => 6, 5 => 15, _ => throw new ArgumentException(nameof(edge)) });
        // Степень Nᵢ x′ ≤ 7. Четыре точки Гаусса на [0,1].
        ReadOnlySpan<double> t = [.06943184420297371,.33000947820757187,.6699905217924281,.9305681557970262];
        for (int q = 0; q < 4; q++)
        {
            double dx = 0, dy = 0;
            for (int i = 1; i < edge.Length; i++)
            {
                double d = rule.Shape(i,t[q],0).X;
                dx += d*(nodes[edge[i]].X-nodes[edge[0]].X);
                dy += d*(nodes[edge[i]].Y-nodes[edge[0]].Y);
            }
            double w = p*(q is 0 or 3 ? .17392742256872693 : .32607257743127307);
            for (int i = 0; i < edge.Length; i++)
            {
                double a = w*rule.Shape(i,t[q],0).N;
                f[2*edge[i]] -= a*dy;
                f[2*edge[i]+1] += a*dx;
            }
        }
    }
}
