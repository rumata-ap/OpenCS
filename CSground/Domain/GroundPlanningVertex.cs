namespace CSground.Domain;

/// <summary>Вершина поверхности вертикальной планировки (красные или чёрные отметки).</summary>
public sealed class GroundPlanningVertex
{
    public int Id { get; set; }
    public int StructureId { get; set; }
    public GroundPlanningKind Kind { get; set; } = GroundPlanningKind.Red;
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}
