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

/// <summary>Grassl и др., arXiv:1307.6998v1, §2.2. МПа, растяжение положительно.
/// На вершине по умолчанию используется закон OOFEM. Обратный Эйлер
/// с возможностью дробления, без касательной и расчёта повреждений.</summary>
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
        if (triple <= -1 + 4e-15) return .5;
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
        if (!double.IsFinite(f)) return new(Status.Overflow, state);
        if (f <= Tolerance) return new(Status.Success, state, trial, Branch.Elastic);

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
            return (Surface(p, r, radius, a, h), cross, kp, forward);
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
            for (int i = 0; i < 80; i++)
            {
                double mid = (outside + inside) / 2;
                var point = Residual(mid, 0, true);
                if (Math.Abs(point.F) <= Tolerance && (!oofem || point.F <= 0))
                {
                    if (point.Forward) return Finish(mid, 0, point.Kp);
                    break;
                }
                if (point.F > 0) outside = mid;
                else inside = mid;
            }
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
            for (int i = 0; i < 50 && r > 0; i++)
            {
                var x = Residual(p, r);
                double norm = Math.Max(Math.Abs(x.F), Math.Abs(x.Cross));
                if (norm <= Tolerance && x.Forward) return Finish(p, r, x.Kp);

                // Численный якобиан локальной системы 2×2 с поиском длины шага.
                const double step = 1e-8;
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
            return new(Status.InvalidReturn, state);
        }
    }
}
