namespace CSfea.Materials;

public enum Status { Uninitialized, Success, InvalidInput, Overflow, NoSolution, InvalidReturn, NoTangent }
public enum Branch { None, Elastic, Smooth, Apex }

/// <summary>Пробный отклик ДП. Численные поля действительны только при успешном статусе.</summary>
public readonly record struct MaterialResponse(Status Status, Branch Branch = Branch.None,
    Stress6 Stress = default, Strain6 Plastic = default, double TrialYield = 0,
    double Lambda = 0, double Yield = 0, bool OnTransition = false);

/// <summary>Идеальная пластичность Друкера — Прагера. f = q + αp − c, g = q + βp.</summary>
public sealed class DruckerPrager : IMaterial3D<Strain6>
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
        double f = kBeta == 0 || ap > c/2 ? q + (ap - c) : q + ap - c;
        if (!double.IsFinite(f)) return new(Status.Overflow);
        if (f <= 0)
        {
            if (!tangent.IsEmpty && !RadialTangent.Write(tangent, elastic, default, 1, 0)) return new(Status.Overflow);
            return new(Status.Success, Branch.Elastic, trial, plastic, f, 0, f, f == 0);
        }

        double lambda = f / h;
        // При постоянном давлении или цилиндрической поверхности радиус известен.
        // Разность q и 3Gλ может округлиться в нуль даже при c > αp.
        double qEnd = kBeta == 0 || alpha == 0 ? c - ap : q - threeG * lambda;
        if (alpha > 0 && kBeta > 0 && Math.Abs(qEnd) < q/16)
        {
            // У вершины вычитание q−3Gλ теряет даже знак. Вычисляем
            // [3G(c−αp)+αKβq]/h с компенсацией округления произведений и разности.
            double gap = c-ap, part = gap-c;
            double gapError = (c-(gap-part)) + (-ap-part) - Math.FusedMultiplyAdd(alpha,p,-ap);
            double coupling = alpha*kBeta, term = coupling*q;
            double correction = Math.FusedMultiplyAdd(coupling,q,-term)
                + Math.FusedMultiplyAdd(alpha,kBeta,-coupling)*q + threeG*gapError;
            double numerator = Math.FusedMultiplyAdd(threeG,gap,term)+correction;
            if (double.IsFinite(numerator) && double.IsNormal(term)) qEnd = numerator/h;
        }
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
            else if (!RadialTangent.Write(tangent, elastic, s.ScaleAndShift(1 / q, 0), qEnd / q, 1 / h, alpha, kBeta))
                return new(Status.Overflow);
        }
        return new(Status.Success, branch, stress, next, f, lambda, end, qEnd == 0 || fixedLimit);
    }

    private static double MaxNormal(in Strain6 e) =>
        Math.Max(Math.Abs(e.Xx), Math.Max(Math.Abs(e.Yy), Math.Abs(e.Zz)));

    /// <summary>Начальная пластическая деформация равна нулю.</summary>
    public Strain6 Initial => default;

    MaterialTrial<Strain6> IMaterial3D<Strain6>.Evaluate(in Strain6 strain, in Strain6 state, Span<double> tangent)
    {
        var a = Evaluate(strain, state, tangent);
        return new(a.Status, a.Branch, a.Stress, a.Plastic, a.OnTransition);
    }
}
