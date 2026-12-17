using System.Diagnostics;
using static CScore.Design.RebarDesignZoneKind;

namespace CScore.Design;

/// <summary>Поиск в глубину. Отсечение только по геометрии, расходу и нижней границе цели.</summary>
internal sealed class RebarDesignSearch(RebarDesignModel model, RebarDesignOptions o,
    IReadOnlyList<LoadItem> loads, CancellationToken token, Action<int,int>? progress)
{
    readonly RebarDesignRows geometry = new(model,o);
    readonly List<RebarDesignZoneResult> placed = [];
    readonly List<RebarDesignZoneKind[]> groups = [];
    readonly List<CandidateEvaluation> best = [];
    readonly SortedSet<int> active = [];
    readonly HashSet<string> seeds = [];
    CandidateEvaluation? rejected;
    int evaluated, unresolved;
    long visited, geometryRejected, boundRejected;
    (long Main,long Area,int Count,int Types)? unresolvedBound;
    bool stopped;
    (int Count,int Mm)[] choices = [];
    int[] diameters = [];

    (long Main,long Area,int Count,int Types) Score(IReadOnlyList<RebarDesignZoneResult> rows)
    {
        long area = rows.Sum(z => (long)z.Count*z.DiameterMm*z.DiameterMm);
        int count = rows.Sum(z => z.Count);
        int types = rows.Select(z => z.DiameterMm).Distinct().Count();
        long main = o.Objective switch
        {
            "count" => count,
            "diameters" => types,
            "practical" => rows.Count * 1000L + types,
            "combined" => area + 50L*count + 200L*types,
            _ => area
        };
        return (main,area,count,types);
    }

    // Обязательные оставшиеся ряды дают нижнюю оценку без предположений о прочности.
    bool Prune(int group)
    {
        int rows = 0;
        for (int j = group+1; j < groups.Count; j++) rows += groups[j].Length;
        int bars = Math.Max(1,o.MinCount)*rows;
        long additional = (long)bars*diameters[0]*diameters[0];
        var lower = Score(placed);
        lower.Area += additional;
        lower.Count += bars;
        lower.Main += o.Objective switch
        {
            "count" => bars,
            "diameters" => 0,
            "practical" => rows*1000L,
            "combined" => additional + 50L*bars,
            _ => additional
        };
        return lower.Area * Math.PI / 4e6 > model.Layout.ConcreteAreaM2 * o.MaxPercent / 100 + 1e-12 ||
            best.Count == o.TopK && lower.CompareTo(Score(best[^1].Zones)) >= 0;
    }

    public RebarDesignResult Run(Stopwatch watch)
    {
        diameters = (o.DiametersMm ?? []).Distinct().Order().ToArray();
        if (loads.Any(l => !double.IsFinite(l.N) || !double.IsFinite(l.Mx) || !double.IsFinite(l.My)) ||
            !(o.MaxPercent > 0) || o.MinPercentOverride < 0 || o.MinPercentOverride > o.MaxPercent ||
            diameters.Length == 0 || diameters.Any(x => x is < 1 or > 1000) ||
            o.MaxCount is < 1 or > 1000 || o.MinCount < 0 || o.MinCount > o.MaxCount ||
            o.TopK is < 1 or > 10 || o.MaxRows is < 1 or > 10 || o.Budget < 1 ||
            !(o.VerticalSpacingMm > 0) || !(o.MinSpacingM > 0) || o.SurfaceCoverMm is <= 0 ||
            o.StirrupMm < 0 || o.StirrupMm > 0 && o.SurfaceCoverMm == null ||
            o.Objective is not ("area" or "count" or "diameters" or "practical" or "combined") ||
            model.Layout.Edges.Count == 0 || model.Layout.Edges.Any(e => !model.RebarMaterials.ContainsKey(e.MaterialId)))
            return RebarDesignResult.NotApplicable("RebarDesignInvalidInput");
        int min = Math.Max(geometry.Polar ? 7 : 1,o.MinCount);
        choices = (from mm in diameters
                   from n in Enumerable.Range(min,Math.Max(0,o.MaxCount-min+1))
                   orderby o.Objective == "count" ? n : n*mm*mm, n, mm
                   select (n,mm)).ToArray();
        if (geometry.Polar) groups.Add([Corner]);
        else
        {
            if (geometry.Contour) groups.Add([Corner]);
            Pair(EdgeBottom,EdgeTop,o.Symmetry is RebarDesignSymmetry.Mx or RebarDesignSymmetry.Both);
            if (geometry.Contour) Pair(EdgeLeft,EdgeRight,o.Symmetry is RebarDesignSymmetry.My or RebarDesignSymmetry.Both);
        }
        foreach (Func<LoadItem,double> f in new Func<LoadItem,double>[] { l=>l.N,l=>l.Mx,l=>l.My })
        {
            active.Add(Enumerable.Range(0,loads.Count).MaxBy(i => f(loads[i])));
            active.Add(Enumerable.Range(0,loads.Count).MinBy(i => f(loads[i])));
        }
        // Пробные однородные схемы дают начальную верхнюю границу, не сужая точный поиск.
        if (geometry.Contour || o.MaxRows > 1 || !o.Exact && (long)choices.Length*choices.Length > o.Budget)
        {
            // Начать со среднего расхода. При неуспехе попробовать более тяжёлые ряды.
            foreach (var choice in choices.Skip(choices.Length/2).Concat(choices.Take(choices.Length/2).Reverse()))
            {
                if (stopped || best.Count >= o.TopK || evaluated >= Math.Max(1,Math.Min(16,o.Budget/4))) break;
                Visit(0,1,choice);
            }
        }
        Visit(0,1,null);
        var selected = best.FirstOrDefault() ?? rejected;
        if (best.Count == 0 && selected != null && selected.Combinations.Count != loads.Count)
            selected = RebarDesignSolver.EvaluateRows(model,o,selected.Zones,loads,token);
        var minimumChecks = new List<RebarDesignResult.MinimumCheck>();
        if (selected != null)
            RebarDesignSolver.AreaAllowed(model, o, loads, selected.Zones, minimumChecks);
        progress?.Invoke(evaluated,evaluated);
        return new()
        {
            Status = best.Count > 0 ? RebarDesignStatus.Ok : RebarDesignStatus.NotPassed,
            Reason = best.Count > 0 ? null : stopped ? "RebarDesignBudgetHit" : unresolved > 0 ?
                "RebarDesignUnresolved" : evaluated == 0 ? "RebarDesignNoGeometry" : "RebarDesignNoSolution",
            MinimumChecks = minimumChecks,
            Zones = selected?.Zones ?? [], TotalAreaM2 = selected?.TotalAreaM2 ?? 0,
            Percent = selected?.Percent ?? 0, Utilization = selected?.Utilization ?? 0,
            WorstCombinationIndex = selected?.WorstCombinationIndex, Combinations = selected?.Combinations ?? [],
            IsBiaxial = model.Layout.IsBiaxial, CoverM = geometry.Explicit ? 0 : model.Layout.Edges[0].CoverM,
            VariantsChecked = evaluated, Elapsed = watch.Elapsed, Alternatives = best,
            BudgetExhausted = stopped, Unresolved = unresolved, Visited = visited,
            GeometryRejected = geometryRejected, BoundRejected = boundRejected,
            Optimal = best.Count > 0 && !stopped &&
                (!unresolvedBound.HasValue || unresolvedBound.Value.CompareTo(Score(best[0].Zones)) >= 0),
            ExplicitPositions = geometry.Explicit
        };
    }

    void Pair(RebarDesignZoneKind a, RebarDesignZoneKind b, bool symmetric)
    {
        groups.Add(symmetric ? [a,b] : [a]);
        if (!symmetric) groups.Add([b]);
    }

    void Visit(int group, int row, (int Count,int Mm)? seed)
    {
        if (stopped) return;
        token.ThrowIfCancellationRequested();
        if (group == groups.Count) { Check(seed.HasValue); return; }
        bool corners = groups[group][0] == Corner && !geometry.Polar;
        var variants = seed is { } one ? new[] { one } : corners
            ? diameters.Select(mm => (Count:4,Mm:mm)).ToArray() : choices;
        foreach (var (n,mm) in variants)
        {
            if (stopped) return;
            token.ThrowIfCancellationRequested();
            if (++visited > o.Budget * 200L && !o.Exact) { stopped = true; return; }
            if (o.SameDiameter && placed.Count > 0 && placed[0].DiameterMm != mm) continue;
            int start = placed.Count;
            foreach (var kind in groups[group])
            {
                var added = geometry.Make(kind,row,n,mm,placed);
                if (added == null) break;
                placed.Add(added);
            }
            if (placed.Count != start + groups[group].Length) geometryRejected++;
            else if (Prune(group)) boundRejected++;
            else
            {
                Visit(group+1,1,seed);
                if (row < o.MaxRows && !corners && !geometry.Polar && seed == null)
                    Visit(group,row+1,null);
            }
            placed.RemoveRange(start,placed.Count-start);
        }
    }

    void Check(bool seed)
    {
        if (seed || seeds.Count != 0)
        {
            string key = string.Join("|",placed.Select(z => $"{z.Kind}/{z.Row}/{z.Count}/{z.DiameterMm}"));
            if (seed) { if (!seeds.Add(key)) return; }
            else if (seeds.Contains(key)) return;
        }
        if (!RebarDesignSolver.AreaAllowed(model,o,loads,placed)) { boundRejected++; return; }
        if (!o.Exact && evaluated >= o.Budget) { stopped = true; return; }
        var e = RebarDesignSolver.EvaluateRows(model,o,placed.ToArray(),loads,token,active);
        evaluated++;
        if (evaluated == 1 || evaluated % 10 == 0) progress?.Invoke(evaluated,o.Exact ? 0 : o.Budget);
        if (!e.Passed)
        {
            var violation = e.Combinations.FirstOrDefault(c => !c.Passed && c.Governing != RebarDesignGoverning.None);
            if (violation != null) active.Add(violation.Index);
            else if (e.Combinations.Any(c => !c.Passed))
            {
                unresolved++;
                var score = Score(e.Zones);
                if (unresolvedBound == null || score.CompareTo(unresolvedBound.Value) < 0) unresolvedBound = score;
            }
            if (rejected == null || e.Utilization < rejected.Utilization) rejected = e;
            return;
        }
        int index = best.FindIndex(x => Score(e.Zones).CompareTo(Score(x.Zones)) < 0);
        best.Insert(index < 0 ? best.Count : index,e);
        if (best.Count > o.TopK) best.RemoveAt(o.TopK);
    }
}
