using CSground.Geometry;

namespace CSground.Domain;

/// <summary>Именованный вариант работ. Выемки объединяются до укладки материалов.</summary>
public sealed record GeologyVariant(Guid Id, string Name, GroundWork[] Works);

public enum GroundWorkKind { Excavation, Replace, ReplaceToLayer, Fill, Backfill, Preparation }

/// <summary>Отметки абсолютные в метрах. Пустой верх насыпи означает проектную поверхность.
/// Для подготовки Thickness отсчитывается от FL вниз. PitId задаёт контур дна с отступом.</summary>
public sealed record GroundWork(GroundWorkKind Kind, int? PitId = null, int? StructureId = null,
    Point2d[]? Outline = null, double? Top = null, double? Bottom = null, int? MaterialId = null,
    int? TargetId = null, int? FoundationId = null, double? Thickness = null, double Margin = 0,
    string? Grade = null, double? Compaction = null);
