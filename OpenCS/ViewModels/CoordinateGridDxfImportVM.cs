using System.Collections.ObjectModel;
using CScore.Grids;
using OpenCS.Services.Cad;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Слой чертежа с флажком.</summary>
public sealed class GridDxfLayerItem(string name, Action changed) : ViewModelBase
{
    bool _isChecked;
    public string Name { get; } = name;
    public bool IsChecked { get => _isChecked; set { _isChecked = value; OnPropertyChanged(); changed(); } }
}

/// <summary>Найденная ось или отметка: брать ли и под каким именем.</summary>
public sealed class GridDxfRow : ViewModelBase
{
    bool _include = true;
    string _name = "";
    public Action? Changed;
    public bool Include { get => _include; set { _include = value; OnPropertyChanged(); Changed?.Invoke(); } }
    public string Name { get => _name; set { _name = value ?? ""; OnPropertyChanged(); Changed?.Invoke(); } }
    public GridAxis? Axis { get; init; }
    public GridLevel? Level { get; init; }
    public double Z => Level?.Z ?? 0;
}

/// <summary>
/// Импорт сетки из DXF: в новую сетку (<c>target == null</c>) или дополнением существующей.
/// </summary>
public sealed class CoordinateGridDxfImportVM : ViewModelBase
{
    readonly GridDxfDrawing _drawing;
    readonly CoordinateGrid? _target;
    readonly List<string> _otherNames;
    CoordinateGrid? _analyzed;
    string _name, _errorText = "", _warningsText = "";
    int _unitIndex;
    bool _takeAxes = true, _takeLevels = true;

    public CoordinateGridDxfImportVM(GridDxfDrawing drawing, string fileName, CoordinateGrid? target,
        IEnumerable<string> otherNames)
    {
        _drawing = drawing;
        _target = target;
        _otherNames = [.. otherNames];
        _name = target?.Name ?? GridMerge.UniqueName(fileName, _otherNames);
        _unitIndex = Math.Max(0, DxfFile.UnitIndexOf(drawing.MetersPerUnit));
        List<GridDxfLayerItem> Layers() => [.. drawing.Layers.Select(l => new GridDxfLayerItem(l, Analyze))];
        AxisLayers = Layers();
        LabelLayers = Layers();
        LevelLayers = Layers();
        Analyze();
    }

    /// <summary>Изменился состав осей — перерисовать план.</summary>
    public event Action? PreviewChanged;

    public List<GridDxfLayerItem> AxisLayers { get; }
    public List<GridDxfLayerItem> LabelLayers { get; }
    public List<GridDxfLayerItem> LevelLayers { get; }
    public List<string> Units { get; } = DxfFile.UnitLabels();
    public int UnitIndex { get => _unitIndex; set { _unitIndex = value; OnPropertyChanged(); Analyze(); } }
    public bool IsSupplement => _target is not null;
    public bool IsNew => _target is null;
    public string Name { get => _name; set { _name = value ?? ""; OnPropertyChanged(); } }
    public bool TakeAxes { get => _takeAxes; set { _takeAxes = value; OnPropertyChanged(); } }
    public bool TakeLevels { get => _takeLevels; set { _takeLevels = value; OnPropertyChanged(); } }
    public ObservableCollection<GridDxfRow> Axes { get; } = [];
    public ObservableCollection<GridDxfRow> Levels { get; } = [];
    public string ErrorText { get => _errorText; private set { _errorText = value; OnPropertyChanged(); } }
    public string WarningsText { get => _warningsText; private set { _warningsText = value; OnPropertyChanged(); } }
    public bool CanAccept => _analyzed is not null && (Axes.Count > 0 || Levels.Count > 0);

    public IReadOnlyList<GridAxis> PreviewAxes()
        => [.. Axes.Where(r => r.Include).Select(r => r.Axis! with { Name = r.Name.Trim() })];

    static HashSet<string> Checked(List<GridDxfLayerItem> layers)
        => [.. layers.Where(l => l.IsChecked).Select(l => l.Name)];

    static string Text(GridDxfIssue issue)
        => string.Format(Loc.S("GridDxf_" + issue.Code, issue.Code + " {0}"), issue.Arg);

    void Analyze()
    {
        var options = new GridDxfOptions(Checked(AxisLayers), Checked(LabelLayers), Checked(LevelLayers),
            DxfFile.UnitMeters[UnitIndex]);
        var result = GridDxfAnalyzer.Analyze(_drawing.Segments, _drawing.Texts, options);
        _analyzed = result.Grid;
        Axes.Clear();
        Levels.Clear();
        var messages = result.Issues.Select(Text).ToList();
        if (result.Grid is null)
        {
            ErrorText = string.Join(Environment.NewLine, messages);
            WarningsText = "";
        }
        else
        {
            ErrorText = "";
            if (_drawing.ArcsSkipped > 0 && options.AxisLayers.Count > 0)
                messages.Add(Text(new("arcs_skipped", _drawing.ArcsSkipped.ToString())));
            WarningsText = string.Join(Environment.NewLine, messages);
            foreach (var a in result.Grid.Axes)
                Axes.Add(new GridDxfRow { Name = a.Name, Axis = a, Changed = () => PreviewChanged?.Invoke() });
            foreach (var l in result.Grid.Levels) Levels.Add(new GridDxfRow { Name = l.Name, Level = l });
        }
        OnPropertyChanged(nameof(CanAccept));
        PreviewChanged?.Invoke();
    }

    /// <summary>Сетка для записи (владельца новой задаёт вызывающий); null — причина в <see cref="ErrorText"/>.</summary>
    public CoordinateGrid? ToGrid()
    {
        if (_analyzed is null) return null;
        var imported = _analyzed.Clone();
        imported.Axes = [.. PreviewAxes()];
        imported.Levels = [.. Levels.Where(r => r.Include).Select(r => r.Level! with { Name = r.Name.Trim() })];

        CoordinateGrid? grid;
        if (_target is null)
        {
            grid = imported;
            grid.Name = Name.Trim();
        }
        else
        {
            grid = GridMerge.Supplement(_target, imported, TakeAxes && imported.Axes.Count > 0, TakeLevels);
            if (grid is null)
            {
                ErrorText = Loc.S("GridDxf_no_common_axes");
                return null;
            }
        }

        var errors = grid.Validate().ToList();
        if (_otherNames.Contains(grid.Name, StringComparer.CurrentCultureIgnoreCase)) errors.Add("name_duplicate");
        ErrorText = string.Join("; ", errors.Select(e => Loc.S("GridErr_" + e)));
        return errors.Count == 0 ? grid : null;
    }
}
