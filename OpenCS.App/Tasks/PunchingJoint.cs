using System.Globalization;
using CScore.Grids;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>Разделы задачи продавливания, которые живут в узле: геометрия, материалы, арматура, μ, контуры пользователя.</summary>
public sealed record PunchingJointGeometry
{
    public PunchingAreaParams Area { get; init; } = new();
    public PunchingWallParams Wall { get; init; } = new();
    public PunchingCapitalParams Capital { get; init; } = new();
    public PunchingSlabParams Slab { get; init; } = new();
    public List<PunchingEdgeParams> Edges { get; init; } = [];
    public List<PunchingHoleParams> Holes { get; init; } = [];
    public PunchingReinforcementParams Reinforcement { get; init; } = new();
    /// <summary>μ продольного армирования плиты, доля; null — множитель 1.</summary>
    public double? Mu { get; init; }
    public List<PunchingCustomContourParams> CustomContours { get; init; } = [];

    public static PunchingJointGeometry From(PunchingTaskParams p) => new()
    {
        Area = p.Area, Wall = p.Wall, Capital = p.Capital, Slab = p.Slab, Edges = [.. p.Edges], Holes = [.. p.Holes],
        Reinforcement = p.Reinforcement, Mu = p.Options.Mu, CustomContours = [.. p.CustomContours],
    };

    /// <summary>Разделы узла вместо встроенных; усилия, настройки (кроме μ) и источник — задачи.</summary>
    public PunchingTaskParams ApplyTo(PunchingTaskParams p) => p with
    {
        Area = Area, Wall = Wall, Capital = Capital, Slab = Slab, Edges = [.. Edges], Holes = [.. Holes],
        Reinforcement = Reinforcement, CustomContours = [.. CustomContours], Options = p.Options with { Mu = Mu },
    };

    /// <summary>Пустые списки и разделы после чтения старого или неполного JSON.</summary>
    public PunchingJointGeometry Normalized()
    {
        var sw = Reinforcement ?? new();
        return this with
        {
            Area = Area ?? new(), Wall = Wall ?? new(), Capital = Capital ?? new(), Slab = Slab ?? new(),
            Edges = Edges ?? [], Holes = Holes ?? [], CustomContours = CustomContours ?? [],
            Reinforcement = sw with { Layout = sw.Layout ?? "uniform", CrossX = sw.CrossX ?? new(), CrossY = sw.CrossY ?? new() },
        };
    }
}

/// <summary>Узел продавливания проекта: место плиты (необязательная привязка к сетке проекта) и его исходные данные.</summary>
public sealed class PunchingJoint
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Сетка проекта; null — без привязки.</summary>
    public int? GridId { get; set; }
    public Guid? Axis1Id { get; set; }
    public Guid? Axis2Id { get; set; }
    public Guid? LevelId { get; set; }
    /// <summary>Смещение от пересечения вдоль осей сетки, м.</summary>
    public double Dx { get; set; }
    public double Dy { get; set; }
    /// <summary>Поворот местной оси x узла относительно оси X сетки, град, против часовой.</summary>
    public double RotationDeg { get; set; }
    /// <summary>Последняя построенная подпись положения — показывается при потерянной привязке.</summary>
    public string LabelCache { get; set; } = "";
    /// <summary>
    /// Привязка (вся или часть) потеряна при правке, замене или удалении сетки: в дереве — пометка и подпись из кэша.
    /// Снимается, когда в окне узла выбрана новая привязка.
    /// </summary>
    public bool RefLost { get; set; }
    public PunchingJointGeometry Geometry { get; set; } = new();

    public PunchingJoint Clone()
    {
        var c = (PunchingJoint)MemberwiseClone();
        c.Geometry = Geometry with { };
        return c;
    }

    /// <summary>Коды ошибок (ключ локализации — «PunchingJointErr_» + код).</summary>
    public IReadOnlyList<string> Validate(CoordinateGrid? grid)
    {
        var e = new List<string>();
        bool anyRef = Axis1Id is not null || Axis2Id is not null || LevelId is not null;
        if (anyRef && (GridId is null || grid is null || grid.Id != GridId)) { e.Add("grid_missing"); return e; }
        if ((Axis1Id is null) != (Axis2Id is null)) e.Add("axis_single");
        if (grid is not null && Axis1Id is { } a1 && Axis2Id is { } a2)
        {
            var x = grid.Axes.FirstOrDefault(a => a.Id == a1);
            var y = grid.Axes.FirstOrDefault(a => a.Id == a2);
            if (x is null || y is null) e.Add("axis_missing");
            else if (a1 == a2 || CoordinateGrid.Intersect(x, y) is null) e.Add("axes_parallel");
        }
        if (grid is not null && LevelId is { } l && grid.Levels.All(v => v.Id != l)) e.Add("level_missing");
        if (!new[] { Dx, Dy, RotationDeg }.All(double.IsFinite)) e.Add("value_invalid");
        return e;
    }
}

