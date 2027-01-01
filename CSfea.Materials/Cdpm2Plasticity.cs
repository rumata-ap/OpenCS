namespace CSfea.Materials;

/// <summary>Закон накопления κp на гидростатической оси. Фиксируется на всю историю.</summary>
public enum Cdpm2VertexLaw
{
    /// <summary>Трёхмерная вершина OOFEM 7e2b8bbe, θ = π/3.</summary>
    Oofem,
    /// <summary>Grassl (2013), (32–33), θ = 0.</summary>
    Grassl2013,
    /// <summary>Исследовательское продолжение (32) на границе конуса, только в EvaluateSubsteps.</summary>
    GrasslRelaxed
}

/// <summary>Принятая история эффективной пластичности CDPM2, без повреждений.</summary>
public readonly record struct Cdpm2State(Strain6 Plastic, double Kp);

/// <summary>Проба точки. При отказе история сохранена, напряжение недействительно.</summary>
public readonly record struct Cdpm2Result(Status Status, Cdpm2State State,
    Stress6 Effective = default, Branch Branch = Branch.None);

/// <summary>Столбец производной эффективного отклика и пробной истории.</summary>
public readonly record struct Cdpm2Derivative(Stress6 Effective, Strain6 Plastic, double Kp);

/// <summary>Grassl и др., arXiv:1307.6998v1, §2.2. МПа, растяжение положительно.
/// На вершине по умолчанию используется закон OOFEM. Обратный Эйлер
/// с возможностью дробления, без расчёта повреждений.</summary>
public sealed class Cdpm2Plasticity
{
    private readonly IsotropicElasticity elastic;
    private readonly Cdpm2VertexLaw vertexLaw;
    private readonly double fc, t, eccentricity, m0, q0, hp, df, ah, bh, ch, dh;
    private const double Root6 = 2.449489742783178;
    private const double Tolerance = 1e-11;
    internal double PeakStrain { get; }
    internal double TensileStrength => fc * t;
    internal double Dilation => df;

    /// <summary>Прочности задаются положительными. Отношение двухосной прочности к fc и
    /// значения параметров по умолчанию взяты из §5.</summary>
    public Cdpm2Plasticity(double e, double nu, double fc, double ft, double biaxialRatio = 1.16,
        double q0 = .3, double hp = .01, double df = .85,
        double ah = .08, double bh = .003, double ch = 2, double dh = 1e-6,
        Cdpm2VertexLaw vertexLaw = Cdpm2VertexLaw.Oofem)
    {
        if (!Enum.IsDefined(vertexLaw)) throw new ArgumentOutOfRangeException(nameof(vertexLaw));
        this.vertexLaw = vertexLaw;
        elastic = new(e, nu);
        if (!(fc > 0 && double.IsFinite(fc))) throw new ArgumentOutOfRangeException(nameof(fc));
        if (!(ft > 0 && ft < fc)) throw new ArgumentOutOfRangeException(nameof(ft));
        this.fc = fc;
        t = ft / fc;
        PeakStrain = ft / e;
        double z = t * (biaxialRatio - 1 / biaxialRatio) / (1 - t * t);
        eccentricity = (1 + z) / (2 - z);
        if (!(biaxialRatio > 1 && eccentricity > .5 && eccentricity <= 1)) throw new ArgumentOutOfRangeException(nameof(biaxialRatio));
        m0 = 3 * (1 - t * t) / t * eccentricity / (1 + eccentricity);
        if (!(q0 > 0 && q0 <= 1)) throw new ArgumentOutOfRangeException(nameof(q0));
        if (!(hp >= 0 && 2 * hp <= 3 * (1 - q0))) throw new ArgumentOutOfRangeException(nameof(hp));
        if (!(df > .5 && double.IsFinite(df))) throw new ArgumentOutOfRangeException(nameof(df));
        if (!(double.IsFinite(ah) && ah > bh && bh > dh && dh > 0 && ch > 0 && double.IsFinite(ch)))
            throw new ArgumentException("ah > bh > dh > 0, ch > 0");
        (this.q0, this.hp, this.df) = (q0, hp, df);
        (this.ah, this.bh, this.ch, this.dh) = (ah, bh, ch, dh);
    }

