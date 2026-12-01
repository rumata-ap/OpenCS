using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// Справочник видов: <c>describe task [вид]</c> — требования вида задачи и поля <c>params</c> (тип, умолчание, варианты,
/// описание из документации классов параметров). Проект не нужен.
/// </summary>
sealed partial class CliApp
{
    readonly Argument<string?> _describeTaskKind = new("kind") { Arity = ArgumentArity.ZeroOrOne };

    Command DescribeCommand()
    {
        _describeTaskKind.Description = Loc.S("CliArgDescribeTaskKind");
        var task = new Command("task", Loc.S("CliCmdDescribeTask")) { _describeTaskKind };
        task.SetAction((p, ct) => Handle(p, ct, DescribeTaskAsync));
        return new Command("describe", Loc.S("CliCmdDescribe")) { task, DescribeWizardCommand() };
    }

    Task<int> DescribeTaskAsync(CliCall call)
    {
        string? kind = call.Parse.GetValue(_describeTaskKind)?.Trim();
        if (string.IsNullOrEmpty(kind))
        {
            WriteKindList(call);
            return Task.FromResult(CliExitCode.Ok);
        }
        var spec = CalcTaskKinds.Get(kind)
            ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrUnknownKind"), kind,
                string.Join(", ", CalcTaskKinds.Names)));
        var groups = CalcTaskParamsCatalog.Describe(kind);

        if (call.Json)
        {
            CliOutput.WriteJson(call.Out, new
            {
                Kind = spec.Kind,
                Section = Code(spec.Section),
                ForceSet = Code(spec.Set),
                ForceSetKind = spec.Set == CalcTaskRefNeed.None ? null : spec.ShellSet ? "shell" : "bar",
                Row = Code(spec.Row),
                CalcTypes = spec.CalcTypes.Select(c => c.ToString()),
                DefaultCalcType = spec.CalcTypes[0].ToString(),
                spec.ParamsInOwnWindow,
                Params = groups
            });
            return Task.FromResult(CliExitCode.Ok);
        }

        var o = call.Out;
        CliOutput.WritePairs(o,
        [
            (Loc.S("CliDescribeKind"), spec.Kind),
            (Loc.S("CliDescribeSection"), SectionText(spec.Section)),
            (Loc.S("CliDescribeSet"), spec.Set == CalcTaskRefNeed.None ? RefText(spec.Set)
                : $"{RefText(spec.Set)} ({Loc.S(spec.ShellSet ? "CliDescribeSetShell" : "CliDescribeSetBar")})"),
            (Loc.S("CliDescribeRow"), RefText(spec.Row)),
            (Loc.S("CliDescribeCalcTypes"), string.Format(Loc.S("CliDescribeCalcTypesValue"),
                string.Join(", ", spec.CalcTypes), spec.CalcTypes[0]))
        ]);
        if (spec.ParamsInOwnWindow)
        {
            o.WriteLine();
            o.WriteLine(Loc.S("CliDescribeOwnWindow"));
        }
        foreach (var g in groups)
        {
            o.WriteLine();
            o.WriteLine(string.Format(Loc.S("CliDescribeParams"), g.TypeName) + (g.Description is { } d ? " " + d : ""));
            if (g.Fields.Count == 0)
            {
                o.WriteLine(Loc.S("CliDescribeNoParams"));
                continue;
            }
            var rows = new List<string[]>();
            Flatten(g.Fields, "", rows);
            CliOutput.WriteTable(o,
                [Loc.S("CliDescribeColParam"), Loc.S("CliDescribeColType"), Loc.S("CliDescribeColDefault"), Loc.S("CliDescribeColDescription")],
                rows);
        }
        o.WriteLine();
        o.WriteLine(Loc.S("CliDescribeFooter"));
        return Task.FromResult(CliExitCode.Ok);
    }

    void WriteKindList(CliCall call)
    {
        var specs = CalcTaskKinds.Names.Select(n => CalcTaskKinds.Get(n)!).ToList();
        if (call.Json)
        {
            CliOutput.WriteJson(call.Out, specs.Select(s => new
            {
                s.Kind,
                Section = Code(s.Section),
                ForceSet = Code(s.Set),
                Row = Code(s.Row),
                CalcTypes = s.CalcTypes.Select(c => c.ToString())
            }));
            return;
        }
        CliOutput.WriteTable(call.Out,
            [Loc.S("CliDescribeColKind"), Loc.S("CliDescribeSection"), Loc.S("CliDescribeSet"), Loc.S("CliDescribeRow"),
             Loc.S("CliDescribeCalcTypes")],
            specs.Select(s => new[]
            {
                s.Kind, SectionText(s.Section),
                s.Set == CalcTaskRefNeed.None ? RefText(s.Set)
                    : $"{RefText(s.Set)} ({Loc.S(s.ShellSet ? "CliDescribeSetShell" : "CliDescribeSetBar")})",
                RefText(s.Row), string.Join(", ", s.CalcTypes)
            }));
        call.Out.WriteLine();
        call.Out.WriteLine(Loc.S("CliDescribeListFooter"));
    }

    /// <summary>Строки таблицы полей: вложенные — через точку, элементы массива — «[]».</summary>
    static void Flatten(IReadOnlyList<CalcTaskParamField> fields, string prefix, List<string[]> rows)
    {
        foreach (var f in fields)
        {
            string name = prefix + f.Name;
            string type = (f.ItemType != null ? f.ItemType + "[]" : f.Type) + (f.Nullable ? "?" : "");
            string description = f.Description ?? "";
            if (f.Values is { Count: > 0 })
                description = (description.Length > 0 ? description + " " : "")
                              + string.Format(Loc.S("CliDescribeValues"), string.Join(", ", f.Values));
            rows.Add([name, type, f.Default == null ? "—" : f.Default.ToJsonString(CompactJson), description]);
            if (f.Fields is { Count: > 0 })
                Flatten(f.Fields, name + (f.ItemType != null ? "[]." : "."), rows);
        }
    }

    /// <summary>Умолчание одной строкой, кириллица без \u-экранирования.</summary>
    static readonly JsonSerializerOptions CompactJson = new() { Encoder = CliOutput.Json.Encoder };

    static string Code<T>(T value) where T : Enum => value.ToString().ToLowerInvariant();

    static string SectionText(CalcTaskSectionKind kind) => Loc.S(kind switch
    {
        CalcTaskSectionKind.Staged => "CliDescribeSectionStaged",
        CalcTaskSectionKind.Plate => "CliDescribeSectionPlate",
        CalcTaskSectionKind.Fire => "CliDescribeSectionFire",
        CalcTaskSectionKind.None => "CliDescribeSectionNone",
        _ => "CliDescribeSectionCross",
    });

    static string RefText(CalcTaskRefNeed need) => Loc.S(need switch
    {
        CalcTaskRefNeed.Required => "CliDescribeRefRequired",
        CalcTaskRefNeed.Optional => "CliDescribeRefOptional",
        _ => "CliDescribeRefNone",
    });
}
