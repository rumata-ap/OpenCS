namespace CSfea.Materials;

/// <summary>Норма приращения пластической деформации только для (44), (48).</summary>
public enum Cdpm2DamageNorm
{
    /// <summary>Тензорная норма, инвариантная относительно поворота.</summary>
    Tensor,
    /// <summary>Для сверки с OOFEM 7e2b8bbe. Норма шести компонент с инженерными сдвигами зависит от осей.</summary>
    OofemEngineering
}

/// <summary>Максимум эквивалентной деформации, две истории смягчения и повреждение.</summary>
public readonly record struct Cdpm2Softening(double K, double K1, double K2, double Omega)
{
    internal bool Valid => K >= 0 && K1 >= 0 && K2 >= 0 && double.IsFinite(K + K1 + K2)
        && Omega is >= 0 and <= 1;
}

/// <summary>Принятая история точки, включая текущие значения (43), (47) до взятия максимума.</summary>
public readonly record struct Cdpm2DamageState(Cdpm2State Plasticity, double Equivalent, double EquivalentC,
    Cdpm2Softening Tension, Cdpm2Softening Compression, double Alpha = 0);

/// <summary>Отклик точки с двумя повреждениями. При отказе возвращается исходная история.</summary>
public readonly record struct Cdpm2DamageResult(Status Status, Cdpm2DamageState State,
    Stress6 Effective = default, Stress6 Nominal = default);

/// <summary>CDPM2, Grassl и др. (2013), §2.3. Один шаг без скоростных эффектов.
/// При смене знака нагружения задавать отдельную точку разгрузки до нуля.</summary>
public sealed class Cdpm2Damage
{
    private readonly Cdpm2Plasticity model;
    private readonly double ef, efc, ductility, shearWeight;