    /// <summary>Размер и форма поверхности по (30–31).</summary>
    public (double Qh1, double Qh2) Hardening(double kp)
    {
        if (!(kp >= 0 && double.IsFinite(kp))) throw new ArgumentOutOfRangeException(nameof(kp));
        double u = 1 - kp;
        return u > 0 ? (q0 + (1 - q0) * kp * (1 + u + u * u) - hp * kp * u * (1 + u), 1)
                     : (1, 1 - hp * u);
    }

    private static Stress6 Square(Stress6 n) => new(n.Xx * n.Xx + n.Xy * n.Xy + n.Xz * n.Xz,
            n.Yy * n.Yy + n.Xy * n.Xy + n.Yz * n.Yz, n.Zz * n.Zz + n.Yz * n.Yz + n.Xz * n.Xz,
            n.Xy * (n.Xx + n.Yy) + n.Xz * n.Yz, n.Yz * (n.Yy + n.Zz) + n.Xy * n.Xz,
            n.Xz * (n.Xx + n.Zz) + n.Xy * n.Yz);

    private static double CosTheta(Stress6 dev, double rho)
    {
        if (rho == 0) return 1;
        // Повторно убираем след после вычитания почти гидростатического давления.
        dev = dev.Deviator;
        double norm = Math.Sqrt(dev.NormSquared);
        if (norm == 0) return 1;
        var s = dev.ScaleAndShift(1 / norm, 0);
        double j3 = s.Xx * s.Yy * s.Zz + 2 * s.Xy * s.Yz * s.Xz
            - s.Xx * s.Yz * s.Yz - s.Yy * s.Xz * s.Xz - s.Zz * s.Xy * s.Xy;
        double triple = 3 * Root6 * j3;
        // На меридиане acos усиливает ошибку округления определителя.
        // У сжимающего меридиана 1+cos(3θ) = 3 ‖dev(n²)+n/√6‖².
        // Суммируем квадраты малых компонент вместо вычитания близких чисел.
        if (triple < -.99)
        {
            var a = Square(s).Deviator;
            double Component(int i) => a[i] + s[i] / Root6;
            Stress6 delta = new(Component(0), Component(1), Component(2), Component(3), Component(4), Component(5));
            double half = Math.Sqrt(1.5 * delta.NormSquared);
            return half < 1e-14 ? .5 : Math.Cos((Math.PI - 2 * Math.Asin(half)) / 3);
        }
        if (triple >= 1 - 4e-15) return 1;
        return Math.Cos(Math.Acos(triple) / 3);
    }

    private double Radius(double c)
    {
        double a = 1 - eccentricity * eccentricity, b = 2 * eccentricity - 1;
        return (4 * a * c * c + b * b) / (2 * a * c + b * Math.Sqrt(4 * a * c * c +
            eccentricity * (5 * eccentricity - 4)));
    }

    // p и r — среднее напряжение и норма девиатора, оба делены на fc.
    private double Surface(double p, double r, double radius, double a, double h)
    {
        double y = p + r / Root6;
        double w = (1 - a) * y * y + 3 * r / Root6;
        return w * w + a * a * h * (m0 * (p + radius * r / Root6) - h);
    }

    /// <summary>Безразмерная функция текучести (18) в эффективных напряжениях.</summary>
    public double Yield(Stress6 stress, double kp)
    {
        var (a, h) = Hardening(kp);
        var dev = stress.Deviator;
        double rho = Math.Sqrt(dev.NormSquared);
        return Surface(stress.P / fc, rho / fc, Radius(CosTheta(dev, rho)), a, h);
    }

    /// <summary>Эквивалентная деформация (37). При отрицательном среднем
    /// члене используем сопряжённое выражение для малого корня.</summary>
    public double EquivalentStrain(Stress6 stress)
    {
        var dev = stress.Deviator;
        double rho = Math.Sqrt(dev.NormSquared);
        double b = .5 * m0 * (stress.P + rho * Radius(CosTheta(dev, rho)) / Root6) / fc;
        double q = 1.5 * (rho / fc) * (rho / fc);
        double root = Math.Sqrt(b * b + q);
        return PeakStrain * (b < 0 ? q / (root - b) : root + b);
    }

