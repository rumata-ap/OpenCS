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
/// <summary>Граница в мм². Пустая граница при доказанном отсутствии решения.</summary>
public sealed record TypeLimitResult(long? LowerArea, bool Complete, bool CatalogueImpossible, bool PendingChecks);
public sealed record LayoutResults<T>(CheckedLayout<T>?[] Best, CheckedLayout<T>[] Examples,
    SearchProgress Progress, bool Complete, long LowerArea)
{
    public required TypeLimitResult[] Limits { get; init; }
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
        IProgress<SearchProgress>? progress = null, int workers = 0,
        Func<CheckedLayout<T>, IEnumerable<int>>? problemIds = null, LayoutCheck<T>? originalCheck = null)
    {
        if (group.Length is 0 or > 256 || maxTypes < 1 || maxTypes > group.Length || budget < 1 ||
            group.Select(g => g.Id).Distinct().Count() != group.Length ||
            group.Any(g => g.Allowed.Length == 0 || g.Allowed.Any(s => s.B is <= 0 or > 1000000 || s.L is <= 0 or > 1000000)))
            throw new ArgumentException(nameof(group));
        var order = Enumerable.Range(0, group.Length).OrderBy(i => group[i].Allowed.Length).ThenBy(i => group[i].Id).ToArray();
        var byId = order.OrderBy(i => group[i].Id).ToArray();
        var lists = order.Select(i => group[i].Allowed.Distinct().OrderBy(s => s.Area).ThenBy(s => s.B).ThenBy(s => s.L).ToArray()).ToArray();
        var suffix = new long[group.Length + 1];
        UInt128 combinations = 1;
        for (int i = group.Length - 1; i >= 0; i--)
        {
            suffix[i] = suffix[i + 1] + lists[i][0].Area;
            // Округление decimal.MaxValue / 2 вверх опасно при 2^96 сочетаниях.
            combinations = UInt128.Min((UInt128)decimal.MaxValue, combinations * (uint)lists[i].Length);
        }
        decimal total = (decimal)combinations;
        // Если из самых дешёвых размеров приходится исключить m−K типов,
        // каждая затронутая опора платит как минимум разницу до второго варианта.
        var cheapest = lists.GroupBy(c => c[0]).ToArray();
        var penalties = cheapest.Where(g => g.All(c => c.Length > 1))
            .Select(g => g.Sum(c => c[1].Area - c[0].Area)).Order().ToArray();
        int mandatory = cheapest.Length - penalties.Length;
        var bounds = Enumerable.Range(1, maxTypes)
            .Select(k => suffix[0] + penalties.Take(cheapest.Length - k).Sum()).ToArray();
        var best = new CheckedLayout<T>?[maxTypes];
        var pending = new Layout?[maxTypes];
        // Исходная проверка сделана до поиска. Даже при малом бюджете
        // нельзя предлагать заведомо худший вариант из того же каталога.
        if (originalCheck != null && group.All(g => g.Allowed.Contains(g.Original)))
        {
            var original = Describe(group, group.Select(g => g.Original).ToArray());
            var item = new CheckedLayout<T>(original, originalCheck);
            for (int k = original.Types - 1; k < maxTypes; k++)
            {
                if (originalCheck.Status == LayoutStatus.Passed) best[k] = item;
                if (originalCheck.Status == LayoutStatus.Unresolved) pending[k] = original;
            }
        }
        var floor = new Layout?[maxTypes];
        var indices = group.Select((g,i) => (g.Id,i)).ToDictionary(x => x.Id, x => x.i);
        var discouraged = group.Select(_ => new HashSet<FootSize>()).ToArray();
        int uniformCount = -1, uniformTested = 0;
        bool exact = false;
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
        // После последнего пакета продолжаем тот же обход без расчёта площадки.
        // В остаток входят также ещё не выданные пробы. Для листьев учитываем
        // все критерии, для целых поддеревьев оставляем равенство открытым.
        var remaining = new long?[maxTypes];
        bool collecting = false;
        int expansions = 4096;
        void Include(Layout layout)
        {
            for (int k = layout.Types - 1; k < maxTypes; k++)
                if (Better(layout, best[k]?.Layout) && layout.Area < (remaining[k] ?? long.MaxValue))
                    remaining[k] = layout.Area;
        }

        bool CanImprove(int k, long bound)
        {
            if (k + 1 < mandatory || (exact && floor[k] == null) ||
                (k == 0 && uniformTested == uniformCount)) return false;
            if (best[k] is { } known && (known.Layout.Area < bound ||
                floor[k] is { } min && !Better(min, known.Layout))) return false;
            return !collecting || bound < (remaining[k] ?? long.MaxValue);
        }

        long Lower(int k, long branch) => Math.Max(branch, floor[k]?.Area ?? bounds[k]);

        IEnumerable<Layout> Branch(int depth, long area)
        {
            token.ThrowIfCancellationRequested();
            if (used.Count > maxTypes) yield break;
            long bound = area + suffix[depth];
            bool useful = false;
            for (int k = Math.Max(0, used.Count - 1); k < maxTypes; k++)
            {
                if (!CanImprove(k, Lower(k, bound))) continue;
                useful = true;
                break;
            }
            if (!useful) yield break;
            if (depth == group.Length)
            {
                yield return Describe(group, [.. current]);
                yield break;
            }
            foreach (var size in lists[depth])
            {
                if (collecting && expansions-- <= 0)
                {
                    // Списки упорядочены по площади. Одна оценка покрывает
                    // этот размер и всех его ещё не посещённых соседей.
                    long tail = area + size.Area + suffix[depth + 1];
                    for (int k = Math.Max(0, used.Count - 1); k < maxTypes; k++)
                    {
                        long lower = Lower(k, tail);
                        if (CanImprove(k, lower)) remaining[k] = lower;
                    }
                    yield break;
                }
                current[order[depth]] = size;
                bool added = used.Add(size);
                foreach (var layout in Branch(depth + 1, area + size.Area)) yield return layout;
                if (added) used.Remove(size);
            }
        }

        // Для каждой номенклатуры независимо выбираем минимум по опорам.
        // Подмножества меньшего размера также перебираются, включая случаи равных площадей.
        var catalogues = group.Select(g => g.Allowed.Distinct().OrderBy(s => s.Area)
            .ThenBy(s => s != g.Original).ThenBy(s => s.B).ThenBy(s => s.L).ToArray()).ToArray();
        void CatalogueMinima(Layout?[] minima, bool guided)
        {
            var types = lists.SelectMany(l => l).Distinct().Take(11).ToArray();
            if (types.Length > 10) return;
            var masks = types.Select((s, i) => (s, bit: 1 << i)).ToDictionary(x => x.s, x => x.bit);
            for (int mask = 1; mask < 1 << types.Length; mask++)
            {
                token.ThrowIfCancellationRequested();
                int count = System.Numerics.BitOperations.PopCount((uint)mask);
                if (count > maxTypes) continue;
                var sizes = new FootSize[group.Length];
                for (int i = 0; i < sizes.Length; i++)
                {
                    foreach (var s in catalogues[i])
                        if ((mask & masks[s]) != 0 && (!guided || !discouraged[i].Contains(s)))
                        {
                            sizes[i] = s;
                            break;
                        }
                    if (sizes[i] == default) break;
                }
                if (sizes[^1] == default) continue;
                var layout = Describe(group, sizes);
                if (Better(layout, minima[count - 1])) minima[count - 1] = layout;
            }
            for (int k = 1; k < maxTypes; k++)
                if (minima[k - 1] is { } prev && Better(prev, minima[k])) minima[k] = prev;
            if (!guided) exact = true;
        }

        // Пробы по уровням каталогов затрагивают сразу всю группу, включая разные списки и закрепления.
        var seeds = new List<Layout>();
        void Seed(Layout layout)
        {
            if (layout.Types <= maxTypes && !seeds.Any(a => a.Sizes.SequenceEqual(layout.Sizes))) seeds.Add(layout);
        }
        void Prepare()
        {
            token.ThrowIfCancellationRequested();
            var shared = lists[0].ToHashSet();
            foreach (var list in lists.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                shared.IntersectWith(list);
                if (shared.Count == 0) break;
            }
            var common = lists[0].Where(shared.Contains).ToArray();
            uniformCount = common.Length;
            if (uniformCount > 0)
            {
                var frequencies = group.CountBy(g => g.Original).ToDictionary();
                var first = common.TakeWhile(s => s.Area == common[0].Area)
                    .OrderByDescending(s => frequencies.GetValueOrDefault(s)).First();
                floor[0] = Describe(group, Enumerable.Repeat(first, group.Length).ToArray());
            }
            var minima = new Layout?[maxTypes];
            CatalogueMinima(minima, false);
            if (exact) floor = minima;
            if (total <= 16) return;
            void Level(double fraction) => Seed(Describe(group, catalogues.Select(c => c[(int)Math.Round(fraction * (c.Length - 1))]).ToArray()));
            if (floor[0] is { } uniform && (maxTypes == 1 || uniform.Area == suffix[0])) Seed(uniform);
            Level(0);
            Level(1);
            foreach (var s in common.TakeLast(1).Concat(common.Take(6)))
                Seed(Describe(group, Enumerable.Repeat(s, group.Length).ToArray()));
            Level(.5);
            Level(.25);
            Level(.75);
            foreach (var layout in floor.OfType<Layout>().Distinct().Take(5)) Seed(layout);
        }

        IEnumerable<Layout> Candidates()
        {
            // Отказы подсказывают порядок проб. Дерево и доказательные границы от них не зависят.
            if (discouraged.Any(d => d.Count > 0))
            {
                int start = seeds.Count;
                var guided = new Layout?[maxTypes];
                CatalogueMinima(guided, true);
                Seed(Describe(group, catalogues.Select((c, i) =>
                    c.FirstOrDefault(s => !discouraged[i].Contains(s), c[^1])).ToArray()));
                foreach (var layout in guided.OfType<Layout>().Distinct()) Seed(layout);
                foreach (var layout in seeds.Skip(start)) yield return layout;
            }
            foreach (var layout in Branch(0, 0))
                if (!seeds.Any(a => a.Sizes.SequenceEqual(layout.Sizes))) yield return layout;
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
            Prepare();
            int nextSeed = 0;
            while (true)
            {
                var batch = new List<Layout>();
                if (nextSeed < seeds.Count)
                {
                    while (nextSeed < seeds.Count && batch.Count < 16 && tested + batch.Count < budget)
                        batch.Add(seeds[nextSeed++]);
                }
                else
                {
                    while (batch.Count < 16 && tested + batch.Count < budget && source.MoveNext()) batch.Add(source.Current);
                    nextSeed = seeds.Count;
                }
                if (batch.Count == 0)
                {
                    if (tested == budget)
                    {
                        collecting = true;
                        while (nextSeed < seeds.Count) Include(seeds[nextSeed++]);
                        while (source.MoveNext()) Include(source.Current);
                        stopped = budgetReached = remaining.Any(a => a.HasValue);
                    }
                    break;
                }
                var results = new LayoutCheck<T>?[batch.Count];
                try { Parallel.For(0, batch.Count, options, i =>
                    results[i] = originalCheck != null && batch[i].Changes == 0 ? originalCheck : evaluate(batch[i], token)); }
                finally
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (results[i] is not { } check) continue;
                        tested++;
                        var item = new CheckedLayout<T>(batch[i], check);
                        if (item.Layout.Types == 1) uniformTested++;
                        if (check.Status == LayoutStatus.Unresolved)
                            for (int k = item.Layout.Types - 1; k < maxTypes; k++)
                                if (Better(item.Layout, pending[k])) pending[k] = item.Layout;
                        if (check.Status != LayoutStatus.Passed)
                        {
                            if (check.Status == LayoutStatus.Failed) rejected++; else unresolved++;
                            if (problemIds != null)
                                foreach (int id in problemIds(item))
                                    if (indices.TryGetValue(id, out int index)) discouraged[index].Add(item.Layout.Sizes[index]);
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
        var limits = new TypeLimitResult[maxTypes];
        for (int k = 0; k < maxTypes; k++)
        {
            var winner = best[k]?.Layout;
            bool open = pending[k] is { } unknown && Better(unknown, winner);
            bool impossible = k + 1 < mandatory || (exact && floor[k] == null) || (k == 0 && uniformCount == 0);
            bool exhausted = !stopped || (budgetReached && remaining[k] == null) ||
                (k == 0 && uniformTested == uniformCount);
            bool complete = !open && (exhausted || impossible || (floor[k] is { } min && !Better(min, winner)));
            long? lower = complete ? winner?.Area : exhausted ? pending[k]?.Area : floor[k]?.Area ?? bounds[k];
            if (!complete && budgetReached)
                lower = Math.Min(winner?.Area ?? long.MaxValue,
                    Math.Min(pending[k]?.Area ?? long.MaxValue, remaining[k] ?? long.MaxValue));
            limits[k] = new(lower, complete, impossible, open);
        }
        return new(best, [.. examples], State(), !token.IsCancellationRequested && limits.All(l => l.Complete), suffix[0])
            { BudgetReached = budgetReached, Limits = limits };
    }
}
