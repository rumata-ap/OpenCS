namespace CSfea.Materials;

/// <summary>Принятая история пластичности. X в МПа.</summary>
public readonly record struct BudarinState(Strain6 Plastic, double Kp, double X);

/// <summary>Пробный отклик без повреждений. При отказе история сохраняется, напряжения недействительны.</summary>
public readonly record struct BudarinResult(bool Success, Stress6 Effective, BudarinState State, int Iterations);

/// <summary>
/// Исследовательский корректор Бударина (2025, гл. 2). Только эффективные напряжения.
/// Радиальный возврат при фиксированном угле Лоде. Замыкание на оси описано в Evaluate.
/// </summary>
public sealed class BudarinPlasticity
{
    private static readonly double S3 = Math.Sqrt(3), S6 = Math.Sqrt(6);
    private readonly IsotropicElasticity elastic;
    private readonly double rb, rt, rv, m, ecc, ch0, bg, ah, bh, ch, dh, fh, av;
    private readonly double apex, d0, bulk, shear, eta;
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
        apex = S3 * rb / m;
        d0 = m / S6;
        bulk = 3 * elastic.K;
        shear = 2 * elastic.G;
        eta = S3 * av / bulk;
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
            (2 * a * cos + b * Math.Sqrt(b * b + 4 * a * (cos * cos - .25)));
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

    // (2.37–40). h = X Rvh − C > 0, 2h² + (P − X Rvh)h = W².
    private double CapCenter(double x, out double derivative)
    {
        double a = apex - rv * x, w = x * (1 - rv);
        double root = Math.Sqrt(a * a + 8 * w * w);
        double h = 2 * w * w / (a + root);
        derivative = rv - (rv * h + 2 * w * (1 - rv)) / root;
        return rv * x - h;
    }

    private double Brittleness(double p, out double derivative)
    {
        double rh = -p / rb - 1 / S3;
        double term = rh < 0 ? (bh - dh) * Math.Exp(-rh / fh) : (bh - ah) * Math.Exp(-rh / ch);
        derivative = term / (rb * (rh < 0 ? fh : ch));
        return (rh < 0 ? dh : ah) + term;
    }