    private double Ductility(double p)
    {
        double rh = -p - 1.0 / 3;
        return rh >= 0 ? ah - (ah - bh) * Math.Exp(-rh / ch)
            : dh + (bh - dh) * Math.Exp(rh * (ah - bh) / ((bh - dh) * ch));
    }

    // Производные (22) по безразмерным координатам. Логарифм даёт сразу 1/Bg.
    private (double V, double D) Flow(double p, double r, double a, double h)
    {
        double ag = 3 * t * h + m0 / 2;
        double inverseBg = 3 * Math.Log(ag * (df + 1) / ((2 * df - 1) * (3 * h + m0 / 2))) / (h * (1 + t));
        double y = p + r / Root6;
        double w = (1 - a) * y * y + 3 * r / Root6;
        double v = 4 * w * (1 - a) * y;
        return (v + a * a * ag * Math.Exp((p - t * h / 3) * inverseBg),
            (v + 6 * w + a * a * m0) / Root6);
    }

    /// <summary>Линейный путь от принятой полной деформации до заданной за count равных шагов.
    /// При отказе возврата можно повторить весь путь с удвоением числа шагов до maxCount.
    /// Нуль maxCount означает фиксированное разбиение. Ветвь относится к последнему шагу,
    /// при отказе на любом участке возвращается исходная история.
    /// Только для вариантов Grassl выделяем контакт с осью после пика в растяжении.</summary>
    public Cdpm2Result EvaluateSubsteps(Strain6 start, Strain6 end, Cdpm2State state, int count,
        int maxCount = 0)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        if (maxCount == 0) maxCount = count;
        if (maxCount < count) throw new ArgumentOutOfRangeException(nameof(maxCount));
        if (!start.IsFinite || !end.IsFinite) return new(Status.InvalidInput, state);

