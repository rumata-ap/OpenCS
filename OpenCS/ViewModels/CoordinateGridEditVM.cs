using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CScore.Grids;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Строка таблицы осей.</summary>
public sealed class GridAxisRow : ViewModelBase
{
    string _name = "";
    double _x1, _y1, _x2, _y2;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => _name; set { _name = value ?? ""; OnPropertyChanged(); } }
    public double X1 { get => _x1; set { _x1 = value; OnPropertyChanged(); } }
    public double Y1 { get => _y1; set { _y1 = value; OnPropertyChanged(); } }
    public double X2 { get => _x2; set { _x2 = value; OnPropertyChanged(); } }
    public double Y2 { get => _y2; set { _y2 = value; OnPropertyChanged(); } }

    public GridAxis ToAxis() => new(Id, Name.Trim(), X1, Y1, X2, Y2);
    public static GridAxisRow From(GridAxis a)
        => new() { Id = a.Id, Name = a.Name, X1 = a.X1, Y1 = a.Y1, X2 = a.X2, Y2 = a.Y2 };
}

/// <summary>Строка таблицы отметок.</summary>
public sealed class GridLevelRow : ViewModelBase
{
    string _name = "";
    double _z;
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Пустое имя — подпись по высоте.</summary>
    public string Name { get => _name; set { _name = value ?? ""; OnPropertyChanged(); } }

    /// <summary>Пустая или автоматическая подпись следует за высотой; заданная вручную остаётся.</summary>
    public double Z
    {
        get => _z;
        set
        {
            bool auto = string.IsNullOrWhiteSpace(_name) || _name.Trim() == GridNaming.Level(_z);
            _z = value;
            OnPropertyChanged();
            if (auto) Name = GridNaming.Level(value);
        }
    }
}

/// <summary>Мастер сетки осей: правит копию, источник не меняется.</summary>
public sealed class CoordinateGridEditVM : ViewModelBase
{
    readonly CoordinateGrid _source;
    readonly List<string> _otherNames;
    bool _building;
    string _name, _stepsX = "3*6", _stepsY = "2*6", _errorText = "";
    bool _swapLabels;

    public CoordinateGridEditVM(CoordinateGrid source, IEnumerable<string> otherNames)
    {
        _source = source.Clone();
        _otherNames = [.. otherNames];
        _name = source.Name;
        X0 = source.X0;
        Y0 = source.Y0;
        Z0 = source.Z0;
        RotationDeg = source.RotationDeg;
        Axes.CollectionChanged += Rows_CollectionChanged;
        Levels.CollectionChanged += Rows_CollectionChanged;
        _building = true;
        // Округление и при открытии: в таблицах сеток, сохранённых до него, не видно «13,200000000000001».
        foreach (var a in source.Axes)
            Axes.Add(GridAxisRow.From(a with
            {
                X1 = GridBuilder.Snap(a.X1), Y1 = GridBuilder.Snap(a.Y1),
                X2 = GridBuilder.Snap(a.X2), Y2 = GridBuilder.Snap(a.Y2),
            }));
        foreach (var l in source.Levels) Levels.Add(new GridLevelRow { Id = l.Id, Z = GridBuilder.Snap(l.Z), Name = l.Name });
        _building = false;
        // Шаги в сетке не хранятся — восстанавливаются по осям.
        if (source.Axes.Count > 0) (_stepsX, _stepsY) = GridBuilder.StepsOf(source.Axes);
    }

    /// <summary>Изменился состав или положение осей — перерисовать план.</summary>
    public event Action? AxesChanged;

