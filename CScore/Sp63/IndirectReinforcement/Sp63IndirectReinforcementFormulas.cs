using System;

namespace CScore.Sp63.IndirectReinforcement;

/// <summary>
/// Чистые формулы учёта косвенного армирования по Приложению И СП 63.13330.2018 (в ред. Изм. № 1)
/// и формуле (8.86) для коэффициента косвенного армирования μs,xy.
/// </summary>
public static class Sp63IndirectReinforcementFormulas
{
    /// <summary>
    /// Коэффициент косвенного армирования μs,xy по формуле (8.86) СП 63.13330.2018:
    /// μs,xy = (nx·Asx·lx + ny·Asy·ly) / (Ab,loc,ef · s).
    /// </summary>
    public static double MuXy(Sp63IndirectMeshParams mesh)
    {
        if (mesh.Nx < 0) throw new ArgumentOutOfRangeException(nameof(mesh), "Число стержней nx не может быть отрицательным.");
        if (mesh.Ny < 0) throw new ArgumentOutOfRangeException(nameof(mesh), "Число стержней ny не может быть отрицательным.");
        EnsureNonNegativeFinite(mesh.Asx, nameof(mesh.Asx));
        EnsureNonNegativeFinite(mesh.Lx, nameof(mesh.Lx));
        EnsureNonNegativeFinite(mesh.Asy, nameof(mesh.Asy));
        EnsureNonNegativeFinite(mesh.Ly, nameof(mesh.Ly));
        EnsurePositiveFinite(mesh.AreaEf, nameof(mesh.AreaEf));
        EnsurePositiveFinite(mesh.Spacing, nameof(mesh.Spacing));

        double volumeX = mesh.Nx * mesh.Asx * mesh.Lx;
        double volumeY = mesh.Ny * mesh.Asy * mesh.Ly;
        return (volumeX + volumeY) / (mesh.AreaEf * mesh.Spacing);
    }

    /// <summary>
    /// Расчёт приведённых характеристик бетона с косвенным армированием по п. И.3–И.4
    /// (формулы (И.7)–(И.9), (И.11)–(И.13) в ред. Изм. № 1).
    /// </summary>
    /// <param name="rbKpa">Расчётное сопротивление исходного бетона сжатию Rb, кПа (положительное).</param>
    /// <param name="epsB0">Деформация в вершине исходного бетона εb0 (положительная или отрицательная — берётся модуль).</param>
    /// <param name="epsB2">Предельная деформация исходного бетона εb2 (положительная или отрицательная — берётся модуль).</param>
    /// <param name="muXy">Коэффициент косвенного армирования μxy (безразмерный, ≥ 0).</param>
    /// <param name="rsxyKpa">Расчётное сопротивление арматуры сеток косвенного армирования Rs,xy, кПа (положительное).</param>
    public static Sp63IndirectReinforcementResult Compute(
        double rbKpa,
        double epsB0,
        double epsB2,
        double muXy,
        double rsxyKpa)
    {
        EnsurePositiveFinite(rbKpa, nameof(rbKpa));
        double e0 = Math.Abs(epsB0);
        double e2 = Math.Abs(epsB2);
        EnsurePositiveFinite(e0, nameof(epsB0));
        EnsurePositiveFinite(e2, nameof(epsB2));
        EnsureNonNegativeFinite(muXy, nameof(muXy));
        EnsureNonNegativeFinite(rsxyKpa, nameof(rsxyKpa));

        // В формуле (И.12) СП 63 напряжения Rs,xy и Rb подставляются строго в МПа.
        double rbMpa = rbKpa / 1000.0;
        double rsxyMpa = rsxyKpa / 1000.0;

        double alphaRed = (muXy * rsxyMpa) / (rbMpa + 10.0);              // (И.12)
        double phi = 1.0 / (0.23 + alphaRed);                              // (И.11)
        double rbRedRawKpa = rbKpa + phi * muXy * rsxyKpa;                 // (И.7)
        double rbCapKpa = 2.0 * rbKpa;
        bool isCapped = rbRedRawKpa > rbCapKpa;
        double rbRedKpa = isCapped ? rbCapKpa : rbRedRawKpa;

        double epsB0Red = e0 + 0.02 * alphaRed;                            // (И.8)
        double epsB2Red = e2 * (epsB0Red / e0);                            // (И.9)
        double nu0 = rbKpa / rbRedKpa;                                     // (И.13)

        return new Sp63IndirectReinforcementResult(
            MuXy: muXy,
            AlphaRed: alphaRed,
            Phi: phi,
            RbRed: rbRedKpa,
            IsRbRedCapped: isCapped,
            EpsB0Red: epsB0Red,
            EpsB2Red: epsB2Red,
            Nu0: nu0);
    }

    static void EnsurePositiveFinite(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0.0)
            throw new ArgumentOutOfRangeException(name, $"Значение {name} должно быть конечным и больше нуля.");
    }

    static void EnsureNonNegativeFinite(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0.0)
            throw new ArgumentOutOfRangeException(name, $"Значение {name} должно быть конечным и неотрицательным.");
    }
}
