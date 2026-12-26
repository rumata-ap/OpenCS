namespace CSfea.Tests;

/// <summary>
/// Независимая монотонная ветвь цилиндра из PlaneMeshTests. Шаг по A = E u(b)/(2b(1−ν²)).
/// До сквозного течения A совпадает с постоянной Ламе упругого кольца.
/// </summary>
internal sealed class CylinderReference
{
    const double E = 200000, Nu = .3, Y = 250, Inner = 100, Outer = 200;
    const double K = 1 - 2 * Nu, Scale = 2 * (1 - Nu * Nu);
    static readonly double Root = Math.Sqrt(3);
    static readonly double Length = Math.Log(Outer / Inner);
    internal static readonly double Limit = 2 * Y * Length / Root;
    static readonly double Through = YieldAt(Length);

    internal readonly record struct Point(double R, double U, double Radial, double Hoop,
        double Axial, double EquivalentPlastic);
    readonly record struct State(double Angle, double S, double W, double Flow)
    {
        public State Add(State v, double h) =>
            new(Angle + h * v.Angle, S + h * v.S, W + h * v.W, Flow + h * v.Flow);
    }

    readonly int n;
    readonly double dx;
    readonly State[] current, trial, sum, rate;
    int last;
    double a;
    internal double Pressure => -current[0].S;
    internal double Front => Inner * Math.Exp(FrontX(a));
    internal double Work { get; private set; } // На радиан и единицу длины.
    internal double ThroughPressure { get; private set; }

    internal CylinderReference(int intervals)
    {
        if (intervals < 4) throw new ArgumentOutOfRangeException(nameof(intervals));
        n = intervals;
        dx = Length / n;
        current = new State[n + 1];
        trial = new State[n + 1];
        sum = new State[n + 1];
        rate = new State[n + 1];
    }

    static double YieldAt(double x) => Y / Math.Sqrt(3 * Math.Exp(4 * (Length - x)) + K * K);
    static double FrontX(double a) => a >= Through ? Length :
        a <= YieldAt(0) ? 0 : Length - .25 * Math.Log(((Y / a) * (Y / a) - K * K) / 3);

    // S = σr, W = E u/r, Flow = E εp_eq. На фронте Z = σz − (σr+σθ)/2 = −K A.
    static State Elastic(double x, double a)
    {
        double f = Math.Exp(2 * (Length - x));
        return new(-Math.Asin(K * a / Y), a * (1 - f), (1 + Nu) * a * (K + f), 0);
    }

    internal Point At(int i)
    {
        double r = Inner * Math.Exp(i * dx);
        var v = current[i];
        if (i > last || a <= YieldAt(0))
            return new(r, r * v.W / E, v.S, 2 * a - v.S, 2 * Nu * a, 0);
        var (sin, cos) = Math.SinCos(v.Angle);
        double d = 2 * Y * cos / Root;
        return new(r, r * v.W / E, v.S, v.S + d, v.S + d / 2 + Y * sin, v.Flow / E);
    }

    // Две строки податливости (z, θ) с ассоциированным течением.
    // Из равновесия и следа деформации получаем производные скоростей по x = ln(r/Ri).
    static State Local(double angle, double s, double w, out double sx, out double wx)
    {
        var (z, c) = Math.SinCos(angle);
        double d = -2 * Y * z / Root, t = Y * c;
        double az = K * d / 2 + t, at = (1 - Nu / 2) * d - Nu * t, nt = (Root * c - z) / 2;
        double det = az * nt - at * z;
        double phi = (-K * s * nt - (w - K * s) * z) / det;
        double flow = (az * (w - K * s) + at * K * s) / det;
        if (!(flow >= 0 && double.IsFinite(flow)))
            throw new ArithmeticException("Нарушена гипотеза активного течения.");
        sx = d * phi;
        wx = K * (3 * s + (1.5 * d + t) * phi) - 2 * w;
        return new(phi, s, w, flow);
    }

    // RK4 от внешней границы пластической зоны внутрь. Справа от фронта скорости Ламе.
    void Rates(double parameter)
    {
        double width = last == n ? 0 : Math.Clamp(FrontX(parameter) / dx - last, 0, 1);
        double s = 0, w = Scale;
        if (last < n)
        {
            double f = Math.Exp(2 * (Length - FrontX(parameter)));
            s = 1 - f;
            w = (1 + Nu) * (K + f);
        }
        for (int i = last; i >= 0; i--)
        {
            double left = trial[i].Angle;
            double h = -dx * (i == last ? width : 1);
            if (h < 0)
            {
                double right = i == last ? -Math.Asin(K * parameter / Y) : trial[i + 1].Angle;
                double mid = (right + left) / 2;
                if (i == last && i > 0)
                {
                    // Неполная ячейка. Квадратичная интерполяция без деления на её ширину.
                    mid -= width * ((right - left) - width * (left - trial[i - 1].Angle)) / (4 * (1 + width));
                }
                else if (i > 0 && i + 2 <= last)
                    mid = (9 * (left + right) - trial[i - 1].Angle - trial[i + 2].Angle) / 16;
                else if (i + 2 <= last)
                    mid -= (left - 2 * right + trial[i + 2].Angle) / 8;
                else if (i > 0)
                    mid -= (right - 2 * left + trial[i - 1].Angle) / 8;

                Local(right, s, w, out double s1, out double w1);
                Local(mid, s + h * s1 / 2, w + h * w1 / 2, out double s2, out double w2);
                Local(mid, s + h * s2 / 2, w + h * w2 / 2, out double s3, out double w3);
                Local(left, s + h * s3, w + h * w3, out double s4, out double w4);
                s += h * (s1 + 2 * s2 + 2 * s3 + s4) / 6;
                w += h * (w1 + 2 * w2 + 2 * w3 + w4) / 6;
            }
            rate[i] = Local(left, s, w, out _, out _);
        }
    }

