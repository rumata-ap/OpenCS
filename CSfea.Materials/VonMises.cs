namespace CSfea.Materials;

/// <summary>Пластические деформации и накопленная эквивалентная деформация, включая реверсы.</summary>
public readonly record struct VonMisesState(Strain6 Plastic, double EquivalentPlasticStrain);

/// <summary>Ассоциированная пластичность Мизеса с линейным изотропным упрочнением.</summary>
public sealed class VonMises : IMaterial3D<VonMisesState>
{
    private const double RelativeBand = 64 * 2.220446049250313e-16;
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

    /// <summary>Принятая полная деформация нужна для восстановления девиатора при реверсе.</summary>
    public readonly record struct PathState(Strain6 Total, VonMisesState History);

    /// <summary>Путь с согласованием направления на поверхности. Один возврат за шаг.</summary>
    public IRestartMaterial<PathState> WithRestart() => new RestartLaw(this);

    private sealed class RestartLaw(VonMises law) : IRestartMaterial<PathState>
    {
        public PathState Initial => default;

        public MaterialTrial<PathState> Evaluate(in Strain6 strain, in PathState state,
            Span<double> tangent = default)
        {
            var r = law.Evaluate(strain,state.History,tangent);
            return r.Status == Status.Success
                ? new(r.Status,r.Branch,r.Stress,new(strain,r.State),r.OnTransition)
                : new(r.Status);
        }

        public bool Loading(in PathState state, in Strain6 direction)
        {
            var s = law.Deviator(state.Total-state.History.Plastic);
            double limit = law.yieldStress + law.hardening*state.History.EquivalentPlasticStrain;
            return Math.Abs(Math.Sqrt(1.5*s.NormSquared)-limit) <= RelativeBand*limit &&
                s.Work(direction) > 0;
        }

        public MaterialTrial<PathState> Restart(in PathState state, bool loading, Span<double> tangent)
        {
            var r = law.Return(state.Total,state.History,tangent,false,forceLoading:loading);
            if (r.Status != Status.Success) return new(r.Status);
            // Повтор базы не должен вызывать дополнительное пластическое течение.
            if (r.Branch != Branch.Elastic || (loading && !r.OnTransition)) return new(Status.NoTangent);
            return new(r.Status,r.Branch,r.Stress,state,r.OnTransition);
        }
    }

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

    private Stress6 Deviator(in Strain6 e)
    {
        double g = elastic.G;
        double xy = e.Xx - e.Yy, yz = e.Yy - e.Zz;
        double c = 2 * g / 3;
        return new Stress6(c * (2 * xy + yz), c * (yz - xy), -c * (xy + 2 * yz),
            g * e.Xy, g * e.Yz, g * e.Xz);
    }

    /// <summary>Первый положительный выход на поверхность вдоль луча полных деформаций
    /// при неизменной истории. Стартовый нуль пропускается. +∞ означает отсутствие
    /// разрешимого выхода (разгрузка в пределах полосы округления пропускается),
    /// NaN — недопустимую базу или арифметическую ошибку.</summary>
    public double FirstYield(in Strain6 strain, in VonMisesState state, in Strain6 direction)
    {
        double r = state.EquivalentPlasticStrain, limit = yieldStress + hardening*r;
        var s = Deviator(strain - state.Plastic);
        var d = Deviator(direction);
        double q = Math.Sqrt(1.5*s.NormSquared), speed = Math.Sqrt(1.5*d.NormSquared);
        double gap = limit-q, tol = RelativeBand * limit;
        if (!(r >= 0 && double.IsFinite(r) && double.IsFinite(gap) && gap >= -tol &&
              double.IsFinite(speed))) return double.NaN;
        if (speed == 0) return d == default ? double.PositiveInfinity : double.NaN;

        // В координате z = t·speed/limit имеем z² + 2bz − c = 0.
        // Нормируем до свёртки, при b>0 рационализуем разность.
        var v = d.ScaleAndShift(1/speed,0);
        var u = s.ScaleAndShift(1/limit,0);
        double b = 1.5*(u.Xx*v.Xx + u.Yy*v.Yy + u.Zz*v.Zz +
            2*(u.Xy*v.Xy + u.Yz*v.Yz + u.Xz*v.Xz));
        // Глубина разгрузки 1−√(1−b²) должна превышать полосу перехода.
        if (gap <= tol && b >= -Math.Sqrt(RelativeBand*(2-RelativeBand))) return double.PositiveInfinity;
        double c = gap <= tol ? 0 : gap/limit*(1+q/limit);
        double root = Math.Sqrt(b*b+c);
        return (b > 0 ? c/(root+b) : root-b)*limit/speed;
    }

    private MaterialTrial<VonMisesState> Return(in Strain6 strain, in VonMisesState state, Span<double> tangent,
        bool deviatoric, Strain6 direction = default, bool forceLoading = false)
    {
        if (!tangent.IsEmpty && tangent.Length != 36) throw new ArgumentException(null, nameof(tangent));
        double r = state.EquivalentPlasticStrain;
        if (!strain.IsFinite || !state.Plastic.IsFinite || !(r >= 0 && double.IsFinite(r)))
            return new(Status.InvalidInput);

        // Вычисляем девиатор до прибавления давления, чтобы сохранить точность при большом K/G.
        var e = strain - state.Plastic;
        double p = deviatoric ? 0 : elastic.K * e.Trace;
        var s = Deviator(e);
        double q = Math.Sqrt(1.5 * s.NormSquared);
        double limit = yieldStress + hardening * r;
        double f = q - limit;
        if (!double.IsFinite(p) || !double.IsFinite(f)) return new(Status.Overflow);
        // Повтор принятой точки на поверхности не должен накапливать округление.
        // В пределах 64 машинных эпсилон выбираем производную со стороны разгрузки.
        double tolerance = RelativeBand * limit;
        if (f <= tolerance)
        {
            if (!tangent.IsEmpty)
            {
                // На выходе наружу берём предел пластической матрицы при dr → 0+.
                double work = f >= -tolerance ? s.Work(direction) : 0;
                if (!double.IsFinite(work)) return new(Status.Overflow);
                bool loading = forceLoading && f >= -tolerance || work > 0;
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
