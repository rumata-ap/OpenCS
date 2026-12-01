using System.Text.Json;

namespace CScore.Fem;

/// <summary>Конструктивный элемент — стержень между двумя FemNode. Создаётся кликом в 3D-редакторе.
/// Сечение и GJ-стратегия — его собственные поля (раньше жили на группе FemMemberGroup).
/// После явной команды «Дискретизировать» превращается в один или несколько расчётных КЭ.</summary>
public class FemMember : IFemCheckable
{
    public int     Id          { get; set; }
    public int     SchemaId    { get; set; }
    public string  ElemTag     { get; set; } = "";
    /// <summary>Тип: "beam" | "shell" | "truss"</summary>
    public string  ElemType    { get; set; } = "beam";
    /// <summary>JSON-массив тегов узлов: [n1, n2] для стержня, [n1,n2,n3,n4] для оболочки.</summary>
    public string  NodeIdsJson { get; set; } = "[]";
    public string? SectionTag  { get; set; }
    public string? MaterialTag { get; set; }
    /// <summary>Толщина оболочки, м (из SCAD GE/GEI). Null для стержней / если неизвестна.</summary>
    public double? ThicknessM  { get; set; }

    /// <summary>FK → cross_sections.id. Собственное сечение элемента (не группы).</summary>
    public int?    CrossSectionId   { get; set; }
    /// <summary>Стратегия крутильной жёсткости: "manual" | "saint_venant".</summary>
    public string  GjStrategy       { get; set; } = "manual";
    /// <summary>Ручное значение GJ, Н·м². Используется при GjStrategy="manual".</summary>
    public double? GjManualValue    { get; set; }
    /// <summary>FK → calc_tasks.id (Kind "torsion_bem"/"torsion_fem"). Используется при GjStrategy="saint_venant".</summary>
    public int?    GjTorsionTaskId  { get; set; }
    /// <summary>Целевая длина элемента сетки при дискретизации, м. Null означает значение по умолчанию.</summary>
    public double? TargetMeshLengthM { get; set; }

    /// <summary>FK → plate_sections.id. Сечение для нормативной проверки этого элемента напрямую
    /// (без группы) — актуально для пластин.</summary>
    public int?    PlateSectionId   { get; set; }
    /// <summary>FK → force_sets.id. Набор усилий, назначенный этому элементу напрямую.</summary>
    public int?    ForceSetId       { get; set; }
    /// <summary>JSON-сериализация SteelDesignParams для проверки этого элемента напрямую (без группы).</summary>
    public string? DesignParamsJson { get; set; }

    /// <summary>Угол поворота локальных осей Y/Z стержня вокруг его продольной оси (β-угол),
    /// градусы. 0 — автоматический выбор ориентации (см. FemLocalAxis.Vecxz), положительный
    /// угол — поворот по правилу правой руки вокруг локальной X (от узла I к узлу J).</summary>
    public double RotationDeg { get; set; }

    /// <summary>Освобождения (шарниры) конца I стержня в местных осях: биты 0–5 — N, Qy, Qz, T, My, Mz (как
    /// <see cref="FemElement.ReleaseI"/>). Null или 0 — жёсткое примыкание. При построении сетки переходит на первый КЭ
    /// КонЭ; у КонЭ с импортированной сеткой не используется (шарниры — у его КЭ).</summary>
    public int? ReleaseI { get; set; }

    /// <summary>Освобождения конца J стержня — как <see cref="ReleaseI"/>; переходят на последний КЭ КонЭ.</summary>
    public int? ReleaseJ { get; set; }

    /// <summary>Хотя бы один конец освобождён.</summary>
    public bool HasReleases => (ReleaseI ?? 0) != 0 || (ReleaseJ ?? 0) != 0;

    /// <summary>FK → planar_regions.id. Геометрическая привязка плоского конструктивного
    /// элемента (плита/стена). Null для элементов без PlanarRegion (стержни, старые импорты).</summary>
    public int?   PlanarRegionId { get; set; }
    /// <summary>Семантический тип плоского элемента: "plate" | "wall". Null для не-shell.</summary>
    public string? Kind          { get; set; }
    /// <summary>Источник Kind: "auto" (геометрическая классификация) | "manual" (ручной override).
    /// Импортёр как источник — за рамками этого среза.</summary>
    public string  KindSource    { get; set; } = "auto";

    public const string MeshSourceGenerated = "generated";
    public const string MeshSourceImported  = "imported";
    /// <summary>Откуда сетка элемента: "generated" — строится дискретизацией; "imported" — взята из
    /// импортированной схемы (кБ ЛИРЫ), дискретизация её не трогает, геометрия элемента заблокирована.</summary>
    public string  MeshSource    { get; set; } = MeshSourceGenerated;

    /// <summary>Сетка элемента импортирована — геометрию менять и пересеткивать нельзя.</summary>
    public bool IsMeshLocked => MeshSource == MeshSourceImported;

    /// <summary>Поверхностная копия КонЭ (все поля — значения или неизменяемые строки).</summary>
    public FemMember ShallowCopy() => (FemMember)MemberwiseClone();

    public const string RigidJunctionOff     = "off";
    public const string RigidJunctionCoupled = "coupled";
    /// <summary>АЖТ примыкания стержня к плите: null — авто, <see cref="RigidJunctionOff"/> — след стержня не строится.</summary>
    public string? RigidJunctionMode { get; set; }
    /// <summary>Маска DOF АЖТ примыкания в общих осях (биты как <see cref="FemNode.DofMask"/>); null — все 6.</summary>
    public int?    RigidJunctionMask { get; set; }
    /// <summary>Вид АЖТ примыкания: null — жёсткое тело, <see cref="RigidJunctionCoupled"/> — объединение перемещений.</summary>
    public string? RigidJunctionKind { get; set; }
    /// <summary>Явный след АЖТ — многоугольник <c>[[x,y,z],…]</c> в общих осях, м; важнее следа по сечению. Null — след
    /// по сечению. Заполняет фрагмент этажа из импортного АЖТ родителя.</summary>
    public string? RigidJunctionTraceJson { get; set; }

    string IFemCheckable.Tag => ElemTag;

    int[]? _nodeIds;
    int[] NodeIds => _nodeIds ??= JsonSerializer.Deserialize<int[]>(NodeIdsJson) ?? [];

    public int? Node1 => NodeIds.Length > 0 ? NodeIds[0] : null;
    public int? Node2 => NodeIds.Length > 1 ? NodeIds[1] : null;
    public int? Node3 => NodeIds.Length > 2 ? NodeIds[2] : null;
    public int? Node4 => NodeIds.Length > 3 ? NodeIds[3] : null;
}
