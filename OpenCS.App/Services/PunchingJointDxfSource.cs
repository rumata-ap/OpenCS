using CScore.Grids;
using CScore.Import.Cad;
using CScore.Sp63Punching.Plan;
using OpenCS.Services.Cad;

namespace OpenCS.Services;

/// <summary>Роли слоёв импорта узлов продавливания из DXF: значения, догадка по имени слоя, разбор по ролям.</summary>
public static class PunchingDxfRoles
{
    public const string None = "";
    public const string Columns = "columns";
    public const string Walls = "walls";
    public const string Slab = "slab";
    public const string Holes = "holes";
    public const string Capitals = "capitals";
    public const string Rebar = "rebar";
    public const string Axes = "axes";
    public const string Labels = "labels";
    public const string Levels = "levels";

    /// <summary>Все роли в порядке списка окна (первая — «не используется»).</summary>
    public static readonly IReadOnlyList<string> All = [None, Columns, Walls, Slab, Holes, Capitals, Rebar, Axes, Labels, Levels];

    static readonly (string Role, string[] Words)[] Guesses =
    [
        (Labels, ["марк", "label", "tag"]),
        (Levels, ["отм", "level", "elev"]),
        (Capitals, ["капит", "capital", "drop"]),
        (Columns, ["колон", "пилон", "column", "pylon"]),
        (Walls, ["стен", "wall"]),
        (Holes, ["отв", "проём", "проем", "hole", "opening"]),
        (Rebar, ["попер", "арм", "хомут", "стерж", "rebar", "stud", "shear"]),
        (Slab, ["плит", "перекр", "slab", "floor"]),
        (Axes, ["оси", "ось", "axis", "axes", "grid"]),
    ];

    /// <summary>Роль по имени слоя (без учёта регистра); пусто — не угадана.</summary>
    public static string Guess(string layer)
    {
        foreach (var (role, words) in Guesses)
            if (words.Any(w => layer.Contains(w, StringComparison.CurrentCultureIgnoreCase))) return role;
        return None;
    }

    static HashSet<string> Of(IReadOnlyDictionary<string, string> roles, string role) =>
        new(roles.Where(kv => kv.Value == role).Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);

    /// <summary>Роли слоёв плана.</summary>
    public static PunchingPlanLayers Plan(IReadOnlyDictionary<string, string> roles) =>
        new(Of(roles, Columns), Of(roles, Walls), Of(roles, Slab), Of(roles, Holes), Of(roles, Capitals), Of(roles, Rebar));

    /// <summary>Слои сетки из того же чертежа.</summary>
    public static GridDxfOptions Grid(IReadOnlyDictionary<string, string> roles, double metersPerUnit) =>
        new(Of(roles, Axes), Of(roles, Labels), Of(roles, Levels), metersPerUnit);

    /// <summary>Есть ли слои осей (сетка «из этого DXF» возможна).</summary>
    public static bool HasAxes(IReadOnlyDictionary<string, string> roles) => roles.Values.Any(v => v == Axes);
}

/// <summary>
/// Чертёж для импорта узлов: снимок геометрии (единицы чертежа), отрезки и тексты для сетки, единицы по $INSUNITS
/// и все слои. Файл читается один раз.
/// </summary>
public sealed class PunchingJointDxfSource
{
    public required string Path { get; init; }
    public required CadSnapshot Snapshot { get; init; }
    public required GridDxfDrawing GridDrawing { get; init; }
    /// <summary>Метров в единице чертежа по $INSUNITS; null — не заданы.</summary>
    public double? MetersPerUnit { get; init; }
    /// <summary>Слои с объектами (снимка и сетки), по алфавиту.</summary>
    public required IReadOnlyList<string> Layers { get; init; }

    /// <summary>Чтение файла; ошибки формата — <see cref="DxfFileException"/>.</summary>
    public static PunchingJointDxfSource Load(string path)
    {
        var doc = DxfFile.Load(path);
        double? mpu = DxfSnapshotReader.MetersPerUnit(doc.DrawingVariables.InsUnits);
        double m = mpu ?? 0.001;
        // Дуги — с отклонением 0,1 мм, допуск сшивки — 0,01 мм (как у импорта сечений).
        var snap = DxfSnapshotReader.Read(doc, CadArcDiscretization.ByDeviation(1e-4 / m), 1e-5 / m, System.IO.Path.GetFileName(path));
        var grid = DxfGridReader.Read(doc);
        var layers = snap.Layers().Select(l => l.Name).Concat(grid.Layers)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        return new PunchingJointDxfSource { Path = path, Snapshot = snap, GridDrawing = grid, MetersPerUnit = mpu, Layers = layers };
    }

    /// <summary>Сетка из этого чертежа по ролям; null и причины — если не собрана.</summary>
    public (CoordinateGrid? Grid, List<GridDxfIssue> Issues) AnalyzeGrid(IReadOnlyDictionary<string, string> roles, double metersPerUnit, string name)
    {
        var o = PunchingDxfRoles.Grid(roles, metersPerUnit);
        if (o.AxisLayers.Count == 0 && o.LevelLayers.Count == 0) return (null, []);
        var r = GridDxfAnalyzer.Analyze(GridDrawing.Segments, GridDrawing.Texts, o);
        if (r.Grid is not null) r.Grid.Name = name;
        return (r.Grid, r.Issues);
    }

    /// <summary>Разбор плана по ролям и шаблону в осях сетки (null — без сетки).</summary>
    public PunchingPlanResult AnalyzePlan(IReadOnlyDictionary<string, string> roles, double metersPerUnit,
        PunchingJointDxfTemplate template, CoordinateGrid? grid) =>
        PunchingPlanAnalyzer.Analyze(Snapshot, PunchingDxfRoles.Plan(roles), PunchingJointDxfImport.Options(template, metersPerUnit, grid));
}
