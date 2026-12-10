using CScore;
using CScore.Design;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>Тесты оценки и поиска продольной арматуры по НДМ.</summary>
public class RebarDesignSolverTests
{
    [Fact]
    public void Evaluate_StrongCandidate_Passes()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options();
        var loads = new[] { new LoadItem { N = -500, Mx = -100 } };
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(4, 16),
            [RebarDesignZoneKind.EdgeTop] = new(2, 12),
        });

        var eval = new RebarDesignSolver().Evaluate(model, options, candidate, loads);

        Assert.True(eval.Passed);
        Assert.InRange(eval.Utilization, 0.05, 1.0);
        Assert.NotNull(eval.WorstLoad);
        Assert.Equal(2, eval.Zones.Count);
        Assert.Contains(eval.Zones, z => z.Kind == RebarDesignZoneKind.EdgeBottom && z.Count == 4);
        Assert.True(eval.TotalAreaM2 > 0);
        Assert.True(eval.Percent > 0);
    }

    [Fact]
    public void Evaluate_WeakCandidate_NotPassed()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options();
        var loads = new[] { new LoadItem { N = -500, Mx = -150 } };
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(4, 10),
            [RebarDesignZoneKind.EdgeTop] = new(2, 10),
        });

        var eval = new RebarDesignSolver().Evaluate(model, options, candidate, loads);

        Assert.False(eval.Passed);
        Assert.True(eval.Utilization > 1.0);
    }

    [Fact]
    public void Evaluate_BelowMinPercent_NotPassed()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options() with { MinPercentOverride = 5.0 };
        var loads = new[] { new LoadItem { N = -100, Mx = -30 } };
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(3, 16),
            [RebarDesignZoneKind.EdgeTop] = new(3, 16),
        });

        var eval = new RebarDesignSolver().Evaluate(model, options, candidate, loads);

        Assert.False(eval.Passed);
        Assert.True(eval.Percent < 5.0);
    }

    [Fact]
    public void Evaluate_SpacingRecorded()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options();
        var loads = new[] { new LoadItem { N = -300, Mx = -80 } };
        var candidate = new RebarDesignCandidate(new Dictionary<RebarDesignZoneKind, RebarDesignZoneChoice>
        {
            [RebarDesignZoneKind.EdgeBottom] = new(4, 16),
            [RebarDesignZoneKind.EdgeTop] = new(2, 12),
        });

        var eval = new RebarDesignSolver().Evaluate(model, options, candidate, loads);

        var bottom = Assert.Single(eval.Zones, z => z.Kind == RebarDesignZoneKind.EdgeBottom);
        Assert.NotNull(bottom.ClearSpacingM);
        Assert.Equal(0.22 / 3 - 0.016, bottom.ClearSpacingM!.Value, 9);
        Assert.Equal(-0.21, bottom.CenterCoordinateM!.Value, 9);
    }
}
