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

/// <summary>CDPM2, Grassl и др. (2013), §2.3. Один шаг без скоростных эффектов и касательной.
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
    {
        Span<double> a = stackalloc double[] { s.Xx, s.Xy, s.Xz, s.Xy, s.Yy, s.Yz, s.Xz, s.Yz, s.Zz };
        Span<double> v = stackalloc double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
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

    private Cdpm2Softening Advance(Cdpm2Softening old, double eq, double dp, double invXs, bool tension)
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
            double u = inelastic / ef;
            double strength = !tension ? Math.Exp(-inelastic / efc)
                : u <= .15 ? 1 - .7 * u / .15 : .3 * Math.Max(0, 1 - u) / .85;
            if ((1 - w) * eq > e0 * strength) lo = w;
            else hi = w;
        }
        return new(eq, k1, k2, Math.Max(old.Omega, hi));
    }

    /// <summary>Проба по полной деформации. Обе истории обновляются после пластического возврата.</summary>
    public Cdpm2DamageResult Evaluate(Strain6 strain, Cdpm2DamageState state)
    {
        if (!state.Tension.Valid || !state.Compression.Valid || !(state.Alpha is >= 0 and <= 1) ||
            !(state.Equivalent >= 0 && state.Equivalent <= state.Tension.K &&
              double.IsFinite(state.EquivalentC) && state.EquivalentC <= state.Compression.K))
            return new(Status.InvalidInput, state);
        var x = model.Evaluate(strain, state.Plasticity);
        if (x.Status != Status.Success) return new(x.Status, state);
        var s = x.Effective;
        var (p, alpha) = Split(s);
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
        var t = Advance(state.Tension, eq, dp * invXs, invXs, true);
        var c = Advance(state.Compression, eqC, dp * alpha * betaOverXs, invXs, false);
        double Component(int i) => (1 - t.Omega) * p[i] + (1 - c.Omega) * (s[i] - p[i]);
        Stress6 nominal = new(Component(0), Component(1), Component(2), Component(3), Component(4), Component(5));
        if (!nominal.IsFinite || !t.Valid || !c.Valid || !double.IsFinite(eq + eqC))
            return new(Status.Overflow, state);
        return new(Status.Success, new(x.State, eq, eqC, t, c, alpha), s, nominal);
    }
}
