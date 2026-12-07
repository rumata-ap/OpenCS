using CSlimit.Geometry;
using CSlimit.Plates;
using Xunit;
using Xunit.Abstractions;
using static CSlimit.Tests.Plates.PlateCases;

namespace CSlimit.Tests.Plates;

/// <summary>Собственная схема излома пользователя: λ — ровно по заданной схеме, как в ручном расчёте.</summary>
public class PlateLimitUserLinesTests(ITestOutputHelper output)
{
    static readonly EdgeSupport S = EdgeSupport.Simple, C = EdgeSupport.Clamped;

    static PlateLimitResult SolveUser(PlateLimitModel m, double h)
    {
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(h, MeshPattern.UserLines), PlateCases.Lp);
        Assert.True(r.Status == PlateLimitStatus.Ok, $"{r.Status}: {string.Join("; ", r.Messages)}");
        return r;
    }

    static UserYieldLine Line(params (double X, double Y)[] p) => new(p.Select(q => new Pt(q.X, q.Y)).ToArray());

    /// <summary>Шарнирный прямоугольник a × b, «конверт» с коньком: треугольники у коротких сторон длиной x.</summary>
    static double HipRoof(double a, double b, double x, double m) =>
        (4 * m * a / b + 2 * m * b / x) / (b * (a / 2 - x / 3));

    static PlateLimitModel HipRoofModel(double a, double b, double x)
    {
        var m = Rect(a, b, All(S), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((0, 0), (x, b / 2), (a - x, b / 2), (a, 0)));
        m.UserYieldLines.Add(Line((0, b), (x, b / 2)));
        m.UserYieldLines.Add(Line((a, b), (a - x, b / 2)));
        return m;
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.1)]
    public void SimpleSquare_TwoCrossingDiagonals_24m(double h)
    {
        var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((0, 0), (1, 1)));
        m.UserYieldLines.Add(Line((1, 0), (0, 1))); // пересечение в центре находится само
        Assert.Equal(24, SolveUser(m, h).Lambda, 24 * 1e-6);
    }

    [Fact]
    public void ClampedSquare_Diagonals_48m_SupportLinesAutomatic()
    {
        var m = Rect(1, 1, All(C), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((0, 0), (1, 1)));
        m.UserYieldLines.Add(Line((1, 0), (0, 1)));
        var r = SolveUser(m, 0.25);
        Assert.Equal(48, r.Lambda, 48 * 1e-6);
        Assert.Equal(4.0, r.YieldLines.Where(l => l.Sign < 0).Sum(l => l.Length), 1e-6); // опорные по защемлённому контуру
    }

    [Fact]
    public void Rectangle_HipRoof_ExactlyHandFormula_AndJohansenAtOptimum()
    {
        double a = 2, b = 1;
        double given = HipRoof(a, b, 0.6, 1);
        Assert.Equal(given, SolveUser(HipRoofModel(a, b, 0.6), 0.25).Lambda, given * 1e-6);

        double xOpt = Enumerable.Range(1, 9999).Select(i => i * (a / 2) / 10000).MinBy(x => HipRoof(a, b, x, 1));
        double exact = JohansenRect(a, b, 1);
        double atOpt = SolveUser(HipRoofModel(a, b, xOpt), 0.25).Lambda;
        output.WriteLine($"x* = {xOpt:F4}: λ = {atOpt:F5}, Йохансен {exact:F5}");
        Assert.Equal(exact, atOpt, exact * 1e-5);
    }

    [Fact]
    public void UserLinesInCrissCross_AreUsedBySolver()
    {
        double a = 2, b = 1;
        double xOpt = Enumerable.Range(1, 9999).Select(i => i * (a / 2) / 10000).MinBy(x => HipRoof(a, b, x, 1));
        var r = PlateLimitSolver.Solve(HipRoofModel(a, b, xOpt), new PlateLimitOptions(1.0 / 8, MeshPattern.CrissCross), PlateCases.Lp);
        double plain = PlateLimitSolver.Solve(Rect(a, b, All(S), PlateMoments.Isotropic(1, 1)), new PlateLimitOptions(1.0 / 8, MeshPattern.CrissCross), PlateCases.Lp).Lambda;
        output.WriteLine($"«конверт» {plain:F4}, «конверт» + линии пользователя {r.Lambda:F4}, Йохансен {JohansenRect(a, b, 1):F4}");
        Assert.Equal(PlateLimitStatus.Ok, r.Status);
        Assert.True(r.Lambda <= JohansenRect(a, b, 1) * 1.001, $"{r.Lambda}");
        Assert.Equal(0, r.Mesh!.UnmatchedBoundaryEdges);
    }

    [Fact]
    public void Auto_IsDefault_TakesMinimum_AndChecksUserPatternSeparately()
    {
        double a = 2, b = 1;
        var r = PlateLimitSolver.Solve(HipRoofModel(a, b, 0.6), new PlateLimitOptions(1.0 / 8), PlateCases.Lp);
        Assert.Equal(PlateLimitStatus.Ok, r.Status);
        Assert.Equal(PlateLimitSolver.AutoVariants.Count, r.Variants.Count);
        Assert.Equal(r.Variants.Where(v => v.Status == PlateLimitStatus.Ok).Min(v => v.Lambda), r.Lambda);
        foreach (var v in r.Variants) output.WriteLine($"{v.Variant!.Name}: {v.Lambda:F4}, {v.TotalTime.TotalSeconds:F2} с");
        Assert.NotNull(r.UserPatternCheck);
        Assert.Equal(HipRoof(a, b, 0.6, 1), r.UserPatternCheck!.Lambda, 1e-6 * HipRoof(a, b, 0.6, 1));
        output.WriteLine($"Auto: {r.Lambda:F4} ({r.Variant!.Name}), схема пользователя {r.UserPatternCheck.Lambda:F4}, всего {r.TotalTime.TotalSeconds:F2} с");
        // автоматические узоры линии пользователя не используют
        Assert.True(r.Lambda > JohansenRect(a, b, 1) * 1.001);
    }

    [Fact]
    public void Auto_WithoutUserLines_HasNoUserCheck()
    {
        var r = PlateLimitSolver.Solve(Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1)), new PlateLimitOptions(0.125), PlateCases.Lp);
        Assert.Null(r.UserPatternCheck);
        Assert.Equal(24, r.Lambda, 24 * 1e-3);
    }

    [Fact]
    public void PatternWithoutMechanism_IsMessage()
    {
        var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((0, 0), (1, 1))); // два треугольника, каждый опёрт по двум сторонам — сместиться не могут
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.25, MeshPattern.UserLines), PlateCases.Lp);
        Assert.Equal(PlateLimitStatus.NoMechanism, r.Status);
        Assert.Contains(r.Messages, s => s.Contains("не образует механизма"));
    }

    [Fact]
    public void LineOutsidePlate_IsValidationError()
    {
        var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((2, 2), (3, 3)));
        Assert.Contains(PlateLimitModelValidator.Validate(m, 0.25), e => e.Contains("Линия излома 1"));
    }
}
