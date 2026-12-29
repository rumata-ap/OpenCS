using CSground.Calculations;
using Xunit;

namespace CSground.Tests;

public class FootingSearchTests
{
    static FootSize S(int n) => new(n, n);
    static FootChoices[] Group() =>
    [
        new(1,S(1800),[S(1800),S(2100)]), new(2,S(1800),[S(1800),S(2100)]),
        new(3,S(2100),[S(2100),S(2400)]), new(4,S(2400),[S(2400)])
    ];

    [Theory]
    [InlineData(true, 18990000, 17820000)]
    [InlineData(false, 18000000, 16650000)]
    public void OutsideControlPair(bool pair, long two, long three)
    {
        var result = FootingSearch.Run<bool>(Group(), 4, 100, (l, _) =>
            new(pair && l.Sizes[1].B == 1800 ? LayoutStatus.Failed : LayoutStatus.Passed, true));
        Assert.True(result.Complete);
        Assert.Null(result.Best[0]);
        Assert.Equal(two, result.Best[1]!.Layout.Area);
        Assert.Equal(three, result.Best[2]!.Layout.Area);
        Assert.Equal(result.Best[2], result.Best[3]);
    }

    [Fact]
    public void ExhaustiveOracle()
    {
        var random = new Random(71);
        for (int n = 0; n < 40; n++)
        {
            var choices = Enumerable.Range(1, 6).Select(i => new FootChoices(i, S(2000),
                Enumerable.Range(1, 4).Where(_ => random.Next(2) == 0).Append(5).Select(x => S(x * 500)).ToArray())).ToArray();
            var oracle = new long?[6];
            IEnumerable<int[]> rows = [Array.Empty<int>()];
            foreach (var g in choices)
                rows = rows.SelectMany(r => g.Allowed.Select(s => r.Append(s.B).ToArray()));
            foreach (var row in rows.Where(r => r[0] + r[3] >= 3000 && r[2] != r[5]))
                for (int k = row.Distinct().Count() - 1; k < 6; k++)
                    oracle[k] = Math.Min(oracle[k] ?? long.MaxValue, row.Sum(x => (long)x * x));
            LayoutResults<bool> Run(int workers) => FootingSearch.Run<bool>(choices, 6, 100000, (l, _) =>
                new(l.Sizes[0].B + l.Sizes[3].B >= 3000 && l.Sizes[2] != l.Sizes[5] ? LayoutStatus.Passed : LayoutStatus.Failed, true),
                workers: workers);
            var one = Run(1);
            Assert.True(one.Complete);
            Assert.Equal(oracle, one.Limits.Select(l => l.LowerArea));
            var partial = FootingSearch.Run<bool>(choices, 6, 12, (l, _) =>
                new(l.Sizes[0].B + l.Sizes[3].B >= 3000 && l.Sizes[2] != l.Sizes[5] ? LayoutStatus.Passed : LayoutStatus.Failed, true));
            for (int k = 0; k < 6; k++)
            {
                if (oracle[k].HasValue) Assert.True(partial.Limits[k].LowerArea <= oracle[k]);
                if (partial.Limits[k].Complete) Assert.Equal(oracle[k], partial.Best[k]?.Layout.Area);
            }
            Assert.Equal(oracle, one.Best.Select(x => x?.Layout.Area));
            Assert.Equal(one.Best.Select(x => x?.Layout.Sizes), Run(4).Best.Select(x => x?.Layout.Sizes));
        }
    }

    [Fact]
    public void IncompleteSearchNeverClaimsMinimum()
    {
        LayoutCheck<int> Check(Layout l, CancellationToken t) => new(LayoutStatus.Passed, 0);
        var limited = FootingSearch.Run(Group(), 4, 1, Check);
        Assert.False(limited.Complete);
        Assert.True(limited.BudgetReached);
        Assert.NotNull(limited.Best[3]);
        Assert.False(FootingSearch.Run(Group(), 4, 10, Check, new CancellationToken(true)).Complete);
        Assert.False(FootingSearch.Run<int>(Group(), 4, 10, (_, _) => new(LayoutStatus.Unresolved, 0)).Complete);
    }

    [Fact]
    public void TiesUseIdEvenWhenTheLargerCatalogueIsVisitedLast()
    {
        FootChoices[] group = [new(2, S(3), [S(1), S(2)]), new(1, S(3), [S(1), S(2), S(3)])];
        var r = FootingSearch.Run<int>(group, 2, 10, (l, _) =>
            new(l.Area == 5 ? LayoutStatus.Passed : LayoutStatus.Failed, 0));
        Assert.Equal(S(1), r.Best[1]!.Layout.Sizes[1]);
    }

