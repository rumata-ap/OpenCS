using CScore.Planar;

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
    /// <summary>Шаг сетки пластин схемы, м (<see cref="FemSchema.MeshPlateStepM"/>).</summary>
    public double? MeshPlateStepM { get; set; }

    /// <summary>Плоские области пластинчатых КонЭ (тег области = тег КонЭ); Id назначает служба при записи в БД.</summary>
    public List<PlanarRegion> Regions { get; } = [];
    /// <summary>Тег пластинчатого КонЭ → роль сечения пластины (<see cref="PlateWizard.RolePlate"/>); Id назначает служба.</summary>
    public Dictionary<string, string> PlateRoles { get; } = new(StringComparer.Ordinal);
    /// <summary>Линейные связи граней пластин (тег КонЭ, сторона контура, маска).</summary>
    public List<FemLineSupport> LineSupports { get; } = [];
    /// <summary>Нагрузки на КЭ с целью «теги КонЭ»; <c>LoadCaseId</c> — Id загружения модели.</summary>
    public List<FemElementLoad> ElementLoads { get; } = [];
    /// <summary>Поля схемы (заданные смещения); <see cref="Fields.FemFieldDefinition.LoadCaseId"/> — Id загружения модели,
    /// Id схемы и загружения в БД назначает служба.</summary>
    public List<Fields.FemField> Fields { get; } = [];
}
