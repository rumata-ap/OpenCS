using System.CommandLine;
using System.CommandLine.Help;

using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// Справка <c>--help</c>: своё описание опции (стандартное не переведено) и раздел «Примеры» у ключевых команд —
/// готовые строки вызова, по которым человек или агент видит синтаксис без чтения сайта.
/// </summary>
sealed partial class CliApp
{
    /// <summary>Примеры по пути команды («add tasks»; корень — пустая строка). Имена файлов — русские, в --lang en заменяются.</summary>
    static readonly Dictionary<string, string[]> Examples = new(StringComparer.Ordinal)
    {
        [""] =
        [
            "opencs describe task",
            "opencs describe task limit_force",
            "opencs list tasks проект.db --json",
            "opencs add tasks проект.db --kind limit_force_batch --section Ригель --set РСУ --param solver=fast",
            "opencs run task проект.db --all --in-place --json",
            "opencs export result проект.db --task 3 -o результат.json",
        ],
        ["describe task"] =
        [
            "opencs describe task",
            "opencs describe task steel_check",
            "opencs describe task crack_width --json",
        ],
        ["add tasks"] =
        [
            "opencs add tasks проект.db --kind strain_state --section Ригель --param N=-100 --param Mx=-80 --param My=0",
            "opencs add tasks проект.db --kind limit_force_batch --section Ригель --set РСУ --param solver=fast --tag Пакет",
            "opencs add tasks проект.db --kind steel_check_batch --section Колонна --set РСУ --param LefX=6 --param LefY=3",
            "opencs add tasks проект.db --kind crack_width --section Ригель --set РСУ --calc-type NL --params @параметры.json",
        ],
        ["apply"] =
        [
            "opencs export model проект.db --to модель.json --only tasks",
            "opencs apply проект.db модель.json --dry-run",
            "opencs apply проект.db модель.json --json",
        ],
        ["export model"] =
        [
            "opencs export model проект.db --to модель.json",
            "opencs export model проект.db --to модель.json --only materials,sections,tasks",
        ],
        ["schema"] = ["opencs schema tasks", "opencs schema sections"],
        ["run task"] =
        [
            "opencs run task проект.db --all --in-place",
            "opencs run task проект.db 6 7 --out результат.db --json",
        ],
        ["run check"] = ["opencs run check проект.db --all --in-place --yes --json"],
        ["run analysis"] = ["opencs run analysis проект.db Линейный --in-place --json"],
        ["export result"] =
        [
            "opencs export result проект.db 89",
            "opencs export result проект.db --task 6 -o результат.json",
            "opencs export result проект.db --check 2",
            "opencs export result проект.db --analysis 1",
        ],
        ["import forces"] = ["opencs import forces проект.db \"РСУ в стержнях.docx\" --tag РСУ"],
    };

    static readonly (string Ru, string En)[] ExampleWords =
    [
        ("проект.db", "project.db"), ("результат.db", "result.db"), ("результат.json", "result.json"),
        ("модель.json", "model.json"), ("параметры.json", "params.json"), ("РСУ в стержнях.docx", "bar forces.docx"),
        ("Ригель", "Beam"), ("Колонна", "Column"), ("Пакет", "Batch"), ("Линейный", "Linear"), ("РСУ", "Forces"),
    ];

    /// <summary>Переводит описание опции справки (стандартное не переведено на русский).</summary>
    static void ConfigureHelp(RootCommand root)
    {
        if (root.Options.OfType<HelpOption>().FirstOrDefault() is { } help) help.Description = Loc.S("CliOptHelp");
    }

    /// <summary>
    /// «Примеры» команды — после стандартной справки. Печатаются вызывающим кодом, а не своим действием справки:
    /// HelpAction запечатан, а только для него System.CommandLine не считает ошибкой незаполненные обязательные опции.
    /// </summary>
    internal static void WriteExamples(Command command, TextWriter output)
    {
        if (!Examples.TryGetValue(CommandPath(command), out var lines)) return;
        bool english = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        output.WriteLine(Loc.S("CliHelpExamples"));
        foreach (var line in lines)
        {
            string text = line;
            if (english)
                foreach (var (ru, en) in ExampleWords) text = text.Replace(ru, en, StringComparison.Ordinal);
            output.WriteLine("  " + text);
        }
        output.WriteLine();
    }

    /// <summary>Путь команды без корня: «add tasks»; у корня — пустая строка.</summary>
    static string CommandPath(Command command)
    {
        var names = new List<string>();
        for (var c = command; c != null && c is not RootCommand; c = c.Parents.OfType<Command>().FirstOrDefault())
            names.Add(c.Name);
        names.Reverse();
        return string.Join(' ', names);
    }
}