    [Fact]
    public void LargeGroupCancellationKeepsOnlyFinishedLayouts()
    {
        var group = Enumerable.Range(1, 256).Select(i => new FootChoices(i, S(3), [S(1), S(2), S(3)])).ToArray();
        using var stop = new CancellationTokenSource();
        int calls = 0;
        var result = FootingSearch.Run<int>(group, 256, 1000, (l, token) =>
        {
            if (++calls == 3) stop.Cancel();
            token.ThrowIfCancellationRequested();
            return new(LayoutStatus.Passed, calls);
        }, stop.Token, workers: 1);
        Assert.False(result.Complete);
        Assert.False(result.BudgetReached);
        Assert.Equal(2, result.Progress.Tested);
        Assert.All(result.Best, item => Assert.Equal(256, item!.Layout.Area));
    }

    [Fact]
    public void SeparateLimitsWithFixedFooting()
    {
        var limited = FootingSearch.Run<int>(Group(), 4, 1, (l, _) => new(LayoutStatus.Failed, 0));
        Assert.True(limited.Limits[0].CatalogueImpossible);
        Assert.True(limited.Limits[0].Complete);
        Assert.Equal(18000000, limited.Limits[1].LowerArea);
        Assert.Equal(17820000, limited.Limits[2].LowerArea);
        Assert.False(limited.Limits[1].Complete);
    }

