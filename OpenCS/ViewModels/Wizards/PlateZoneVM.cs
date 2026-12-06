using System.Collections.ObjectModel;
using System.Globalization;
using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>
/// Зона или линия нагрузок мастера плиты: имя, вид, вершины (таблица со вставкой из буфера). Подпись — «Имя — зона,
/// k верш.»; ошибки имени и вершин — под полями и в списке. Любая правка — <see cref="FemWizardFieldVM.Edited"/>.
/// </summary>
public sealed class PlateZoneVM : FemWizardFieldVM
{
    string _name = "";
    PlateZoneKind _kind;
    bool _fromDxf;
    string? _nameError, _pointsError;

    public PlateZoneVM()
    {
        Points.CollectionChanged += (_, e) =>
        {
            foreach (PlateLineVertexRowVM r in e.NewItems ?? Array.Empty<object>()) r.Edited += _ => RaiseEdited("points");
            OnPropertyChanged(nameof(Title));
            RaiseEdited("points");
        };
        PasteCommand = new RelayCommand(_ => Paste(System.Windows.Clipboard.GetText()));
    }

    /// <summary>Виды: зона и линия.</summary>
    public static IReadOnlyList<WizardOption<PlateZoneKind>> Kinds =>
        [new(PlateZoneKind.Area, Loc.S("WizardPlateZoneKindArea")), new(PlateZoneKind.Line, Loc.S("WizardPlateZoneKindLine"))];

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value ?? "")) OnPropertyChanged(nameof(Title)); }
    }

    public PlateZoneKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(IsArea));
        }
    }

    public bool IsArea => _kind == PlateZoneKind.Area;

    /// <summary>Создана разбором DXF (заменяется повторным импортом).</summary>
    public bool FromDxf { get => _fromDxf; set => Set(ref _fromDxf, value); }

    public ObservableCollection<PlateLineVertexRowVM> Points { get; } = [];

    public System.Windows.Input.ICommand PasteCommand { get; }

    public string Title => string.Format(CultureInfo.CurrentCulture, Loc.S(IsArea ? "WizardPlateZoneTitleArea" : "WizardPlateZoneTitleLine"),
        string.IsNullOrWhiteSpace(_name) ? "—" : _name.Trim(), Points.Count);

    public string? NameError { get => _nameError; private set => Set(ref _nameError, value); }
    public string? PointsError { get => _pointsError; private set => Set(ref _pointsError, value); }

    /// <summary>Вершины из буфера: строки «x y» (разделители <c>\t ; ,</c> и пробел). Ошибка разбора — вершины прежние.</summary>
    public bool Paste(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || PlateContourVM.ParseRows(text, 2) is not { Count: > 0 } rows) return false;
        Points.Clear();
        foreach (var r in rows) Points.Add(new PlateLineVertexRowVM(r[0], r[1]));
        return true;
    }

    public PlateZoneParams ToParams() => new()
    {
        Name = _name, Kind = _kind, FromDxf = _fromDxf, Points = [.. Points.Select(p => new[] { p.X, p.Y })],
    };

    public static PlateZoneVM Create(PlateZoneParams p)
    {
        var vm = new PlateZoneVM { _name = p.Name, _kind = p.Kind, _fromDxf = p.FromDxf };
        foreach (var v in p.Points.Where(v => v is { Length: 2 })) vm.Points.Add(new PlateLineVertexRowVM(v[0], v[1]));
        return vm;
    }

    /// <summary>Ошибки <c>{prefix}.name</c>, <c>{prefix}.points</c> (и общая строка в списке).</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors, string prefix)
    {
        NameError = Join(errors.Where(e => e.Path == $"{prefix}.name").Select(e => e.Message));
        PointsError = Join(errors.Where(e => e.Path == $"{prefix}.points").Select(e => e.Message));
        Error = Join([NameError ?? "", PointsError ?? ""]);
    }
}
