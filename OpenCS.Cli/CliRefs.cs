using System.Globalization;
using OpenCS.Utilites;

namespace OpenCS.Cli;

/// <summary>
/// Ссылки на объекты проекта в аргументах правящих команд: целое число (или «#число») — id, иначе точный тег.
/// Дальше по ступеням, пока точный тег не нашёлся: псевдонимы (<paramref name="aliases"/>, напр. подпись положения узла)
/// и начало тега (<paramref name="prefix"/>, «A240» → «A240 (6-40 мм)») — оба без учёта пробелов, регистра, вида минуса,
/// десятичной запятой и кириллических двойников латиницы (А/A, В/B…). Первая ступень с совпадениями решает:
/// одно — найдено, несколько — ошибка использования (код 2) со списком подходящих; ничего — тоже код 2.
/// </summary>
static class CliRefs
{
    public static T Resolve<T>(IEnumerable<T> items, string spec, Func<T, int> id, Func<T, string> tag, string kindKey,
        Func<T, IEnumerable<string>>? aliases = null, bool prefix = false, Func<T, string>? describe = null)
    {
        var all = items.ToList();
        string text = spec.Trim();
        string idText = text.StartsWith('#') ? text[1..] : text;
        if (int.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return all.FirstOrDefault(i => id(i) == value)
                ?? throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrNotFound"), Loc.S(kindKey), value));

        string key = Normalize(text);
        var tiers = new List<Func<T, bool>> { i => string.Equals(tag(i), text, StringComparison.Ordinal) };
        if (aliases is not null)
            tiers.Add(i => key.Length > 0 && aliases(i).Any(a => Normalize(a) == key));
        if (prefix)
            tiers.Add(i => Normalize(tag(i)) is var t && (t == key || IsPrefix(t, key)));

        foreach (var tier in tiers)
        {
            var found = all.Where(tier).ToList();
            if (found.Count == 1) return found[0];
            if (found.Count > 1)
                throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrRefAmbiguous"), Loc.S(kindKey), text,
                    string.Join("; ", found.Select(i => describe is null ? $"#{id(i)}" : $"#{id(i)} {describe(i)}"))));
        }
        throw new CliException(CliExitCode.Usage, string.Format(Loc.S("CliErrRefNotFound"), Loc.S(kindKey), text));
    }

    /// <summary>Начало тега по границе слова: «A240» подходит к «A240(6-40ММ)», но не к «A2400».</summary>
    static bool IsPrefix(string tag, string key) =>
        key.Length > 0 && tag.Length > key.Length && tag.StartsWith(key, StringComparison.Ordinal)
        && !char.IsLetterOrDigit(tag[key.Length]);

    /// <summary>Ключ сравнения: без пробелов, верхний регистр, минусы и тире → «-», запятая между цифрами → «.», кириллические двойники → латиница.</summary>
    internal static string Normalize(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        for (int k = 0; k < s.Length; k++)
        {
            char c = s[k];
            if (char.IsWhiteSpace(c)) continue;
            c = char.ToUpperInvariant(c);
            c = c switch
            {
                '−' or '–' or '—' => '-',
                ',' when k > 0 && k + 1 < s.Length && char.IsDigit(s[k - 1]) && char.IsDigit(s[k + 1]) => '.',
                'А' => 'A', 'В' => 'B', 'С' => 'C', 'Е' => 'E', 'Н' => 'H', 'К' => 'K', 'М' => 'M',
                'О' => 'O', 'Р' => 'P', 'Т' => 'T', 'Х' => 'X',
                _ => c,
            };
            sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>Список номеров КЭ «1,2,5-8» и его сжатая запись.</summary>
static class ElementList
{
    /// <summary>Разбор — общий с окнами (<see cref="ElementRanges"/>); ошибка — с указанием неверной части.</summary>
    public static IReadOnlySet<int> Parse(string text) =>
        ElementRanges.TryParse(text, out var ids, out string? error)
            ? ids
            : throw new CliException(CliExitCode.Usage, error!);

    /// <summary>«1-3, 7» по возрастанию; пусто — пустая строка.</summary>
    public static string Format(IEnumerable<int> elements)
    {
        var sorted = elements.Distinct().Order().ToList();
        var parts = new List<string>();
        for (int i = 0; i < sorted.Count;)
        {
            int j = i;
            while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1) j++;
            parts.Add(j == i ? sorted[i].ToString(CultureInfo.InvariantCulture)
                : j == i + 1 ? $"{sorted[i]}, {sorted[j]}" : $"{sorted[i]}-{sorted[j]}");
            i = j + 1;
        }
        return string.Join(", ", parts);
    }
}
