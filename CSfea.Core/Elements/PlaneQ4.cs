using CSfea.Materials;

namespace CSfea.Core;

/// <summary>Четыре узла против часовой стрелки. Единичная толщина, малые деформации.</summary>
public sealed class PlaneQ4 : PlaneElement
{
    /// <summary>Интегралы функций формы по физическому элементу. det J аффинен.</summary>
    internal void NodalAreas(Span<double> result)
    {
        double dx = (weights[1]+weights[2]-weights[0]-weights[3]) / Math.Sqrt(3);
        double dy = (weights[2]+weights[3]-weights[0]-weights[1]) / Math.Sqrt(3);
        result[0] = (area-dx-dy)/4;
        result[1] = (area+dx-dy)/4;
        result[2] = (area+dx+dy)/4;
        result[3] = (area-dx+dy)/4;
    }

    public PlaneQ4(ReadOnlySpan<(double X, double Y)> nodes) : base(8,4)
    {
        if (nodes.Length != 4) throw new ArgumentException(nameof(nodes));
        Span<double> dx = stackalloc double[4], dy = stackalloc double[4];
        // det J билинеарного отображения аффинен. Проверяем также все углы.
        for (int q = 0; q < 8; q++)
        {
            double a = q < 4 ? 1 : 1 / Math.Sqrt(3);
            double xi = (q % 4 is 0 or 3) ? -a : a, eta = q % 4 < 2 ? -a : a;
            double xx = 0, xy = 0, yx = 0, yy = 0;
            for (int i = 0; i < 4; i++)
            {
                int s = i is 0 or 3 ? -1 : 1, t = i < 2 ? -1 : 1;
                dx[i] = s * (1 + t * eta) / 4;
                dy[i] = t * (1 + s * xi) / 4;
                double x = nodes[i].X - nodes[0].X, y = nodes[i].Y - nodes[0].Y;
                xx += dx[i] * x;
                xy += dy[i] * x;
                yx += dx[i] * y;
                yy += dy[i] * y;
            }
            double det = xx * yy - xy * yx;
            if (!(det > 0 && double.IsFinite(det))) throw new ArgumentException(nameof(nodes));
            if (q < 4) continue;
            weights[q - 4] = det;
            area += det;
            for (int i = 0; i < 4; i++)
            {
                int k = 8 * (q - 4) + 2 * i;
                gradients[k] = (yy * dx[i] - yx * dy[i]) / det;
                gradients[k + 1] = (xx * dy[i] - xy * dx[i]) / det;
            }
        }
        // Интеграл grad N по границе. Противоположные узлы имеют противоположные коэффициенты.
        for (int i = 0; i < 4; i++)
        {
            var next = nodes[(i+1)%4];
            var prev = nodes[(i+3)%4];
            flux[2*i] = (next.Y-prev.Y)/2;
            flux[2*i+1] = (prev.X-next.X)/2;
        }
        band = ElementBand.FromQuad(nodes[0], nodes[1], nodes[2], nodes[3], area);
    }

    /// <summary>Давление внутрь тела по ориентированному ребру (материал слева).</summary>
    public static void AddPressure((double X, double Y)[] nodes, int i, int j, double p, Span<double> f)
    {
        double x = (nodes[i].Y - nodes[j].Y) * p / 2, y = (nodes[j].X - nodes[i].X) * p / 2;
        f[2 * i] += x;
        f[2 * i + 1] += y;
        f[2 * j] += x;
        f[2 * j + 1] += y;
    }

    /// <summary>Проба из четырёх принятых состояний в порядке (−,−), (+,−), (+,+), (−,+) при единичной толщине
    /// и малых деформациях. При отказе все выходы недействительны.
    /// Для Мизеса допускается замена только объёмной энергии на энергию среднего следа.</summary>
    public Status Evaluate<T>(IMaterial3D<T> material, ReadOnlySpan<double> u, ReadOnlySpan<T> accepted,
        Span<T> trial, Span<Stress6> stress, Span<double> force, Span<double> k, out int failed,
        bool projectVolume = false) where T : unmanaged
        => base.Evaluate(material,u,accepted,trial,stress,force,k,out failed,projectVolume,default);

}
