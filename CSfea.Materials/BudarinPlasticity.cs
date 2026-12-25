namespace CSfea.Materials;

/// <summary>Принятая история пластичности. X в МПа.</summary>
public readonly record struct BudarinState(Strain6 Plastic, double Kp, double X);

/// <summary>Пробный отклик без повреждений. При отказе история сохраняется, напряжения недействительны.</summary>
public readonly record struct BudarinResult(bool Success, Stress6 Effective, BudarinState State, int Iterations);

/// <summary>
/// Исследовательский корректор Бударина (2025, гл. 2). Только эффективные напряжения.
/// Радиальный возврат при фиксированном угле Лоде. Особые точки требуют отдельного алгоритма.
/// </summary>
public sealed class BudarinPlasticity
{
    private static readonly double S3 = Math.Sqrt(3), S6 = Math.Sqrt(6);
    private readonly IsotropicElasticity elastic;
    private readonly double rb, rt, rv, m, ecc, ch0, bg, ah, bh, ch, dh, fh, av;
    public BudarinState Initial { get; }

    /// <summary>МПа, безразмерные деформации, положительный параметр дилатации ψb по (2.34).</summary>
    public BudarinPlasticity(double e, double nu, double rb, double rbt, double r2b, double x0,
        double rvh, double psiB, double ah, double bh, double ch, double dh)
    {
        elastic = new(e, nu);
        if (!(rbt > 0 && rb > rbt && r2b > rb && double.IsFinite(r2b)))
            throw new ArgumentOutOfRangeException(nameof(r2b));
        if (!(x0 < 0 && double.IsFinite(x0) && rvh > 0 && rvh < 1))
            throw new ArgumentOutOfRangeException(nameof(x0));
        if (!(ah > bh && bh > dh && dh > 0 && ch > 0 && double.IsFinite(ah + ch)))
            throw new ArgumentOutOfRangeException(nameof(ah));

        this.rb = rb;
        rt = rbt;
        rv = rvh;
        this.ah = ah;
        this.bh = bh;
        this.ch = ch;
        this.dh = dh;
        fh = (bh - dh) * ch / (bh - ah);
        av = 3 * e * (1 - nu) / (5 * (1 + nu) * (1 - 2 * nu));
        Initial = new(default, 0, x0);

        double xi = rbt / r2b * (r2b * r2b - rb * rb) / (rb * rb - rbt * rbt);
        ecc = (1 + xi) / (2 - xi);
        if (!(ecc > .5 && ecc <= 1)) throw new ArgumentOutOfRangeException(nameof(r2b));
        m = 3 * (rb / rt - rt / rb) * ecc / (ecc + 1);
        ch0 = Math.Sqrt(1 - Math.Exp(-.052 * Math.Pow(rb, .642)));
        bg = 3 * Math.Pow(rb / (rt + rb), 2) * Math.Log(psiB * Math.Sqrt(2) * (m + 6) / (m + 6 * rt / rb));
        if (!double.IsFinite(bg) || !(fh < 0 && double.IsFinite(fh) && ch0 > 0 && double.IsFinite(av)))
            throw new ArgumentOutOfRangeException(nameof(psiB));
    }

    // (2.17–19). Нормируем девиатор до вычисления J3. На оси член q*r тождественно нулевой.
    private static double CosTheta(in Stress6 dev, double q)
    {
        if (q == 0) return 1;
        var s = dev.ScaleAndShift(1 / q, 0);
        double det = s.Xx * s.Yy * s.Zz + 2 * s.Xy * s.Yz * s.Xz
            - s.Xx * s.Yz * s.Yz - s.Yy * s.Xz * s.Xz - s.Zz * s.Xy * s.Xy;
        double triple = 3 * S6 * det;
        // У кратных главных напряжений acos усиливает ошибку округления до O(√ε).
        if (triple <= -1 + 2e-15) return .5;
        if (triple >= 1 - 2e-15) return 1;
        return Math.Cos(Math.Acos(triple) / 3);
    }