        while (true)
        {
            var history = state;
            var previous = start;
            for (int i = 1; ; i++)
            {
                double t = (double)i / count;
                var total = i == count ? end : start * (1 - t) - end * -t;
                var result = Evaluate(total, history);
                if (vertexLaw != Cdpm2VertexLaw.Oofem &&
                    (result.Status == Status.InvalidReturn || result.Branch == Branch.Apex))
                    result = ResolveContact(previous, total, history, result);
                if (result.Status != Status.Success)
                {
                    if (result.Status != Status.InvalidReturn || count == maxCount)
                        return new(result.Status, state);
                    count = count > maxCount / 2 ? maxCount : 2 * count;
                    break;
                }
                if (i == count) return result;
                history = result.State;
                previous = total;
            }
        }
    }

    // На границе конуса потока при qh1=1 решаем v=d gp/gr, p=h/m.
    // Weight — множитель, который потребовался бы в (32) при таком возврате.
    private (double Gap, double Weight, Cdpm2Result Point) Boundary(Strain6 total, Cdpm2State state)
    {
        var trial = elastic.Stress(total - state.Plastic);
        double pt = trial.P / fc, baseKp = Math.Max(1, state.Kp);
        double p0 = Hardening(baseKp).Qh2 / m0;
        if (!(pt > p0)) return default;
        var dev = trial.Deviator;
        double rho = Math.Sqrt(dev.NormSquared), d = rho / (2 * elastic.G);
        if (!(rho > Tolerance * fc)) return default;
        // Ищем приращение давления, чтобы не вычитать два близких давления
        // повторно при проверке малых шагов.
        double Balance(double dp)
        {
            double p = p0 + dp;
            var (gp, gr) = Flow(p, 0, 1, m0 * p);
            return (pt - p0 - dp) * fc / elastic.K - d * gp / gr;
        }
        double lo = 0, hi = pt - p0;
        if (!(Balance(lo) >= 0 && Balance(hi) <= 0)) return default;
        for (int i = 0; i < 60; i++)
        {
            double mid = (lo + hi) / 2;
            if (mid == lo || mid == hi) break;
            if (Balance(mid) >= 0) lo = mid;
            else hi = mid;
        }
        double v = (pt - p0 - lo) * fc / elastic.K;
        double dk = m0 * lo / hp, kp = baseKp + dk;
        double weight = (baseKp - state.Kp + dk) * Ductility(p0 + lo) / Math.Sqrt(v * v / 3 + d * d);
        double c = CosTheta(dev, rho);
        double pressure = (p0 + lo) * fc;
        var stress = new Stress6(pressure, pressure, pressure);
        var plastic = total - elastic.Strain(stress);
        if (!double.IsFinite(weight) || !plastic.IsFinite || !double.IsFinite(kp) || !(kp > state.Kp)
            || Math.Abs(Balance(lo)) > Tolerance * d || Math.Abs(Yield(stress, kp)) > Tolerance)
            return default;
        return (weight - 4 * c * c, weight, new(Status.Success, new(plastic, kp), stress, Branch.Apex));
    }

    private Cdpm2Result ResolveContact(Strain6 start, Strain6 end, Cdpm2State state,
        Cdpm2Result result)
    {
        bool relaxAxis = vertexLaw == Cdpm2VertexLaw.GrasslRelaxed;
        if (hp == 0) return result;
        var edge = Boundary(end, state);
        if (edge.Point.Branch != Branch.Apex || edge.Gap < -1e-10) return result;

        // Один вход на прямом участке. До контакта угол берём со стороны r>0.
        var initial = elastic.Stress(start - state.Plastic);
        if (initial.Q > Tolerance * fc || Yield(initial, state.Kp) < -Tolerance)
        {
            double left = 0, right = 1;
            for (int i = 0; i < 55; i++)
            {
                double mid = (left + right) / 2;
                var test = Boundary(start * (1 - mid) - end * -mid, state);
                if (test.Point.Branch == Branch.Apex && test.Gap >= 0)
                    (right, edge) = (mid, test);
                else left = mid;
            }
            if (edge.Gap > 1e-8) return result;
            state = edge.Point.State;
            if (right == 1) return edge.Point;
            result = Evaluate(end, state);
            if (result.Status != Status.InvalidReturn || !relaxAxis) return result;
            edge = Boundary(end, state);
        }
        // Дополнительная гипотеза только при несовместимости ветвей.
        // Максимальный допустимый вес между пределом гладкой ветви и 4.
        return relaxAxis && result.Status == Status.InvalidReturn && edge.Point.Branch == Branch.Apex
            && edge.Gap >= 0 && edge.Weight <= 4 ? edge.Point : result;
    }

    /// <summary>Полная деформация с инженерными сдвигами. Гладкий возврат сохраняет направление
    /// девиатора. На оси проверяется допустимость потока по субградиенту нормы.</summary>
    public Cdpm2Result Evaluate(Strain6 strain, Cdpm2State state)
    {
        if (!strain.IsFinite || !state.Plastic.IsFinite || !(state.Kp >= 0 && double.IsFinite(state.Kp)))
            return new(Status.InvalidInput, state);
        var trial = elastic.Stress(strain - state.Plastic);
        double f = Yield(trial, state.Kp);
        double h0 = Hardening(state.Kp).Qh2;
        if (!double.IsFinite(f)) return new(Status.Overflow, state);
        if (f <= (h0 > 10 ? Tolerance * h0 * h0 : Tolerance)) return new(Status.Success, state, trial, Branch.Elastic);

        var dev = trial.Deviator;
        double rho = Math.Sqrt(dev.NormSquared);
        double pt = trial.P / fc, rt = rho / fc;
        double c = CosTheta(dev, rho), radius = Radius(c);

        // Исключаем λ и κ из системы. V и D — след и радиальная компонента Δεp.
        (double F, double Cross, double Kp, bool Forward) Residual(double p, double r, bool axis = false)
        {
            double v = (pt - p) * fc / elastic.K, d = (rt - r) * fc / (2 * elastic.G);
            // OOFEM 7e2b8bbe, computeTempKappa: на вершине вес 1 и
            // объёмная компонента v/3. Гладкое течение в обоих случаях по (32).
            double increment = axis && vertexLaw == Cdpm2VertexLaw.Oofem
                ? Math.Sqrt(v * v / 9 + d * d)
                : Math.Sqrt(v * v / 3 + d * d) * (axis ? 4 : 4 * c * c);
            double kp = state.Kp + increment / Ductility(p);
            if (!double.IsFinite(kp)) return (double.NaN, double.NaN, kp, false);
            var (a, h) = Hardening(kp);
            var (gv, gd) = Flow(p, r, a, h);
            double cross = (v * gd - d * gv) * elastic.K / fc / Math.Sqrt(gv * gv + gd * gd);
            bool forward = axis ? v * gv > 0 && d * Math.Abs(gv) <= Math.Abs(v) * gd
                                : v * gv + d * gd > 0;
            double sf = Surface(p, r, radius, a, h);
            if (h > 10) sf /= h * h;
            return (sf, cross, kp, forward);
        }

        Cdpm2Result Finish(double p, double r, double kp)
        {
            var stress = dev.ScaleAndShift(r == 0 ? 0 : r / rt, p * fc);
            var plastic = strain - elastic.Strain(stress);
            return stress.IsFinite && plastic.IsFinite
                ? new(Status.Success, new(plastic, kp), stress, r == 0 ? Branch.Apex : Branch.Smooth)
                : new(Status.Overflow, state);
        }

        // На оси ищем корень между пробным давлением и нулём.
        bool oofem = vertexLaw == Cdpm2VertexLaw.Oofem;
        if ((pt > 0 || pt < 0 && (!oofem || state.Kp < 1)) && Residual(pt, 0, true).F > 0)
        {
            double outside = pt, inside = 0;
            if (!oofem && pt > 0 && hp > 0 && state.Kp >= 1 && trial.Xx == trial.Yy && trial.Yy == trial.Zz
                && trial.Xy == 0 && trial.Yz == 0 && trial.Xz == 0)
            {
                // Чистое растяжение на оси. Возможны три корня. Выбираем
                // первый от принятой κ, ограничивая поиск первым максимумом
                // y(A + X exp(-y)), y = (p-pₙ)/Fh. См. Plasticity 94.
                double pn = Hardening(state.Kp).Qh2 / m0;
                double a = dh + 4 / Math.Sqrt(3) * fc / elastic.K * hp / m0;
                double x = Ductility(pn) - dh;
                if (a < x * Math.Exp(-2))
                {
                    double l = 1, u = 2;
                    for (int j = 0; j < 52; j++)
                    {
                        double y = (l + u) / 2;
                        if (a > x * (y - 1) * Math.Exp(-y)) l = y;
                        else u = y;
                    }
                    double peak = pn + u * (bh - dh) * ch / (ah - bh);
                    if (peak < pt && Residual(peak, 0, true).F >= 0) outside = peak;
                }
            }
            // После достижения допуска уточняем давление до машинной точности,
            // сохраняя последний допустимый корень со стороны f ≤ 0 для OOFEM.
            Cdpm2Result best = default;
            for (int i = 0; i < 80; i++)
            {
                double mid = (outside + inside) / 2;
                if (mid == inside || mid == outside) break;
                var point = Residual(mid, 0, true);
                if (Math.Abs(point.F) <= Tolerance && (!oofem || point.F <= 0))
                {
                    if (!point.Forward) break;
                    best = Finish(mid, 0, point.Kp);
                    if (point.F == 0) break;
                }
                if (point.F > 0) outside = mid;
                else inside = mid;
            }
            if (best.Status != Status.Uninitialized) return best;
        }
        if (rt == 0) return new(Status.InvalidReturn, state);
        var first = Smooth(pt, rt);
        if (first.Status == Status.Success) return first;

        // При быстром изменении κ вблизи пробы первый шаг Ньютона может
        // выйти за r_trial. Повторяем с прогнозом вдоль пробного потока.
        var (q1, q2) = Hardening(state.Kp);
        var (vol, rad) = Flow(pt, rt, q1, q2);
        return Smooth(pt - elastic.K / (2 * elastic.G) * rt / 2 * vol / rad, rt / 2);

        Cdpm2Result Smooth(double p, double r)
        {
            Cdpm2Result best = new(Status.InvalidReturn, state);
            for (int i = 0; i < 50 && r > 0; i++)
            {
                var x = Residual(p, r);
                double norm = Math.Max(Math.Abs(x.F), Math.Abs(x.Cross));
                if (norm <= Tolerance && x.Forward)
                {
                    best = Finish(p, r, x.Kp);
                    if (norm <= 1e-15) break;
                }

                // Численный якобиан локальной системы 2×2 с поиском длины шага.
                double scaleStep = Math.Max(Math.Abs(p), r);
                double step = scaleStep > 10 ? 1e-8 * scaleStep : 1e-8;
                double dp = p < pt || (p == pt && pt >= 0) ? -step : step;
                var u = Residual(p + dp, r);
                var w = Residual(p, r - step);
                double a = (u.F - x.F) / dp, b = (x.F - w.F) / step;
                double g = (u.Cross - x.Cross) / dp, h = (x.Cross - w.Cross) / step;
                double det = a * h - b * g;
                double pc = (b * x.Cross - h * x.F) / det, rc = (g * x.F - a * x.Cross) / det;
                bool accepted = false;
                for (double scale = 1; scale >= 1e-8; scale *= .5)
                {
                    double pn = p + scale * pc, rn = r + scale * rc;
                    if (!(rn > 0 && rn <= rt)) continue;
                    var y = Residual(pn, rn);
                    if (Math.Max(Math.Abs(y.F), Math.Abs(y.Cross)) < norm)
                    {
                        (p, r) = (pn, rn);
                        accepted = true;
                        break;
                    }
                }
                if (!accepted) break;
            }
            return best;
        }
    }

    internal static double Dot(Stress6 a, Stress6 b) =>
        a.Xx * b.Xx + a.Yy * b.Yy + a.Zz * b.Zz + 2 * (a.Xy * b.Xy + a.Yz * b.Yz + a.Xz * b.Xz);

    // cos(3θ) = √6 tr(n³). На меридиане сжатия симметричный выбор dc=0.
    private static double AngleDerivative(Stress6 n, Stress6 ds, double rho, double c)
    {
        if (c == .5 || c == 1) return 0;
        var square = Square(n);
        return Root6 * (Dot(square, ds) - Dot(square, n) * Dot(n, ds)) / (rho * (4 * c * c - 1));
    }

    private double RadiusSlope(double c)
    {
        double a = 1 - eccentricity * eccentricity, b = 2 * eccentricity - 1;
        double z = Math.Sqrt(4 * a * c * c + eccentricity * (5 * eccentricity - 4));
        return (8 * a * c - Radius(c) * (2 * a + b * 4 * a * c / z)) / (2 * a * c + b * z);
    }

    internal double HardeningSlope(double k) => k >= 1 ? hp : 0;

    // Дифференциал положительного корня (37) через его квадратное уравнение.
    internal double EquivalentDerivative(Stress6 s, Stress6 ds, double eq, double rho, double drho)
    {
        double c = CosTheta(s.Deviator, rho);
        double dc = rho == 0 ? 0 : AngleDerivative(s.Deviator.ScaleAndShift(1 / rho, 0), ds.Deviator, rho, c);
        double b = .5 * m0 * (s.P + rho * Radius(c) / Root6) / fc;
        double db = .5 * m0 * (ds.P + (drho * Radius(c) + rho * RadiusSlope(c) * dc) / Root6) / fc;
        double root = eq / PeakStrain - b;
        return root == 0 ? 0 : (eq * db + PeakStrain * 1.5 * rho * drho / (fc * fc)) / root;
    }

    /// <summary>Один шаг и шесть столбцов по полной деформации xx, yy, zz, γxy, γyz, γxz.
    /// На границе текучести выбирается упругая сторона, при cosθ=1/2 принято dcosθ=0.</summary>
    public Cdpm2Result Evaluate(Strain6 strain, Cdpm2State state, Span<Cdpm2Derivative> columns)
    {
        if (columns.Length != 6) throw new ArgumentException(nameof(columns));
        var x = Evaluate(strain, state);
        if (x.Status != Status.Success) return x;
        if (x.Branch == Branch.Elastic)
        {
            for (int j = 0; j < 6; j++) columns[j] = new(elastic.Stress(Strain6.Unit(j)), default, 0);
            return x;
        }

        bool axis = x.Branch == Branch.Apex;
        var trial = elastic.Stress(strain - state.Plastic);
        double rho = Math.Sqrt(trial.Deviator.NormSquared);
        var n = rho == 0 ? default : trial.Deviator.ScaleAndShift(1 / rho, 0);
        double p = x.Effective.P / fc, r = axis ? 0 : Math.Sqrt(x.Effective.Deviator.NormSquared) / fc;
        double v = (trial.P - p * fc) / elastic.K, d = (rho - r * fc) / (2 * elastic.G);
        double c = CosTheta(trial.Deviator, rho), radius = Radius(c);
        double k = x.State.Kp, u = 1 - k;
        var (a, h) = Hardening(k);
        var (gv, gd) = Flow(p, r, a, h);
        double y = p + r / Root6, w = (1 - a) * y * y + 3 * r / Root6;
        double ag = 3 * t * h + m0 / 2, z = 3 * h + m0 / 2;
        double inv = 3 * Math.Log(ag * (df + 1) / ((2 * df - 1) * z)) / (h * (1 + t));
        double xh = Ductility(p);
        double slope = p <= -1.0 / 3 ? (xh - ah) / ch : -(xh - dh) * (ah - bh) / ((bh - dh) * ch);
        double weight = axis && vertexLaw == Cdpm2VertexLaw.Oofem ? 1.0 / 9 : 1.0 / 3;

        // Дифференцируем f и ненормированный остаток потока в найденном корне.
        // На вершине второе уравнение заменено на r=0.
        (double F, double G, double K) Linear(double dp, double dr, double dpt, double drt, double dc)
        {
            double dv = (dpt - dp) * fc / elastic.K, dd = (drt - dr) * fc / (2 * elastic.G);
            double dk = (k - state.Kp) * ((weight * v * dv + d * dd) / (weight * v * v + d * d)
                - slope * dp / xh + (axis ? 0 : 2 * dc / c));
            double da = k >= 1 ? 0 : (3 * (1 - q0) * u * u - hp * (3 * u * u - 1)) * dk;
            double dh2 = HardeningSlope(k) * dk;
            double dy = dp + dr / Root6, dw = 2 * (1 - a) * y * dy - da * y * y + 3 * dr / Root6;
            double f = 2 * w * dw + (2 * a * h * da + a * a * dh2) * (m0 * (p + radius * r / Root6) - h)
                + a * a * h * (m0 * (dp + (radius * dr + r * RadiusSlope(c) * dc) / Root6) - dh2);
            if (axis) return (f, dr, dk);
            double dinv = (9 * (t / ag - 1 / z) / (1 + t) - inv) * dh2 / h;
            double part = 4 * ((dw * y + w * dy) * (1 - a) - w * y * da);
            double dgv = part + (gv - 4 * w * (1 - a) * y) * (2 * da / a + 3 * t * dh2 / ag
                + (dp - t * dh2 / 3) * inv + (p - t * h / 3) * dinv);
            double dgd = (part + 6 * dw + 2 * a * da * m0) / Root6;
            return (f, dv * gd + v * dgd - dd * gv - d * dgv, dk);
        }

        var l = Linear(1, 0, 0, 0, 0);
        var b = Linear(0, 1, 0, 0, 0);
        double det = l.F * b.G - b.F * l.G;
        if (det == 0 || !double.IsFinite(det)) return new(Status.NoTangent, state);
        Span<Cdpm2Derivative> result = stackalloc Cdpm2Derivative[6];
        for (int j = 0; j < 6; j++)
        {
            var e = Strain6.Unit(j);
            var dt = elastic.Stress(e);
            double drho = Dot(n, dt.Deviator);
            var rhs = Linear(0, 0, dt.P / fc, drho / fc, axis ? 0 : AngleDerivative(n, dt.Deviator, rho, c));
            double dp = (b.F * rhs.G - b.G * rhs.F) / det, dr = (l.G * rhs.F - l.F * rhs.G) / det;
            double dk = rhs.K + l.K * dp + b.K * dr;
            double scale = axis ? 0 : r * fc / rho;
            double Component(int i) => scale * dt.Deviator[i] + n[i] * (fc * dr - scale * drho) + (i < 3 ? fc * dp : 0);
            Stress6 ds = new(Component(0), Component(1), Component(2), Component(3), Component(4), Component(5));
            var plastic = e - elastic.Strain(ds);
            if (!ds.IsFinite || !plastic.IsFinite || !double.IsFinite(dk)) return new(Status.NoTangent, state);
            result[j] = new(ds, plastic, dk);
        }
        result.CopyTo(columns);
        return x;
    }
}
