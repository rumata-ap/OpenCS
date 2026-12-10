using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
        if (options.EtaEnabled)
            throw new NotSupportedException("Учёт η по п. 8.1.15 — Task 9.");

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
        int? worstIndex = null;
        bool allPassed = true;
        var combinations = new List<RebarDesignCombinationResult>(loads.Count);

        for (int i = 0; i < loads.Count; i++)
        {
            var load = loads[i];
            var result = NdmStrengthCheck.Evaluate(section, load, options.CalcType, options.Ten,
                options.SolverTol, options.SolverMaxIter, options.SolverH);
            double utilization = result.Converged ? result.Utilization : double.MaxValue;
            var governing = GoverningOf(result);
            bool passed = result.Converged && result.StrengthOk
                && utilization <= 1.0 + options.UtilizationTolerance;
            combinations.Add(new RebarDesignCombinationResult(i, load.Label, load.N, load.Mx, load.My,
                passed, utilization, governing));
            if (!passed) allPassed = false;
            if (worstLoad is null || utilization > worstUtilization)
            {
                worstUtilization = utilization;
                worstLoad = load;
                worstGoverning = governing;
                worstIndex = i;
            }
        }

        return new CandidateEvaluation(allPassed && percentOk, worstUtilization, worstLoad,
            worstGoverning, zones, totalArea, percent)
        {
            Combinations = combinations,
            WorstCombinationIndex = worstIndex,
        };
    }

    /// <summary>
    /// Ищет минимальное по площади армирование, проходящее все сочетания
    /// и конструктивные ограничения. Одноосный режим — перебор верх/низ
    /// по возрастанию суммарной площади.
    /// </summary>
    /// <param name="model">Модель раскладки.</param>
    /// <param name="options">Параметры подбора.</param>
    /// <param name="loads">Сочетания усилий.</param>
    /// <param name="cancellationToken">Отмена поиска.</param>
    public RebarDesignResult Solve(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loads);

        var watch = Stopwatch.StartNew();
        if (loads.Count == 0)
            return RebarDesignResult.NotApplicable("Нет сочетаний усилий для подбора.");
        return model.Layout.IsBiaxial
            ? SolveBiaxial(model, options, loads, watch, cancellationToken)
            : SolveUniaxial(model, options, loads, watch, cancellationToken);
    }

    /// <summary>Одноосный поиск: две зоны (верх/низ), полные ряды.</summary>
    RebarDesignResult SolveUniaxial(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads, Stopwatch watch, CancellationToken cancellationToken)
    {
        var layout = model.Layout;
        var bottomEdge = layout.Edges.FirstOrDefault(e => e.Kind == RebarDesignZoneKind.EdgeBottom);
        var topEdge = layout.Edges.FirstOrDefault(e => e.Kind == RebarDesignZoneKind.EdgeTop);
        if (bottomEdge is null || topEdge is null)
            return RebarDesignResult.NotApplicable("В раскладке нет верхней и нижней граней.");

        var bottomChoices = Choices(bottomEdge, options);
        var topChoices = Choices(topEdge, options);
        if (bottomChoices.Count == 0 || topChoices.Count == 0)
            return NotPassed(model, "Ни один вариант армирования не помещается по ширине грани.",
                null, 0, watch);

        bool symmetric = options.Symmetry is RebarDesignSymmetry.Mx or RebarDesignSymmetry.Both;
        var pairs = new List<(RebarDesignZoneChoice Bottom, RebarDesignZoneChoice Top, double Area)>();
        if (symmetric)
        {
            foreach (var choice in bottomChoices)
                pairs.Add((choice, choice, 2 * AreaOf(choice)));
        }
        else
        {
            foreach (var bottom in bottomChoices)
                foreach (var top in topChoices)
                    pairs.Add((bottom, top, AreaOf(bottom) + AreaOf(top)));
        }
        pairs.Sort((a, b) =>
        {
            int byArea = a.Area.CompareTo(b.Area);
            if (byArea != 0) return byArea;
            int byCount = (a.Bottom.Count + a.Top.Count).CompareTo(b.Bottom.Count + b.Top.Count);
            return byCount != 0 ? byCount : a.Bottom.DiameterMm.CompareTo(b.Bottom.DiameterMm);
        });

        return SearchPairs(model, options, loads, pairs, watch, cancellationToken);
    }

    /// <summary>Перебор вариантов одноосной раскладки по возрастанию площади.</summary>
    RebarDesignResult SearchPairs(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads,
        IReadOnlyList<(RebarDesignZoneChoice Bottom, RebarDesignZoneChoice Top, double Area)> pairs,
        Stopwatch watch, CancellationToken cancellationToken)
    {
        int variants = 0;
        CandidateEvaluation? best = null;
        foreach (var (bottom, top, _) in pairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = new RebarDesignCandidate(
                new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
                {
                    [RebarDesignZoneKind.EdgeBottom] = bottom,
                    [RebarDesignZoneKind.EdgeTop] = top,
                });
            var eval = Evaluate(model, options, candidate, loads);
            variants++;
            if (eval.Passed)
                return Ok(model, eval, variants, watch);

            if (best is null || eval.Utilization < best.Utilization)
                best = eval;
        }

        return NotPassed(model, "Ни один вариант армирования не прошёл все сочетания.",
            best, variants, watch);
    }

    /// <summary>Двухосный поиск (реализуется отдельной задачей плана).</summary>
    RebarDesignResult SolveBiaxial(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads, Stopwatch watch, CancellationToken cancellationToken)
        => RebarDesignResult.NotApplicable("Двухосный подбор ещё не реализован.");

    /// <summary>Допустимые по расстоянию в свету варианты зоны, по возрастанию площади.</summary>
    List<RebarDesignZoneChoice> Choices(RebarDesignEdge edge, RebarDesignOptions options,
        double? cornerDiameterM = null)
    {
        var list = new List<RebarDesignZoneChoice>();
        int minCount = Math.Max(options.MinCount, 1);
        foreach (int diameterMm in options.DiametersMm.Distinct().OrderBy(d => d))
        {
            if (diameterMm <= 0) continue;
            double diameterM = diameterMm / 1000.0;
            for (int count = minCount; count <= options.MaxCount; count++)
            {
                if (!FitsSpacing(edge, count, diameterM, cornerDiameterM, options.MinSpacingM))
                    continue;
                list.Add(new RebarDesignZoneChoice(count, diameterMm));
            }
        }
        list.Sort((a, b) =>
        {
            int byArea = AreaOf(a).CompareTo(AreaOf(b));
            if (byArea != 0) return byArea;
            int byCount = a.Count.CompareTo(b.Count);
            return byCount != 0 ? byCount : a.DiameterMm.CompareTo(b.DiameterMm);
        });
        return list;
    }

    /// <summary>Помещаются ли стержни зоны с требуемым расстоянием в свету.</summary>
    static bool FitsSpacing(RebarDesignEdge edge, int count, double diameterM,
        double? cornerDiameterM, double minSpacingM)
    {
        if (count <= 0) return false;
        if (edge.CountIncludesEnds)
        {
            if (count == 1) return diameterM <= edge.LengthM;
            double step = edge.LengthM / (count - 1);
            return step - diameterM >= minSpacingM - 1e-12;
        }
        double intermediateStep = edge.LengthM / (count + 1);
        double clearBetween = intermediateStep - diameterM;
        double clearCorner = cornerDiameterM is { } corner
            ? intermediateStep - (corner + diameterM) / 2
            : double.MaxValue;
        return Math.Min(clearBetween, clearCorner) >= minSpacingM - 1e-12;
    }

    /// <summary>Площадь зоны, м².</summary>
    static double AreaOf(RebarDesignZoneChoice choice)
    {
        double diameterM = choice.DiameterMm / 1000.0;
        return choice.Count * Math.PI * diameterM * diameterM / 4.0;
    }

    /// <summary>Результат успешного подбора.</summary>
    static RebarDesignResult Ok(RebarDesignModel model, CandidateEvaluation eval,
        int variants, Stopwatch watch) => new()
    {
        Status = RebarDesignStatus.Ok,
        Zones = eval.Zones,
        TotalAreaM2 = eval.TotalAreaM2,
        Percent = eval.Percent,
        Utilization = eval.Utilization,
        WorstCombinationIndex = eval.WorstCombinationIndex,
        Combinations = eval.Combinations,
        VariantsChecked = variants,
        Elapsed = watch.Elapsed,
        IsBiaxial = model.Layout.IsBiaxial,
        CoverM = model.Layout.Edges.FirstOrDefault()?.CoverM ?? 0,
    };

    /// <summary>Результат неудачного подбора с лучшим найденным вариантом.</summary>
    static RebarDesignResult NotPassed(RebarDesignModel model, string reason,
        CandidateEvaluation? best, int variants, Stopwatch watch) => new()
    {
        Status = RebarDesignStatus.NotPassed,
        Reason = reason,
        Zones = best?.Zones ?? [],
        TotalAreaM2 = best?.TotalAreaM2 ?? 0,
        Percent = best?.Percent ?? 0,
        Utilization = best?.Utilization ?? 0,
        WorstCombinationIndex = best?.WorstCombinationIndex,
        Combinations = best?.Combinations ?? [],
        VariantsChecked = variants,
        Elapsed = watch.Elapsed,
        IsBiaxial = model.Layout.IsBiaxial,
        CoverM = model.Layout.Edges.FirstOrDefault()?.CoverM ?? 0,
    };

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