/// <summary>Подписи узла в дереве и списках.</summary>
public static class PunchingJointLabel
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    static string Signed(double v) => (v < -5e-4 ? "−" : "+") + Math.Abs(v).ToString("0.000", Ru);

    /// <summary>Привязка потеряна (<see cref="PunchingJoint.RefLost"/>) или задана, но сетки, одной из осей или отметки уже нет.</summary>
    public static bool IsLost(PunchingJoint j, CoordinateGrid? grid)
    {
        if (j.RefLost) return true;
        bool anyRef = j.Axis1Id is not null || j.Axis2Id is not null || j.LevelId is not null;
        if (!anyRef) return false;
        if (grid is null || grid.Id != j.GridId) return true;
        bool axesOk = (j.Axis1Id is null || grid.Axes.Any(a => a.Id == j.Axis1Id))
                      && (j.Axis2Id is null || grid.Axes.Any(a => a.Id == j.Axis2Id));
        bool levelOk = j.LevelId is null || grid.Levels.Any(l => l.Id == j.LevelId);
        return !(axesOk && levelOk);
    }

    /// <summary>«Б/3 (+0,200; −0,150), +7,200»; пусто — без привязки или при потерянной.</summary>
    public static string Position(PunchingJoint j, CoordinateGrid? grid)
    {
        if (grid is null || IsLost(j, grid)) return "";
        var parts = new List<string>();
        if (j.Axis1Id is { } a1 && j.Axis2Id is { } a2)
        {
            string axes = $"{grid.Axes.First(a => a.Id == a1).Name}/{grid.Axes.First(a => a.Id == a2).Name}";
            if (Math.Abs(j.Dx) > 5e-4 || Math.Abs(j.Dy) > 5e-4) axes += $" ({Signed(j.Dx)}; {Signed(j.Dy)})";
            parts.Add(axes);
        }
        if (j.LevelId is { } l) parts.Add(GridNaming.Level(grid.Levels.First(v => v.Id == l).Z));
        return string.Join(", ", parts);
    }

    /// <summary>Имя, иначе положение (или кэш при потере), иначе «Узел N».</summary>
    public static string Display(PunchingJoint j, CoordinateGrid? grid)
    {
        if (!string.IsNullOrWhiteSpace(j.Name)) return j.Name.Trim();
        string pos = IsLost(j, grid) ? j.LabelCache : Position(j, grid);
        return pos.Length > 0 ? pos : string.Format(Loc.S("PunchingJointDefaultName", "Узел {0}"), j.Id);
    }

    /// <summary>Порядок дерева: отметка (без неё — в конце), затем подпись осей.</summary>
    public static (double Z, string Axes) SortKey(PunchingJoint j, CoordinateGrid? grid)
    {
        double z = grid is not null && !IsLost(j, grid) && j.LevelId is { } l ? grid.Levels.First(v => v.Id == l).Z : double.MaxValue;
        return (z, Position(j, grid));
    }
}