    /// <summary>Предельное раскрытие wf и заданная длина полосы h в одинаковых единицах.
    /// Порог сжатия efc задаётся деформацией. Излом при 0.15 wf и 0.3 ft.</summary>
    public Cdpm2Damage(Cdpm2Plasticity model, double wf, double h, double efc, double aSoft = 15,
        Cdpm2DamageNorm norm = Cdpm2DamageNorm.Tensor)
    {
        ArgumentNullException.ThrowIfNull(model);
        shearWeight = norm switch
        {
            Cdpm2DamageNorm.Tensor => .5,
            Cdpm2DamageNorm.OofemEngineering => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(norm))
        };
        if (!(h > 0 && double.IsFinite(h))) throw new ArgumentOutOfRangeException(nameof(h));
        ef = wf / h;
        if (!(ef > 0 && double.IsFinite(ef))) throw new ArgumentOutOfRangeException(nameof(wf));
        if (!(efc > 0 && double.IsFinite(efc))) throw new ArgumentOutOfRangeException(nameof(efc));
        if (!(aSoft >= 1 && double.IsFinite(aSoft))) throw new ArgumentOutOfRangeException(nameof(aSoft));
        (this.model, this.efc, ductility) = (model, efc, aSoft);
    }

    /// <summary>Положительная часть (1) и доля сжатия (46). Вращения Якоби
    /// не требуют деления на разность кратных главных напряжений.</summary>
    public static (Stress6 Positive, double Alpha) Split(Stress6 s)
        => Split(s, stackalloc double[9], stackalloc double[9]);

    private static (Stress6 Positive, double Alpha) Split(Stress6 s, Span<double> a, Span<double> v)
    {
        ReadOnlySpan<double> initial = [s.Xx, s.Xy, s.Xz, s.Xy, s.Yy, s.Yz, s.Xz, s.Yz, s.Zz];
        initial.CopyTo(a);
        v.Clear();
        v[0] = v[4] = v[8] = 1;
        double norm = Math.Sqrt(s.NormSquared);
        if (norm == 0) return default;
        for (int sweep = 0; sweep < 12; sweep++)
        {
            bool done = true;
            for (int i = 0; i < 2; i++)
                for (int j = i + 1; j < 3; j++)
                {
                    double b = a[3 * i + j];
                    if (Math.Abs(b) <= 2e-16 * norm) continue;
                    done = false;
                    double z = (a[4 * j] - a[4 * i]) / (2 * b);
                    double t = Math.CopySign(1 / (Math.Abs(z) + Math.Sqrt(1 + z * z)), z);
                    double c = 1 / Math.Sqrt(1 + t * t), r = t * c;
                    a[4 * i] -= t * b;
                    a[4 * j] += t * b;
                    a[3 * i + j] = a[3 * j + i] = 0;
                    int k = 3 - i - j;
                    double x = a[3 * k + i], y = a[3 * k + j];
                    a[3 * k + i] = a[3 * i + k] = c * x - r * y;
                    a[3 * k + j] = a[3 * j + k] = r * x + c * y;
                    for (int m = 0; m < 9; m += 3)
                    {
                        x = v[m + i];
                        y = v[m + j];
                        v[m + i] = c * x - r * y;
                        v[m + j] = r * x + c * y;
                    }
                }
            if (done) break;
        }
        if (a[0] >= 0 && a[4] >= 0 && a[8] >= 0) return (s, 0);
        if (a[0] <= 0 && a[4] <= 0 && a[8] <= 0) return (default, 1);
        double negative = 0;
        Stress6 p = default;
        for (int i = 0; i < 3; i++)
        {
            double l = a[4 * i];
            if (l <= 0) { negative += l * l; continue; }
            double x = v[i], y = v[i + 3], z = v[i + 6];
            p = new(p.Xx + l * x * x, p.Yy + l * y * y, p.Zz + l * z * z, p.Xy + l * x * y, p.Yz + l * y * z, p.Xz + l * x * z);
        }
        return (p, Math.Min(1, negative / s.NormSquared));
    }

    private Cdpm2Softening Advance(Cdpm2Softening old, double eq, double dp, double invXs, bool tension, double efVal)
    {
        if (eq <= old.K) return old;
        double e0 = model.PeakStrain;
        double k2 = old.K2 + (eq - old.K) * invXs;
        if (eq <= e0) return old with { K = eq, K2 = k2 };
        // Отсекаем допиковую долю шага отдельно для каждого порога.
        double k1 = old.K1 + dp * ((eq - Math.Max(old.K, e0)) / (eq - old.K));
        // (51–55) в долях ft. Остаток выпуклый, на концах знаки + и −
        // (либо 0 при полном раскрытии). Ищем первый переход через нуль.
        double lo = 0, hi = 1;
        for (int i = 0; i < 54; i++)
        {
            double w = (lo + hi) / 2;
            double inelastic = k1 + w * k2;
            double u = inelastic / efVal;
            double strength = !tension ? Math.Exp(-inelastic / efc)
                : u <= .15 ? 1 - .7 * u / .15 : .3 * Math.Max(0, 1 - u) / .85;
            if ((1 - w) * eq > e0 * strength) lo = w;
            else hi = w;
        }
        return new(eq, k1, k2, Math.Max(old.Omega, hi));
    }


    // Разделённые разности функции max(λ,0) в главных осях.
    // При совпадающих знаках разность собственных значений не нужна.
    private static Stress6 PositiveDerivative(Stress6 ds, ReadOnlySpan<double> a, ReadOnlySpan<double> v)
    {
        if (a[0] > 0 && a[4] > 0 && a[8] > 0) return ds;
        if (a[0] <= 0 && a[4] <= 0 && a[8] <= 0) return default;
        Span<double> m = stackalloc double[9];
        m.Clear();
        for (int i = 0; i < 3; i++)
        {
            double x = v[i], y = v[i + 3], z = v[i + 6], l = a[4 * i];
            double u = ds.Xx * x + ds.Xy * y + ds.Xz * z, w = ds.Xy * x + ds.Yy * y + ds.Yz * z, t = ds.Xz * x + ds.Yz * y + ds.Zz * z;
            for (int j = 0; j < 3; j++)
            {
                double r = a[4 * j];
                if (l <= 0 && r <= 0) continue;
                double b = u * v[j] + w * v[j + 3] + t * v[j + 6];
                if (l < 0 || r < 0) b *= (Math.Max(l, 0) - Math.Max(r, 0)) / (l - r);
                for (int k = 0; k < 9; k += 3)
                {
                    m[k] += v[k + i] * b * v[j];
                    m[k + 1] += v[k + i] * b * v[j + 3];
                    m[k + 2] += v[k + i] * b * v[j + 6];
                }
            }
        }
        return new(m[0], m[4], m[8], m[1], m[5], m[2]);
    }

    // Неявная производная (1−ω)κ = ε₀ S(κ₁+ωκ₂) на активном участке.
    private double OmegaDerivative(Cdpm2Softening old, Cdpm2Softening next, double de,
        double increment, double derivative, double invXs, double dinv, bool tension, double efVal, double dLogH = 0)
    {
        double omega = next.Omega;
        if (omega <= old.Omega || omega == 1) return 0;
        double delta = next.K - old.K, cut = Math.Max(0, model.PeakStrain - old.K);
        double dk1 = derivative * (1 - cut / delta) + increment * cut * de / (delta * delta);
        double dk2 = de * invXs + delta * dinv;
        double opening = next.K1 + omega * next.K2;
        double slope = model.PeakStrain * (!tension ? -Math.Exp(-opening / efc) / efc
            : opening <= .15 * efVal ? -.7 / (.15 * efVal) : -.3 / (.85 * efVal));
        return ((1 - omega) * de - slope * (dk1 + omega * dk2 + opening * dLogH)) / (next.K + slope * next.K2);
    }

    /// <summary>Проба по полной деформации. Касательная номинального напряжения в МПа,
    /// 36 значений по строкам xx, yy, zz, xy, yz, xz, сдвиги деформаций инженерные.
    /// На нуле выбрана сторона сжатия, при равенстве максимуму — разгрузка.
    /// При отказе история и буфер сохраняются.</summary>
    public Cdpm2DamageResult Evaluate(Strain6 strain, Cdpm2DamageState state, Span<double> tangent = default)
        => EvaluateWithEf(strain, state, ef, tangent, default);

    /// <summary>Проба с учётом изменения длины полосы. Компоненты dLogH равны
    /// (∂h/∂εⱼ)/h для текущей длины конструктора, сдвиги инженерные.
    /// При зафиксированной нормали использовать обычную перегрузку.</summary>
    public Cdpm2DamageResult Evaluate(Strain6 strain, Cdpm2DamageState state, Span<double> tangent, Strain6 dLogH)
        => EvaluateWithEf(strain, state, ef, tangent, dLogH);

    internal Cdpm2DamageResult EvaluateWithEf(Strain6 strain, Cdpm2DamageState state, double efVal,
        Span<double> tangent, Strain6 dLogH)
    {
        if (!(efVal > 0 && double.IsFinite(efVal))) return new(Status.InvalidInput, state);
        if (!tangent.IsEmpty && tangent.Length != 36) throw new ArgumentException(nameof(tangent));
        if (!state.Tension.Valid || !state.Compression.Valid || !(state.Alpha is >= 0 and <= 1) ||
            !(state.Equivalent >= 0 && state.Equivalent <= state.Tension.K &&
              double.IsFinite(state.EquivalentC) && state.EquivalentC <= state.Compression.K))
            return new(Status.InvalidInput, state);
        Span<Cdpm2Derivative> columns = stackalloc Cdpm2Derivative[tangent.IsEmpty ? 0 : 6];
        var x = tangent.IsEmpty ? model.Evaluate(strain, state.Plasticity) : model.Evaluate(strain, state.Plasticity, columns);
        if (x.Status != Status.Success) return new(x.Status, state);
        var s = x.Effective;
        Span<double> a = stackalloc double[9], v = stackalloc double[9];
        var (p, alpha) = Split(s, a, v);
        // При пропорциональной разгрузке до нуля (46) имеет предел со стороны
        // предыдущего шага. Иначе повторное сжатие удвоило бы историю (47).
        if (s == default) alpha = state.Alpha;
        double eq = model.EquivalentStrain(s);
        double eqC = state.EquivalentC + alpha * (eq - state.Equivalent);
        var d = x.State.Plastic - state.Plasticity.Plastic;
        double dp = Math.Sqrt(d.Xx * d.Xx + d.Yy * d.Yy + d.Zz * d.Zz
            + shearWeight * (d.Xy * d.Xy + d.Yz * d.Yz + d.Xz * d.Xz));
        // Сразу вычисляем ρ xs для (50), (56–57), без деления на ρ на оси.
        double rho = Math.Sqrt(s.Deviator.NormSquared);
        double den = rho + Math.Sqrt(6) * (ductility - 1) * Math.Max(0, -s.P);
        double invXs = den == 0 ? 1 : rho / den;
        double betaOverXs = alpha == 0 || den == 0 ? 0 :
            model.TensileStrength * model.Hardening(x.State.Kp).Qh2 / den *
            Math.Sqrt((2.0 / 3) / (1 + 2 * model.Dilation * model.Dilation));
        var t = Advance(state.Tension, eq, dp * invXs, invXs, true, efVal);
        var c = Advance(state.Compression, eqC, dp * alpha * betaOverXs, invXs, false, efVal);
        double Component(int i) => (1 - t.Omega) * p[i] + (1 - c.Omega) * (s[i] - p[i]);
        Stress6 nominal = new(Component(0), Component(1), Component(2), Component(3), Component(4), Component(5));
        if (!nominal.IsFinite || !t.Valid || !c.Valid || !double.IsFinite(eq + eqC))
            return new(Status.Overflow, state);
        if (!tangent.IsEmpty)
        {
            Span<double> matrix = stackalloc double[36];
            double h = model.Hardening(x.State.Kp).Qh2;
            for (int j = 0; j < 6; j++)
            {
                var ds = columns[j].Effective;
                var positive = PositiveDerivative(ds, a, v);
                double da = alpha == 0 || alpha == 1 ? 0 :
                    2 * ((1 - alpha) * Cdpm2Plasticity.Dot(s, ds) - Cdpm2Plasticity.Dot(p, ds)) / s.NormSquared;
                double drho = rho == 0 ? 0 : Cdpm2Plasticity.Dot(s.Deviator, ds.Deviator) / rho;
                double de = model.EquivalentDerivative(s, ds, eq, rho, drho);
                double dec = alpha * de + da * (eq - state.Equivalent);
                var dd = columns[j].Plastic;
                double ddp = dp == 0 ? 0 : (d.Xx * dd.Xx + d.Yy * dd.Yy + d.Zz * dd.Zz
                    + shearWeight * (d.Xy * dd.Xy + d.Yz * dd.Yz + d.Xz * dd.Xz)) / dp;
                double dden = drho - (s.P < 0 ? Math.Sqrt(6) * (ductility - 1) * ds.P : 0);
                double dinv = den == 0 ? 0 : (drho - invXs * dden) / den;
                double dbeta = den == 0 ? 0 : betaOverXs * (model.HardeningSlope(x.State.Kp) * columns[j].Kp / h - dden / den);
                double dt = OmegaDerivative(state.Tension, t, de, dp * invXs, ddp * invXs + dp * dinv, invXs, dinv, true, efVal, dLogH[j]);
                double dc = OmegaDerivative(state.Compression, c, dec, dp * alpha * betaOverXs,
                    (ddp * alpha + dp * da) * betaOverXs + dp * alpha * dbeta, invXs, dinv, false, efVal);
                for (int i = 0; i < 6; i++)
                {
                    double value = (1 - t.Omega) * positive[i] + (1 - c.Omega) * (ds[i] - positive[i])
                        - dt * p[i] - dc * (s[i] - p[i]);
                    if (!double.IsFinite(value)) return new(Status.NoTangent, state);
                    matrix[6 * i + j] = value;
                }
            }
            matrix.CopyTo(tangent);
        }
        return new(Status.Success, new(x.State, eq, eqC, t, c, alpha), s, nominal);
    }
}