    // Проба без изменения принятого состояния. Шаг не пересекает момент входа узла в пластику.
    double Step(double end)
    {
        double h = end - a, work = Work;
        for (int stage = 0; stage < 4; stage++)
        {
            double weight = stage is 0 or 3 ? h / 6 : h / 3;
            double shift = stage == 0 ? 0 : stage == 3 ? h : h / 2;
            for (int i = 0; i <= last; i++)
                trial[i] = stage == 0 ? current[i] : current[i].Add(rate[i], shift);
            Rates(a + shift);
            work -= weight * Inner * Inner * trial[0].S * rate[0].W / E;
            for (int i = 0; i <= last; i++)
                sum[i] = (stage == 0 ? current[i] : sum[i]).Add(rate[i], weight);
        }
        return work;
    }

    internal void Advance(double target, int divisions = 1, double postYieldStep = 1)
    {
        if (!(target > Pressure && target < Limit)) throw new ArgumentOutOfRangeException(nameof(target));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(divisions);
        if (!(postYieldStep > 0 && double.IsFinite(postYieldStep)))
            throw new ArgumentOutOfRangeException(nameof(postYieldStep));
        if (a < YieldAt(0))
        {
            a = Math.Min(target / 3, YieldAt(0));
            current[0] = Elastic(0, a);
            Work = Pressure * Inner * At(0).U / 2;
        }
        while (target - Pressure > 1e-11)
        {
            double next = last == n ? double.PositiveInfinity : last == n - 1 ? Through : YieldAt((last + 1) * dx);
            double end = last < n ? Math.Min(next, a + (next - YieldAt(last * dx)) / divisions) : a + postYieldStep;
            if (next - end < 1e-12) end = next;
            double work = Step(end);
            if (!(-sum[0].S > Pressure)) throw new ArithmeticException("Потеря монотонности давления.");
            if (-sum[0].S > target)
            {
                double lo = a, hi = end;
                for (int j = 0; j < 50; j++)
                {
                    end = (lo + hi) / 2;
                    work = Step(end);
                    if (Math.Abs(sum[0].S + target) < 1e-12) break;
                    if (-sum[0].S > target) hi = end;
                    else lo = end;
                }
            }
            Array.Copy(sum, current, last + 1);
            Work = work;
            a = end;
            if (a == next)
            {
                last++;
                current[last] = Elastic(last * dx, a);
                if (last == n) ThroughPressure = Pressure;
            }
        }
        for (int i = last + 1; i <= n; i++) current[i] = Elastic(i * dx, a);
    }

    internal (double Energy, double Dissipation, double Equilibrium) Integrals()
    {
        // Упругое кольцо интегрируем аналитически. Внутри фронта — Симпсон и 3/8.
        double c = Front, b2 = Outer * Outer, f = b2 / (c * c);
        double energy = (1 + Nu) * a * a / (2 * E) * (b2 - c * c) * (K + f);
        double equilibrium = a * (f - 1), dissipation = 0;
        void Add(Point point, double weight)
        {
            var (r, _, s, t, z, flow) = point;
            energy += weight * r * r * (s * s + t * t + z * z - 2 * Nu * (s * t + t * z + s * z)) / (2 * E);
            dissipation += weight * r * r * Y * flow;
            equilibrium += weight * (t - s);
        }
        int even = last % 2 == 0 ? last : Math.Max(0, last - 3);
        for (int i = 0; i < even; i += 2)
        {
            Add(At(i), dx / 3);
            Add(At(i + 1), 4 * dx / 3);
            Add(At(i + 2), dx / 3);
        }
        if (last - even == 3)
            for (int i = 0; i < 4; i++) Add(At(even + i), dx * 3 / 8 * (i is 0 or 3 ? 1 : 3));
        if (last == 1)
        {
            Add(At(0), dx / 2);
            Add(At(1), dx / 2);
        }

        // Остаток до фронта. Интеграл полинома Лагранжа на узлах −2, −1, 0, l.
        double l = FrontX(a) / dx - last;
        if (last < n && l > 0)
        {
            var front = new Point(c, 0, a * (1 - f), a * (1 + f), 2 * Nu * a, 0);
            if (last < 2)
            {
                Add(At(last), l * dx / 2);
                Add(front, l * dx / 2);
            }
            else
            {
                double h = l * dx;
                Add(At(last - 2), h * l * l / 24);
                Add(At(last - 1), -h * l * l * (l + 4) / (12 * (l + 1)));
                Add(At(last), h * (l * l + 6 * l + 12) / 24);
                Add(front, h * (l + 2) / (4 * (l + 1)));
            }
        }
        return (energy, dissipation, equilibrium);
    }
}
