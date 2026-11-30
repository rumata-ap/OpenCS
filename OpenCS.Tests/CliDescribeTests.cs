using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCS.Cli;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Справка консоли для агентов: <c>describe task</c> (поля params по видам), примеры в <c>--help</c>, допустимые имена
/// в ошибке неизвестного параметра. Консоль задаёт язык строк глобально — коллекция без параллельности с LocTests.
/// </summary>
[Collection("Loc language")]
public sealed class CliDescribeTests : IDisposable
{
    public void Dispose() => Loc.SetLanguage(null);

    static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = await CliApp.RunAsync(args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task DescribeTask_Json_GivesRequirementsDefaultsAndDescriptions()
    {
        var (code, output, _) = await Run("describe", "task", "limit_force", "--json");

        Assert.Equal(CliExitCode.Ok, code);
        var root = JsonNode.Parse(output)!;
        Assert.Equal("cross", (string?)root["section"]);
        Assert.Equal("optional", (string?)root["forceSet"]);
        Assert.Equal("C", (string?)root["defaultCalcType"]);
        var fields = root["params"]![0]!["fields"]!.AsArray();
        var solver = fields.Single(f => (string?)f!["name"] == "Solver")!;
        Assert.Equal("string", (string?)solver["type"]);
        Assert.Equal("bisection", (string?)solver["default"]);
        var n = fields.Single(f => (string?)f!["name"] == "N")!;
        Assert.True((bool)n["nullable"]!);
        // Описание — из XML-документации CScore (кН — единица ручного N).
        Assert.Contains("кН", (string?)n["description"]);
    }

    [Fact]
    public async Task DescribeTask_NestedFieldsAndEnums()
    {
        var (code, output, _) = await Run("describe", "task", "steel_check");

        Assert.Equal(CliExitCode.Ok, code);
        Assert.Contains("ManualForces.N", output);
        Assert.Contains("Profile.Kind", output);
        Assert.Contains("IBeam", output);        // варианты перечисления
        Assert.DoesNotContain("DesignLengthX", output); // устаревшие поля скрыты
    }

    [Fact]
    public async Task DescribeTask_WithoutKind_ListsAllKinds()
    {
        var (code, output, _) = await Run("describe", "task", "--json");

        Assert.Equal(CliExitCode.Ok, code);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(CalcTaskKinds.Names.Count, json.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task DescribeTask_UnknownKind_IsUsageError()
    {
        var (code, _, err) = await Run("describe", "task", "nope");

        Assert.Equal(CliExitCode.Usage, code);
        Assert.Contains("limit_force", err);
    }

    /// <summary>Справочник согласован с проверкой: умолчания всех полей верхнего уровня принимаются как params.</summary>
    [Fact]
    public void Catalog_DefaultsOfEveryKind_PassParamsShapeCheck()
    {
        foreach (string kind in CalcTaskKinds.Names)
        {
            var groups = CalcTaskParamsCatalog.Describe(kind);
            Assert.NotEmpty(groups);
            var obj = new JsonObject();
            foreach (var f in groups.SelectMany(g => g.Fields))
                if (f.Default != null && !obj.ContainsKey(f.Name)) obj[f.Name] = f.Default.DeepClone();
            var errors = CalcTaskAuthoring.ValidateParamsShape(kind, obj.ToJsonString());
            Assert.True(errors.Count == 0, $"{kind}: {string.Join("; ", errors.Select(e => $"{e.Path}: {e.Message}"))}");
        }
    }

    [Fact]
    public void UnknownParam_MessageListsKnownNames()
    {
        Loc.SetLanguage(Loc.Russian);
        var errors = CalcTaskAuthoring.ValidateParams("strain_state", "{\"Nx\": 1}");

        var error = Assert.Single(errors);
        Assert.Equal("params.Nx", error.Path);
        Assert.Contains("EtaL", error.Message);
        Assert.Contains("Solver", error.Message);
    }

    [Fact]
    public async Task Help_ShowsExamples_EvenWithoutRequiredOptions()
    {
        var (code, output, err) = await Run("add", "tasks", "--help");

        Assert.Equal(CliExitCode.Ok, code);
        Assert.Equal("", err);
        Assert.Contains("Примеры:", output);
        Assert.Contains("opencs add tasks проект.db --kind", output);
        Assert.Contains("Показать справку по команде", output);
    }

    [Fact]
    public async Task Help_English_TranslatesExampleFileNames()
    {
        var (code, output, _) = await Run("--help", "--lang", "en");

        Assert.Equal(CliExitCode.Ok, code);
        Assert.Contains("Examples:", output);
        Assert.Contains("opencs run task project.db --all", output);
    }
}
