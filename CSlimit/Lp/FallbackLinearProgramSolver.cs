namespace CSlimit.Lp;

/// <summary>Основной решатель ЛП и запасной: запасной вызывается только при сбое основного (Failed —
/// не загружена DLL, паника, решение не найдено). «Несовместна» и «неограничена» — ответ по существу, не сбой.</summary>
public sealed class FallbackLinearProgramSolver(ILinearProgramSolver primary, ILinearProgramSolver backup, string backupName)
    : ILinearProgramSolver
{
    public ILinearProgramSolver Primary { get; } = primary;
    public ILinearProgramSolver Backup { get; } = backup;

    public LpResult Solve(LinearProgram lp, CancellationToken cancel = default)
    {
        var r = Primary.Solve(lp, cancel);
        if (r.Status != LpStatus.Failed) return r;
        var b = Backup.Solve(lp, cancel);
        string note = $"{r.Message}; решено запасным решателем {backupName}";
        return b with { Time = r.Time + b.Time, Message = b.Message == "" ? note : $"{note}: {b.Message}" };
    }
}
