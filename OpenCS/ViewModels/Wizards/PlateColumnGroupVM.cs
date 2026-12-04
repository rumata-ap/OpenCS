using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Точка колонны группы «таблица»: x, y, м; угол стороны b к оси X, °.</summary>
public sealed class PlateColumnPointRowVM : FemWizardFieldVM
{
    double _x, _y, _angle;

    public PlateColumnPointRowVM() { }
    public PlateColumnPointRowVM(double x, double y, double angle) => (_x, _y, _angle) = (x, y, angle);

    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double Angle { get => _angle; set => Set(ref _angle, value); }

    public PlateColumnPoint ToParams() => new() { X = _x, Y = _y, Angle = _angle };
}

/// <summary>
/// Группа колонн мастера плиты в окне: источник (сетка осей проекта с диапазонами, шаги, таблица со вставкой из буфера),
/// угол, вид (стержень с сечением, высотами вниз/вверх и условием дальнего конца или точечная опора). Любая правка —
/// <see cref="FemWizardFieldVM.Edited"/> (страница перепроверяет параметры). Ошибки — под полями и строкой группы в списке.
/// </summary>
public sealed class PlateColumnGroupVM : FemWizardFieldVM
{
    string _name = "", _gridName = "", _axes1 = "", _axes2 = "", _stepsX = "6", _stepsY = "6";
    double _x0, _y0, _angle, _heightBelow = 3, _heightAbove = 3;
    bool _above, _fromDxf;
    int _count;
    PlateColumnSource _source = PlateColumnSource.Steps;
    PlateColumnKind _kind = PlateColumnKind.Bar;
    // дальний конец стержня и опирание точки — свои значения: переключение вида не переносит одно в другое
    PlateColumnSupport _barSupport = PlateColumnSupport.Fixed, _pointSupport = PlateColumnSupport.Pinned;
    string? _sourceError, _gridError, _axes1Error, _axes2Error, _x0Error, _y0Error, _stepsXError, _stepsYError, _pointsError,
        _angleError, _heightBelowError, _heightAboveError;

    public PlateColumnGroupVM(IReadOnlyList<string> existingSections, ISteelSortament? sortament, IReadOnlyList<string> gridNames)
    {
        GridNames = gridNames;
        Section = new FemWizardSectionVM(existingSections, sortament, allowCircle: true);
        Section.Edited += n => RaiseEdited("section." + n);
        Points.CollectionChanged += (_, e) =>
        {
            foreach (PlateColumnPointRowVM r in e.NewItems ?? Array.Empty<object>()) r.Edited += n => RaiseEdited("points");
            RaiseEdited("points");
        };
        PasteCommand = new RelayCommand(_ => PastePoints(System.Windows.Clipboard.GetText()));
        RemovePointCommand = new RelayCommand(p => { if (p is PlateColumnPointRowVM r) Points.Remove(r); });
    }

    public static IReadOnlyList<WizardOption<PlateColumnSource>> Sources =>
    [
        new(PlateColumnSource.Grid, Loc.S("WizardPlateColumnSourceGrid")), new(PlateColumnSource.Steps, Loc.S("WizardPlateColumnSourceSteps")),
        new(PlateColumnSource.Table, Loc.S("WizardPlateColumnSourceTable")),
    ];
    public static IReadOnlyList<WizardOption<PlateColumnKind>> Kinds =>
        [new(PlateColumnKind.Bar, Loc.S("WizardPlateColumnKindBar")), new(PlateColumnKind.Point, Loc.S("WizardPlateColumnKindPoint"))];
    public static IReadOnlyList<WizardOption<PlateColumnSupport>> Supports =>
        [new(PlateColumnSupport.Pinned, Loc.S("WizardPlateColumnPinned")), new(PlateColumnSupport.Fixed, Loc.S("WizardPlateColumnFixed"))];

    /// <summary>Имена сеток осей проекта.</summary>
    public IReadOnlyList<string> GridNames { get; }
    public bool HasGrids => GridNames.Count > 0;
    /// <summary>Источник «сетка», а сеток в проекте нет — подсказка.</summary>
    public bool ShowNoGrids => IsGrid && !HasGrids;

