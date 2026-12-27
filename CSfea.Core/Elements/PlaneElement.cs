using CSfea.Materials;

namespace CSfea.Core;

/// <summary>Интегрирование плоской деформации с независимым состоянием в каждой точке.</summary>
public abstract class PlaneElement
{
    private protected readonly double[] gradients, weights, flux;
    private protected double area;
    private readonly int width;

    private protected PlaneElement(int dofs, int points)
    {
        width = dofs;
        gradients = new double[dofs*points];
        weights = new double[points];
        flux = dofs == 8 ? new double[8] : [];
    }

    internal bool Redirect<T>(IRestartMaterial<T> material, ReadOnlySpan<T> states,
        ReadOnlySpan<double> direction, Span<bool> active) where T : unmanaged
    {
        bool changed = false;
        for (int q = 0; q < weights.Length; q++)
        {
            var g = gradients.AsSpan(width*q,width);
            double x = 0, y = 0, xy = 0;
            for (int i = 0; i < width; i += 2)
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
            || u.Length != width || force.Length != width || !k.IsEmpty && k.Length != width*width
            || accepted.Length != weights.Length || trial.Length != weights.Length || stress.Length != weights.Length) throw new ArgumentException();
        double bulk = 0, pressure = 0;
        if (projectVolume)
        {
            if (width != 8 || material is not VonMises mises || mises.Deviatoric is not IMaterial3D<T> dev)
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
        for (int q = 0; q < weights.Length; q++)
        {
            var g = gradients.AsSpan(width * q, width);
            double xx = 0, yy = 0, gamma = 0;
            for (int i = 0; i < width; i += 2)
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
            for (int i = 0; i < width; i += 2)
            {
                double x = w * g[i], y = w * g[i + 1];
                force[i] += x * s.Xx + y * s.Xy;
                force[i + 1] += y * s.Yy + x * s.Xy;
                if (k.IsEmpty) continue;
                double a = x * d[0] + y * d[6], b = x * d[1] + y * d[7], c = x * d[2] + y * d[8];
                double l = y * d[3] + x * d[6], m = y * d[4] + x * d[7], n = y * d[5] + x * d[8];
                for (int j = 0; j < width; j += 2)
                {
                    int h = width * i + j;
                    k[h] += a * g[j] + c * g[j + 1];
                    k[h + 1] += b * g[j + 1] + c * g[j];
                    k[h + width] += l * g[j] + n * g[j + 1];
                    k[h + width + 1] += m * g[j + 1] + n * g[j];
                }
            }
        }
        // Ранг один. Не формируем большие локальные K-члены, которые затем пришлось бы вычитать.
        if (projectVolume)
        {
            for (int i = 0; i < width; i++)
            {
                force[i] += pressure * flux[i];
                if (k.IsEmpty) continue;
                double a = bulk * (flux[i] / area);
                for (int j = 0; j < width; j++) k[8*i+j] += a * flux[j];
            }
        }
        failed = -1;
        return Status.Success;
    }
}
