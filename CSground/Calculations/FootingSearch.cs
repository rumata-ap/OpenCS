namespace CSground.Calculations;

/// <summary>Размеры вдоль локальных осей в миллиметрах. Поворот не подразумевается.</summary>
public readonly record struct FootSize(int B, int L)
{
    public long Area => (long)B * L;
    public override string ToString() => $"{B}×{L}";
}

public sealed record FootChoices(int Id, FootSize Original, FootSize[] Allowed);
public sealed record Layout(FootSize[] Sizes, long Area, int Types, int Changes);
public enum LayoutStatus { Passed, Failed, Unresolved }
public sealed record LayoutCheck<T>(LayoutStatus Status, T Details);
public sealed record CheckedLayout<T>(Layout Layout, LayoutCheck<T> Check);
public sealed record SearchProgress(long Tested, long Rejected, long Unresolved, decimal Total);
public sealed record LayoutResults<T>(CheckedLayout<T>?[] Best, CheckedLayout<T>[] Examples,
    SearchProgress Progress, bool Complete, long LowerArea)
{
    public bool BudgetReached { get; init; }
}

/// <summary>Один поиск для всех пределов числа типоразмеров. Порядок размеров в ответе совпадает со входом.</summary>
public static class FootingSearch
{
    public static Layout Describe(FootChoices[] group, FootSize[] sizes) =>
        new(sizes, sizes.Sum(s => s.Area), sizes.Distinct().Count(),
            group.Where((g, i) => g.Original != sizes[i]).Count());

    public static LayoutResults<T> Run<T>(FootChoices[] group, int maxTypes, long budget,
        Func<Layout, CancellationToken, LayoutCheck<T>> evaluate, CancellationToken token = default,
        IProgress<SearchProgress>? progress = null, int workers = 0)
    {
        if (group.Length is 0 or > 256 || maxTypes < 1 || maxTypes > group.Length || budget < 1 ||
            group.Select(g => g.Id).Distinct().Count() != group.Length ||
            group.Any(g => g.Allowed.Length == 0 || g.Allowed.Any(s => s.B is <= 0 or > 1000000 || s.L is <= 0 or > 1000000)))
            throw new ArgumentException(nameof(group));
        var order = Enumerable.Range(0, group.Length).OrderBy(i => group[i].Allowed.Length).ThenBy(i => group[i].Id).ToArray();
        var byId = order.OrderBy(i => group[i].Id).ToArray();
        var lists = order.Select(i => group[i].Allowed.Distinct().OrderBy(s => s.Area).ThenBy(s => s.B).ThenBy(s => s.L).ToArray()).ToArray();
        var suffix = new long[group.Length + 1];
        decimal total = 1;
        for (int i = group.Length - 1; i >= 0; i--)
        {
            suffix[i] = suffix[i + 1] + lists[i][0].Area;
            total = total > decimal.MaxValue / lists[i].Length ? decimal.MaxValue : total * lists[i].Length;
        }
        var best = new CheckedLayout<T>?[maxTypes];
        var examples = new List<CheckedLayout<T>>();
        var current = new FootSize[group.Length];
        var used = new HashSet<FootSize>();
        long tested = 0, rejected = 0, unresolved = 0;
        bool stopped = false, budgetReached = false;
        SearchProgress State() => new(tested, rejected, unresolved, total);
        bool Better(Layout x, Layout? y)
        {
            if (y == null || x.Area != y.Area) return y == null || x.Area < y.Area;
            if (x.Types != y.Types) return x.Types < y.Types;
            if (x.Changes != y.Changes) return x.Changes < y.Changes;
            foreach (int i in byId)
            {
                if (x.Sizes[i] != y.Sizes[i])
                    return (x.Sizes[i].B, x.Sizes[i].L).CompareTo((y.Sizes[i].B, y.Sizes[i].L)) < 0;
            }
            return false;
        }
        IEnumerable<Layout> Branch(int depth, long area)
        {
            token.ThrowIfCancellationRequested();
            if (used.Count > maxTypes) yield break;
            long bound = area + suffix[depth];
            if (best.Skip(Math.Max(0, used.Count - 1)).All(b => b != null && b.Layout.Area < bound)) yield break;
            if (depth == group.Length)
            {
                yield return Describe(group, [.. current]);
                yield break;
            }
            foreach (var size in lists[depth])
            {
                current[order[depth]] = size;
                bool added = used.Add(size);
                foreach (var layout in Branch(depth + 1, area + size.Area)) yield return layout;
                if (added) used.Remove(size);
            }
        }

        // При небольшом бюджете дадим шанс общей номенклатуре ещё до обхода глубоких ветвей.
        IEnumerable<Layout> Candidates()
        {
            var seeds = new List<FootSize[]>();
            if (total > 16)
            {
                var shared = lists[0].ToHashSet();
                foreach (var list in lists.Skip(1))
                {
                    token.ThrowIfCancellationRequested();
                    shared.IntersectWith(list);
                    if (shared.Count == 0) break;
                }
                var common = lists[0].Where(shared.Contains).ToArray();
                var minima = new FootSize[group.Length];
                for (int i = 0; i < order.Length; i++) minima[order[i]] = lists[i][0];
                if (minima.Distinct().Count() <= maxTypes) seeds.Add(minima);
                foreach (var s in common.TakeLast(1).Concat(common.Take(30)))
                {
                    var uniform = Enumerable.Repeat(s, group.Length).ToArray();
                    if (!seeds.Any(a => a.SequenceEqual(uniform))) seeds.Add(uniform);
                }
                foreach (var seed in seeds) yield return Describe(group, seed);
            }
            foreach (var layout in Branch(0, 0))
                if (!seeds.Any(a => a.SequenceEqual(layout.Sizes))) yield return layout;
        }

        // Состав пакетов и порядок редукции не зависят от числа потоков.
        using var source = Candidates().GetEnumerator();
        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = workers > 0 ? workers : Math.Clamp(Environment.ProcessorCount - 1, 1, 8)
        };
        try
        {
            while (true)
            {
                var batch = new List<Layout>();
                while (batch.Count < 16 && tested + batch.Count < budget && source.MoveNext()) batch.Add(source.Current);
                if (batch.Count == 0) { stopped = budgetReached = tested == budget && source.MoveNext(); break; }
                var results = new LayoutCheck<T>?[batch.Count];
                try { Parallel.For(0, batch.Count, options, i => results[i] = evaluate(batch[i], token)); }
                finally
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (results[i] is not { } check) continue;
                        tested++;
                        var item = new CheckedLayout<T>(batch[i], check);
                        if (check.Status != LayoutStatus.Passed)
                        {
                            if (check.Status == LayoutStatus.Failed) rejected++; else unresolved++;
                            if (examples.Count < 20) examples.Add(item);
                            continue;
                        }
                        for (int k = item.Layout.Types - 1; k < maxTypes; k++)
                            if (Better(item.Layout, best[k]?.Layout)) best[k] = item;
                    }
                    progress?.Report(State());
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { stopped = true; }
        return new(best, [.. examples], State(), !stopped && unresolved == 0, suffix[0]) { BudgetReached = budgetReached };
    }
}
