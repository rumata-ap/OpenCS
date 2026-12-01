namespace CScore.Fem.Editing;

/// <summary>
/// Шарниры концов набора стержневых КонЭ, как их показывает окно «Шарниры концов…»: по каждому из шести местных DOF
/// (N, Qy, Qz, T, My, Mz) конца I и J — освобождён у всех (true) / закреплён у всех (false) / разный (null).
/// </summary>
public sealed record MemberReleasesSummary(bool?[] I, bool?[] J)
{
    /// <summary>Шарнир: освобождены изгибающие моменты My и Mz.</summary>
    public const int Hinge = 0b110000;

    public static MemberReleasesSummary Of(IReadOnlyList<FemMember> members) =>
        new(Bits(members.Select(m => m.ReleaseI ?? 0)), Bits(members.Select(m => m.ReleaseJ ?? 0)));

    static bool?[] Bits(IEnumerable<int> masks)
    {
        var list = masks.ToList();
        var r = new bool?[6];
        for (int b = 0; b < 6; b++)
        {
            int bit = b;
            var d = list.Select(m => (m & (1 << bit)) != 0).Distinct().ToList();
            r[b] = d.Count == 1 ? d[0] : null;
        }
        return r;
    }

    /// <summary>
    /// Команда одной отменой: заданные биты ставятся всем КонЭ, неопределённые (null) остаются у каждого свои.
    /// Пустая маска хранится как null. Null — менять нечего.
    /// </summary>
    public static IFemEditCommand? BuildCommand(IReadOnlyList<FemMember> members, IReadOnlyList<bool?> i, IReadOnlyList<bool?> j)
    {
        var commands = members
            .Select(m => (Member: m, Target: (I: Apply(m.ReleaseI, i), J: Apply(m.ReleaseJ, j))))
            .Where(x => x.Target != (Norm(x.Member.ReleaseI), Norm(x.Member.ReleaseJ)))
            .GroupBy(x => x.Target)
            .Select(g => (IFemEditCommand)new SetMemberReleasesCommand(g.Select(x => x.Member).ToList(), g.Key.I, g.Key.J))
            .ToList();
        return commands.Count == 0 ? null : new CompositeFemCommand(commands);
    }

    static int? Norm(int? mask) => (mask ?? 0) == 0 ? null : mask;

    static int? Apply(int? current, IReadOnlyList<bool?> bits)
    {
        int mask = current ?? 0;
        for (int b = 0; b < 6; b++)
        {
            if (bits[b] == true) mask |= 1 << b;
            else if (bits[b] == false) mask &= ~(1 << b);
        }
        return mask == 0 ? null : mask;
    }
}

/// <summary>Шарниры концов у стержневых КонЭ (маски местных DOF; null — жёстко).</summary>
public sealed class SetMemberReleasesCommand(IReadOnlyList<FemMember> members, int? releaseI, int? releaseJ) : IFemEditCommand
{
    (int? I, int? J)[] _old = [];

    public void Do(FemSchemaEditSession session)
    {
        _old = members.Select(m => (m.ReleaseI, m.ReleaseJ)).ToArray();
        foreach (var m in members) (m.ReleaseI, m.ReleaseJ) = (releaseI, releaseJ);
    }

    public void Undo(FemSchemaEditSession session)
    {
        for (int k = 0; k < members.Count; k++) (members[k].ReleaseI, members[k].ReleaseJ) = _old[k];
    }
}