    public FemWizardSectionVM Section { get; }
    public ObservableCollection<PlateColumnPointRowVM> Points { get; } = [];
    public ICommand PasteCommand { get; }
    public ICommand RemovePointCommand { get; }

    public string Name { get => _name; set { if (Set(ref _name, value ?? "")) OnPropertyChanged(nameof(Title)); } }

    public PlateColumnSource Source
    {
        get => _source;
        set
        {
            if (!Set(ref _source, value)) return;
            OnPropertyChanged(nameof(IsGrid)); OnPropertyChanged(nameof(IsSteps)); OnPropertyChanged(nameof(IsTable));
            OnPropertyChanged(nameof(HasGroupAngle)); OnPropertyChanged(nameof(ShowNoGrids));
        }
    }
    public bool IsGrid => _source == PlateColumnSource.Grid;
    public bool IsSteps => _source == PlateColumnSource.Steps;
    public bool IsTable => _source == PlateColumnSource.Table;
    /// <summary>Угол — общий для группы (сетка и шаги); у таблицы — свой в каждой строке.</summary>
    public bool HasGroupAngle => !IsTable;

    public string GridName { get => _gridName; set => Set(ref _gridName, value ?? ""); }
    public string Axes1 { get => _axes1; set => Set(ref _axes1, value ?? ""); }
    public string Axes2 { get => _axes2; set => Set(ref _axes2, value ?? ""); }
    public double X0 { get => _x0; set => Set(ref _x0, value); }
    public double Y0 { get => _y0; set => Set(ref _y0, value); }
    public string StepsX { get => _stepsX; set => Set(ref _stepsX, value ?? ""); }
    public string StepsY { get => _stepsY; set => Set(ref _stepsY, value ?? ""); }
    public double Angle { get => _angle; set => Set(ref _angle, value); }

