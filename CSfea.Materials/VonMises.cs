namespace CSfea.Materials;

/// <summary>Пластические деформации и накопленная эквивалентная деформация, включая реверсы.</summary>
public readonly record struct VonMisesState(Strain6 Plastic, double EquivalentPlasticStrain);

/// <summary>Ассоциированная пластичность Мизеса с линейным изотропным упрочнением.</summary>
public sealed class VonMises : IMaterial3D<VonMisesState>
{
    private readonly IsotropicElasticity elastic;
    private readonly double yieldStress, hardening, inverseModulus;

    /// <summary>Модули и предел текучести в МПа. H = dσт/dr по накопленной пластической деформации.</summary>
    public VonMises(double e, double nu, double yieldStress, double hardening)
    {
        elastic = new(e, nu);
        if (!(yieldStress > 0 && double.IsFinite(yieldStress)))
            throw new ArgumentOutOfRangeException(nameof(yieldStress));
        double modulus = 3 * elastic.G + hardening;
        if (!(hardening >= 0 && double.IsFinite(modulus) && double.IsFinite(1 / modulus)))
            throw new ArgumentOutOfRangeException(nameof(hardening));
        this.yieldStress = yieldStress;
        this.hardening = hardening;
        inverseModulus = 1 / modulus;
        Deviatoric = new DeviatoricPart(this);
    }

    /// <summary>Ненагруженная точка без пластической истории.</summary>
    public VonMisesState Initial => default;

    /// <summary>Модуль упругого объёмного отклика для проекции среднего давления.</summary>
    public double BulkModulus => elastic.K;

    /// <summary>Тот же возврат и история без среднего напряжения и объёмной касательной.
    /// Для элементов, самостоятельно вычисляющих давление.</summary>
    public IMaterial3D<VonMisesState> Deviatoric { get; }

    private sealed class DeviatoricPart(VonMises law) : IMaterial3D<VonMisesState>
    {
        public VonMisesState Initial => law.Initial;

        public MaterialTrial<VonMisesState> Evaluate(in Strain6 strain, in VonMisesState state,
            Span<double> tangent = default) => law.Return(strain, state, tangent, true);
    }

    /// <inheritdoc/>
    public MaterialTrial<VonMisesState> Evaluate(in Strain6 strain, in VonMisesState state, Span<double> tangent = default)
        => Return(strain, state, tangent, false);

    /// <summary>На границе текучести выбирает касательную по направлению приращения
    /// полной деформации. Напряжение и история те же, что у обычной пробы.</summary>
    public MaterialTrial<VonMisesState> EvaluateDirected(in Strain6 strain, in VonMisesState state,
        in Strain6 direction, Span<double> tangent)
        => direction.IsFinite ? Return(strain, state, tangent, false, direction) : new(Status.InvalidInput);

    private MaterialTrial<VonMisesState> Return(in Strain6 strain, in VonMisesState state, Span<double> tangent,
        bool deviatoric, Strain6 direction = default)
    {
        if (!tangent.IsEmpty && tangent.Length != 36) throw new ArgumentException(null, nameof(tangent));
        double r = state.EquivalentPlasticStrain;
        if (!strain.IsFinite || !state.Plastic.IsFinite || !(r >= 0 && double.IsFinite(r)))
            return new(Status.InvalidInput);

        // Вычисляем девиатор до прибавления давления, чтобы сохранить точность при большом K/G.
        var e = strain - state.Plastic;
        double p = deviatoric ? 0 : elastic.K * e.Trace, g = elastic.G;
        double xy = e.Xx - e.Yy, yz = e.Yy - e.Zz;
        double c = 2 * g / 3;
        var s = new Stress6(c * (2 * xy + yz), c * (yz - xy), -c * (xy + 2 * yz),
            g * e.Xy, g * e.Yz, g * e.Xz);
        double q = Math.Sqrt(1.5 * s.NormSquared);
        double limit = yieldStress + hardening * r;
        double f = q - limit;
        if (!double.IsFinite(p) || !double.IsFinite(f)) return new(Status.Overflow);
        // Повтор принятой точки на поверхности не должен накапливать округление.
        // В пределах 64 машинных эпсилон выбираем производную со стороны разгрузки.
        double tolerance = 64 * 2.220446049250313e-16 * limit;
        if (f <= tolerance)
        {
            if (!tangent.IsEmpty)
            {
                // На выходе наружу берём предел пластической матрицы при dr → 0+.
                double work = f >= -tolerance ? s.Work(direction) : 0;
                if (!double.IsFinite(work)) return new(Status.Overflow);
                bool loading = work > 0;
                if (!RadialTangent.Write(tangent, elastic, loading ? s.ScaleAndShift(1/q,0) : default,
                    1, loading ? inverseModulus : 0, deviatoric:deviatoric))
                    return new(Status.Overflow);
            }
            return new(Status.Success, Branch.Elastic, s.ScaleAndShift(1, p), state, f >= -tolerance);
        }

        // q > σт > 0. Конечный радиус берём из закона упрочнения без вычитания близких чисел.
        double dr = f * inverseModulus;
        double nextR = r + dr;
        double radius = yieldStress + hardening * nextR;
        if (!double.IsFinite(radius) || !double.IsFinite(nextR)) return new(Status.Overflow);
        double a = radius / q;
        var n = s.ScaleAndShift(1 / q, 0);
        double k = 1.5 * dr;
        var old = state.Plastic;
        var plastic = new Strain6(old.Xx + k * n.Xx, old.Yy + k * n.Yy, old.Zz + k * n.Zz,
            old.Xy + 2 * k * n.Xy, old.Yz + 2 * k * n.Yz, old.Xz + 2 * k * n.Xz);
        if (!plastic.IsFinite) return new(Status.Overflow);
        if (!tangent.IsEmpty && !RadialTangent.Write(tangent, elastic, n, a, inverseModulus, deviatoric:deviatoric))
            return new(Status.Overflow);
        return new(Status.Success, Branch.Smooth, s.ScaleAndShift(a, p), new(plastic, nextR));
    }
}
