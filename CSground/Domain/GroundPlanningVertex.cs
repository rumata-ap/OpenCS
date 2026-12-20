using NetTopologySuite.Geometries;

namespace CSground.Domain;

/// <summary>Вершина поверхности вертикальной планировки (красные или чёрные отметки).</summary>
public sealed class GroundPlanningVertex
{
    public int Id { get; set; }
    public int RingIndex { get; set; }
    public int StructureId { get; set; }
    public GroundPlanningKind Kind { get; set; } = GroundPlanningKind.Red;
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}

/// <summary>Вершина замкнутой границы сооружения. Ноль обозначает внешний контур, остальные номера — отверстия.</summary>
public sealed class StructureVertex
{
    public int RingIndex { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double? Red { get; set; }
    public double? Black { get; set; }

    /// <summary>Сопоставляет старые независимые списки по координатам, сохраняя непарные отметки и порядок.</summary>
    public static List<StructureVertex> Combine(IEnumerable<GroundPlanningVertex> vertices)
    {
        var rows = new List<StructureVertex>();
        foreach (var v in vertices.OrderBy(v => v.Kind == GroundPlanningKind.Black))
        {
            var row = v.Kind == GroundPlanningKind.Black
                ? rows.FirstOrDefault(r => r.RingIndex == v.RingIndex && r.X == v.X && r.Y == v.Y && r.Black == null)
                : null;
            if (row == null)
            {
                row = new StructureVertex { RingIndex = v.RingIndex, X = v.X, Y = v.Y };
                rows.Add(row);
            }
            if (v.Kind == GroundPlanningKind.Black) row.Black = v.Z;
            else row.Red = v.Z;
        }
        return rows;
    }

    public IEnumerable<GroundPlanningVertex> Split()
    {
        if (Red is double red)
            yield return new() { RingIndex = RingIndex, X = X, Y = Y, Kind = GroundPlanningKind.Red, Z = red };
        if (Black is double black)
            yield return new() { RingIndex = RingIndex, X = X, Y = Y, Kind = GroundPlanningKind.Black, Z = black };
    }

    /// <summary>Проверяет замыкание, отсутствие пересечений и положение отверстий внутри внешней границы.</summary>
    public static Polygon? Boundary(IEnumerable<StructureVertex> vertices)
    {
        var rings = new List<LinearRing>();
        foreach (var group in vertices.GroupBy(v => v.RingIndex).OrderBy(g => g.Key))
        {
            if (group.Key < 0 || (rings.Count == 0 && group.Key != 0)) return null;
            var pts = group.Select(v => new Coordinate(v.X, v.Y)).ToList();
            if (pts.Count < 3 || pts.Any(p => !p.IsValid)) return null;
            if (!pts[0].Equals2D(pts[^1])) pts.Add(pts[0]);
            if (pts.Count < 4) return null;
            rings.Add(new LinearRing(pts.ToArray()));
        }
        if (rings.Count == 0) return null;
        var polygon = new Polygon(rings[0], rings.Skip(1).ToArray());
        return polygon.IsValid && polygon.Area > 0 ? polygon : null;
    }
}
