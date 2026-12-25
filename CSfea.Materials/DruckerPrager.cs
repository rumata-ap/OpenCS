namespace CSfea.Materials;

public enum Status { Uninitialized, Success, InvalidInput, Overflow, NoSolution, InvalidReturn, NoTangent }
public enum Branch { None, Elastic, Smooth, Apex }

/// <summary>Пробный отклик ДП. Численные поля действительны только при успешном статусе.</summary>
public readonly record struct MaterialResponse(Status Status, Branch Branch = Branch.None,
    Stress6 Stress = default, Strain6 Plastic = default, double TrialYield = 0,
    double Lambda = 0, double Yield = 0, bool OnTransition = false);

/// <summary>Идеальная пластичность Друкера — Прагера. f = q + αp − c, g = q + βp.</summary>
public sealed class DruckerPrager
{
    private readonly IsotropicElasticity elastic;
    private readonly double alpha, beta, c, kBeta, threeG, h;
    private const double Tolerance = 64 * 2.220446049250313e-16;

    public DruckerPrager(double e, double nu, double alpha, double beta, double c)
    {
        elastic = new(e, nu);
        if (!double.IsFinite(alpha) || alpha < 0) throw new ArgumentOutOfRangeException(nameof(alpha));
        if (!double.IsFinite(beta) || beta < 0) throw new ArgumentOutOfRangeException(nameof(beta));
        if (!double.IsFinite(c) || c <= 0) throw new ArgumentOutOfRangeException(nameof(c));
        this.alpha = alpha;
        this.beta = beta;
        this.c = c;
        kBeta = elastic.K * beta;
        threeG = 3 * elastic.G;
        h = threeG + alpha * kBeta;
        if (!double.IsFinite(h) || beta > 0 && kBeta == 0)
            throw new ArgumentOutOfRangeException(nameof(beta));
    }

    /// <summary>Полная деформация и принятая пластическая история. Касательная по строкам 6×6 либо пустой буфер.</summary>
    public MaterialResponse Evaluate(in Strain6 strain, in Strain6 plastic, Span<double> tangent = default)
    {
        if (!tangent.IsEmpty && tangent.Length != 36) throw new ArgumentException(null, nameof(tangent));
        if (!strain.IsFinite || !plastic.IsFinite) return new(Status.InvalidInput);

        var trial = elastic.Stress(strain - plastic);
        double p = trial.P;
        var s = trial.Deviator;
        double q = Math.Sqrt(1.5 * s.NormSquared);
        double ap = alpha * p;
        double f = q + ap - c;
        if (!double.IsFinite(f)) return new(Status.Overflow);
        if (f <= 0)
        {
            if (!tangent.IsEmpty && !WriteTangent(tangent, default, 1, 0)) return new(Status.Overflow);
            return new(Status.Success, Branch.Elastic, trial, plastic, f, 0, f, f == 0);
        }

        double lambda = f / h;
        double qEnd = q - threeG * lambda;
        if (!double.IsFinite(qEnd)) return new(Status.Overflow);
        bool fixedLimit = kBeta == 0 && ap >= c;
        Stress6 stress;
        Branch branch;
        if (qEnd > 0 && !fixedLimit)
        {
            branch = Branch.Smooth;
            stress = s.ScaleAndShift(qEnd / q, p - kBeta * lambda);
        }
        else
        {
            branch = Branch.Apex;
            if (alpha == 0) return new(Status.InvalidReturn);
            double peak = c / alpha;
            if (kBeta == 0)
            {
                if (ap > c) return new(Status.NoSolution);
                if (ap < c) return new(Status.InvalidReturn);
                if (!tangent.IsEmpty) return new(Status.NoTangent);
                lambda = q / threeG;
            }
            else
            {
                lambda = (p - peak) / kBeta;
                if (lambda + Tolerance * Math.Max(1, lambda) < q / threeG)
                    return new(Status.InvalidReturn);
            }
            stress = new(peak, peak, peak);
        }

        var next = strain - elastic.Strain(stress);
        double end = stress.Q + alpha * stress.P - c;
        if (!next.IsFinite || !double.IsFinite(end) || !double.IsFinite(lambda)) return new(Status.Overflow);
        double scale = Math.Max(Math.Max(1, c), Math.Max(q, Math.Max(Math.Abs(ap), f)));
        if (lambda < 0 || Math.Abs(end) > Tolerance * scale) return new(Status.InvalidReturn);
        double volume = beta * lambda;
        double error = (next - plastic).Trace - volume;
        if (!double.IsFinite(error)) return new(Status.Overflow);
        double strainScale = Math.Max(1, Math.Max(volume, Math.Max(MaxNormal(next), MaxNormal(plastic))));
        if (Math.Abs(error) > Tolerance * strainScale) return new(Status.InvalidReturn);
        if (!tangent.IsEmpty)
        {
            if (branch == Branch.Apex) tangent.Clear();
            else if (!WriteTangent(tangent, s.ScaleAndShift(1 / q, 0), qEnd / q, 1 / h))
                return new(Status.Overflow);
        }
        return new(Status.Success, branch, stress, next, f, lambda, end, qEnd == 0 || fixedLimit);
    }

    private static double MaxNormal(in Strain6 e) =>
        Math.Max(Math.Abs(e.Xx), Math.Max(Math.Abs(e.Yy), Math.Abs(e.Zz)));

    // n = sₜ/qₜ, dqₜ/dεⱼ = 3G nⱼ с учётом инженерных сдвигов.
    // В упругой ветви a = 1 и dλ = 0. В пластической учитываем поворот девиатора.
    private bool WriteTangent(Span<double> d, in Stress6 n, double a, double inverseH)
    {
        double g = a * elastic.G;
        double v = elastic.K - 2 * g / 3;
        for (int i = 0; i < 6; i++)
        {
            double flow = (threeG * n[i] + (i < 3 ? kBeta : 0)) * inverseH;
            double normal = i < 3 ? v : 0;
            if (inverseH != 0) normal -= flow * alpha * elastic.K;
            double radial = threeG * ((1 - a) * n[i] - flow);
            // |nⱼ| ≤ 1. Проверяем верхнюю границу для всех элементов строки.
            if (!double.IsFinite(Math.Abs(normal) + Math.Abs(radial) + 2 * g)) return false;
            int row = 6 * i;
            d[row] = normal + radial * n.Xx;
            d[row + 1] = normal + radial * n.Yy;
            d[row + 2] = normal + radial * n.Zz;
            d[row + 3] = radial * n.Xy;
            d[row + 4] = radial * n.Yz;
            d[row + 5] = radial * n.Xz;
            d[row + i] += i < 3 ? 2 * g : g;
        }
        return true;
    }
}
