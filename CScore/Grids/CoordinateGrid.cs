namespace CScore.Grids;

/// <summary>Ось сетки — отрезок в локальном плане сетки, м.</summary>
public sealed record GridAxis(Guid Id, string Name, double X1, double Y1, double X2, double Y2);

/// <summary>Отметка — высота от начала сетки, м.</summary>
public sealed record GridLevel(Guid Id, string Name, double Z);

/// <summary>Пространственная сетка осей и отметок.</summary>
public sealed class CoordinateGrid
{
    public int Id { get; set; }
    /// <summary>null — сетка проекта.</summary>
    public int? OwnerSchemaId { get; set; }
    public string Name { get; set; } = "";
    public double X0 { get; set; }
    public double Y0 { get; set; }
    public double Z0 { get; set; }
    public double RotationDeg { get; set; }
    public bool Visible { get; set; } = true;
    /// <summary>Отметка, на которой рисуются оси в 3D; null — нижняя.</summary>
    public Guid? DisplayLevelId { get; set; }
    public List<GridAxis> Axes { get; set; } = [];
    public List<GridLevel> Levels { get; set; } = [];

    public (double X, double Y, double Z) ToOwner(double x, double y, double z = 0)
    {
        double a = RotationDeg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return (X0 + x * c - y * s, Y0 + x * s + y * c, Z0 + z);
    }

    /// <summary>Пересечение прямых двух осей в локальном плане; null — параллельны.</summary>
    public static (double X, double Y)? Intersect(GridAxis a, GridAxis b)
    {
        double ax = a.X2 - a.X1, ay = a.Y2 - a.Y1, bx = b.X2 - b.X1, by = b.Y2 - b.Y1;
        double d = ax * by - ay * bx;
        if (Math.Abs(d) < 1e-9 * Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by))) return null;
        double t = ((b.X1 - a.X1) * by - (b.Y1 - a.Y1) * bx) / d;
        return (a.X1 + t * ax, a.Y1 + t * ay);
    }

    /// <summary>Коды ошибок (ключ локализации — «GridErr_» + код).</summary>
    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) e.Add("name_empty");
        if (Axes.Any(a => string.IsNullOrWhiteSpace(a.Name))) e.Add("axis_name_empty");
        if (Axes.Select(a => a.Name.Trim()).Distinct().Count() < Axes.Count) e.Add("axis_name_duplicate");
        if (Axes.Any(a => !(Math.Abs(a.X2 - a.X1) + Math.Abs(a.Y2 - a.Y1) > 1e-6))) e.Add("axis_zero_length");
        if (Levels.Any(l => string.IsNullOrWhiteSpace(l.Name))) e.Add("level_name_empty");
        if (Levels.Select(l => l.Name.Trim()).Distinct().Count() < Levels.Count) e.Add("level_name_duplicate");
        double[] nums = [X0, Y0, Z0, RotationDeg, .. Axes.SelectMany(a => new[] { a.X1, a.Y1, a.X2, a.Y2 }), .. Levels.Select(l => l.Z)];
        if (!nums.All(double.IsFinite)) e.Add("value_invalid");
        return e;
    }

    /// <summary>Глубокая копия (записи осей и отметок неизменяемы).</summary>
    public CoordinateGrid Clone()
    {
        var c = (CoordinateGrid)MemberwiseClone();
        c.Axes = [.. Axes];
        c.Levels = [.. Levels];
        return c;
    }
}
