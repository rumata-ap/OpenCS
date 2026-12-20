using CSground.Calculations.Sp22;
using CSground.Loads;

namespace CSground.Calculations.Subgrade;

public readonly record struct BedLayer(double H, double E, double Nu)
{
    public double Compliance => H * (1 - 2 * Nu * Nu) / E;
}

public readonly record struct Moduli(double C1, double C2);

public interface ISubgradeModulusMethod
{
    Moduli Compute(double pressure, double settlement, IReadOnlyList<BedLayer> layers);
}

/// <summary>Пастернак, гл. V, (80), (82), (86)–(89). Метод 1 заменяет вертикальную жёсткость секущей по осадке СП 22.</summary>
public sealed class PasternakMethod(bool bySettlement) : ISubgradeModulusMethod
{
    public Moduli Compute(double pressure, double settlement, IReadOnlyList<BedLayer> layers)
    {
        if (layers.Count == 0 || layers.Any(l => !(l.H > 0 && l.E > 0 && l.Nu >= 0 && l.Nu < .5)))
            throw new ArgumentException(nameof(layers));
        double compliance = layers.Sum(l => l.Compliance), psi = 1, c2 = 0;
        foreach (var l in layers)
        {
            double next = psi - l.Compliance / compliance;
            c2 += l.E * l.H * (psi * psi + psi * next + next * next) / (6 * (1 + l.Nu));
            psi = next;
        }
        if (bySettlement && !(settlement > 0 && pressure >= 0)) throw new ArgumentException(nameof(settlement));
        return new(bySettlement ? pressure / settlement : 1 / compliance, c2);
    }
}

public sealed record CrossResult(Moduli[] Field, int Iterations, double Error, bool Converged);

/// <summary>Обратная связь с расчётом плиты. На каждом шаге требуется новый отпор и пересчёт осадки.</summary>
public static class CrossIteration
{
    /// <summary>Метод 3 для сетки плиты. Отпоры в кПа следуют порядку КЭ исходного поля.
    /// Соседние нагрузки при обновлении сохраняются. Пересчёт грунта выполняется методом 1.</summary>
    public static CrossResult Solve(SiteLoadField site, int target,
        Func<IReadOnlyList<Moduli>, double[]> platePressures,
        Func<SiteLoadField, GroundReport> soil, double tolerance = .001, int limit = 50, double relaxation = .5)
    {
        var f = site.Foundations.Single(t => t.FoundationId == target);
        if (f.SourceKind is not (LoadFieldSourceKind.SldMeshElements or LoadFieldSourceKind.FemReactions))
            throw new GroundInputException("GroundCalcCross");
        Moduli[] Calculate(SiteLoadField current)
        {
            var report = soil(current);
            if (report.Options.Method != 1 || report.Points.Length != f.Patches.Count)
                throw new GroundInputException("GroundCalcCross");
            return report.Points.Select(t => new Moduli(t.C1, t.C2)).ToArray();
        }
        return Run(Calculate(site), field =>
        {
            var q = platePressures(field);
            if (q.Length != f.Patches.Count || q.Any(v => !double.IsFinite(v) || v <= 0))
                throw new GroundInputException("GroundCalcCross");
            var elements = f.Patches.Select((p, i) => p with
            {
                PressureMin = q[i],
                PressureMax = q[i],
                PressureAvg = q[i],
                ForceN = p.Area * q[i],
                GradientX = 0,
                GradientY = 0
            }).ToArray();
            var revised = f with
            {
                Patches = elements,
                SourceKind = LoadFieldSourceKind.FemReactions,
                Summary = LoadFieldSummary.FromPatches(elements, f.Summary.FootprintArea)
            };
            var all = site.AllPatches.Where(t => t.FoundationId != target).Concat(elements).ToArray();
            return Calculate(site with
            {
                Foundations = site.Foundations.Select(t => t.FoundationId == target ? revised : t).ToArray(),
                AllPatches = all,
                Summary = LoadFieldSummary.FromPatches(all, site.Summary.FootprintArea)
            });
        }, tolerance, limit, relaxation);
    }

    public static CrossResult Run(Moduli[] initial, Func<IReadOnlyList<Moduli>, Moduli[]> solvePlateAndSoil,
        double tolerance = .001, int limit = 50, double relaxation = .5)
    {
        if (initial.Length == 0 || !(tolerance > 0 && limit > 0 && relaxation > 0 && relaxation <= 1))
            throw new ArgumentException(nameof(initial));
        var field = initial.ToArray();
        double error = 0;
        for (int i = 1; i <= limit; i++)
        {
            var next = solvePlateAndSoil(Array.AsReadOnly(field));
            if (next.Length != field.Length) throw new ArgumentException(nameof(next));
            error = 0;
            for (int j = 0; j < field.Length; j++)
            {
                var a = field[j]; var b = next[j];
                if (!(a.C1 > 0 && b.C1 > 0 && a.C2 >= 0 && b.C2 >= 0 && double.IsFinite(a.C1 + b.C1 + a.C2 + b.C2)))
                    throw new ArgumentException(nameof(next));
                error = Math.Max(error, Math.Abs(b.C1 / a.C1 - 1));
                field[j] = new(a.C1 + relaxation * (b.C1 - a.C1), a.C2 + relaxation * (b.C2 - a.C2));
            }
            if (error < tolerance) return new(field, i, error, true);
        }
        return new(field, limit, error, false);
    }
}
