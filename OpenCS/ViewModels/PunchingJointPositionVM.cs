using CScore.Grids;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Пункт выбора сетки; Id == null — «не задано».</summary>
public sealed record GridChoice(int? Id, string Name) { public override string ToString() => Name; }
/// <summary>Пункт выбора оси; Id == null — «не задано».</summary>
public sealed record AxisChoice(Guid? Id, string Name) { public override string ToString() => Name; }
/// <summary>Пункт выбора отметки; Id == null — «не задано».</summary>
public sealed record LevelChoice(Guid? Id, string Name) { public override string ToString() => Name; }

/// <summary>Раздел «Положение» редактора узла продавливания: имя и необязательная привязка к сетке проекта.</summary>
public sealed class PunchingJointPositionVM : ViewModelBase
{
    readonly Dictionary<int, CoordinateGrid> _grids;
    readonly PunchingJoint _source;
    static string None => Loc.S("PunchingJointNotSet", "— не задано —");

    public PunchingJointPositionVM(PunchingJoint joint, IEnumerable<CoordinateGrid> projectGrids)
    {
        _source = joint;
        _grids = projectGrids.Where(g => g.OwnerSchemaId is null).ToDictionary(g => g.Id);
        Grids = [new(null, None), .. _grids.Values.Select(g => new GridChoice(g.Id, g.Name))];
        _name = joint.Name;
        _dx = joint.Dx; _dy = joint.Dy; _rot = joint.RotationDeg;
        var grid = joint.GridId is { } id ? _grids.GetValueOrDefault(id) : null;
        bool lost = PunchingJointLabel.IsLost(joint, grid);
        _grid = lost || grid is null ? Grids[0] : Grids.First(g => g.Id == grid.Id);
        FillLists();
        if (!lost)
        {
            _axis1 = Axes.FirstOrDefault(a => a.Id == joint.Axis1Id) ?? Axes[0];
            _axis2 = Axes.FirstOrDefault(a => a.Id == joint.Axis2Id) ?? Axes[0];
            _level = Levels.FirstOrDefault(l => l.Id == joint.LevelId) ?? Levels[0];
        }
        LostCache = lost ? joint.LabelCache : "";
    }

    /// <summary>Подпись прежнего положения, если привязка потеряна.</summary>
    public string LostCache { get; }
    public IReadOnlyList<GridChoice> Grids { get; }
    public IReadOnlyList<AxisChoice> Axes { get; private set; } = [];
    public IReadOnlyList<LevelChoice> Levels { get; private set; } = [];

    string _name;
    double _dx, _dy, _rot;
    GridChoice _grid;
    AxisChoice _axis1 = null!, _axis2 = null!;
    LevelChoice _level = null!;

    public string Name { get => _name; set { _name = value ?? ""; Changed(); } }
    /// <summary>Смещение от пересечения осей вдоль X сетки, м.</summary>
    public double Dx { get => _dx; set { _dx = value; Changed(); } }
    public double Dy { get => _dy; set { _dy = value; Changed(); } }
    /// <summary>Поворот местной оси x узла, град.</summary>
    public double RotationDeg { get => _rot; set { _rot = value; Changed(); } }

    public GridChoice? Grid
    {
        get => _grid;
        set
        {
            value ??= Grids[0];
            if (value == _grid) return;
            _grid = value;
            FillLists();
            OnPropertyChanged(nameof(Axes)); OnPropertyChanged(nameof(Levels));
            OnPropertyChanged(nameof(HasGrid));
            Changed();
            // Смена списков у ComboBox пишет в выбор null (он игнорируется); выбор «— не задано —» списки получают
            // после выхода из записи привязки сетки — уведомление во время неё WPF не перечитывает.
            DeferUi(() =>
            {
                OnPropertyChanged(nameof(Axis1)); OnPropertyChanged(nameof(Axis2)); OnPropertyChanged(nameof(Level));
            });
        }
    }
    // null приходит от ComboBox при замене списка — не выбор пользователя.
    public AxisChoice? Axis1 { get => _axis1; set { if (value is null || !Axes.Contains(value)) return; _axis1 = value; Changed(); } }
    public AxisChoice? Axis2 { get => _axis2; set { if (value is null || !Axes.Contains(value)) return; _axis2 = value; Changed(); } }
    public LevelChoice? Level { get => _level; set { if (value is null || !Levels.Contains(value)) return; _level = value; Changed(); } }

    /// <summary>Действие после выхода из текущей записи привязки; окно ставит отложенный вызов диспетчера, тесты — сразу.</summary>
    public Action<Action> DeferUi { get; set; } = a => a();

    /// <summary>Выбрана сетка — оси и отметка доступны.</summary>
    public bool HasGrid => _grid.Id is not null;

    void FillLists()
    {
        var g = Selected;
        Axes = [new(null, None), .. g?.Axes.Select(a => new AxisChoice(a.Id, a.Name)) ?? []];
        Levels = [new(null, None), .. g?.Levels.Select(l => new LevelChoice(l.Id, l.Name)) ?? []];
        _axis1 = Axes[0]; _axis2 = Axes[0]; _level = Levels[0];
    }

    CoordinateGrid? Selected => _grid.Id is { } id ? _grids[id] : null;

    void Changed([System.Runtime.CompilerServices.CallerMemberName] string? p = null)
    {
        OnPropertyChanged(p);
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasErrors));
    }

    PunchingJoint Preview() { var j = _source.Clone(); WriteTo(j); return j; }

    /// <summary>Подпись положения по текущему выбору.</summary>
    public string PositionText
    {
        get
        {
            string pos = PunchingJointLabel.Position(Preview(), Selected);
            if (pos.Length > 0) return pos;
            return LostCache.Length > 0 && _grid.Id is null
                ? string.Format(Loc.S("PunchingJointLostWas", "привязка потеряна: {0}"), LostCache)
                : Loc.S("PunchingJointUnbound", "без привязки");
        }
    }

    /// <summary>Коды ошибок (ключ — «PunchingJointErr_» + код).</summary>
    public IReadOnlyList<string> Errors => Preview().Validate(Selected);
    public string ErrorText => string.Join("\n", Errors.Select(c => Loc.S("PunchingJointErr_" + c, c)));
    public bool HasErrors => Errors.Count > 0;

    /// <summary>Записывает имя, привязку и смещение в узел; без осей и отметки — без сетки.</summary>
    public void WriteTo(PunchingJoint j)
    {
        j.Name = _name.Trim();
        j.GridId = _grid.Id;
        j.Axis1Id = _axis1.Id; j.Axis2Id = _axis2.Id; j.LevelId = _level.Id;
        if (j.Axis1Id is null && j.Axis2Id is null && j.LevelId is null) j.GridId = null;
        // Потерянная привязка остаётся потерянной (подпись из кэша), пока не выбрана новая.
        j.RefLost = LostCache.Length > 0 && j.GridId is null;
        j.Dx = _dx; j.Dy = _dy; j.RotationDeg = _rot;
    }
}
