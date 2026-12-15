using CScore;
using CScore.Design;
using Xunit;

namespace CScore.Tests.Design;

/// <summary>Тесты оценки и поиска продольной арматуры по НДМ.</summary>
public class RebarDesignSolverTests
{
    [Fact]
    public void SymmetricRows_CheckSpacingOnNarrowerTopEdge()
    {
        var model = TestModels.UniaxialRectangle();
        var edges = model.Layout.Edges.Select(e => e.Kind == RebarDesignZoneKind.EdgeTop
            ? e with { StartX = -0.05, EndX = 0.05, LengthM = 0.10 } : e).ToArray();
        model = model with { Layout = model.Layout with { Edges = edges } };
        var options = TestModels.Options() with
        {
            Symmetry = RebarDesignSymmetry.Mx, DiametersMm = [12, 16],
            MinCount = 3, MaxCount = 4, MinSpacingM = 0.025, MinPercentOverride = 0.55,
        };
        var result = new RebarDesignSolver().Solve(model, options, [new LoadItem { N = -100 }]);
        Assert.Equal(RebarDesignStatus.Ok, result.Status);
        Assert.All(result.Zones, z => Assert.True(z.ClearSpacingM >= options.MinSpacingM));
    }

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

    [Fact]
    public void Solve_Uniaxial_FindsLessThanFourD16()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options();
        var loads = new[] { new LoadItem { N = -500, Mx = -100 } };

        var result = new RebarDesignSolver().Solve(model, options, loads);

