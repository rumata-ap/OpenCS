using System.Globalization;
using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>
/// Группа стен мастера плиты в окне: имя, вид (линейная опора или стена-пластина), условие, у стены-пластины — высота и
/// сечение пластины (проекта или толщина + бетон + арматура), ломаные осей. Любая правка — <see cref="FemWizardFieldVM.Edited"/>.
/// </summary>
public sealed class PlateWallGroupVM : FemWizardFieldVM
{
    string _name = "", _concrete = "B25", _rebar = "A500";
    string? _plateTag;
    double _height = 3, _h = 0.2;
    bool _fromDxf;
    int _count, _number;
    PlateWallKind _kind = PlateWallKind.Line;
    PlateWallSupport _support = PlateWallSupport.Pinned;
    FemWizardPlateKind _plateKind = FemWizardPlateKind.New;
    string? _heightError, _plateTagError, _hError, _concreteError, _rebarError;

    public PlateWallGroupVM(IReadOnlyList<string> existingPlateSections)
    {
        ExistingPlateTags = existingPlateSections;
        Lines.Edited += n => RaiseEdited("lines");
    }

    public static IReadOnlyList<WizardOption<PlateWallKind>> Kinds =>
        [new(PlateWallKind.Line, Loc.S("WizardPlateWallKindLine")), new(PlateWallKind.Plate, Loc.S("WizardPlateWallKindPlate"))];
    public static IReadOnlyList<WizardOption<PlateWallSupport>> Supports =>
        [new(PlateWallSupport.Pinned, Loc.S("WizardPlateColumnPinned")), new(PlateWallSupport.Fixed, Loc.S("WizardPlateColumnFixed"))];

    public IReadOnlyList<string> ExistingPlateTags { get; }
    public PlateLinesVM Lines { get; } = new();

    public string Name { get => _name; set { if (Set(ref _name, value ?? "")) OnPropertyChanged(nameof(Title)); } }

    public PlateWallKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsPlate));
            OnPropertyChanged(nameof(SupportCaption));
        }
    }
    public bool IsPlate => _kind == PlateWallKind.Plate;
    /// <summary>Подпись условия: у линии — «Опирание плиты», у стены-пластины — «Низ стены».</summary>
    public string SupportCaption => Loc.S(IsPlate ? "WizardPlateWallBottom" : "WizardPlateWallSupport");

    public PlateWallSupport Support { get => _support; set => Set(ref _support, value); }
    public double Height { get => _height; set => Set(ref _height, value); }

    public FemWizardPlateKind PlateKind
    {
        get => _plateKind;
        set
        {
            if (!Set(ref _plateKind, value)) return;
            OnPropertyChanged(nameof(IsNewPlate));
            OnPropertyChanged(nameof(IsExistingPlate));
        }
    }
    public bool IsNewPlate => _plateKind == FemWizardPlateKind.New;
    public bool IsExistingPlate => _plateKind == FemWizardPlateKind.Existing;
    public string? PlateTag { get => _plateTag; set => Set(ref _plateTag, value); }
    public double H { get => _h; set => Set(ref _h, value); }
    public string Concrete { get => _concrete; set => Set(ref _concrete, value ?? ""); }
    public string Rebar { get => _rebar; set => Set(ref _rebar, value ?? ""); }

    /// <summary>Группа из DXF (заменяется повторным импортом).</summary>
    public bool FromDxf { get => _fromDxf; set => Set(ref _fromDxf, value); }

    /// <summary>Номер группы в списке (задаёт страница).</summary>
    public int Number { get => _number; set { _number = value; OnPropertyChanged(nameof(Title)); } }

    /// <summary>Число кусков стен в плите (задаёт страница после проверки).</summary>
    public int Count { get => _count; set { if (_count == value) return; _count = value; OnPropertyChanged(); OnPropertyChanged(nameof(Title)); } }

    /// <summary>Строка списка: «Стены 1 — 3 уч.».</summary>
    public string Title => string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateWallGroupCount"),
        string.IsNullOrWhiteSpace(_name) ? $"{Loc.S("WizardPlateWalls")} {_number}" : _name.Trim(), _count);

    public string? HeightError { get => _heightError; private set { _heightError = value; OnPropertyChanged(); } }
    public string? PlateTagError { get => _plateTagError; private set { _plateTagError = value; OnPropertyChanged(); } }
    public string? HError { get => _hError; private set { _hError = value; OnPropertyChanged(); } }
    public string? ConcreteError { get => _concreteError; private set { _concreteError = value; OnPropertyChanged(); } }
    public string? RebarError { get => _rebarError; private set { _rebarError = value; OnPropertyChanged(); } }

    public PlateWallGroupParams ToParams() => new()
    {
        Name = _name, Kind = _kind, Support = _support, Height = _height, FromDxf = _fromDxf, Lines = Lines.ToParams(),
        Plate = new() { Kind = _plateKind, Tag = _plateTag, H = _h, Concrete = _concrete, Rebar = _rebar },
    };

    /// <summary>Поля из параметров (без события правки).</summary>
    public void Load(PlateWallGroupParams g)
    {
        (_name, _kind, _support, _height, _fromDxf) = (g.Name, g.Kind, g.Support, g.Height, g.FromDxf);
        (_plateKind, _plateTag, _h, _concrete, _rebar) = (g.Plate.Kind, g.Plate.Tag, g.Plate.H, g.Plate.Concrete, g.Plate.Rebar);
        Lines.Load(g.Lines);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Ошибки путей <c>{prefix}.*</c> (prefix — <c>walls[i]</c>) — под полями; все — <see cref="FemWizardFieldVM.Error"/>.</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors, string prefix)
    {
        var mine = errors.Where(e => e.Path == prefix || e.Path.StartsWith(prefix + ".", StringComparison.Ordinal)).ToList();
        string? Get(string field) => Join(mine.Where(e => e.Path == $"{prefix}.{field}").Select(e => e.Message));
        HeightError = Get("height");
        PlateTagError = Get("plate.tag");
        HError = Get("plate.h");
        ConcreteError = Get("plate.concrete");
        RebarError = Get("plate.rebar");
        Lines.ApplyErrors(errors, prefix);
        Error = Join(mine.Select(e => e.Message));
    }
}

