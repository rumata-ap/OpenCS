using CSground.Calculations.Sp22;
using CSground.Loads;

namespace CSground.Calculations.Subgrade;

/// <summary>Формула вычисления многослойных коэффициентов постели C1 и C2.</summary>
public enum SubgradeFormula
{
    /// <summary>П. Л. Пастернак (1954), гл. V, формулы (86)–(89).</summary>
    Pasternak = 0,
    /// <summary>К. Г. Шашкин (1999), формулы (6)–(7) с одометрическим модулем E_oed.</summary>
    Shashkin = 1
}

public readonly record struct BedLayer(double H, double E, double Nu)
{
    /// <summary>Податливость слоя по Пастернаку (86).</summary>
    public double Compliance => H * (1 - 2 * Nu * Nu) / E;

    /// <summary>Одометрический модуль слоя по Шашкину (1999): E_oed = E₀·(1−ν)/((1+ν)(1−2ν)).</summary>
    public double OedometricModulus => E * (1 - Nu) / ((1 + Nu) * (1 - 2 * Nu));

    /// <summary>Одометрическая податливость слоя h / E_oed.</summary>
    public double OedometricCompliance => H / OedometricModulus;

    /// <summary>Модуль сдвига слоя G = E₀ / (2·(1+ν)).</summary>
    public double ShearModulus => E / (2 * (1 + Nu));

    /// <summary>Податливость слоя для выбранной формулы.</summary>
    public double ComplianceOf(SubgradeFormula formula) =>
        formula == SubgradeFormula.Shashkin ? OedometricCompliance : Compliance;
}

public readonly record struct Moduli(double C1, double C2);

public interface ISubgradeModulusMethod
{
    Moduli Compute(double pressure, double settlement, IReadOnlyList<BedLayer> layers);
}

/// <summary>Пастернак, гл. V, (80), (82), (86)–(89) или Шашкин (1999), (6)–(7).
/// Метод 1 заменяет вертикальную жёсткость секущей по осадке.</summary>
public sealed class PasternakMethod(bool bySettlement, SubgradeFormula formula = SubgradeFormula.Pasternak) : ISubgradeModulusMethod
{
    public Moduli Compute(double pressure, double settlement, IReadOnlyList<BedLayer> layers)
    {
        if (layers.Count == 0 || layers.Any(l => !(l.H > 0 && l.E > 0 && l.Nu >= 0 && l.Nu < .5)))
            throw new ArgumentException(nameof(layers));
        double compliance = layers.Sum(l => l.ComplianceOf(formula)), psi = 1, c2 = 0;
        foreach (var l in layers)
        {
            double next = psi - l.ComplianceOf(formula) / compliance;
            c2 += l.ShearModulus * l.H * (psi * psi + psi * next + next * next) / 3;
            psi = next;
        }
        if (bySettlement && !(settlement > 0 && pressure >= 0)) throw new ArgumentException(nameof(settlement));
        return new(bySettlement ? pressure / settlement : 1 / compliance, c2);
    }
}

/// <summary>Строка развёртки НДС массива грунта по глубине по К. Г. Шашкину (1999, формула 8).
/// Сжимающие напряжения σzp и σx положительны (кПа), осадка w вниз положительна (мм).</summary>
public sealed record SoilDepthProfileRow(
    double Z,
    double H,
    double SigmaZpKpa,
    double SigmaXKpa,
    double WMm,
    double TauXzKpa,
    double TauYzKpa,
    double EoedKpa,
    double GKpa);

/// <summary>Развёртка поверхностного решения двухпараметрической модели на массив грунта по глубине (К. Г. Шашкин, 1999, ф. 8).</summary>
public static class ShashkinUnfolding
{
    /// <summary>Вычисляет профиль σzp(z), σx=σy(z), w(z), τxz(z), τyz(z) по глубине толщи.
    /// Единицы: слои (м, кПа), w0M (м, вниз положительно), pressureKpa (кПа), gradX/gradY (рад).</summary>
    public static SoilDepthProfileRow[] Compute(
        IReadOnlyList<BedLayer> layers,
        double w0M,
        double pressureKpa,
        double gradX = 0,
        double gradY = 0,
        double stepM = 0.25)
    {
        if (layers.Count == 0 || !(stepM > 0) || layers.Any(l => !(l.H > 0 && l.E > 0 && l.Nu >= 0 && l.Nu < .5)))
            throw new ArgumentException(nameof(layers));

        // Разбиваем геологические слои на расчётные подслои толщиной <= stepM.
        var sub = new List<BedLayer>();
        foreach (var l in layers)
        {
            int n = Math.Max(1, (int)Math.Ceiling(l.H / stepM));
            double dz = l.H / n;
            for (int k = 0; k < n; k++) sub.Add(new BedLayer(dz, l.E, l.Nu));
        }

        int m = sub.Count;
        var delta = new double[m + 1];
        for (int i = m - 1; i >= 0; i--)
            delta[i] = delta[i + 1] + sub[i].OedometricCompliance;
        double delta1 = delta[0];
        var phi = new double[m + 1];
        for (int i = 0; i <= m; i++) phi[i] = delta[i] / delta1;

        var moduli = new PasternakMethod(false, SubgradeFormula.Shashkin).Compute(0, 0, layers);
        double laplacian = moduli.C2 > 1e-12 ? (moduli.C1 * w0M - pressureKpa) / moduli.C2 : 0.0;

        // Интеграл I₁(z) = ∫₀ᶻ G·φ dζ (на подслое φ линейна => точная трапеция).
        var i1 = new double[m + 1];
        var i1Mid = new double[m];
        for (int i = 0; i < m; i++)
        {
            double g = sub[i].ShearModulus, h = sub[i].H;
            double phiMid = 0.5 * (phi[i] + phi[i + 1]);
            i1Mid[i] = i1[i] + g * (0.5 * h) * (0.5 * (phi[i] + phiMid));
            i1[i + 1] = i1[i] + g * h * phiMid;
        }

        // Интеграл I₂(z) = ∫_z^H (I₁(ζ) / E_oed(ζ)) dζ (на подслое I₁ квадратична => точная формула Симпсона).
        var i2 = new double[m + 1];
        for (int i = m - 1; i >= 0; i--)
        {
            double eOed = sub[i].OedometricModulus, h = sub[i].H;
            i2[i] = i2[i + 1] + (h / (6.0 * eOed)) * (i1[i] + 4.0 * i1Mid[i] + i1[i + 1]);
        }

        var rows = new SoilDepthProfileRow[m + 1];
        double z = 0;
        for (int i = 0; i <= m; i++)
        {
            var layer = sub[Math.Min(i, m - 1)];
            double nu = layer.Nu, g = layer.ShearModulus, eOed = layer.OedometricModulus;
            double sigmaZp = pressureKpa + laplacian * i1[i];
            double sigmaX = (nu / (1.0 - nu)) * sigmaZp;
            double wM = phi[i] * (w0M - laplacian * i2[0]) + laplacian * i2[i];
            double tauXz = g * phi[i] * gradX;
            double tauYz = g * phi[i] * gradY;
            double h = i == 0 ? 0.0 : sub[i - 1].H;
            rows[i] = new(z, h, sigmaZp, sigmaX, wM * 1000.0, tauXz, tauYz, eOed, g);
            if (i < m) z += sub[i].H;
        }
        return rows;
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
