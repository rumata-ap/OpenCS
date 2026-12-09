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

    /// <summary>Шарнирный квадрат 6 × 6, «конверт» пользователя; участок нагрузки 0,4 × 0,4 у угла (6, 0), его диагональ
    /// лежит на диагонали плиты — отрезок линии пользователя проходит точно через вершины участка (5,8; 0,2) и (5,4; 0,6)
    /// и разбивается в них: треугольников-игл нет, λ — ровно по схеме: 8m / (12 + 2 · 0,08/9).</summary>
    [Theory]
    [InlineData(0.1)]
    [InlineData(0.125)]
    [InlineData(0.25)]
    public void Envelope_ThroughPatchVertices_NoSliver(double h)
    {
        var m = Rect(6, 6, All(S), PlateMoments.Isotropic(1, 1));
        m.AreaLoads.Add(new AreaLoad(1, [new(5.4, 0.2), new(5.8, 0.2), new(5.8, 0.6), new(5.4, 0.6)]));
        foreach (var (x, y) in new[] { (0.0, 0.0), (6.0, 0.0), (6.0, 6.0), (0.0, 6.0) })
            m.UserYieldLines.Add(Line((x, y), (3, 3)));
        // Прогиб в центре 1: диски w = y/3 и (6 − x)/3; половины участка дают по 0,08 · (1/3) / 3.
        double expected = 8 / (12 + 2 * 0.08 / 9);
        var r = SolveUser(m, h);
        output.WriteLine($"h = {h}: λ = {r.Lambda:F6}, ожидалось {expected:F6}");
        Assert.Equal(expected, r.Lambda, expected * 1e-6);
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

    /// <summary>Концы диагоналей округлены мимо углов на доли миллиметра (как «Взять из результата» до 1 мм):
    /// притягиваются к углам, λ — точно как у диагоналей из углов.</summary>
    [Fact]
    public void EndpointsOffCornersByRounding_SnapToCorners()
    {
        var m = Rect(6, 6, All(S), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((0.0003, 0.0002), (5.9998, 6.0003)));
        m.UserYieldLines.Add(Line((6.0002, -0.0003), (-0.0002, 5.9997)));
        Assert.Equal(24.0 / 36, SolveUser(m, 0.3).Lambda, 24.0 / 36 * 1e-6);
    }

    /// <summary>
    /// Линии к круглому отверстию, концы которых на 0,2–0,6 мм не попадают в вершины его многоугольника (схема из
    /// результата после округления): без притяжения разбивка давала треугольники площадью ~1e-18 м², Clarabel
    /// не сходился, HiGHS отвечал kLoadError. Теперь — ответ по существу, без отказа решателя.
    /// </summary>
    [Fact]
    public void LinesToCircularHole_RoundedEndpoints_NoSolverFailure()
    {
        var m = Rect(6, 6, All(S), PlateMoments.Isotropic(1, 1));
        var circle = Enumerable.Range(0, 24).Select(i => new Pt(3 + 0.5 * Math.Cos(-i * Math.PI / 12), 3 + 0.5 * Math.Sin(-i * Math.PI / 12))).ToArray();
        m.Holes.Add(PlateLoop.Uniform(circle, EdgeSupport.Free));
        double R(double v) => Math.Round(v, 3);
        foreach (int i in new[] { 3, 9, 15, 21 }) // вершины на диагоналях: 45°, 135°, 225°, 315°
        {
            var v = circle[i];
            m.UserYieldLines.Add(Line((v.X < 3 ? 0 : 6, v.Y < 3 ? 0 : 6), (R(v.X) + 0.0002, R(v.Y) - 0.0002)));
        }
        var r = PlateLimitSolver.Solve(m, new PlateLimitOptions(0.3, MeshPattern.UserLines), PlateCases.Lp);
        output.WriteLine($"{r.Status}: λ = {r.Lambda}; {string.Join("; ", r.Messages)}");
        Assert.True(r.Status is PlateLimitStatus.Ok, $"{r.Status}: {string.Join("; ", r.Messages)}");
    }

    [Fact]
    public void LineOutsidePlate_IsValidationError()
    {
        var m = Rect(1, 1, All(S), PlateMoments.Isotropic(1, 1));
        m.UserYieldLines.Add(Line((2, 2), (3, 3)));
        Assert.Contains(PlateLimitModelValidator.Validate(m, 0.25), e => e.Contains("Линия излома 1"));
    }
}