/// <summary>
/// Группа балок мастера плиты в окне: имя, сечение, опора свободных концов, ломаные осей. Любая правка —
/// <see cref="FemWizardFieldVM.Edited"/>.
/// </summary>
public sealed class PlateBeamGroupVM : FemWizardFieldVM
{
    string _name = "";
    bool _fromDxf;
    int _count, _number;
    PlateBeamEndSupport _endSupport = PlateBeamEndSupport.None;

    public PlateBeamGroupVM(IReadOnlyList<string> existingSections, ISteelSortament? sortament)
    {
        Section = new FemWizardSectionVM(existingSections, sortament);
        Section.Edited += n => RaiseEdited("section." + n);
        Lines.Edited += _ => RaiseEdited("lines");
    }

    public static IReadOnlyList<WizardOption<PlateBeamEndSupport>> EndSupports =>
    [
        new(PlateBeamEndSupport.None, Loc.S("WizardPlateBeamEndNone")), new(PlateBeamEndSupport.Pinned, Loc.S("WizardPlateColumnPinned")),
        new(PlateBeamEndSupport.Fixed, Loc.S("WizardPlateColumnFixed")),
    ];

    public FemWizardSectionVM Section { get; }
    public PlateLinesVM Lines { get; } = new();

    public string Name { get => _name; set { if (Set(ref _name, value ?? "")) OnPropertyChanged(nameof(Title)); } }
    public PlateBeamEndSupport EndSupport { get => _endSupport; set => Set(ref _endSupport, value); }
    public bool FromDxf { get => _fromDxf; set => Set(ref _fromDxf, value); }

    public int Number { get => _number; set { _number = value; OnPropertyChanged(nameof(Title)); } }

    /// <summary>Число стержней-отрезков группы (задаёт страница).</summary>
    public int Count { get => _count; set { if (_count == value) return; _count = value; OnPropertyChanged(); OnPropertyChanged(nameof(Title)); } }

    /// <summary>Строка списка: «Балки 1 — 4 шт.».</summary>
    public string Title => string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateColumnGroupCount"),
        string.IsNullOrWhiteSpace(_name) ? $"{Loc.S("WizardPlateBeams")} {_number}" : _name.Trim(), _count);

    public PlateBeamGroupParams ToParams() => new()
    {
        Name = _name, Section = Section.ToChoice(), EndSupport = _endSupport, FromDxf = _fromDxf, Lines = Lines.ToParams(),
    };

    public void Load(PlateBeamGroupParams g)
    {
        (_name, _endSupport, _fromDxf) = (g.Name, g.EndSupport, g.FromDxf);
        Section.Load(g.Section);
        Lines.Load(g.Lines);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Ошибки путей <c>{prefix}.*</c> (prefix — <c>beams[i]</c>).</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors, string prefix)
    {
        var mine = errors.Where(e => e.Path == prefix || e.Path.StartsWith(prefix + ".", StringComparison.Ordinal)).ToList();
        Section.ApplyErrors(errors, prefix + ".section");
        Lines.ApplyErrors(errors, prefix);
        Error = Join(mine.Select(e => e.Message));
    }
}
