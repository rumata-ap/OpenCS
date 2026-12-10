using System;
using System.Collections.Generic;
using System.Linq;
using CScore.Sp63.Normal;

namespace CScore.Design;

/// <summary>
/// Оценка и поиск продольной арматуры по НДМ: критерий прочности точки
/// <see cref="NdmStrengthCheck"/> плюс конструктивные ограничения
/// (минимальный/максимальный процент, расстояние в свету).
/// </summary>
public sealed class RebarDesignSolver
{
    RebarDesignSectionBuilder? _builder;
    RebarDesignModel? _model;

    /// <summary>
    /// Оценивает вариант армирования по набору сочетаний: собирает сечение,
    /// проверяет каждый набор по НДМ и конструктивные ограничения.
    /// </summary>
    /// <param name="model">Модель раскладки.</param>
    /// <param name="options">Параметры подбора.</param>
    /// <param name="candidate">Проверяемый вариант армирования.</param>
    /// <param name="loads">Сочетания усилий (N, Mx, My).</param>
    public CandidateEvaluation Evaluate(RebarDesignModel model, RebarDesignOptions options,
        RebarDesignCandidate candidate, IReadOnlyList<LoadItem> loads)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(loads);

        _model = model;
        _builder = new RebarDesignSectionBuilder(model);
        var section = _builder.Build(candidate);
        var zones = BuildZones(model, candidate);
        double totalArea = zones.Sum(z => z.AreaM2);
        double concreteArea = model.Layout.ConcreteAreaM2;
        double percent = concreteArea > 1e-12 ? totalArea / concreteArea * 100.0 : 0;

        var areas = AreaLimits(options, loads, model.Layout);
        bool percentOk = totalArea >= areas.MinM2 - 1e-12 && totalArea <= areas.MaxM2 + 1e-12;

        double worstUtilization = 0;
        LoadItem? worstLoad = null;
        var worstGoverning = RebarDesignGoverning.None;
        bool allPassed = true;

        for (int i = 0; i < loads.Count; i++)
        {
            var load = loads[i];
            var result = NdmStrengthCheck.Evaluate(section, load, options.CalcType, options.Ten,
                options.SolverTol, options.SolverMaxIter, options.SolverH);
            double utilization = result.Converged ? result.Utilization : double.PositiveInfinity;
            var governing = GoverningOf(result);
            bool passed = result.Converged && result.StrengthOk
                && utilization <= 1.0 + options.UtilizationTolerance;
            if (!passed) allPassed = false;
            if (worstLoad is null || utilization > worstUtilization)
            {
                worstUtilization = utilization;
                worstLoad = load;
                worstGoverning = governing;
            }
        }

        return new CandidateEvaluation(allPassed && percentOk, worstUtilization, worstLoad,
            worstGoverning, zones, totalArea, percent);
    }

    /// <summary>Предельные площади армирования по проценту, м².</summary>
    static (double MinM2, double MaxM2) AreaLimits(RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads, RebarDesignLayout layout)
    {
        double minPercent = options.MinPercentOverride
            ?? (loads.Any(l => l.N < 0)
                ? Sp63NormalConstructiveReinforcement.MinPercentForCompression(
                    options.L0xM > 0 ? options.L0xM : null, layout.HeightM) ?? 0.1
                : 0.1);
        double minArea = minPercent / 100.0 * layout.ConcreteAreaM2;
        double maxArea = options.MaxPercent / 100.0 * layout.ConcreteAreaM2;
        return (minArea, maxArea);
    }

    /// <summary>Определяющий критерий по результату точки.</summary>
    static RebarDesignGoverning GoverningOf(NdmCheckResult result)
    {
        if (!result.Converged) return RebarDesignGoverning.None;
        if (!result.ConcreteOk && result.ConcreteRatio >= result.RebarRatio)
            return RebarDesignGoverning.Concrete;
        if (!result.RebarOk) return RebarDesignGoverning.Rebar;
        return result.ConcreteRatio >= result.RebarRatio
            ? RebarDesignGoverning.Concrete
            : RebarDesignGoverning.Rebar;
    }

    /// <summary>Результат по зонам варианта: площади, координаты, расстояние в свету.</summary>
    IReadOnlyList<RebarDesignZoneResult> BuildZones(RebarDesignModel model, RebarDesignCandidate candidate)
    {
        var zones = new List<RebarDesignZoneResult>();
        foreach (var kind in candidate.Zones.Keys.OrderBy(k => (int)k))
        {
            var choice = candidate.Zones[kind];
            if (choice.Count <= 0 || choice.DiameterMm <= 0) continue;

            var points = _builder!.PointsFor(kind, choice.Count);
            if (points.Count == 0) continue;
            double diameterM = choice.DiameterMm / 1000.0;
            double area = points.Count * Math.PI * diameterM * diameterM / 4.0;
            var edge = model.Layout.Edges.FirstOrDefault(e => e.Kind == kind);
            double? center = kind == RebarDesignZoneKind.Corner || edge is null
                ? null
                : (edge.IsHorizontal
                    ? (edge.StartY + edge.EndY) / 2
                    : (edge.StartX + edge.EndX) / 2);
            double? spacing = ClearSpacing(edge, choice, points.Count,
                candidate.Zones.TryGetValue(RebarDesignZoneKind.Corner, out var corner)
                    ? corner.DiameterMm / 1000.0 : null);
            zones.Add(new RebarDesignZoneResult(kind, choice.Count, choice.DiameterMm, area,
                points, center, spacing));
        }
        return zones;
    }

    /// <summary>Минимальное расстояние в свету между стержнями зоны, м.</summary>
    static double? ClearSpacing(RebarDesignEdge? edge, RebarDesignZoneChoice choice, int count,
        double? cornerDiameterM)
    {
        if (edge is null || count <= 0) return null;
        double diameterM = choice.DiameterMm / 1000.0;
        if (edge.CountIncludesEnds)
        {
            if (count < 2) return null;
            return edge.LengthM / (count - 1) - diameterM;
        }
        double step = edge.LengthM / (count + 1);
        double betweenIntermediates = step - diameterM;
        if (cornerDiameterM is not { } corner) return betweenIntermediates;
        return Math.Min(betweenIntermediates, step - (corner + diameterM) / 2);
    }
}