    [Fact]
    public void OnlyCompetitiveUnknownsBlockProof()
    {
        FootChoices[] group = [new(1,S(1),[S(1),S(2)]), new(2,S(2),[S(1),S(2)])];
        var result = FootingSearch.Run<int>(group, 2, 10, (l, _) =>
            new(l.Area == 2 ? LayoutStatus.Failed : l.Area == 5 ? LayoutStatus.Unresolved : LayoutStatus.Passed, 0));
        Assert.True(result.Limits[0].Complete);
        Assert.Equal(8, result.Limits[0].LowerArea);
        Assert.True(result.Limits[1].PendingChecks);
        Assert.Equal(5, result.Limits[1].LowerArea);
        Assert.False(result.Limits[1].Complete);
        Assert.True(FootingSearch.Run<int>(group, 2, 10, (l, _) =>
            new(l.Area == 2 ? LayoutStatus.Passed : LayoutStatus.Unresolved, 0)).Complete);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GuidedTrialsAreRepeatableAndNeverExcludeSizes(bool mixed)
    {
        var sizes = Enumerable.Range(1,5).Select(S).ToArray();
        var group = Enumerable.Range(0,10).Select(i => new FootChoices(i,S(4),
            !mixed ? sizes : i == 9 ? [S(4)] : i % 2 == 0 ? sizes[..4] : sizes[1..])).ToArray();
        LayoutResults<int[]> Run(int workers) => FootingSearch.Run<int[]>(group, 10, 16, (layout, _) =>
        {
            var ids = Enumerable.Range(0,10).Where(i => layout.Sizes[i].B < (i == 0 ? 1 : i == 2 ? 3 : 2)).ToArray();
            return new(ids.Length == 0 ? LayoutStatus.Passed : LayoutStatus.Failed, ids);
        }, workers: workers, problemIds: item => item.Check.Details);
        var a = Run(1);
        var b = Run(4);
        Assert.Equal(a.Progress,b.Progress);
        Assert.Equal(a.Best.Select(x => x?.Layout.Sizes), b.Best.Select(x => x?.Layout.Sizes));
        Assert.True(a.Limits[0].Complete);
        Assert.False(a.Limits[^1].Complete);
        Assert.Equal(mixed ? 54 : 42, a.Best[^1]!.Layout.Area);
    }

    [Fact]
    public void WideCataloguesRespectMandatorySizesAndEqualAreaTies()
    {
        FootSize a = new(1, 4), b = new(2, 2);
        var many = Enumerable.Range(3, 11).Select(S).ToArray();
        FootChoices[] tied = [new(1,b,[a,b,..many]), new(2,b,[a,b,..many])];
        var r = FootingSearch.Run<int>(tied, 2, 1, (_,_) => new(LayoutStatus.Passed,0));
        Assert.Equal(b, r.Best[0]!.Layout.Sizes[0]);
        Assert.True(r.Limits[0].Complete);
        FootChoices[] group = [new(1,a,[a]), new(2,b,[b]), new(3,S(3),many), new(4,S(4),many[1..])];
        var limited = FootingSearch.Run<int>(group,4,1,(_,_) => new(LayoutStatus.Failed,0));
        Assert.True(limited.Limits[0].CatalogueImpossible);
        Assert.Equal(40, limited.Limits[2].LowerArea);
        Assert.Equal(40, limited.Limits[3].LowerArea);
    }

    [Fact]
    public void MisleadingHintsCannotPruneInteractingLayouts()
    {
        FootChoices[] group = Enumerable.Range(1, 5).Select(i =>
            new FootChoices(i, S(2), [S(1), S(2), S(3)])).ToArray();
        var seen = new HashSet<string>();
        var result = FootingSearch.Run<int>(group, 5, 500, (l, _) =>
        {
            Assert.True(seen.Add(string.Join(",", l.Sizes)));
            return new(l.Sizes[0] == S(1) && l.Sizes[1] == S(3) ? LayoutStatus.Passed : LayoutStatus.Failed, 0);
        }, workers: 1, problemIds: _ => [1]);
        Assert.True(result.Complete);
        Assert.Null(result.Best[0]);
        Assert.Equal(13, result.Best[1]!.Layout.Area);
    }

    [Fact]
    public void BinaryCatalogueCountSaturatesAt96Footings()
    {
        var group = Enumerable.Range(1, 96).Select(i => new FootChoices(i, S(1), [S(1), S(2)])).ToArray();
        var r = FootingSearch.Run<int>(group, 2, 1, (_, _) => new(LayoutStatus.Passed, 0));
        Assert.Equal(decimal.MaxValue, r.Progress.Total);
        Assert.All(r.Limits, x => Assert.True(x.Complete));
    }

    [Fact]
    public void UniformFirstTrialRespectsChangesAcrossWideCatalogues()
    {
        FootSize a = new(1, 4), b = new(2, 2);
        var sizes = new[] { a, b }.Concat(Enumerable.Range(3, 10).Select(S)).ToArray();
        FootChoices[] group = [new(1,a,sizes), new(2,b,sizes), new(3,b,sizes)];
        var r = FootingSearch.Run<int>(group, 1, 1, (_, _) => new(LayoutStatus.Passed, 0));
        Assert.Equal(b, r.Best[0]!.Layout.Sizes[0]);
        Assert.True(r.Complete);
    }

    [Fact]
    public void FrontierSeparatesLimitsAndKeepsUnresolvedTies()
    {
        var group = Enumerable.Range(1, 3).Select(i => new FootChoices(i, S(2), [S(1), S(2)])).ToArray();
        var r = FootingSearch.Run<int>(group, 3, 2, (l, _) =>
            new(l.Area == 3 ? LayoutStatus.Failed : LayoutStatus.Unresolved, 0));
        Assert.Equal(12, r.Limits[0].LowerArea);
        Assert.False(r.Limits[0].PendingChecks);
        Assert.Equal(6, r.Limits[1].LowerArea);
        Assert.True(r.Limits[1].PendingChecks);
        Assert.False(r.Limits[1].Complete);
    }

    [Fact]
    public void WideFrontierMatchesIndependentCartesianProduct()
    {
        FootSize a = new(1, 6), b = new(2, 3), c = new(3, 2);
        FootChoices[] choices =
        [
            new(8,b,[a,b,c,S(3),S(4)]), new(2,c,[b,c,S(5),S(6)]),
            new(5,a,[a,c,S(7),S(8)]), new(1,b,[b,c,S(9),S(10)])
        ];
        string[] Trials(FootChoices[] input, int workers, int budget)
        {
            var order = new List<string>();
            FootingSearch.Run<int>(input, 4, budget, (_, _) => new(LayoutStatus.Failed, 0),
                workers: workers, problemIds: item =>
                {
                    order.Add(Key(item.Layout.Sizes));
                    return [8, 2, 100];
                });
            return order.ToArray();
        }
        var trace = Trials(choices, 1, 64);
        Assert.Equal(64, trace.Distinct().Count());
        Assert.Equal(trace.Take(17), Trials(choices.Select(c => c with { Allowed = c.Allowed.Reverse().ToArray() }).ToArray(), 4, 17));
        var rows = (from x in choices[0].Allowed from y in choices[1].Allowed
                    from z in choices[2].Allowed from w in choices[3].Allowed
                    select new[] { x, y, z, w }).OrderBy(r => r.Sum(s => s.Area))
            .ThenBy(r => r.Distinct().Count()).ThenBy(r => r.Zip(choices).Count(t => t.First != t.Second.Original))
            .ThenBy(r => r[3].B).ThenBy(r => r[3].L).ThenBy(r => r[1].B).ThenBy(r => r[1].L)
            .ThenBy(r => r[2].B).ThenBy(r => r[2].L).ThenBy(r => r[0].B).ThenBy(r => r[0].L).ToArray();
        static string Key(FootSize[] row) => string.Join("/", row);
        foreach (int budget in new[] { 1, 3, 6, 9, 17, 26, 64, 500 })
        foreach (int mode in new[] { 0, 1, 2 })
        {
            LayoutStatus Verdict(FootSize[] r) => mode == 0 || r[0] == r[3] || r[1] == r[2] ? LayoutStatus.Failed :
                mode == 1 && r[2] == a ? LayoutStatus.Unresolved : LayoutStatus.Passed;
            var seen = new HashSet<string>();
            var result = FootingSearch.Run<int>(choices, 4, budget, (l, _) =>
            {
                Assert.True(seen.Add(Key(l.Sizes)));
                return new(Verdict(l.Sizes), 0);
            }, workers: 1, problemIds: _ => [8, 2, 100]);
            for (int k = 1; k <= 4; k++)
            {
                var eligible = rows.Where(r => r.Distinct().Count() <= k).ToArray();
                var winner = eligible.FirstOrDefault(r => seen.Contains(Key(r)) && Verdict(r) == LayoutStatus.Passed);
                var possible = eligible.FirstOrDefault(r => !seen.Contains(Key(r)) || Verdict(r) != LayoutStatus.Failed);
                var limit = result.Limits[k - 1];
                Assert.Equal(winner, result.Best[k - 1]?.Layout.Sizes);
                // Отсечённые варианты могут уступать победителю, но не опережать его.
                Assert.Equal(possible?.Sum(s => s.Area), limit.LowerArea);
                Assert.Equal(possible == winner, limit.Complete);
            }
        }
    }

    [Fact]
    public void LargeEqualAreaTailRemainsOpenWithoutExtraChecks()
    {
        FootSize a = new(1,6), b = new(2,3);
        var choices = Enumerable.Range(1, 16).Select(i => new FootChoices(i, i % 2 == 0 ? b : a, [a,b])).ToArray();
        int calls = 0;
        var r = FootingSearch.Run<int>(choices, 2, 4, (l, _) =>
        {
            calls++;
            return new(l.Types == 1 ? LayoutStatus.Failed : LayoutStatus.Passed, 0);
        }, workers: 1);
        Assert.Equal(4, calls);
        Assert.True(r.BudgetReached);
        Assert.True(r.Limits[0].Complete);
        Assert.Null(r.Limits[0].LowerArea);
        Assert.False(r.Limits[1].Complete);
        Assert.Equal(96, r.Limits[1].LowerArea);
    }

    [Fact]
    public void OriginalMustFitTheCatalogueAndTypeLimitBeforeItCanCompete()
    {
        FootSize[] sizes = [S(1),S(2),S(3)];
        FootChoices[] choices = [new(1,S(2),sizes),new(2,S(3),sizes),new(3,S(2),sizes)];
        LayoutResults<int> Run(LayoutStatus status) => FootingSearch.Run<int>(choices, 3, 2,
            (l, _) => new(l.Area == 3 ? LayoutStatus.Failed : LayoutStatus.Passed, 0), originalCheck: new(status, 42));
        var result = Run(LayoutStatus.Passed);
        Assert.Equal(27, result.Best[0]!.Layout.Area);
        Assert.Equal(17, result.Best[1]!.Layout.Area);
        Assert.Equal(42, result.Best[2]!.Check.Details);
        Assert.Equal(2, result.Progress.Tested);
        Assert.True(Run(LayoutStatus.Unresolved).Limits[1].PendingChecks);
        Assert.Equal(27, Run(LayoutStatus.Failed).Best[1]!.Layout.Area);
        choices[0] = choices[0] with { Allowed = [S(1), S(3)] };
        Assert.Equal(27, Run(LayoutStatus.Passed).Best[1]!.Layout.Area);
    }
}
