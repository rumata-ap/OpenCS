namespace CSfea.Materials;

/// <summary>Изотропная упругость и обратный оператор податливости.</summary>
public sealed class IsotropicElasticity
{
    public double K { get; }
    public double G { get; }

    public IsotropicElasticity(double e, double nu)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(e);
        if (!double.IsFinite(e)) throw new ArgumentOutOfRangeException(nameof(e));
        if (!(nu > -1 && nu < .5)) throw new ArgumentOutOfRangeException(nameof(nu));
        K = e / (3 * (1 - 2 * nu));
        G = e / (2 * (1 + nu));
        if (!(K > 0 && G > 0 && double.IsFinite(3 * K) && double.IsFinite(3 * G)))
            throw new ArgumentOutOfRangeException(nameof(e));
    }

    public Stress6 Stress(in Strain6 e)
    {
        double v = (K - 2 * G / 3) * e.Trace;
        return new(v + 2 * G * e.Xx, v + 2 * G * e.Yy, v + 2 * G * e.Zz, G * e.Xy, G * e.Yz, G * e.Xz);
    }

    public Strain6 Strain(in Stress6 s)
    {
        double p = s.P, v = p / (3 * K);
        return new(v + (s.Xx - p) / (2 * G), v + (s.Yy - p) / (2 * G), v + (s.Zz - p) / (2 * G),
            s.Xy / G, s.Yz / G, s.Xz / G);
    }
}
