namespace CSground.Domain;

/// <summary>Структурированное сообщение предрасчётной валидации (ссылается на ключ локализации).</summary>
public sealed record ValidationIssue(
    ValidationSeverity Severity,
    string Code,
    string MessageKey,
    string? TargetName = null,
    params object[] Args);
