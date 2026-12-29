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
        Assert.NotNull(limited.Best[3]);
        Assert.False(FootingSearch.Run(Group(), 4, 10, Check, new CancellationToken(true)).Complete);
        Assert.False(FootingSearch.Run<int>(Group(), 4, 10, (_, _) => new(LayoutStatus.Unresolved, 0)).Complete);
    }
}
