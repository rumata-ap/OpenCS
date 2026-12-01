namespace CScore.Fem.Wizards;

/// <summary>
/// Результат мастера — состав схемы обычными доменными объектами с временными Id: узлы и КонЭ <c>-(номер)</c>,
/// загружения <c>-(номер)</c>, нагрузки — 0. Ссылки: <see cref="FemMemberLoad.MemberId"/> → Id КонЭ,
/// <see cref="FemNodeLoad.NodeId"/> → Id узла, <c>LoadCaseId</c> → Id загружения; сечения — по ролям
/// (<see cref="MemberRoles"/>: тег КонЭ → роль), их Id назначает служба. Координаты — м, силы — Н.
/// </summary>
public sealed class FemWizardModel
{
    public List<FemNode> Nodes { get; } = [];
    public List<FemMember> Members { get; } = [];
    /// <summary>Тег КонЭ → роль сечения (<see cref="BeamWizard.RoleBeam"/> и др.).</summary>
    public Dictionary<string, string> MemberRoles { get; } = new(StringComparer.Ordinal);
    public List<FemLoadCase> LoadCases { get; } = [];
    public List<FemMemberLoad> MemberLoads { get; } = [];
    public List<FemNodeLoad> NodeLoads { get; } = [];
    /// <summary>Шаг сетки стержней схемы, м (<see cref="FemSchema.MeshBarStepM"/>).</summary>
    public double? MeshBarStepM { get; set; }
}