    private double FlowVolume(double p, double ag)
    {
        double cg = (p - rt / S3) / rb;
        return ag * Math.Exp(bg * cg * cg);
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
        double v = FlowVolume(p, S3 / 6 * (m + 6 * rt * radius / rb));
        double dq = 3 * radius / rb, d = dq * q + d0;
        double vp = v * 2 * bg * cg / rb, vx = 0;
        if (p > rb * S3 / m + q * v * S6 / m) return false;
        // Пересечение нормали с осью p по геометрии рис. 2.7.
        if ((p - center) * d < q * v)
        {
            v = 2 * (p - center);
            vp = 2;
            vx = -2 * centerX;
            d = 2 * q;
            dq = 2;
        }

        double brittle = Brittleness(p, out double brittleP);
        // В печатной (2.50) β сокращается, χ=1 для ψb>0.
        double norm2 = v * v + d * d;
        double hd = Math.Sqrt(norm2) * 4 * cos * cos / brittle;
        double volume = p < center ? av * S3 : 0;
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

    /// <summary>
    /// Пробный шаг. В вершине растяжения используем сектор предельных направлений shear.
    /// На оси гипотеза усреднения 4 cos²θ по равномерным направлениям девиатора даёт 2.9.
    /// При неустановленной допустимости вершины возвращается отказ для дробления шага.
    /// </summary>
    public BudarinResult Evaluate(in Strain6 strain, in BudarinState state)
    {
        BudarinResult failure = new(false, default, state, 0);
        if (!strain.IsFinite || !state.Plastic.IsFinite || !(state.Kp >= 0 && double.IsFinite(state.Kp)
            && state.X < 0 && double.IsFinite(state.X))) return failure;
        var stress = elastic.Stress(strain - state.Plastic);
        var dev = stress.Deviator;
        double pt = S3 * stress.P, qt = Math.Sqrt(dev.NormSquared);
        if (!double.IsFinite(pt) || !double.IsFinite(qt)) return failure;
        double xn = state.X, kn = state.Kp;
        double roundoff = 1e-14 * Math.Max(rb, Math.Abs(pt));
        if (qt <= roundoff)
        {
            if (pt >= xn - roundoff && pt <= apex + roundoff) return new(true, stress, state, 0);
            double p = pt < xn ? (xn + eta * pt) / (1 + eta) : apex;
            double k = kn + 2.9 * Math.Abs(pt - p) / (bulk * Brittleness(p, out _));
            return Finish(strain, dev, p, 0, k, Math.Min(xn, p), 0, failure);
        }

        // При cosθ ≥ 1/2 числитель r ≤ 4a+b², знаменатель ≥ a+b².
        // Внутри этой оценки не требуются ни угол Лоде, ни упрочнение.
        if (pt >= rv * xn && qt * (1.5 * qt / (rb * ch0) + 4 * d0) < rb * (1 - pt / apex))
            return new(true, stress, state, 0);

        // Повторно убираем след у малых девиаторов до вычисления J3.
        if (qt < 1e-4 * Math.Abs(pt))
        {
            dev = dev.Deviator;
            qt = Math.Sqrt(dev.NormSquared);
        }
        double cos = CosTheta(dev, qt), radius = Radius(cos);
        double f = Surface(pt, qt, kn, xn, radius, default);
        if (!double.IsFinite(f)) return failure;
        if (f <= 1e-10 && pt >= xn - roundoff && pt <= apex + roundoff)
            return new(true, stress, state, 0);

        return ReturnPlastic(strain, dev, pt, qt, cos, radius, roundoff, failure);
    }

    private BudarinResult ReturnPlastic(in Strain6 strain, in Stress6 dev, double pt, double qt,
        double cos, double radius, double roundoff, in BudarinResult failure)
    {
        double xn = failure.State.X, kn = failure.State.Kp;
        double ag = S3 / 6 * (m + 6 * rt * radius / rb);
        double weight = 4 * cos * cos;
        double center = CapCenter(xn, out _);
        if (pt > apex && pt - apex >= bulk / shear * qt * FlowVolume(apex, ag) / d0 - roundoff)
        {
            // v(p) ≤ v(P) + A(P−p). Только при B qt A ≤ D d0 исключён
            // регулярный корень за предельным лучом. Иначе нужен меньший шаг.
            // При B_g > 0 отрицательная производная максимальна по модулю
            // на левом конце [C,P]. При B_g ≤ 0 используем v ≤ A_g.
            double slope = bg > 0
                ? 2 * bg * FlowVolume(center, ag) * (rt / S3 - center) / (rb * rb)
                : -2 * bg * ag * (apex - rt / S3) / (rb * rb);
            if (!(bulk * qt * slope <= shear * d0)) return failure;
            double u = (pt - apex) / bulk, y = qt / shear;
            double k = kn + weight * Math.Sqrt(u * u + y * y) / Brittleness(apex, out _);
            return Finish(strain, dev, apex, 0, k, xn, 0, failure);
        }

        bool compression = pt < center;
        double gap = Math.Abs(pt - center);
        // z — изменение p сверх обязательного возврата к X или P.
        // В самом центре объёмная поправка равна нулю, решаем по q.
        double offset = compression ? Math.Max(0, (xn - pt) / (1 + eta)) : Math.Max(0, pt - apex);
        double lo = 0, hi = gap == 0 ? qt : gap - offset;
        if (!(hi > 0 && double.IsFinite(hi))) return failure;

        // Знак остатка меняется от плюса к минусу. Кандидаты за q=0
        // нужны лишь для ограничения интервала и не могут стать решением.
        double Residual(double z, out double p, out double q, out double k, out double x)
        {
            double dp = gap == 0 ? 0 : offset + z;
            double scaled = shear / bulk * dp;
            x = xn;
            if (gap == 0)
            {
                p = pt;
                q = qt - z;
            }
            else if (compression)
            {
                p = pt + dp;
                x = xn - eta * dp;
                // Разделённая разность из квадратного уравнения для h.
                // Не теряем точность вблизи C, когда X почти совпадает с Xₙ.
                double h = rv * x - CapCenter(x, out _), hn = rv * xn - center;
                double dhdx = ((1 - rv) * (1 - rv) * (x + xn) + rv * hn)
                    / (2 * (h + hn) + apex - rv * x);
                double shift = -eta * dp * (rv - dhdx);
                double distance = Math.Max(0, gap - dp + shift);
                q = qt * (distance / (distance + scaled));
            }
            else
            {
                p = pt - dp;
                double distance = gap - dp;
                double qc = qt * (distance / (distance + scaled));
                double v = FlowVolume(p, ag);
                double qs = dp == 0 ? qt : (qt * v - scaled * d0) / (v + scaled * 3 * radius / rb);
                // u/y = min((p−C)/q, v/d). Оба выражения для u убывают по q.
                q = Math.Min(qc, qs);
            }

            double u = dp / bulk, y = (qt - q) / shear;
            k = kn + weight * Math.Sqrt(u * u + y * y) / Brittleness(p, out _);
            double a = 1.5 / (rb * rb * Hardening(k, out _));
            double l = d0 * radius / rb, b = (apex - p) / apex;
            if (p < rv * x)
            {
                // На левом конце p−X = O(q²). Не вычитать близкие p и X.
                double delta = compression ? Math.Max(0, pt - xn) + (1 + eta) * z : p - x;
                double t = delta / (-x * (1 - rv));
                b *= Math.Sqrt(t * (2 - t));
            }
            return q - 2 * b / (l + Math.Sqrt(l * l + 4 * a * b));
        }

        // Секущая с сохранением интервала (Illinois) и страховочной бисекцией.
        double left = Residual(lo, out _, out _, out _, out _);
        double right = Residual(hi, out _, out _, out _, out _);
        if (!(left > 0 && right < 0)) return failure;
        int previous = 0;
        for (int i = 1; i <= 80; i++)
        {
            double z = lo + (hi - lo) * (left / (left - right));
            if (i % 8 == 0 || !(lo < z && z < hi)) z = lo + .5 * (hi - lo);
            double error = Residual(z, out double p, out double q, out double k, out double x);
            if (!double.IsFinite(error)) return failure with { Iterations = i };
            if (Math.Abs(error) <= 1e-13 * rb && q > 0 && q <= qt)
                return Finish(strain, dev, p, q / qt, k, x, i, failure);
            if (z == lo || z == hi) return failure with { Iterations = i };
            if (error > 0)
            {
                lo = z;
                left = error;
                if (previous == 1) right *= .5;
                previous = 1;
            }
            else
            {
                hi = z;
                right = error;
                if (previous == -1) left *= .5;
                previous = -1;
            }
        }
        return failure with { Iterations = 80 };
    }

    private BudarinResult Finish(in Strain6 strain, in Stress6 dev, double p, double scale,
        double k, double x, int iterations, in BudarinResult failure)
    {
        var result = dev.ScaleAndShift(scale, p / S3);
        var plastic = strain - elastic.Strain(result);
        if (!plastic.IsFinite || !double.IsFinite(k) || !double.IsFinite(x)
            || k < failure.State.Kp || x > failure.State.X) return failure with { Iterations = iterations };
        return new(true, result, new(plastic, k, x), iterations);
    }
}
