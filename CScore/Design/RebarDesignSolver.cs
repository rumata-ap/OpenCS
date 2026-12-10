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
            double mx = load.Mx, my = load.My;
            if (options.EtaEnabled)
            {
                var (mxEff, myEff, stable) = ApplyEta(section, load, options);
                if (!stable)
                {
                    combinations.Add(new RebarDesignCombinationResult(i, load.Label,
                        load.N, load.Mx, load.My, false, double.MaxValue, RebarDesignGoverning.Stability));
                    allPassed = false;
                    if (worstLoad is null || double.MaxValue > worstUtilization)
                    {
                        worstUtilization = double.MaxValue;
                        worstLoad = load;
                        worstGoverning = RebarDesignGoverning.Stability;
                        worstIndex = i;
                    }
                    continue;
                }
                mx = mxEff;
                my = myEff;
            }

            var checkLoad = mx == load.Mx && my == load.My
                ? load : new LoadItem { N = load.N, Mx = mx, My = my, Label = load.Label };
            var result = NdmStrengthCheck.Evaluate(section, checkLoad, options.CalcType, options.Ten,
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

    /// <summary>
    /// Двухосный поиск: контурная раскладка, локальный подъём по дискретным вариантам
    /// зон с проверкой активного набора сочетаний и финальной полной проверкой.
    /// </summary>
    RebarDesignResult SolveBiaxial(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads, Stopwatch watch, CancellationToken cancellationToken)
    {
        var layout = model.Layout;
        var horizontalEdge = layout.Edges.FirstOrDefault(e => e.Kind == RebarDesignZoneKind.EdgeTop);
        var verticalEdge = layout.Edges.FirstOrDefault(e => e.Kind == RebarDesignZoneKind.EdgeLeft);
        if (horizontalEdge is null || verticalEdge is null)
            return RebarDesignResult.NotApplicable("В раскладке нет граней для контурного армирования.");

        bool symmetricMx = options.Symmetry is RebarDesignSymmetry.Mx or RebarDesignSymmetry.Both;
        bool symmetricMy = options.Symmetry is RebarDesignSymmetry.My or RebarDesignSymmetry.Both;

        var cornerChoices = CornerChoices(options);
        if (cornerChoices.Count == 0)
            return NotPassed(model, "Сортамент диаметров пуст.", null, 0, watch);
        double maxCornerDiameterM = cornerChoices.Max(c => c.DiameterMm) / 1000.0;
        var horizontalChoices = Choices(horizontalEdge, options, maxCornerDiameterM);
        var verticalChoices = Choices(verticalEdge, options, maxCornerDiameterM);
        if (horizontalChoices.Count == 0 || verticalChoices.Count == 0)
            return NotPassed(model, "Ни один вариант армирования не помещается по граням.",
                null, 0, watch);

        var active = ActiveIndices(loads);
        int variants = 0;
        CandidateEvaluation? best = null;
        var state = new int[5];

        for (int round = 0; round < 3; round++)
        {
            var activeLoads = active.Select(i => loads[i]).ToList();
            var current = (int[])state.Clone();
            var currentEval = EvaluateState(model, options, current, cornerChoices,
                horizontalChoices, verticalChoices, symmetricMx, symmetricMy, activeLoads);
            variants++;

            while (!currentEval.Passed && variants < MaxEvaluations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (next, nextEval) = BestNeighbor(model, options, current, currentEval,
                    cornerChoices, horizontalChoices, verticalChoices,
                    symmetricMx, symmetricMy, activeLoads, ref variants);
                if (next is null) break;
                if (!nextEval.Passed && nextEval.Utilization >= currentEval.Utilization - 1e-9)
                    break;
                current = next;
                currentEval = nextEval;
            }
            state = current;

            var fullEval = EvaluateState(model, options, state, cornerChoices,
                horizontalChoices, verticalChoices, symmetricMx, symmetricMy, loads);
            variants++;
            if (best is null || fullEval.Utilization < best.Utilization ||
                (fullEval.Passed && !best.Passed))
                best = fullEval;
            if (fullEval.Passed)
                return Ok(model, fullEval, variants, watch);

            var failing = fullEval.Combinations.Where(c => !c.Passed).Select(c => c.Index).ToList();
            int added = failing.Count(i => !active.Contains(i));
            if (added == 0) break;
            active = active.Concat(failing).Distinct().OrderBy(i => i).ToList();
        }

        return NotPassed(model, "Ни один вариант армирования не прошёл все сочетания.",
            best, variants, watch);
    }

    /// <summary>Максимум оценок вариантов в двухосном поиске.</summary>
    const int MaxEvaluations = 400;

    /// <summary>Варианты угловой зоны: один стержень на угол, диаметр из сортамента.</summary>
    static List<RebarDesignZoneChoice> CornerChoices(RebarDesignOptions options)
        => options.DiametersMm.Distinct().Where(d => d > 0).OrderBy(d => d)
            .Select(d => new RebarDesignZoneChoice(1, d)).ToList();

    /// <summary>
    /// Соседи текущего состояния по увеличению одной зоны; лучший — проходящий с минимальной
    /// площадью, иначе с минимальным запасом.
    /// </summary>
    (int[]? State, CandidateEvaluation Eval) BestNeighbor(RebarDesignModel model,
        RebarDesignOptions options, int[] current, CandidateEvaluation currentEval,
        List<RebarDesignZoneChoice> cornerChoices, List<RebarDesignZoneChoice> horizontalChoices,
        List<RebarDesignZoneChoice> verticalChoices, bool symmetricMx, bool symmetricMy,
        IReadOnlyList<LoadItem> activeLoads, ref int variants)
    {
        var limits = new[] { cornerChoices.Count, horizontalChoices.Count,
            horizontalChoices.Count, verticalChoices.Count, verticalChoices.Count };
        var activeVars = new List<int> { 0, 1 };
        if (!symmetricMx) activeVars.Add(2);
        activeVars.Add(3);
        if (!symmetricMy) activeVars.Add(4);

        int[]? bestState = null;
        CandidateEvaluation? bestEval = null;
        double bestArea = double.MaxValue;
        foreach (int variable in activeVars)
        {
            if (current[variable] + 1 >= limits[variable]) continue;
            var candidateState = (int[])current.Clone();
            candidateState[variable]++;
            var eval = EvaluateState(model, options, candidateState, cornerChoices,
                horizontalChoices, verticalChoices, symmetricMx, symmetricMy, activeLoads);
            variants++;
            bool better;
            if (eval.Passed && !currentEval.Passed)
                better = bestEval is null || !bestEval.Passed || eval.TotalAreaM2 < bestArea;
            else if (bestEval is null)
                better = true;
            else if (eval.Passed != bestEval.Passed)
                better = eval.Passed;
            else if (eval.Passed)
                better = eval.TotalAreaM2 < bestArea;
            else
                better = eval.Utilization < bestEval.Utilization - 1e-9;
            if (better)
            {
                bestState = candidateState;
                bestEval = eval;
                bestArea = eval.TotalAreaM2;
            }
        }
        return (bestState, bestEval ?? currentEval);
    }

    /// <summary>Оценка дискретного состояния зон.</summary>
    CandidateEvaluation EvaluateState(RebarDesignModel model, RebarDesignOptions options, int[] state,
        List<RebarDesignZoneChoice> cornerChoices, List<RebarDesignZoneChoice> horizontalChoices,
        List<RebarDesignZoneChoice> verticalChoices, bool symmetricMx, bool symmetricMy,
        IReadOnlyList<LoadItem> loads)
    {
        var top = horizontalChoices[state[1]];
        var bottom = symmetricMx ? top : horizontalChoices[state[2]];
        var left = verticalChoices[state[3]];
        var right = symmetricMy ? left : verticalChoices[state[4]];
        var candidate = new RebarDesignCandidate(
            new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
            {
                [RebarDesignZoneKind.Corner] = cornerChoices[state[0]],
                [RebarDesignZoneKind.EdgeTop] = top,
                [RebarDesignZoneKind.EdgeBottom] = bottom,
                [RebarDesignZoneKind.EdgeLeft] = left,
                [RebarDesignZoneKind.EdgeRight] = right,
            });
        return Evaluate(model, options, candidate, loads);
    }

    /// <summary>Активный набор сочетаний: все при малом наборе, иначе характерные строки.</summary>
    static List<int> ActiveIndices(IReadOnlyList<LoadItem> loads)
    {
        if (loads.Count <= 6) return Enumerable.Range(0, loads.Count).ToList();
        var set = new SortedSet<int>();
        void AddMax(Func<LoadItem, double> metric)
        {
            int bestIndex = 0;
            double bestValue = double.NegativeInfinity;
            for (int i = 0; i < loads.Count; i++)
            {
                double value = Math.Abs(metric(loads[i]));
                if (value > bestValue) { bestValue = value; bestIndex = i; }
            }
            set.Add(bestIndex);
        }
        AddMax(l => l.N);
        AddMax(l => l.Mx);
        AddMax(l => l.My);
        AddMax(l => Math.Abs(l.Mx) + Math.Abs(l.My));
        AddMax(l => Math.Abs(l.N) + Math.Abs(l.Mx));
        return set.ToList();
    }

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

    /// <summary>Усиливает моменты сочетания по η (п. 8.1.15) на собранном сечении.</summary>
    /// <returns>Усиленные моменты и диагностика; Stability=false — потеря устойчивости.</returns>
    static (double Mx, double My, bool Stable) ApplyEta(CrossSection section, LoadItem load,
        RebarDesignOptions options)
    {
        var strain = new StrainSolver(section, options.CalcType, ten: options.Ten,
            tol: options.SolverTol, maxIter: options.SolverMaxIter, h: options.SolverH);
        var eta = CScore.Sp63.RodEtaWiring.Apply(section, load.N, load.Mx, load.My,
            options.L0xM, options.L0yM, options.PsiX, options.PsiY, options.EtaIterative,
            (mxTarget, myTarget) => strain.Solve(load.N, mxTarget, myTarget),
            options.SlendernessThreshold);
        return (eta.MxEff, eta.MyEff, eta.X.Stable && eta.Y.Stable);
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
