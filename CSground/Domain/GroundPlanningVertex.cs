using CSgeometry;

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
    public static Polygon2d? Boundary(IEnumerable<StructureVertex> vertices)
    {
        var rings = new List<Vec2d[]>();
        foreach (var group in vertices.GroupBy(v => v.RingIndex).OrderBy(g => g.Key))
        {
            if (group.Key < 0 || (rings.Count == 0 && group.Key != 0)) return null;
            var pts = group.Select(v => new Vec2d(v.X, v.Y)).ToList();
            if (pts.Count < 3 || pts.Any(p => !p.IsFinite)) return null;
            var open = PolygonOps2d.StripClosingDuplicate(pts);
            if (open.Length < 3) return null;
            rings.Add(open);
        }
        if (rings.Count == 0) return null;
        var holes = rings.Count > 1 ? rings.Skip(1).ToArray() : [];
        if (!Predicates2d.IsValidPolygon(rings[0], holes)) return null;
        var polygon = new Polygon2d(rings[0], holes, normalizeOrientation: true);
        return polygon.Area > 0 ? polygon : null;
    }
}
