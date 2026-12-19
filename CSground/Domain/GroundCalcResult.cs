namespace CSground.Domain;

/// <summary>Сохранённый результат геотехнического расчёта площадки.</summary>
public sealed class GroundCalcResult
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public GroundCalcTargetType TargetType { get; set; } = GroundCalcTargetType.Foundation;
    public int TargetId { get; set; }
    public GroundCalcKind CalcKind { get; set; } = GroundCalcKind.Sp22RP;
    public string Name { get; set; } = "";
    public string CreatedAt { get; set; } = "";

    /// <summary>JSON-слепок входных данных и хэш для индикации устаревания результата.</summary>
    public string InputSnapshotJson { get; set; } = "{}";

    /// <summary>JSON-сериализованный результат расчёта.</summary>
    public string ResultJson { get; set; } = "{}";
}
