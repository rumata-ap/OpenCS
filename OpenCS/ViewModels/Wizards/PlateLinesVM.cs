using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Вершина ломаной: x, y, м.</summary>
public sealed class PlateLineVertexRowVM : FemWizardFieldVM
{
    double _x, _y;

    public PlateLineVertexRowVM() { }
    public PlateLineVertexRowVM(double x, double y) => (_x, _y) = (x, y);

    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
}

/// <summary>Ломаная группы стен или балок: вершины; подпись «Линия N — k верш.»; ошибка — под таблицей и в списке.</summary>
public sealed class PlateLineVM : FemWizardFieldVM
{
    int _number;

    public PlateLineVM(IEnumerable<double[]> points)
    {
        Points.CollectionChanged += (_, e) =>
        {
            foreach (PlateLineVertexRowVM r in e.NewItems ?? Array.Empty<object>()) r.Edited += _ => RaiseEdited("points");
            OnPropertyChanged(nameof(Title));
            RaiseEdited("points");
        };
        foreach (var p in points) Points.Add(new PlateLineVertexRowVM(p[0], p[1]));
    }

    public ObservableCollection<PlateLineVertexRowVM> Points { get; } = [];

    public int Number { get => _number; set { _number = value; OnPropertyChanged(nameof(Title)); } }

    public string Title => string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateLineTitle"), _number, Points.Count);

    public PlateLineParams ToParams() => new() { Points = [.. Points.Select(p => new[] { p.X, p.Y })] };
}

/// <summary>
/// Ломаные группы стен или балок: список линий, таблица вершин выбранной, вставка из буфера (строки «x y», пустая строка —
/// новая линия). Любая правка — <see cref="FemWizardFieldVM.Edited"/>.
/// </summary>
public sealed class PlateLinesVM : FemWizardFieldVM
{
    PlateLineVM? _selected;
    string? _linesError;

    public PlateLinesVM()
    {
        Lines.CollectionChanged += (_, e) =>
        {
            foreach (PlateLineVM l in e.NewItems ?? Array.Empty<object>()) l.Edited += _ => RaiseEdited("lines");
            for (int i = 0; i < Lines.Count; i++) Lines[i].Number = i + 1;
            RaiseEdited("lines");
        };
        AddLineCommand = new RelayCommand(_ => AddLine());
        RemoveLineCommand = new RelayCommand(_ => RemoveLine(), _ => _selected != null);
        PasteCommand = new RelayCommand(_ => Paste(System.Windows.Clipboard.GetText()));
        RemovePointCommand = new RelayCommand(p => { if (p is PlateLineVertexRowVM r) _selected?.Points.Remove(r); });
    }

    public ObservableCollection<PlateLineVM> Lines { get; } = [];

    public PlateLineVM? SelectedLine
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedLine));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasSelectedLine => _selected != null;

    public ICommand AddLineCommand { get; }
    public ICommand RemoveLineCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand RemovePointCommand { get; }

    /// <summary>Ошибка «нет линий».</summary>
    public string? LinesError { get => _linesError; private set { _linesError = value; OnPropertyChanged(); } }

    /// <summary>Новая линия: продолжение последней (её конец + 1 м по X) или отрезок (0; 0)–(1; 0).</summary>
    public PlateLineVM AddLine()
    {
        var last = Lines.LastOrDefault()?.Points.LastOrDefault();
        var (x, y) = last != null ? (last.X, last.Y) : (0.0, 0.0);
        var line = new PlateLineVM([[x, y], [x + 1, y]]);
        Lines.Add(line);
        SelectedLine = line;
        return line;
    }

    void RemoveLine()
    {
        if (_selected is not { } l) return;
        int i = Lines.IndexOf(l);
        Lines.Remove(l);
        SelectedLine = Lines.Count == 0 ? null : Lines[Math.Min(i, Lines.Count - 1)];
    }

    /// <summary>Линии из буфера: строки «x y» (разделители <c>\t ; ,</c>), пустая строка — новая линия; линии из одной
    /// точки отбрасываются. Ошибка разбора — линии прежние.</summary>
    public bool Paste(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var blocks = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var parsed = new List<List<double[]>>();
        foreach (var block in blocks)
        {
            if (string.IsNullOrWhiteSpace(block)) continue;
            if (PlateContourVM.ParseRows(block, 2) is not { } rows) return false;
            if (rows.Count >= 2) parsed.Add(rows);
        }
        if (parsed.Count == 0) return false;
        Lines.Clear();
        foreach (var rows in parsed) Lines.Add(new PlateLineVM(rows));
        SelectedLine = Lines[0];
        return true;
    }

    public List<PlateLineParams> ToParams() => [.. Lines.Select(l => l.ToParams())];

    /// <summary>Линии из параметров (без события правки списка — его подписчики ещё не нужны).</summary>
    public void Load(IReadOnlyList<PlateLineParams> lines)
    {
        Lines.Clear();
        foreach (var l in lines) Lines.Add(new PlateLineVM(l.Points.Where(p => p is { Length: 2 })));
        SelectedLine = Lines.FirstOrDefault();
    }

    /// <summary>Ошибки <c>{prefix}.lines</c> и <c>{prefix}.lines[j]</c>.</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors, string prefix)
    {
        LinesError = Join(errors.Where(e => e.Path == $"{prefix}.lines").Select(e => e.Message));
        for (int j = 0; j < Lines.Count; j++)
            Lines[j].Error = Join(errors.Where(e => e.Path == $"{prefix}.lines[{j}]").Select(e => e.Message));
    }
}
