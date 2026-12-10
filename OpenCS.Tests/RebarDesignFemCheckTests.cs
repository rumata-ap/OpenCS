using CScore;
using CScore.Design;
using CScore.Fem;
using OpenCS.Services;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Регистрация подбора продольной арматуры по НДМ (<c>rebar_design</c>) как проверки по КЭ: список видов,
/// подпись, разбор параметров, проверка без источников армирования и общие с задачей диапазоны.
/// </summary>
public sealed class RebarDesignFemCheckTests
{
    static FemCheckRefs Refs()
    {
        var schema = new FemSchema { Id = 1, Tag = "С" };
        schema.MemberGroups.Add(new FemMemberGroup { Id = 3, SchemaId = 1, Tag = "Балки" });
        return new FemCheckRefs(schema, [], [], [new ForceSet { Id = 11, Tag = "РСУ (C)", Kind = "bar" }], []);
    }

    static FemCheck Check(string? json = null) => new()
    {
        SchemaId = 1, MemberId = 3, Tag = "Балки / подбор арматуры", NormCode = FemCheckAuthoring.RebarDesign,
        ForceSetIdsJson = "[11]", ParamsJson = json ?? new RebarDesignParams { DiametersMm = [16, 20] }.ToJson(),
    };

    [Fact]
    public void FemCheckAuthoring_KnowsRebarDesign()
    {
        Assert.Contains("rebar_design", FemCheckAuthoring.NormCodes);
        var json = new RebarDesignParams { DiametersMm = [16, 20] }.ToJson();
        var p = RebarDesignParams.Parse(json);
        Assert.Equal([16, 20], p.DiametersMm);
    }

    /// <summary>
    /// Проверка вида <c>rebar_design</c>: армирование подбирается, источники не нужны — параметры берутся
    /// из <see cref="RebarDesignParams.Parse"/>, ошибок у корректной проверки нет.
    /// </summary>
    [Fact]
    public void FemCheckContext_RebarDesignDoesNotRequireRebarSources()
    {
        var check = Check();

        Assert.False(FemCheckContext.UsesRebarSources(check));
        Assert.True(FemCheckContext.UsesRebarSources(new FemCheck { NormCode = FemCheckAuthoring.RcBar }));
        Assert.True(FemCheckContext.UsesRebarSources(new FemCheck { NormCode = FemCheckAuthoring.RcPlate }));
        Assert.Equal([16, 20], FemCheckContext.DesignParams(check)!.DiametersMm);
        Assert.Null(FemCheckContext.DesignParams(new FemCheck { NormCode = FemCheckAuthoring.RcBar }));

        Assert.Empty(FemCheckAuthoring.Validate(Refs(), check));
    }

    /// <summary>Диапазоны параметров — те же, что у задачи подбора арматуры.</summary>
    [Fact]
    public void FemCheckAuthoring_RebarDesignParams_CheckedAsTask()
    {
        Assert.Contains(FemCheckAuthoring.Validate(Refs(), Check("""{"diametersMm":[]}""")),
            e => e.Path == "params.DiametersMm");
        Assert.Contains(FemCheckAuthoring.Validate(Refs(), Check("""{"symmetry":"tri"}""")),
            e => e.Path == "params.Symmetry");
    }
}
