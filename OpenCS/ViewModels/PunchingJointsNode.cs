using System.Collections.ObjectModel;
using System.ComponentModel;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Строка узла продавливания в дереве.</summary>
public sealed class PunchingJointItem(PunchingJoint joint, string title, int taskCount, bool isLost)
{
    public PunchingJoint Joint { get; } = joint;
    public string Title { get; } = title;
    public int TaskCount { get; } = taskCount;
    public bool IsLost { get; } = isLost;
    public string CountText => TaskCount > 0 ? $" ({TaskCount})" : "";
    public string LostText => IsLost ? Loc.S("PunchingJointLost", "привязка потеряна") : "";

    /// <summary>Вид опоры для значка: column, capital, round, pylon, polygon, end, corner.</summary>
    public string IconKind => KindOf(Joint.Geometry);

    /// <summary>Подсказка значка: вид опоры словами.</summary>
    public string KindText => Loc.S("PunchingJointKind_" + IconKind, IconKind);

    /// <summary>
    /// Вид опоры узла: стена (торец, подвешенная плита у торца — «end»; угол), иначе по площади — круг или кольцо,
    /// многоугольник, пилон (прямоугольник, длинная сторона больше 2·короткой + h0, как в ядре), колонна с капителью или колонна.
    /// </summary>
    public static string KindOf(PunchingJointGeometry g)
    {
        if (g.Wall.IsCorner) return "corner";
        if (g.Wall.IsWall) return "end";
        switch (g.Area.Shape)
        {
            case "circle" or "ring": return "round";
            case "polygon": return "polygon";
        }
        double h0 = g.Slab.H - 0.5 * (g.Slab.Ax + g.Slab.Ay);
        double cmin = Math.Min(g.Area.Bx, g.Area.By), cmax = Math.Max(g.Area.Bx, g.Area.By);
        if (cmax > 2 * cmin + Math.Max(0, h0) + 1e-9) return "pylon";
        return g.Capital.Enabled ? "capital" : "column";
    }
}

/// <summary>Узел «Узлы продавливания» основного дерева: плоский список, по отметке, затем по осям.</summary>
public sealed class PunchingJointsNode : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    readonly DatabaseService _db;

    public PunchingJointsNode(DatabaseService db)
    {
        _db = db;
        db.PunchingJointsChanged += Reload;
        db.CoordinateGridsChanged += owner => { if (owner is null) Reload(); };
        db.CalcTasks.CollectionChanged += (_, _) => Reload();
        Reload();
    }

    public ObservableCollection<PunchingJointItem> Items { get; } = [];
    public int Count => Items.Count;

    public void Reload()
    {
        var grids = _db.GetCoordinateGrids(null).ToDictionary(g => g.Id);
        var counts = _db.CalcTasks.Select(PunchingJointService.JointIdOf).Where(id => id is not null)
            .GroupBy(id => id!.Value).ToDictionary(g => g.Key, g => g.Count());
        Items.Clear();
        foreach (var (j, g) in _db.GetPunchingJoints()
                     .Select(j => (j, g: j.GridId is { } id ? grids.GetValueOrDefault(id) : null))
                     .OrderBy(x => PunchingJointLabel.SortKey(x.j, x.g).Z)
                     .ThenBy(x => PunchingJointLabel.SortKey(x.j, x.g).Axes, StringComparer.CurrentCulture)
                     .ThenBy(x => x.j.Id))
            Items.Add(new(j, PunchingJointLabel.Display(j, g), counts.GetValueOrDefault(j.Id), PunchingJointLabel.IsLost(j, g)));
        PropertyChanged?.Invoke(this, new(nameof(Count)));
    }
}