    private double Radius(double cos)
    {
        double a = 1 - ecc * ecc, b = 2 * ecc - 1;
        // Квадрат (2e−1) по Grassl et al. (2013), (19), обеспечивает r(0)=1/e и r(π/3)=1.
        return (4 * a * cos * cos + b * b) /
            (2 * a * cos + b * Math.Sqrt(4 * a * cos * cos + 5 * ecc * ecc - 4 * ecc));
    }

    /// <summary>Безразмерная функция нагружения (2.20–21) для эффективных напряжений.</summary>
    public double Yield(in Stress6 stress, double kp, double x)
    {
        if (!(kp >= 0 && double.IsFinite(kp))) throw new ArgumentOutOfRangeException(nameof(kp));
        if (!(x < 0 && double.IsFinite(x))) throw new ArgumentOutOfRangeException(nameof(x));
        var s = stress.Deviator;
        double q = Math.Sqrt(s.NormSquared);
        return Surface(S3 * stress.P, q, kp, x, Radius(CosTheta(s, q)), default);
    }

    private double Hardening(double k, out double derivative)
    {
        double t = Math.Max(0, 1 - k);
        derivative = 3 * (1 - ch0) * t * t;
        return 1 - (1 - ch0) * t * t * t;
    }

    private double Surface(double p, double q, double k, double x, double radius, Span<double> row)
    {
        double c = Hardening(k, out double dc);
        double l = m * radius / (S6 * rb), h = m / (S3 * rb);
        double a = 1.5 * q * q / (rb * rb) + c * l * q, b = c * (1 - h * p);
        double aq = 3 * q / (rb * rb) + c * l;
        double fp = c * h, fq = aq, fk = dc * (l * q - (1 - h * p)), fx = 0;
        double f = a - b;
        if (p < 0)
        {
            // Начало шатра по рис. 2.4. Буквальное H(X-p) в (2.24) даёт скачок при X.
            double z = Math.Max(0, (p / x - rv) / (1 - rv));
            double cap = 1 - z * z, slope = 2 * z / (x * (1 - rv));
            f = a * a - cap * b * b;
            fp = slope * b * b + 2 * cap * b * c * h;
            fq = 2 * a * aq;
            fk = 2 * dc * (a * l * q - cap * b * (1 - h * p));
            fx = -slope * b * b * p / x;
        }
        if (!row.IsEmpty)
        {
            row[0] = fp;
            row[1] = fq;
            row[2] = fk;
            row[3] = fx;
            row[4] = 0;
        }
        return f;
    }

    // (2.37–40), общий множитель c_h сокращается. Производная корня из A p²+B p+C=0.
    private double CapCenter(double x, out double derivative)
    {
        double a = 4 * S3 * m, bx = -6 * S3 * rv * m;
        double b = bx * x - 6 * rb, d = 2 * S3 * (2 * rv - 1) * m;
        double c = (d * x + 6 * rb * rv) * x;
        double root = Math.Sqrt(b * b - 4 * a * c);
        double center = (-b - root) / (2 * a);
        derivative = (bx * center + 2 * d * x + 6 * rb * rv) / root;
        return center;
    }

    /// <summary>
    /// Невязки и J=∂r/∂u построчно. trial=(pₜ,qₜ,kₙ,Xₙ), u=(p,q,k,X,Δλ).
    /// p=I₁/√3, q=√(2J₂). Буферы r и J независимы. Вне гладкой области возможен отказ.
    /// </summary>
    public bool Linearize(ReadOnlySpan<double> trial, double cosTheta, ReadOnlySpan<double> u,
        Span<double> residual, Span<double> jacobian)
    {
        if (trial.Length < 4 || u.Length < 5 || residual.Length < 5 || jacobian.Length < 25)
            throw new ArgumentException();
        if (!(cosTheta >= .5 && cosTheta <= 1 && trial[1] > 0 && trial[2] >= 0 && trial[3] < 0))
            return false;
        return Assemble(trial, cosTheta, Radius(cosTheta), u, residual, jacobian);
    }

