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

        return EvaluateRows(model, options, BuildZones(model, candidate), loads, default);
    }

    internal static CandidateEvaluation EvaluateRows(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<RebarDesignZoneResult> zones, IReadOnlyList<LoadItem> loads, CancellationToken token,
        SortedSet<int>? active = null)
    {
        CrossSection Build() => new RebarDesignSectionBuilder(model)
            .Build(zones.Select(z => (z.Kind, z.DiameterMm, z.Positions)),options.Differential);
        double totalArea = zones.Sum(z => z.AreaM2);
        double concreteArea = model.Layout.ConcreteAreaM2;
        double percent = concreteArea > 1e-12 ? totalArea / concreteArea * 100.0 : 0;

        bool percentOk = AreaAllowed(model,options,loads,zones);
        var section = Build();
        var results = new List<RebarDesignCombinationResult>(loads.Count);
        var cache = new Dictionary<(double,double,double),RebarDesignCombinationResult>();
        RebarDesignCombinationResult Check(CrossSection target, int index)
        {
            token.ThrowIfCancellationRequested();
            var load = loads[index];
            RebarDesignCombinationResult Row(bool passed,double utilization,RebarDesignGoverning governing) =>
                new(index,load.Label,load.N,load.Mx,load.My,passed,utilization,governing);
            if (options.EtaEnabled)
            {
                var (mx,my,stable) = ApplyEta(target,load,options);
                if (!stable) return Row(false,double.MaxValue,RebarDesignGoverning.Stability);
                load = new LoadItem { N = load.N, Mx = mx, My = my, Label = load.Label };
            }
            var check = NdmStrengthCheck.Evaluate(target,load,options.CalcType,options.Ten,
                options.SolverTol,options.SolverMaxIter,options.SolverH);
            if (!check.Converged || !double.IsFinite(check.Utilization))
                return Row(false,double.MaxValue,RebarDesignGoverning.None);
            return Row(check.StrengthOk && check.Utilization <= 1 + options.UtilizationTolerance,
                check.Utilization,GoverningOf(check)) with { Check = check };
        }

        (double,double,double) Key(int i) => (loads[i].N,loads[i].Mx,loads[i].My);
        bool Add(int i)
        {
            token.ThrowIfCancellationRequested();
            if (!cache.TryGetValue(Key(i),out var row)) cache[Key(i)] = row = Check(section,i);
            results.Add(row with { Index = i, Label = loads[i].Label });
            return active == null || row.Passed || row.Governing == RebarDesignGoverning.None;
        }
        // Сначала проверяются уже известные определяющие сочетания.
        if (active == null || active.All(Add))
        {
            var rest = Enumerable.Range(0,loads.Count).Where(i => active?.Contains(i) != true);
            if (options.ParallelLoads && loads.Count >= 32)
            {
                int[] unique = rest.Where(i => !cache.ContainsKey(Key(i))).DistinctBy(Key).ToArray();
                var rows = new RebarDesignCombinationResult[unique.Length];
                Parallel.For(0,unique.Length,new ParallelOptions { CancellationToken = token,
                    MaxDegreeOfParallelism = Math.Min(8,Environment.ProcessorCount) },Build,
                    (j,_,local) => { rows[j] = Check(local,unique[j]); return local; }, _ => { });
                for (int j = 0; j < unique.Length; j++) cache.Add(Key(unique[j]),rows[j]);
            }
            foreach (int i in rest) if (!Add(i)) break;
        }
        results.Sort((a,b) => a.Index.CompareTo(b.Index));
        var worst = results.MaxBy(c => c.Utilization);
        return new CandidateEvaluation(percentOk && results.Count == loads.Count && results.All(c => c.Passed),
            worst?.Utilization ?? 0, worst == null ? null : loads[worst.Index],
            worst?.Governing ?? RebarDesignGoverning.None,zones,totalArea,percent)
        {
            Combinations = results, WorstCombinationIndex = worst?.Index
        };
    }

    /// <summary>
    /// Возвращает лучшие проверенные раскладки и сведения о полноте поиска.
    /// </summary>
    /// <param name="model">Модель раскладки.</param>
    /// <param name="options">Параметры подбора.</param>
    /// <param name="loads">Сочетания усилий.</param>
    /// <param name="cancellationToken">Отмена поиска.</param>
    public RebarDesignResult Solve(RebarDesignModel model, RebarDesignOptions options,
        IReadOnlyList<LoadItem> loads, CancellationToken cancellationToken = default, Action<int,int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loads);

        var watch = Stopwatch.StartNew();
        if (loads.Count == 0)
            return RebarDesignResult.NotApplicable("Нет сочетаний усилий для подбора.");
        cancellationToken.ThrowIfCancellationRequested();
        return new RebarDesignSearch(model, options, loads, cancellationToken, progress).Run(watch);
    }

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

    /// <summary>Ограничения проекта и проверка минимальной площади по п. 10.3.6 СП 63.</summary>
    internal static bool AreaAllowed(RebarDesignModel model, RebarDesignOptions o,
        IReadOnlyList<LoadItem> loads, IReadOnlyList<RebarDesignZoneResult> zones,
        List<RebarDesignResult.MinimumCheck>? trace = null)
    {
        const double tol = 1e-12;
        var layout = model.Layout;
        double area = zones.Sum(z => z.AreaM2);
        double ac = layout.ConcreteAreaM2;
        if (!(ac > 0) || area > ac * o.MaxPercent / 100 + tol ||
            area + tol < ac * (o.MinPercentOverride ?? 0) / 100) return false;

        double minimum = .1;
        if (loads.Any(l => l.N < 0))
        {
            double x = Sp63NormalConstructiveReinforcement.MinPercentForCompression(o.L0xM,layout.HeightM) ?? .1;
            double y = Sp63NormalConstructiveReinforcement.MinPercentForCompression(o.L0yM,layout.WidthM) ?? .1;
            minimum = Math.Max(x,y);
        }
        double ratio = minimum / 100;
        if (zones.Any(z => z.Kind == RebarDesignZoneKind.Corner) ||
            loads.Any(l => l.N > 0 && l.Mx == 0 && l.My == 0))
        {
            double required = 2 * ratio * ac;
            trace?.Add(new(null, minimum, null, null, area, required, area + tol >= required));
            return area + tol >= required;
        }
        var d = model.Definition;
        double b = d?.WebThicknessM > 0 ? d.WebThicknessM : layout.WidthM;
        var hull = model.Template.Areas.FirstOrDefault(a => a.Material?.Type == MatType.Concrete)?.Hull;
        double bottom = hull?.Y.Min() ?? -layout.HeightM/2;
        double top = hull?.Y.Max() ?? layout.HeightM/2;
        foreach (var face in new[] { RebarDesignZoneKind.EdgeBottom,RebarDesignZoneKind.EdgeTop })
        {
            bool lower = face == RebarDesignZoneKind.EdgeBottom;
            if (!loads.Any(l => l.N < 0 || l.My != 0 || (lower ? l.Mx <= 0 : l.Mx >= 0))) continue;
            var rows = zones.Where(z => z.Kind == face).ToArray();
            double a = rows.Sum(z => z.AreaM2);
            if (a <= 0) return false;
            if (b > .15 && rows.Sum(z => z.Count) < 2 &&
                loads.Any(l => lower ? l.Mx < 0 : l.Mx > 0)) return false;
            double y = rows.Sum(z => z.AreaM2 * z.Positions.Average(p => p.Y)) / a;
            double depth = lower ? top-y : y-bottom;
            double required = ratio * b * depth;
            trace?.Add(new(face.ToString(), minimum, b, depth, a, required, a + tol >= required));
            if (a + tol < required) return false;
        }
        return true;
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
        var builder = new RebarDesignSectionBuilder(model);
        foreach (var kind in candidate.Zones.Keys.OrderBy(k => (int)k))
        {
            var choice = candidate.Zones[kind];
            if (choice.Count <= 0 || choice.DiameterMm <= 0) continue;

            var points = builder.PointsFor(kind, choice.Count);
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
