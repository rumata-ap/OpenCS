using System;
using System.Linq;

namespace CScore.Design;

/// <summary>
/// Результат проверки прочности одной точки (сочетания усилий) по НДМ.
/// Деформации: сжатие бетона — отрицательные, растяжение арматуры — положительные.
/// </summary>
/// <param name="Converged">Найдена ли плоскость деформаций (сошёлся ли <see cref="StrainSolver"/>).</param>
/// <param name="Iterations">Число итераций решателя.</param>
/// <param name="Residual">Невязка по усилиям, кН (или кН·м).</param>
/// <param name="EpsConcreteCompression">Максимальная по модулю деформация сжатия бетона ε_b.</param>
/// <param name="EpsConcreteUlt">Предельная деформация сжатия бетона ε_b,ult по п. 8.1.30.</param>
/// <param name="EpsRebarTension">Максимальная деформация растяжения арматуры ε_s.</param>
/// <param name="EpsRebarUlt">Предельная деформация растяжения арматуры ε_s,ult по п. 8.1.30.</param>
/// <param name="ConcreteOk">Выполнено ли условие прочности бетона сжатой зоны.</param>
/// <param name="RebarOk">Выполнено ли условие прочности растянутой арматуры.</param>
/// <param name="Strain">Найденная плоскость деформаций.</param>
public sealed record NdmCheckResult(
    bool Converged, int Iterations, double Residual,
    double EpsConcreteCompression, double EpsConcreteUlt,
    double EpsRebarTension, double EpsRebarUlt,
    bool ConcreteOk, bool RebarOk, Kurvature Strain)
{
    /// <summary>Условие прочности выполнено (бетон и арматура) при сошедшемся НДС.</summary>
    public bool StrengthOk => Converged && ConcreteOk && RebarOk;

    /// <summary>Отношение ε_b/ε_b,ult (по модулю); 0 при несошедшемся НДС.</summary>
    public double ConcreteRatio => Converged && Math.Abs(EpsConcreteUlt) > 1e-12
        ? Math.Max(0, -EpsConcreteCompression) / Math.Abs(EpsConcreteUlt) : 0;

    /// <summary>Отношение ε_s/ε_s,ult (только растяжение); 0 при несошедшемся НДС.</summary>
    public double RebarRatio => Converged && EpsRebarUlt > 1e-12
        ? Math.Max(EpsRebarTension, 0) / EpsRebarUlt : 0;

    /// <summary>Максимальное из отношений по бетону и арматуре — запас по прочности точки.</summary>
    public double Utilization => Math.Max(ConcreteRatio, RebarRatio);
}

/// <summary>
/// Критерий прочности точки по нелинейной деформационной модели СП 63.13330:
/// <see cref="StrainSolver"/> находит плоскость деформаций, затем проверяются
/// предельные деформации бетона и арматуры по п. 8.1.30 (включая формулу 8.53).
/// Общий код для задач проверки прочности по НДМ и подбора продольной арматуры.
/// </summary>
public static class NdmStrengthCheck
{
    /// <summary>
    /// Проверяет прочность сечения по НДМ для одной строки усилий (п. 8.1.24, 8.1.30 СП 63).
    /// Диаграммы сечения должны быть построены заранее; <paramref name="section"/> меняет
    /// деформации волокон (<see cref="CrossSection.SetEps"/>), поэтому при параллельном расчёте
    /// передаётся клон.
    /// </summary>
    /// <param name="section">Сечение с построенными диаграммами.</param>
    /// <param name="item">Строка усилий (N, Mx, My).</param>
    /// <param name="calc">Тип расчёта (C, CL, N, NL).</param>
    /// <param name="ten">Учитывать ли растянутый бетон (для железобетона после трещин — false).</param>
    /// <param name="solverTol">Допуск решателя по невязке усилий.</param>
    /// <param name="maxIter">Максимальное число итераций решателя.</param>
    /// <param name="h">Шаг конечных разностей для якобиана.</param>
    public static NdmCheckResult Evaluate(CrossSection section, LoadItem item,
        CalcType calc, bool ten, double solverTol = 0.5, int maxIter = 60, double h = 1e-7)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(item);

        var solver = new StrainSolver(section, calc, ten: ten, tol: solverTol, maxIter: maxIter, h: h);
        var k = solver.Solve(item.N, item.Mx, item.My);

        if (!solver.Converged)
            return new NdmCheckResult(false, solver.Iterations, solver.Residual,
                0, 0, 0, 0, false, false, k);

        section.SetEps(k, calc, ten);

        var (epsConcreteMin, epsConcreteMax) = ComputeExtremeConcreteStrains(section, k);
        var (_, epsRebarMax) = ComputeExtremeRebarStrains(section, k);

        double epsConcreteUlt = ResolveConcreteEpsUlt(section, calc, epsConcreteMin, epsConcreteMax);
        double epsRebarUlt = ResolveRebarEpsUlt(section, calc);

        bool concreteOk = Math.Max(0, -epsConcreteMin) <= Math.Abs(epsConcreteUlt) + 1e-10;
        bool rebarOk = epsRebarMax <= epsRebarUlt + 1e-10;