    public string Name { get => _name; set { _name = value ?? ""; OnPropertyChanged(); } }
    public string StepsX { get => _stepsX; set { _stepsX = value ?? ""; OnPropertyChanged(); } }
    public string StepsY { get => _stepsY; set { _stepsY = value ?? ""; OnPropertyChanged(); } }
    /// <summary>Поменять местами цифровые и буквенные обозначения.</summary>
    public bool SwapLabels { get => _swapLabels; set { _swapLabels = value; OnPropertyChanged(); } }
    public string ErrorText { get => _errorText; private set { _errorText = value; OnPropertyChanged(); } }
    public double X0 { get; set; }
    public double Y0 { get; set; }
    public double Z0 { get; set; }
    public double RotationDeg { get; set; }
    public ObservableCollection<GridAxisRow> Axes { get; } = [];
    public ObservableCollection<GridLevelRow> Levels { get; } = [];
    /// <summary>Таблица осей правилась руками — построение по шагам заменит правки.</summary>
    public bool AxesEdited { get; private set; }

    public IReadOnlyList<GridAxis> PreviewAxes() => [.. Axes.Select(a => a.ToAxis())];

    /// <summary>Строит прямоугольную сетку по шагам; Id осей с прежними именами сохраняются.</summary>
    public void BuildFromSteps()
    {
        ErrorText = "";
        if (!GridBuilder.TryParseSteps(StepsX, out var x, out var bad) || !GridBuilder.TryParseSteps(StepsY, out var y, out bad))
        {
            ErrorText = string.Format(Loc.S("GridErr_steps", "Не разобран шаг «{0}»"), bad);
            return;
        }
        if (x.Count == 0 && y.Count == 0)
        {
            ErrorText = Loc.S("GridErr_steps_empty", "Задайте шаги");
            return;
        }
        bool digitsAlongX = (x.Count >= y.Count) != SwapLabels;
        var ids = Axes.GroupBy(a => a.Name.Trim()).ToDictionary(g => g.Key, g => g.First().Id);
        _building = true;
        Axes.Clear();
        foreach (var axis in GridBuilder.Orthogonal(x, y, digitsAlongX))
            Axes.Add(GridAxisRow.From(ids.TryGetValue(axis.Name, out var id) ? axis with { Id = id } : axis));
        _building = false;
        AxesEdited = false;
        AxesChanged?.Invoke();
    }

    /// <summary>Готовая сетка; null — ошибка, см. <see cref="ErrorText"/>.</summary>
    public CoordinateGrid? ToGrid()
    {
        var grid = _source.Clone();
        grid.Name = Name.Trim();
        grid.X0 = X0;
        grid.Y0 = Y0;
        grid.Z0 = Z0;
        grid.RotationDeg = RotationDeg;
        // Округление и при сохранении: сетки, построенные до него, теряют «27,599999999» после правки.
        grid.Axes = [.. PreviewAxes().Select(a => a with
        {
            X1 = GridBuilder.Snap(a.X1), Y1 = GridBuilder.Snap(a.Y1),
            X2 = GridBuilder.Snap(a.X2), Y2 = GridBuilder.Snap(a.Y2),
        })];
        grid.Levels = [.. Levels
            .Select(l => new GridLevel(l.Id, string.IsNullOrWhiteSpace(l.Name) ? GridNaming.Level(l.Z) : l.Name.Trim(), GridBuilder.Snap(l.Z)))
            .OrderBy(l => l.Z)];
        if (grid.Levels.All(l => l.Id != grid.DisplayLevelId)) grid.DisplayLevelId = null;

        var errors = grid.Validate().ToList();
        if (_otherNames.Contains(grid.Name, StringComparer.CurrentCultureIgnoreCase)) errors.Add("name_duplicate");
        ErrorText = string.Join("; ", errors.Select(e => Loc.S("GridErr_" + e)));
        return errors.Count == 0 ? grid : null;
    }

    void Rows_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (INotifyPropertyChanged row in e.NewItems ?? Array.Empty<object>())
            row.PropertyChanged += Row_PropertyChanged;
        foreach (INotifyPropertyChanged row in e.OldItems ?? Array.Empty<object>())
            row.PropertyChanged -= Row_PropertyChanged;
        if (_building || !ReferenceEquals(sender, Axes)) return;
        AxesEdited = true;
        AxesChanged?.Invoke();
    }

    void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_building || sender is not GridAxisRow) return;
        AxesEdited = true;
        AxesChanged?.Invoke();
    }
}