    private bool Assemble(ReadOnlySpan<double> trial, double cos, double radius, ReadOnlySpan<double> u,
        Span<double> r, Span<double> j)
    {
        double p = u[0], q = u[1], k = u[2], x = u[3], lambda = u[4];
        if (!(q > 0 && k >= 0 && x < 0 && lambda >= 0)) return false;
        double center = CapCenter(x, out double centerX);
        if (!double.IsFinite(centerX)) return false;

        // (2.29–35), угол фиксирован. v=∂g/∂p, d=∂g/∂q.
        double cg = (p - rt / S3) / rb;
        double v = S3 / 6 * (m + 6 * rt * radius / rb) * Math.Exp(bg * cg * cg);
        double dq = 3 * radius / rb, d = dq * q + m / S6;
        double vp = v * 2 * bg * cg / rb, vx = 0;
        if (p > rb * S3 / m + q * v * S6 / m) return false;
        // Пересечение нормали с осью p по геометрии рис. 2.7.
        if (p - q * v / d < center)
        {
            v = 2 * (p - center);
            vp = 2;
            vx = -2 * centerX;
            d = 2 * q;
            dq = 2;
        }

        double rh = -p / rb - 1 / S3;
        double term = rh < 0 ? (bh - dh) * Math.Exp(-rh / fh) : (bh - ah) * Math.Exp(-rh / ch);
        double brittle = (rh < 0 ? dh : ah) + term;
        double brittleP = term / (rb * (rh < 0 ? fh : ch));
        // В печатной (2.50) β сокращается, χ=1 для ψb>0.
        double norm2 = v * v + d * d;
        double hd = Math.Sqrt(norm2) * 4 * cos * cos / brittle;
        double volume = p < center ? av * S3 : 0;
        double bulk = 3 * elastic.K, shear = 2 * elastic.G;
        r[0] = trial[0] - p - bulk * lambda * v;
        r[1] = trial[1] - q - shear * lambda * d;
        r[2] = trial[2] - k + lambda * hd;
        r[3] = trial[3] - x + lambda * volume * v;
        r[4] = Surface(p, q, k, x, radius, j[20..]);
        j[..20].Clear();
        j[0] = -1 - bulk * lambda * vp;
        j[3] = -bulk * lambda * vx;
        j[4] = -bulk * v;
        j[6] = -1 - shear * lambda * dq;
        j[9] = -shear * d;
        j[10] = lambda * hd * (v * vp / norm2 - brittleP / brittle);
        j[11] = lambda * hd * d * dq / norm2;
        j[12] = -1;
        j[13] = lambda * hd * v * vx / norm2;
        j[14] = hd;
        j[15] = lambda * volume * vp;
        j[18] = -1 + lambda * volume * vx;
        j[19] = volume * v;
        return Finite(r[..5]) && Finite(j[..25]);
    }

    private static bool Finite(ReadOnlySpan<double> values)
    {
        foreach (double value in values)
            if (!double.IsFinite(value)) return false;
        return true;
    }

