using CScore.Design;
using CScore.Fem;
using OpenCS.Services;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Параметры задачи подбора продольной арматуры (<see cref="RebarDesignParams"/>), регистрация видов
/// <c>rebar_design</c> / <c>rebar_design_batch</c>, их группа в дереве задач и проверка диапазонов.
/// </summary>
public sealed class RebarDesignParamsTests
{
    [Fact]
    public void RebarDesignParams_RoundTripAndValidation()
    {
        var p = new RebarDesignParams
        {
            DiametersMm = [12, 16, 20, 25], MinSpacingMm = 30, MinCount = 0, MaxCount = 5,
            Symmetry = "auto", MaxPercent = 4.5, UseManualForces = true, N = -500, Mx = -100, My = 25,
            Eta = new FemEtaParams { Enabled = true, MuX = 1.2 },
        };

        var back = RebarDesignParams.Parse(p.ToJson());

        Assert.Equal(new[] { 12, 16, 20, 25 }, back.DiametersMm);
        Assert.Equal(30, back.MinSpacingMm, 9);
        Assert.Equal(5, back.MaxCount);
        Assert.Equal(4.5, back.MaxPercent, 9);
        Assert.Equal(-500, back.N, 9);
        Assert.Equal(-100, back.Mx, 9);
        Assert.Equal(25, back.My, 9);
        Assert.True(back.UseManualForces);
        Assert.True(back.Eta is { Enabled: true, MuX: 1.2 });
    }

    [Fact]
    public void RebarDesignParams_ParseEmptyOrBroken_ReturnsDefaults()
    {
        foreach (string? json in new[] { null, "", "  ", "{}", "{не json" })
        {
            var p = RebarDesignParams.Parse(json);
            Assert.Equal(10, p.DiametersMm.Length);
            Assert.Equal(25, p.MinSpacingMm, 9);
            Assert.Equal(0, p.MinCount);
            Assert.Equal(6, p.MaxCount);
            Assert.Equal("auto", p.Symmetry);
            Assert.Equal(5.0, p.MaxPercent, 9);
            Assert.False(p.UseManualForces);
            Assert.Null(p.Eta);
        }
    }

    [Fact]
    public void CalcTaskKinds_KnowsRebarDesign()
    {
        Assert.NotNull(CalcTaskKinds.Get("rebar_design"));
        Assert.NotNull(CalcTaskKinds.Get("rebar_design_batch"));
        Assert.Equal(CalcTaskGroups.Uls, CalcTaskGroups.Classify("rebar_design"));
        Assert.Equal(CalcTaskGroups.Uls, CalcTaskGroups.Classify("rebar_design_batch"));
    }

    /// <summary>JSON по умолчанию проходит строгую проверку формы: имена полей совпадают с теми, что читает расчёт.</summary>
    [Fact]
    public void RebarDesignParams_DefaultsPassShapeAndRanges()
    {
        Assert.Empty(CalcTaskAuthoring.ValidateParams("rebar_design", new RebarDesignParams().ToJson()));
        Assert.Empty(CalcTaskAuthoring.ValidateParams("rebar_design_batch", "{}"));
    }

    [Fact]
    public void CalcTaskAuthoring_RejectsInvalidRebarDesignParams()
    {
        foreach (string json in new[] { """{"maxRows":0}""", """{"verticalSpacingMm":0}""",
            """{"objective":"unknown"}""", """{"topK":0}""", """{"budget":0}""", """{"stirrupMm":8}""" })
            Assert.NotEmpty(CalcTaskAuthoring.ValidateParams("rebar_design",json));
        Assert.NotEmpty(CalcTaskAuthoring.ValidateParams("rebar_design", """{"maxCount":0}"""));
        Assert.NotEmpty(CalcTaskAuthoring.ValidateParams("rebar_design_batch", """{"minPercentOverride":2,"maxPercent":1}"""));
        Assert.NotEmpty(CalcTaskAuthoring.ValidateParams("rebar_design", """{"minPercentOverride":-1}"""));
        Assert.Contains(CalcTaskAuthoring.ValidateParams("rebar_design", """{"diametersMm":[]}"""),
            e => e.Path == "params.DiametersMm");
        Assert.Contains(CalcTaskAuthoring.ValidateParams("rebar_design", """{"diametersMm":[12,-4]}"""),
            e => e.Path == "params.DiametersMm");
        Assert.Contains(CalcTaskAuthoring.ValidateParams("rebar_design", """{"minSpacingMm":0}"""),
            e => e.Path == "params.MinSpacingMm");
        Assert.Contains(CalcTaskAuthoring.ValidateParams("rebar_design", """{"minCount":5,"maxCount":2}"""),
            e => e.Path == "params.MaxCount");
        Assert.Contains(CalcTaskAuthoring.ValidateParams("rebar_design", """{"maxPercent":0}"""),
            e => e.Path == "params.MaxPercent");
        Assert.Contains(CalcTaskAuthoring.ValidateParams("rebar_design", """{"symmetry":"tri"}"""),
            e => e.Path == "params.Symmetry");
    }
}
