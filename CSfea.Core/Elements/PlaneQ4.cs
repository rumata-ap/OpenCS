using CSfea.Materials;

namespace CSfea.Core;

/// <summary>Четыре узла против часовой стрелки. Единичная толщина, малые деформации.</summary>
public sealed class PlaneQ4
{
    // В каждой точке 4 пары производных функций формы (для x и y меняются роли производных).
    private readonly double[] gradients = new double[32];
    private readonly double[] weights = new double[4];
    private readonly double[] flux = new double[8];
    private readonly double area;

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

    public PlaneQ4(ReadOnlySpan<(double X, double Y)> nodes)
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

    /// <summary>Проба из четырёх принятых состояний. При отказе все выходы недействительны.
    /// Для Мизеса допускается замена только объёмной энергии на энергию среднего следа.</summary>
    public Status Evaluate<T>(IMaterial3D<T> material, ReadOnlySpan<double> u, ReadOnlySpan<T> accepted,
        Span<T> trial, Span<Stress6> stress, Span<double> force, Span<double> k, out int failed,
        bool projectVolume = false) where T : unmanaged
        => Evaluate(material,u,accepted,trial,stress,force,k,out failed,projectVolume,default);

    internal bool Redirect<T>(IRestartMaterial<T> material, ReadOnlySpan<T> states,
        ReadOnlySpan<double> direction, Span<bool> active) where T : unmanaged
    {
        bool changed = false;
        for (int q = 0; q < 4; q++)
        {
            var g = gradients.AsSpan(8*q,8);
            double x = 0, y = 0, xy = 0;
            for (int i = 0; i < 8; i += 2)
            {
                x += g[i]*direction[i];
                y += g[i+1]*direction[i+1];
                xy += g[i+1]*direction[i]+g[i]*direction[i+1];
            }
            bool next = material.Loading(states[q],new(x,y,0,xy));
            changed |= next != active[q];
            active[q] = next;
        }
        return changed;
    }

    internal Status Evaluate<T>(IMaterial3D<T> material, ReadOnlySpan<double> u, ReadOnlySpan<T> accepted,
        Span<T> trial, Span<Stress6> stress, Span<double> force, Span<double> k, out int failed,
        bool projectVolume, ReadOnlySpan<bool> active) where T : unmanaged
    {
        if (accepted.Overlaps(trial) || u.Overlaps(force) || u.Overlaps(k) || force.Overlaps(k)
            || u.Length != 8 || force.Length != 8 || k.Length is not (0 or 64)
            || accepted.Length != 4 || trial.Length != 4 || stress.Length != 4) throw new ArgumentException();
        double bulk = 0, pressure = 0;
        if (projectVolume)
        {
            if (material is not VonMises mises || mises.Deviatoric is not IMaterial3D<T> dev)
                throw new NotSupportedException();
            material = dev;
            bulk = mises.BulkModulus;
            double volume = 0;
            for (int i = 0; i < 4; i++) volume += flux[i] * (u[i] - u[i+4]);
            pressure = bulk * (volume / area);
        }
        force.Clear();
        k.Clear();
        Span<double> d = stackalloc double[9];
        for (int q = 0; q < 4; q++)
        {
            var g = gradients.AsSpan(8 * q, 8);
            double xx = 0, yy = 0, gamma = 0;
            for (int i = 0; i < 8; i += 2)
            {
                xx += g[i] * u[i];
                yy += g[i + 1] * u[i + 1];
                gamma += g[i + 1] * u[i] + g[i] * u[i + 1];
            }
            var r = active.IsEmpty
                ? PlaneStrain.Evaluate(material, accepted[q], xx, yy, gamma, k.IsEmpty ? default : d)
                : PlaneStrain.Restart((IRestartMaterial<T>)material,accepted[q],active[q],d);
            if (r.Status != Status.Success) { failed = q; return r.Status; }
            trial[q] = r.State;
            var s = r.Stress;
            stress[q] = projectVolume
                ? new(s.Xx + pressure, s.Yy + pressure, s.Zz + pressure, s.Xy, s.Yz, s.Xz) : s;
            if (!stress[q].IsFinite) { failed = q; return Status.Overflow; }
            double w = weights[q];
            for (int i = 0; i < 8; i += 2)
            {
                double x = w * g[i], y = w * g[i + 1];
                force[i] += x * s.Xx + y * s.Xy;
                force[i + 1] += y * s.Yy + x * s.Xy;
                if (k.IsEmpty) continue;
                double a = x * d[0] + y * d[6], b = x * d[1] + y * d[7], c = x * d[2] + y * d[8];
                double l = y * d[3] + x * d[6], m = y * d[4] + x * d[7], n = y * d[5] + x * d[8];
                for (int j = 0; j < 8; j += 2)
                {
                    int h = 8 * i + j;
                    k[h] += a * g[j] + c * g[j + 1];
                    k[h + 1] += b * g[j + 1] + c * g[j];
                    k[h + 8] += l * g[j] + n * g[j + 1];
                    k[h + 9] += m * g[j + 1] + n * g[j];
                }
            }
        }
        // Ранг один. Не формируем большие локальные K-члены, которые затем пришлось бы вычитать.
        if (projectVolume)
        {
            for (int i = 0; i < 8; i++)
            {
                force[i] += pressure * flux[i];
                if (k.IsEmpty) continue;
                double a = bulk * (flux[i] / area);
                for (int j = 0; j < 8; j++) k[8*i+j] += a * flux[j];
            }
        }
        failed = -1;
        return Status.Success;
    }
}