    public PlateColumnKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsBar)); OnPropertyChanged(nameof(IsPoint)); OnPropertyChanged(nameof(Support));
        }
    }
    public bool IsBar => _kind == PlateColumnKind.Bar;
    public bool IsPoint => _kind == PlateColumnKind.Point;
    public double HeightBelow { get => _heightBelow; set => Set(ref _heightBelow, value); }
    public bool Above { get => _above; set => Set(ref _above, value); }
    public double HeightAbove { get => _heightAbove; set => Set(ref _heightAbove, value); }
    /// <summary>Дальний конец стержня (вид «стержень») или опирание точки (вид «точка»).</summary>
    public PlateColumnSupport Support
    {
        get => IsBar ? _barSupport : _pointSupport;
        set
        {
            if (IsBar) Set(ref _barSupport, value);
            else Set(ref _pointSupport, value);
        }
    }

    /// <summary>Группа из DXF (заменяется повторным импортом).</summary>
    public bool FromDxf { get => _fromDxf; set => Set(ref _fromDxf, value); }

    /// <summary>Подпись в списке групп (номер группы задаёт страница).</summary>
    public int Number { get; set; }

    /// <summary>Число колонн группы в плите (задаёт страница после проверки).</summary>
    public int Count { get => _count; set { if (_count == value) return; _count = value; OnPropertyChanged(); OnPropertyChanged(nameof(Title)); } }

    /// <summary>Строка списка: «Колонны 1 — 6 шт.».</summary>
    public string Title => string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateColumnGroupCount"),
        string.IsNullOrWhiteSpace(_name) ? $"Колонны {Number}" : _name.Trim(), _count);

    public string? SourceError { get => _sourceError; private set { _sourceError = value; OnPropertyChanged(); } }
    public string? GridError { get => _gridError; private set { _gridError = value; OnPropertyChanged(); } }
    public string? Axes1Error { get => _axes1Error; private set { _axes1Error = value; OnPropertyChanged(); } }
    public string? Axes2Error { get => _axes2Error; private set { _axes2Error = value; OnPropertyChanged(); } }
    public string? X0Error { get => _x0Error; private set { _x0Error = value; OnPropertyChanged(); } }
    public string? Y0Error { get => _y0Error; private set { _y0Error = value; OnPropertyChanged(); } }
    public string? StepsXError { get => _stepsXError; private set { _stepsXError = value; OnPropertyChanged(); } }
    public string? StepsYError { get => _stepsYError; private set { _stepsYError = value; OnPropertyChanged(); } }
    public string? PointsError { get => _pointsError; private set { _pointsError = value; OnPropertyChanged(); } }
    public string? AngleError { get => _angleError; private set { _angleError = value; OnPropertyChanged(); } }
    public string? HeightBelowError { get => _heightBelowError; private set { _heightBelowError = value; OnPropertyChanged(); } }
    public string? HeightAboveError { get => _heightAboveError; private set { _heightAboveError = value; OnPropertyChanged(); } }

    /// <summary>Точки из таблицы буфера: x, y и (необязательно) угол; ошибка разбора — точки прежние.</summary>
    public bool PastePoints(string? text)
    {
        if (PlateContourVM.ParseRows(text, 2) is not { Count: > 0 } rows) return false;
        Points.Clear();
        foreach (var r in rows) Points.Add(new PlateColumnPointRowVM(r[0], r[1], r.Length > 2 ? r[2] : 0));
        return true;
    }

    public PlateColumnGroupParams ToParams() => new()
    {
        Name = _name, Source = _source, Angle = _angle, Kind = _kind, Section = Section.ToChoice(), HeightBelow = _heightBelow,
        Above = _above, HeightAbove = _heightAbove, Support = Support, FromDxf = _fromDxf,
        Grid = _source == PlateColumnSource.Grid ? new() { Name = _gridName, Axes1 = _axes1, Axes2 = _axes2 } : null,
        Steps = _source == PlateColumnSource.Steps ? new() { X0 = _x0, Y0 = _y0, StepsX = _stepsX, StepsY = _stepsY } : null,
        Points = _source == PlateColumnSource.Table ? [.. Points.Select(p => p.ToParams())] : [],
    };

    /// <summary>Поля из параметров (без события правки).</summary>
    public void Load(PlateColumnGroupParams g)
    {
        (_name, _source, _angle, _kind, _heightBelow, _above, _heightAbove, _fromDxf) =
            (g.Name, g.Source, g.Angle, g.Kind, g.HeightBelow, g.Above, g.HeightAbove, g.FromDxf);
        (_barSupport, _pointSupport) = g.Kind == PlateColumnKind.Bar
            ? (g.Support, PlateColumnSupport.Pinned) : (PlateColumnSupport.Fixed, g.Support);
        (_gridName, _axes1, _axes2) = g.Grid is { } gr ? (gr.Name, gr.Axes1, gr.Axes2) : (GridNames.FirstOrDefault() ?? "", "", "");
        (_x0, _y0, _stepsX, _stepsY) = g.Steps is { } s ? (s.X0, s.Y0, s.StepsX, s.StepsY) : (0, 0, "6", "6");
        Section.Load(g.Section);
        Points.Clear();
        foreach (var p in g.Points) Points.Add(new PlateColumnPointRowVM(p.X, p.Y, p.Angle));
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Ошибки путей <c>{prefix}.*</c> (prefix — <c>columnGroups[i]</c>) — под полями; общая — <see cref="FemWizardFieldVM.Error"/>.</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors, string prefix)
    {
        var mine = errors.Where(e => e.Path == prefix || e.Path.StartsWith(prefix + ".", StringComparison.Ordinal)).ToList();
        string? Get(params string[] fields) => Join(mine.Where(e => fields.Any(f =>
            f.Length == 0 ? e.Path == prefix : e.Path == $"{prefix}.{f}" || e.Path.StartsWith($"{prefix}.{f}[", StringComparison.Ordinal)
                || f == "points" && e.Path.StartsWith($"{prefix}.points[", StringComparison.Ordinal))).Select(e => e.Message));
        SourceError = Get("");
        GridError = Get("grid.name");
        Axes1Error = Get("grid.axes1");
        Axes2Error = Get("grid.axes2");
        X0Error = Get("steps.x0");
        Y0Error = Get("steps.y0");
        StepsXError = Get("steps.stepsX");
        StepsYError = Get("steps.stepsY");
        PointsError = Get("points");
        AngleError = Get("angle");
        HeightBelowError = Get("heightBelow");
        HeightAboveError = Get("heightAbove");
        Section.ApplyErrors(errors, prefix + ".section");
        Error = Join(mine.Select(e => e.Message));
    }
}