    /// <summary>Пробный шаг. На пластической оси и при переходе к g_tens возвращается отказ.</summary>
    public BudarinResult Evaluate(in Strain6 strain, in BudarinState state)
    {
        BudarinResult failure = new(false, default, state, 0);
        if (!strain.IsFinite || !state.Plastic.IsFinite || !(state.Kp >= 0 && double.IsFinite(state.Kp)
            && state.X < 0 && double.IsFinite(state.X))) return failure;
        var stress = elastic.Stress(strain - state.Plastic);
        var dev = stress.Deviator;
        double p = S3 * stress.P, q = Math.Sqrt(dev.NormSquared);
        double cos = CosTheta(dev, q), radius = Radius(cos);
        double f = Surface(p, q, state.Kp, state.X, radius, default);
        if (!double.IsFinite(f)) return failure;
        if (f <= 1e-10) return new(true, stress, state, 0);
        if (q <= 1e-14 * Math.Max(rb, Math.Abs(p))) return failure;

        ReadOnlySpan<double> trial = stackalloc double[] { p, q, state.Kp, state.X };
        Span<double> u = stackalloc double[5], next = stackalloc double[5];
        trial.CopyTo(u);
        u[4] = 0;
        Span<double> candidate = stackalloc double[5];
        Span<double> r = stackalloc double[5], j = stackalloc double[25];
        if (!Assemble(trial, cos, radius, u, r, j)) return failure;
        for (int iteration = 0; iteration <= 32; iteration++)
        {
            failure = failure with { Iterations = iteration };
            double error = Error(r, u);
            if (error <= 1e-10)
            {
                var result = dev.ScaleAndShift(u[1] / q, u[0] / S3);
                var plastic = strain - elastic.Strain(result);
                if (!plastic.IsFinite || u[2] < state.Kp || u[3] > state.X) return failure;
                return new(true, result, new(plastic, u[2], u[3]), iteration);
            }
            // У f есть общий множитель c_h² при p<0 и c_h иначе после вынесения
            // c_h из обеих скобок. Вдали от корня его производная может развернуть
            // шаг Ньютона к Δλ<0. Решаем эквивалентное уравнение f/c_h^n=0.
            double c = Hardening(u[2], out double dc);
            j[22] -= (u[0] < 0 ? 2 : 1) * r[4] * dc / c;
            if (iteration == 32 || !Solve(j, r)) return failure;
            double step = 1;
            for (; ; step *= .5)
            {
                if (step < 1.0 / 4096) return failure;
                for (int i = 0; i < 5; i++) next[i] = u[i] - step * r[i];
                if (Assemble(trial, cos, radius, next, candidate, j) && Error(candidate, next) < error)
                {
                    next.CopyTo(u);
                    candidate.CopyTo(r);
                    break;
                }
            }
        }
        return failure;
    }

    private double Error(ReadOnlySpan<double> r, ReadOnlySpan<double> u)
    {
        double c = Hardening(u[2], out _);
        return Math.Max(Math.Max(Math.Abs(r[2]), Math.Abs(r[4]) / (u[0] < 0 ? c * c : c)),
            Math.Max(Math.Max(Math.Abs(r[0]), Math.Abs(r[1])), Math.Abs(r[3])) / rb);
    }

    // J z = r с выбором главного элемента по столбцу. Поправка Ньютона равна -z.
    private static bool Solve(Span<double> a, Span<double> b)
    {
        for (int k = 0; k < 5; k++)
        {
            int pivot = k;
            for (int i = k + 1; i < 5; i++)
                if (Math.Abs(a[5 * i + k]) > Math.Abs(a[5 * pivot + k])) pivot = i;
            if (a[5 * pivot + k] == 0) return false;
            if (pivot != k)
            {
                for (int c = k; c < 5; c++)
                    (a[5 * k + c], a[5 * pivot + c]) = (a[5 * pivot + c], a[5 * k + c]);
                (b[k], b[pivot]) = (b[pivot], b[k]);
            }
            for (int i = k + 1; i < 5; i++)
            {
                double ratio = a[5 * i + k] / a[5 * k + k];
                for (int c = k + 1; c < 5; c++) a[5 * i + c] -= ratio * a[5 * k + c];
                b[i] -= ratio * b[k];
            }
        }
        for (int i = 4; i >= 0; i--)
        {
            for (int c = i + 1; c < 5; c++) b[i] -= a[5 * i + c] * b[c];
            b[i] /= a[5 * i + i];
        }
        return Finite(b);
    }
}
