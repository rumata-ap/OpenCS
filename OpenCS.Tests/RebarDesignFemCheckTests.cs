using System.Text.Json;
using CScore;
using CScore.Design;
using CScore.Fem;
using OpenCS.Services;
using OpenCS.Tasks;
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

    /// <summary>
    /// Подбор по двум КЭ одного сечения: строки по КЭ, сводка по сечению с рекомендацией по огибающей.
    /// </summary>
    [Fact]
    public void Run_TwoElementsOneSection_GroupsAndRecommends()
    {
        var (db, section, path) = RebarDesignTestProject.Create();
        try
        {
            var check = new FemCheck
            {
                NormCode = "rebar_design",
                ParamsJson = new RebarDesignParams { DiametersMm = [12, 16, 20, 25] }.ToJson(),
            };
            var scope = new FemCheckScope([], [
                new FemCheckScopeElement(1, new FemElement { ElemType = "bar", CrossSectionId = section.Id }, null),
                new FemCheckScopeElement(2, new FemElement { ElemType = "bar", CrossSectionId = section.Id }, null),
            ], RefersToMeshElements: false);
            var sets = new List<ForceSet>
            {
                new()
                {
                    Tag = "РСУ", Items =
                    [
                        new LoadItem { SourceElementNum = 1, N = -500, Mx = -100 },
                        new LoadItem { SourceElementNum = 2, N = -800, Mx = -60, My = 40 },
                    ],
                },
            };
            var inputs = new FemPerElementInputs { TargetBarSection = section, BarSectionById = _ => section };

            var result = RebarDesignFemCheckRunner.Run(db, check, scope, sets, inputs);

            Assert.Equal("ok", result.Status);
            Assert.Equal("rebar_design", result.TaskKind);
            using var doc = JsonDocument.Parse(result.DataJson);
            var elements = doc.RootElement.GetProperty("elements");
            Assert.Equal(2, elements.GetArrayLength());
            Assert.All(elements.EnumerateArray(), row =>
            {
                Assert.Equal("ok", row.GetProperty("status").GetString());
                Assert.Equal(section.Id, row.GetProperty("sectionId").GetInt32());
                Assert.True(row.GetProperty("utilization").GetDouble() > 0);
                Assert.True(row.GetProperty("zones").GetArrayLength() > 0);
            });

            var sections = doc.RootElement.GetProperty("sections").EnumerateArray().ToList();
            var summary = Assert.Single(sections);
            Assert.Equal(section.Id, summary.GetProperty("sectionId").GetInt32());
            Assert.Equal("ok", summary.GetProperty("status").GetString());
            Assert.True(summary.GetProperty("worstElementId").GetInt32() is 1 or 2);
            Assert.True(summary.GetProperty("recommended").GetArrayLength() > 0);
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }

    /// <summary>Непараметрическое сечение КЭ — строка и проверка целиком «неприменимы».</summary>
    [Fact]
    public void Run_NonParametricSection_IsNotApplicable()
    {
        var (db, _, path) = RebarDesignTestProject.Create();
        try
        {
            var plain = new CrossSection { Tag = "Непараметрическое сечение" };
            var check = new FemCheck
            {
                NormCode = "rebar_design",
                ParamsJson = new RebarDesignParams { DiametersMm = [12, 16, 20] }.ToJson(),
            };
            var scope = new FemCheckScope([], [
                new FemCheckScopeElement(1, new FemElement { ElemType = "bar", CrossSectionId = plain.Id }, null),
            ], RefersToMeshElements: false);
            var sets = new List<ForceSet>
            {
                new() { Tag = "РСУ", Items = [new LoadItem { SourceElementNum = 1, N = -500, Mx = -100 }] },
            };
            var inputs = new FemPerElementInputs { TargetBarSection = plain, BarSectionById = _ => plain };

            var result = RebarDesignFemCheckRunner.Run(db, check, scope, sets, inputs);

            Assert.Equal("not_applicable", result.Status);
            using var doc = JsonDocument.Parse(result.DataJson);
            var row = Assert.Single(doc.RootElement.GetProperty("elements").EnumerateArray());
            Assert.Equal("not_applicable", row.GetProperty("status").GetString());
            Assert.Contains("параметрическим", row.GetProperty("reason").GetString());
            Assert.Equal(0, doc.RootElement.GetProperty("sections").GetArrayLength());
        }
        finally
        {
            db.Dispose();
            RebarDesignTestProject.Delete(path);
        }
    }
}