        Assert.Equal(RebarDesignStatus.Ok, result.Status);
        Assert.True(result.Utilization <= 1 + 1e-3, $"η = {result.Utilization}");
        Assert.True(result.TotalAreaM2 < 4 * Math.PI * 0.016 * 0.016 / 4,
            $"ΣAs = {result.TotalAreaM2 * 1e4:F2} см²");
        Assert.Contains(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeBottom);
        Assert.True(result.VariantsChecked > 0);
        Assert.NotEmpty(result.Combinations);
    }

    [Fact]
    public void Solve_Uniaxial_SymmetricColumn_UsesEqualRows()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options() with { Symmetry = RebarDesignSymmetry.Mx };
        var loads = new[] { new LoadItem { N = -500, Mx = -100 } };

        var result = new RebarDesignSolver().Solve(model, options, loads);

        Assert.Equal(RebarDesignStatus.Ok, result.Status);
        var bottom = Assert.Single(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeBottom);
        var top = Assert.Single(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeTop);
        Assert.Equal(bottom.Count, top.Count);
        Assert.Equal(bottom.DiameterMm, top.DiameterMm);
    }

    [Fact]
    public void Solve_ImpossibleLoad_ReturnsNotPassed()
    {
        var model = TestModels.UniaxialRectangle();
        var options = TestModels.Options() with { MaxCount = 2 };
        var loads = new[] { new LoadItem { N = -500, Mx = -400 } };

        var result = new RebarDesignSolver().Solve(model, options, loads);

        Assert.Equal(RebarDesignStatus.NotPassed, result.Status);
        Assert.NotNull(result.Reason);
        Assert.True(result.VariantsChecked > 0);
    }

    [Fact]
    public void Solve_TeeUniaxial_RejectsCrowdedWeb()
    {
        var model = TestModels.UniaxialTee();
        // На отметке −380 мм между крайними осями остаётся всего 17,3 мм.
        var result = new RebarDesignSolver().Solve(model, TestModels.Options(),
            [new LoadItem { N = -600, Mx = -120 }]);
        Assert.Equal(RebarDesignStatus.NotPassed, result.Status);
        Assert.Equal(0, result.VariantsChecked);
    }

    [Fact]
    public void Solve_TeeUniaxial_Passes()
    {
        var model = TestModels.UniaxialTee(bottomY: -0.43);
        var result = new RebarDesignSolver().Solve(model, TestModels.Options(),
            [new LoadItem { N = -600, Mx = -120 }]);

        Assert.Equal(RebarDesignStatus.Ok, result.Status);
        Assert.True(result.Utilization <= 1 + 1e-3, $"η = {result.Utilization}");
        Assert.Contains(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeTop);
        Assert.Contains(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeBottom);
    }

    [Fact]
    public void Solve_SlenderColumn_WithEta_NeedsNoLessThanWithout()
    {
        var model = TestModels.SlenderRectangle();
        var loads = new[] { new LoadItem { N = -800, Mx = 10 } };
        var options = TestModels.Options();

        var without = new RebarDesignSolver().Solve(model, options, loads);
        var with = new RebarDesignSolver().Solve(model, options with
        {
            EtaEnabled = true,
            L0xM = 10,
            L0yM = 10,
            PsiX = 1,
            PsiY = 1,
        }, loads);

        Assert.Equal(RebarDesignStatus.Ok, without.Status);
        Assert.Equal(RebarDesignStatus.Ok, with.Status);
        Assert.True(with.TotalAreaM2 >= without.TotalAreaM2 - 1e-12,
            $"с η {with.TotalAreaM2 * 1e4:F2} см² < без η {without.TotalAreaM2 * 1e4:F2} см²");
    }

    [Fact]
    public void Solve_SlenderColumn_WithEta_HighSlenderness_NotPassed()
    {
        var model = TestModels.SlenderRectangle();
        var options = TestModels.Options() with { MaxCount = 2 };
        var loads = new[] { new LoadItem { N = -800, Mx = 10 } };

        var without = new RebarDesignSolver().Solve(model, options, loads);
        var with = new RebarDesignSolver().Solve(model, options with
        {
            EtaEnabled = true,
            L0xM = 40,
            L0yM = 40,
            PsiX = 1,
            PsiY = 1,
        }, loads);

        Assert.Equal(RebarDesignStatus.Ok, without.Status);
        Assert.Equal(RebarDesignStatus.NotPassed, with.Status);
        Assert.Contains(with.Combinations, c => c.Governing == RebarDesignGoverning.Stability);
    }

    [Fact]
    public void Solve_Biaxial_SymmetricColumn_Passes()
    {
        var model = TestModels.BiaxialRectangle();
        var options = TestModels.Options() with
        {
            Symmetry = RebarDesignSymmetry.Both,
            MaxCount = 4,
        };
        var loads = new[]
        {
            new LoadItem { N = -1000, Mx = -150, My = -100 },
            new LoadItem { N = -800, Mx = 120, My = 80 },
        };

        var result = new RebarDesignSolver().Solve(model, options, loads);

        Assert.Equal(RebarDesignStatus.Ok, result.Status);
        Assert.True(result.Utilization <= 1 + 1e-3, $"η = {result.Utilization}");
        Assert.Contains(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeTop);
        Assert.Contains(result.Zones, z => z.Kind == RebarDesignZoneKind.EdgeLeft);
        Assert.Contains(result.Zones, z => z.Kind == RebarDesignZoneKind.Corner);
    }

    [Fact]
    public void Solve_Biaxial_NoSymmetry_Passes()
    {
        var model = TestModels.BiaxialRectangle();
        var options = TestModels.Options() with
        {
            Symmetry = RebarDesignSymmetry.None,
            MaxCount = 3,
        };
        var loads = new[]
        {
            new LoadItem { N = -900, Mx = -140, My = 90 },
        };

        var result = new RebarDesignSolver().Solve(model, options, loads);

        Assert.Equal(RebarDesignStatus.Ok, result.Status);
        Assert.True(result.Utilization <= 1 + 1e-3, $"η = {result.Utilization}");
        Assert.Equal(4, result.Zones.Count(z => z.Kind
            is RebarDesignZoneKind.EdgeTop or RebarDesignZoneKind.EdgeBottom
                or RebarDesignZoneKind.EdgeLeft or RebarDesignZoneKind.EdgeRight));
    }
}
