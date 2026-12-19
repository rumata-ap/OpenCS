using System;
using System.Linq;
using System.Text.Json;
using CScore;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>
/// Обработчик задачи «Кривизна-момент (двухплоскостной изгиб)» — составная 4-участковая
/// диаграмма по п. 8.2.23-8.2.32 СП 63.13330 для произвольного направления изгиба.
/// </summary>
public sealed class MomentCurvatureBiaxialHandler : ITaskHandler
{
    /// <inheritdoc/>
    public string Kind => "moment_curvature_biaxial";

    /// <inheritdoc/>
    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item,
        CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin,
                pool: ctx?.Database?.Diagrams,
                rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);

            var parameters = MomentCurvatureBiaxialTaskParams.Parse(task.ParamsJson);
            var nMode = parameters.NMode == "proportional"
                ? CurvatureNMode.Proportional
                : CurvatureNMode.Constant;

            // Задача не ограничена 2-й ГПС (N/NL) — трещинообразование, текучесть и предел
            // несущей способности можно строить и на диаграммах 1-й ГПС (C/CL), поэтому
            // выбранный пользователем CalcType передаётся решателю напрямую, без подмены.
            var calcCrc = task.CalcType;
            var solver = new BiaxialCurvatureCurveSolver(section,
                calcCrc: calcCrc, calcService: calcCrc,
                solverTol: settings.NewtonTolerance,
                solverMaxIter: settings.NewtonMaxIter,
                solverH: settings.NewtonDeltaH,
                centralJacobian: settings.NewtonJacobian == "central",
                auxPointsPerSegment: parameters.ResolveAuxPointsPerSegment(),
                stepMode: parameters.ResolveStepMode(),
                elasticBaseWithoutRebar: settings.ElasticStiffnessWithoutRebar,
                cancellationToken: ctx?.CancellationToken ?? default);

            var result = solver.Compute(item.N, item.Mx, item.My, nMode, parameters.UsePsi);

            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                Status = result.Status,
                DataJson = JsonSerializer.Serialize(MomentCurvatureBiaxialJson.Build(result, new
                {
                    n0 = item.N, mx0 = item.Mx, my0 = item.My,
                    calc = calcCrc.ToString(), bare = settings.ElasticStiffnessWithoutRebar,
                    axial_start = result.AxialStartOnly, fallback = result.ReferenceFallback,
                    et = result.TensionLimit, ecr = result.TensionAtCracking,
                    ey = result.YieldLimit, es = result.StrainAtYield,
                    bar = PsiExample(section, result)
                }))
            };
        }
        catch (OperationCanceledException)
        {
            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag, Created = created,
                Status = "error", DataJson = JsonSerializer.Serialize(new { error = "Отменено" })
            };
        }
        catch (Exception ex)
        {
            return new CalcResult
            {
                TaskId = task.Id, TaskKind = task.Kind, TaskTag = task.Tag, Created = created,
                Status = "error", DataJson = JsonSerializer.Serialize(new { error = ex.Message })
            };
        }
    }
    // Для подстановки (8.161) сохраняем один наиболее растянутый стержень.
    // Обе плоскости локальны для области, в том числе в составном сечении.
    static object? PsiExample(CrossSection section, BiaxialCurvatureCurveResult result)
    {
        var point = result.Yield ?? (result.ReferenceFallback ? null : result.Ultimate);
        if (point is not { Converged: true, PsiActive: true } || result.CrackTransitionPoint is not {} transition)
            return null;

        static Kurvature Plane(BiaxialCurveScanPoint p) => new() { e0 = p.E0, ky = p.Ky, kz = p.Kz };
        object? example = null;
        double max = 0;
        foreach (var (before, now) in section.EnumerateAreas(Plane(transition)).Zip(section.EnumerateAreas(Plane(point))))
        {
            var (area, k) = now;
            if (area.Material?.Type is not (MatType.ReSteelF or MatType.ReSteelU)) continue;
            foreach (var f in area.Fibers)
            {
                if (f.TypeFiber != FiberType.point) continue;
                double Strain(Kurvature plane) => plane.e0 + plane.ky * f.Y + plane.kz * f.X;
                double eps = Strain(k), crc = Strain(before.Item2);
                double psi = f.Eps_p == 0 ? Curvature8232.PsiS(crc, eps) : Curvature8232.PsiSForCurrentPlane(crc, eps);
                if (eps <= max || psi >= 1 - 1e-12 || psi <= 0) continue;
                max = eps;
                example = new { stage = point.Segment, x = f.X, y = f.Y, k.e0, k.ky, k.kz, eps, crc, psi, ep = f.Eps_p };
            }
        }
        return example;
    }
}

/// <summary>JSON-контракт результата задачи moment_curvature_biaxial.</summary>
internal static class MomentCurvatureBiaxialJson
{
    public static object Build(BiaxialCurvatureCurveResult result, object? trace = null) => new
    {
        trace,
        n_mode = result.NMode == CurvatureNMode.Proportional ? "proportional" : "constant",
        use_psi = result.UsePsi,
        has_mx = result.HasMx,
        has_my = result.HasMy,
        ea0 = Math.Round(result.Ea0, 2),
        b0x = Math.Round(result.B0x, 4),
        b0y = Math.Round(result.B0y, 4),
        status = result.Status,
        cracked_at_zero_load = result.CrackedAtZeroLoad,
        cracking = PointJson(result.Cracking),
        crack_transition = PointJson(result.CrackTransitionPoint),
        yield_point = PointJson(result.Yield),
        ultimate = PointJson(result.Ultimate),
        ultimate_reference = PointJson(result.UltimateReference),
        points = result.Points.Select(PointJson)
    };

    static object? PointJson(BiaxialCurveScanPoint? p) => p == null ? null : new
    {
        n = p.N, mx = p.Mx, my = p.My,
        e0 = p.E0, ky = p.Ky, kz = p.Kz,
        segment = p.Segment,
        converged = p.Converged,
        psi_active = p.PsiActive,
        non_physical = p.NonPhysical
    };
}
