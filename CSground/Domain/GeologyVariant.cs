using CSground.Geometry;

namespace CSground.Domain;

/// <summary>Именованный вариант работ. Выемки объединяются до укладки материалов.</summary>
public sealed record GeologyVariant(Guid Id, string Name, GroundWork[] Works)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Draft { get; init; }
}

public enum GroundWorkKind { Excavation, Replace, ReplaceToLayer, Fill, Backfill, Preparation }

/// <summary>Отметки абсолютные в метрах. Пустой верх насыпи означает проектную поверхность.
/// Для подготовки Thickness отсчитывается от FL вниз. PitId задаёт контур дна с отступом.</summary>
public sealed record GroundWork(GroundWorkKind Kind, int? PitId = null, int? StructureId = null,
    Point2d[]? Outline = null, double? Top = null, double? Bottom = null, int? MaterialId = null,
    int? TargetId = null, int? FoundationId = null, double? Thickness = null, double Margin = 0,
    string? Grade = null, double? Compaction = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ToContact { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WorkGroup? Group { get; init; }
    /// <summary>Опоры, для которых обязательно покрытие общим фиксированным контуром.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? RequiredIds { get; init; }
}

/// <summary>Общие параметры операции. Отличающиеся поля участника сохраняются при изменении группы.</summary>
public sealed record WorkGroup(Guid Id, string Name, GroundWork Defaults)
{
    public GroundWork For(int foundationId, GroundWork? member = null)
    {
        var next = Defaults with { FoundationId = foundationId, Group = this };
        if (member?.Group is not { } group) return next;
        var old = group.Defaults;
        if (group.Id != Id || member.FoundationId != foundationId || member.Kind != next.Kind)
            throw new ArgumentException(nameof(member));
        bool keepTop = member.Top != old.Top || member.ToContact != old.ToContact;
        return next with
        {
            Top = keepTop ? member.Top : next.Top,
            ToContact = keepTop ? member.ToContact : next.ToContact,
            Bottom = member.Bottom != old.Bottom ? member.Bottom : next.Bottom,
            Grade = member.Grade != old.Grade ? member.Grade : next.Grade,
            Thickness = member.Thickness != old.Thickness ? member.Thickness : next.Thickness,
            Margin = member.Margin != old.Margin ? member.Margin : next.Margin,
            MaterialId = member.MaterialId != old.MaterialId ? member.MaterialId : next.MaterialId,
            TargetId = member.TargetId != old.TargetId ? member.TargetId : next.TargetId,
            Compaction = member.Compaction != old.Compaction ? member.Compaction : next.Compaction
        };
    }
}
