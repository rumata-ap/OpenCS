using System.Text.Json.Nodes;
using OpenCS.Cli;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Консоль: <c>describe task</c> для задач подбора продольной арматуры (<c>rebar_design</c> и
/// <c>rebar_design_batch</c>). Вид описан общей таблицей <see cref="CalcTaskKinds"/>, поэтому отдельной
/// ветки консоли нет — проверяются требования вида и поля параметров.
/// Коллекция без параллельности: консоль задаёт язык строк глобально.
/// </summary>
[Collection("Loc language")]
public sealed class RebarDesignCliTests : IDisposable
{
    /// <summary>Поля параметров, которые обязана показать справка обоих видов.</summary>
    static readonly string[] ParamFields =
    [
        "DiametersMm", "MinSpacingMm", "MinCount", "MaxCount", "Symmetry", "MaxPercent", "UseManualForces", "MaxRows", "Objective", "Exact", "Budget", "TopK",
    ];

    [Fact]
    public async Task CliCreatesAndRunsMultirowDesignWithAlternatives()
    {
        var (db,section,path) = RebarDesignTestProject.Create();
        db.Dispose();
        try
        {
            var add = await Run("add","tasks",path,"--kind","rebar_design","--section",section.Id.ToString(),
                "--params","""{"diametersMm":[16,18],"minCount":2,"maxCount":2,"maxRows":2,"minPercentOverride":0.8,"surfaceCoverMm":25,"stirrupMm":8,"exact":true,"topK":2,"useManualForces":true,"n":-100}""",
                "--json");
            Assert.True(add.Code == CliExitCode.Ok,add.Err + add.Out);
            var run = await Run("run","task",path,"--all","--in-place","--with-data","--json");
            Assert.True(run.Code == CliExitCode.Ok,run.Err + run.Out);
            Assert.Contains("\"alternatives\"",run.Out);
            Assert.Contains("\"optimal\":true",run.Out.Replace(" ",""));
            Assert.Contains("\"row\":2",run.Out.Replace(" ",""));
        }
        finally { RebarDesignTestProject.Delete(path); }
    }

    public void Dispose() => Loc.SetLanguage(null);

    static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Описание вида: одиночная задача — набор и строка необязательны, пакет — набор обязателен.</summary>
    [Theory]
    [InlineData("rebar_design", "optional", "optional")]
    [InlineData("rebar_design_batch", "required", "none")]
    public async Task DescribeTask_Json_HasKindRequirementsAndParamFields(string kind, string forceSet, string row)
    {
        var (code, output, err) = await Run("describe", "task", kind, "--json");

        Assert.Equal(CliExitCode.Ok, code);
        Assert.Equal("", err);
        var root = JsonNode.Parse(output)!;
        Assert.Equal(kind, (string?)root["kind"]);
        Assert.Equal("cross", (string?)root["section"]);
        Assert.Equal(forceSet, (string?)root["forceSet"]);
        Assert.Equal(row, (string?)root["row"]);

        var groups = root["params"]!.AsArray();
        var group = Assert.Single(groups)!;
        Assert.Equal("RebarDesignParams", (string?)group["typeName"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)group["description"]));
        var names = group["fields"]!.AsArray().Select(f => (string?)f!["name"]).ToList();
        foreach (string name in ParamFields)
            Assert.Contains(name, names);
    }

    /// <summary>Текстовая справка перечисляет все ключевые поля параметров для обоих видов.</summary>
    [Theory]
    [InlineData("rebar_design")]
    [InlineData("rebar_design_batch")]
    public async Task DescribeTask_Text_ListsRebarDesignFields(string kind)
    {
        var (code, output, err) = await Run("describe", "task", kind);

        Assert.Equal(CliExitCode.Ok, code);
        Assert.Equal("", err);
        Assert.Contains("RebarDesignParams", output);
        foreach (string name in ParamFields)
            Assert.Contains(name, output);
    }
}
