namespace CScore.Fem.Wizards;

/// <summary>
/// Ошибка параметров мастера схемы: путь поля в виде JSON-параметров (<c>spans[0]</c>, <c>loadCases[1].loads[0].to</c>,
/// <c>section.b</c>) и ключ строки локализации с аргументами подстановки. Текст собирает служба (ядро без Loc).
/// </summary>
public sealed record FemWizardIssue(string Path, string Key, params object[] Args);