        return new NdmCheckResult(true, solver.Iterations, solver.Residual,
            epsConcreteMin, epsConcreteUlt, epsRebarMax, epsRebarUlt, concreteOk, rebarOk, k);
    }

    /// <summary>
    /// Экстремальные деформации бетона (сжатие — min, растяжение — max)
    /// по вершинам контуров Hull.
    /// </summary>
    static (double min, double max) ComputeExtremeConcreteStrains(CrossSection section, Kurvature k)
    {
        double min = 0, max = 0;
        bool found = false;
        foreach (var (area, ka) in section.EnumerateAreas(k))
        {
            if (area.Material?.Type != MatType.Concrete) continue;
            if (area.Hull == null) continue;
            var xs = area.Hull.X; var ys = area.Hull.Y;
            for (int i = 0; i < xs.Count; i++)
            {
                double eps = ka.e0 + ka.ky * ys[i] + ka.kz * xs[i];
                if (!found) { min = max = eps; found = true; }
                else { if (eps < min) min = eps; if (eps > max) max = eps; }
            }
        }
        return (min, max);
    }

    /// <summary>
    /// Экстремальные деформации арматуры (растяжение — max)
    /// по точечным волокнам.
    /// </summary>
    static (double min, double max) ComputeExtremeRebarStrains(CrossSection section, Kurvature k)
    {
        double min = 0, max = 0;
        bool found = false;
        foreach (var (area, ka) in section.EnumerateAreas(k))
        {
            foreach (var f in area.Fibers.Where(f => f.TypeFiber == FiberType.point))
            {
                double eps = ka.e0 + ka.ky * f.Y + ka.kz * f.X;
                if (!found) { min = max = eps; found = true; }
                else { if (eps < min) min = eps; if (eps > max) max = eps; }
            }
        }
        return (min, max);
    }

    /// <summary>
    /// Предельная деформация сжатия бетона ε_b,ult по п.8.1.30 СП63.13330.
    /// При двузначной эпюре (изгиб, внецентренное сжатие/растяжение с большими эксцентриситетами):
    ///   ε_b,ult = ε_b2 (предельная деформация диаграммы).
    /// При однозначной эпюре (всё сечение в сжатии):
    ///   ε_b,ult = ε_b2 - (ε_b2 - ε_b0) * ε_1/ε_2,
    /// где ε_1, ε_2 — деформации на противоположных гранях (|ε_2| ≥ |ε_1|).
    /// </summary>
    static double ResolveConcreteEpsUlt(CrossSection section, CalcType calc,
        double epsConcreteMin, double epsConcreteMax)
    {
        if (epsConcreteMax <= 0)
        {
            double eps1 = Math.Abs(epsConcreteMax);
            double eps2 = Math.Abs(epsConcreteMin);

            double eb2 = double.NaN, eb0 = double.NaN;
            foreach (var area in section.Areas)
            {
                if (area.Material?.Type != MatType.Concrete) continue;
                if (!area.Diagramms.TryGetValue(calc, out var dgr)) continue;
                if (dgr.Ic.X.Length == 0) continue;

                eb2 = dgr.Ic.X.Min();
                var ch = calc switch
                {
                    CalcType.C => area.Material.C,
                    CalcType.CL => area.Material.CL,
                    CalcType.N => area.Material.N,
                    CalcType.NL => area.Material.NL,
                    _ => area.Material.C
                };
                if (ch != null && double.IsFinite(ch.Ec0) && ch.Ec0 < 0)
                    eb0 = ch.Ec0;
                else
                    eb0 = eb2;
                break;
            }

            if (!double.IsFinite(eb2)) return -0.0035;

            if (eps2 > 1e-12 && double.IsFinite(eb0))
                return eb2 - (eb2 - eb0) * (eps1 / eps2);
            return eb2;
        }
        else
        {
            double eb2 = double.NaN;
            foreach (var area in section.Areas)
            {
                if (area.Material?.Type != MatType.Concrete) continue;
                if (!area.Diagramms.TryGetValue(calc, out var dgr)) continue;
                if (dgr.Ic.X.Length == 0) continue;

                eb2 = dgr.Ic.X.Min();
                break;
            }
            return double.IsFinite(eb2) ? eb2 : -0.0035;
        }
    }

    /// <summary>
    /// Предельная деформация растяжения арматуры ε_s,ult по п.8.1.30 СП63.13330:
    ///   0,025 — для арматуры с физическим пределом текучести (ReSteelF);
    ///   0,015 — для арматуры с условным пределом текучести (ReSteelU).
    /// </summary>
    static double ResolveRebarEpsUlt(CrossSection section, CalcType calc)
    {
        double maxEps = double.NaN;
        foreach (var area in section.Areas)
        {
            if (area.Material == null) continue;
            if (area.Material.Type != MatType.ReSteelF && area.Material.Type != MatType.ReSteelU)
                continue;

            var ch = calc switch
            {
                CalcType.C => area.Material.C,
                CalcType.CL => area.Material.CL,
                CalcType.N => area.Material.N,
                CalcType.NL => area.Material.NL,
                _ => area.Material.C
            };
            if (ch != null && double.IsFinite(ch.Et2) && ch.Et2 > 0)
            {
                maxEps = ch.Et2;
                break;
            }

            if (area.Diagramms.TryGetValue(calc, out var dgr) && dgr.It.X.Length > 0)
            {
                double dMax = dgr.It.X.Max();
                if (double.IsFinite(dMax) && dMax > 0)
                {
                    maxEps = dMax;
                    break;
                }
            }

            maxEps = area.Material.Type == MatType.ReSteelU ? 0.015 : 0.025;
            break;
        }
        return double.IsFinite(maxEps) ? maxEps : 0.025;
    }
}
