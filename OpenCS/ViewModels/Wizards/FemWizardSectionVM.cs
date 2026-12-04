using System.Collections.ObjectModel;
using System.Globalization;
using CScore.Fem.Wizards;
using CScore.Sp16;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>
/// Выбор сечения роли мастера: сечение проекта по имени, ЖБ-прямоугольник b × h (мм в окне, м в параметрах) с классами
/// бетона и арматуры либо сталь по сортаменту (вид → стандарт → профиль) с маркой стали. Классы — редактируемые списки;
/// их существование проверяет служба при «Создать».
/// </summary>
public sealed class FemWizardSectionVM : FemWizardFieldVM
{
    readonly ISteelSortament? _sortament;
    FemWizardSectionKind _kind = FemWizardSectionKind.RcRectangle;
    string? _existingTag;
    double _bMm = 300, _hMm = 600, _dMm = 400;
    string _concrete = "B25", _rebar = "A500", _steel = "С255";
    SteelProfileKind _profileKind = SteelProfileKind.IBeam;
    SteelCatalogSubtype? _subtype;
    SteelCatalogProfileItem? _profile;
    string? _profileName, _standard;
    bool _loading;
    string? _kindError, _tagError, _bError, _hError, _dError, _concreteError, _rebarError, _profileError, _steelError;

    /// <param name="allowCircle">Есть вид «ЖБ круглое» (колонны плиты).</param>
    public FemWizardSectionVM(IReadOnlyList<string> existingSections, ISteelSortament? sortament, bool allowCircle = false)
    {
        _sortament = sortament;
        ExistingTags = existingSections;
        Kinds =
        [
            new(FemWizardSectionKind.RcRectangle, Loc.S("WizardSectionRc")),
            .. allowCircle ? new WizardOption<FemWizardSectionKind>[] { new(FemWizardSectionKind.RcCircle, Loc.S("WizardSectionRcCircle")) } : [],
            new(FemWizardSectionKind.SteelCatalog, Loc.S("WizardSectionSteel")),
            new(FemWizardSectionKind.Existing, Loc.S("WizardSectionExisting")),
        ];
        ProfileKinds = Enum.GetValues<SteelProfileKind>().Where(k => k != SteelProfileKind.Generic)
            .Select(k => new WizardOption<SteelProfileKind>(k, Loc.S("ParametricSteelKind" + k))).ToList();
        RefreshSubtypes();
    }

    /// <summary>Варианты вида выбора.</summary>
    public IReadOnlyList<WizardOption<FemWizardSectionKind>> Kinds { get; }
    /// <summary>Имена сечений проекта.</summary>
    public IReadOnlyList<string> ExistingTags { get; }
    /// <summary>Классы бетона для списка.</summary>
    public IReadOnlyList<string> ConcreteClasses { get; } =
        ["B7,5", "B10", "B12,5", "B15", "B20", "B25", "B30", "B35", "B40", "B45", "B50", "B55", "B60"];
    /// <summary>Классы арматуры для списка.</summary>
    public IReadOnlyList<string> RebarClasses { get; } = ["A240", "A400", "A500", "A600", "B500"];
    /// <summary>Марки стали для списка.</summary>
    public IReadOnlyList<string> SteelMarks { get; } = ["С235", "С245", "С255", "С345", "С355", "С390"];
    /// <summary>Виды профилей сортамента.</summary>
    public IReadOnlyList<WizardOption<SteelProfileKind>> ProfileKinds { get; }
    /// <summary>Стандарты выбранного вида: прокатные, затем сварные.</summary>
    public ObservableCollection<SteelCatalogSubtype> Subtypes { get; } = [];
    /// <summary>Профили выбранного стандарта.</summary>
    public ObservableCollection<SteelCatalogProfileItem> Profiles { get; } = [];
    /// <summary>Сортамент доступен.</summary>
    public bool HasSortament => _sortament != null;

    public FemWizardSectionKind Kind
    {
        get => _kind;
        set
        {
            if (Set(ref _kind, value))
            {
                OnPropertyChanged(nameof(IsExisting));
                OnPropertyChanged(nameof(IsRc));
                OnPropertyChanged(nameof(IsRect));
                OnPropertyChanged(nameof(IsCircle));
                OnPropertyChanged(nameof(IsSteel));
            }
        }
    }

    public bool IsExisting => _kind == FemWizardSectionKind.Existing;
    /// <summary>ЖБ (прямоугольное или круглое): бетон и арматура.</summary>
    public bool IsRc => _kind is FemWizardSectionKind.RcRectangle or FemWizardSectionKind.RcCircle;
    public bool IsRect => _kind == FemWizardSectionKind.RcRectangle;
    public bool IsCircle => _kind == FemWizardSectionKind.RcCircle;
    public bool IsSteel => _kind == FemWizardSectionKind.SteelCatalog;

    public string? ExistingTag { get => _existingTag; set => Set(ref _existingTag, value); }
    /// <summary>Ширина b, мм.</summary>
    public double BMm { get => _bMm; set => Set(ref _bMm, value); }
    /// <summary>Высота h, мм.</summary>
    public double HMm { get => _hMm; set => Set(ref _hMm, value); }
    /// <summary>Диаметр, мм (круг).</summary>
    public double DMm { get => _dMm; set => Set(ref _dMm, value); }
    public string Concrete { get => _concrete; set => Set(ref _concrete, value ?? ""); }
    public string Rebar { get => _rebar; set => Set(ref _rebar, value ?? ""); }
    public string Steel { get => _steel; set => Set(ref _steel, value ?? ""); }

    public SteelProfileKind ProfileKind
    {
        get => _profileKind;
        set
        {
            if (!Set(ref _profileKind, value)) return;
            RefreshSubtypes();
        }
    }

    /// <summary>Стандарт сортамента; null от списка при его замене не сбрасывает выбор.</summary>
    public SteelCatalogSubtype? Subtype
    {
        get => _subtype;
        set
        {
            if (value == null && !_loading) return;
            if (!Set(ref _subtype, value)) return;
            if (value != null) _standard = value.Id.ToString(CultureInfo.InvariantCulture);
            RefreshProfiles();
        }
    }

    public SteelCatalogProfileItem? Profile
    {
        get => _profile;
        set
        {
            if (value == null && !_loading) return;
            if (!Set(ref _profile, value)) return;
            if (value != null) _profileName = value.Name;
        }
    }

    void RefreshSubtypes()
    {
        bool was = _loading;
        _loading = true;
        Subtypes.Clear();
        if (_sortament != null)
            foreach (var f in new[] { SteelFabrication.Rolled, SteelFabrication.Welded })
                foreach (var s in _sortament.GetSteelCatalogSubtypes(_profileKind, f)) Subtypes.Add(s);
        Subtype = Subtypes.FirstOrDefault(s => _subtype != null && s.Id == _subtype.Id) ?? Subtypes.FirstOrDefault();
        _loading = was;
        RefreshProfiles();
    }

    void RefreshProfiles()
    {
        bool was = _loading;
        _loading = true;
        Profiles.Clear();
        if (_sortament != null && _subtype != null)
            foreach (var p in _sortament.GetSteelCatalogProfiles(_subtype.Id)) Profiles.Add(p);
        Profile = Profiles.FirstOrDefault(p => _profileName != null
            && SteelCatalogSearch.NormalizeProfileName(p.Name) == SteelCatalogSearch.NormalizeProfileName(_profileName))
            ?? (was && _profileName != null ? null : Profiles.FirstOrDefault()); // не найденный при открытии — пусто с ошибкой
        _loading = was;
    }

    /// <summary>Выбор для параметров мастера (b, h — в м).</summary>
    public FemWizardSectionChoice ToChoice() => new()
    {
        Kind = _kind,
        Tag = _existingTag,
        B = Math.Round(_bMm, 6) / 1000,
        H = Math.Round(_hMm, 6) / 1000,
        D = Math.Round(_dMm, 6) / 1000,
        Concrete = _concrete,
        Rebar = _rebar,
        Profile = _profile?.Name ?? _profileName,
        Standard = _profile != null && _subtype != null ? _subtype.Id.ToString(CultureInfo.InvariantCulture) : _standard,
        Steel = _steel,
    };

    /// <summary>Заполняет поля из параметров; профиль сортамента ищется по имени и стандарту.</summary>
    public void Load(FemWizardSectionChoice c)
    {
        _loading = true;
        try
        {
            Kind = c.Kind;
            ExistingTag = c.Tag;
            BMm = Math.Round(c.B * 1000, 6);
            HMm = Math.Round(c.H * 1000, 6);
            DMm = Math.Round(c.D * 1000, 6);
            Concrete = c.Concrete;
            Rebar = c.Rebar;
            Steel = c.Steel;
            _profileName = c.Profile;
            _standard = c.Standard;
            _subtype = null;
            _profile = null;
            if (_sortament != null && !string.IsNullOrWhiteSpace(c.Profile)
                && SteelCatalogSearch.Find(_sortament, c.Profile, c.Standard).Entry is { } entry)
            {
                _profileKind = entry.Kind;
                OnPropertyChanged(nameof(ProfileKind));
                Subtypes.Clear();
                foreach (var f in new[] { SteelFabrication.Rolled, SteelFabrication.Welded })
                    foreach (var s in _sortament.GetSteelCatalogSubtypes(_profileKind, f)) Subtypes.Add(s);
                Subtype = Subtypes.FirstOrDefault(s => s.Id == entry.SubTypeId);
                Profile = Profiles.FirstOrDefault(p => p.Id == entry.Id);
            }
            else RefreshSubtypes();
        }
        finally { _loading = false; }
    }

    public string? KindError { get => _kindError; private set { _kindError = value; OnPropertyChanged(); } }
    public string? TagError { get => _tagError; private set { _tagError = value; OnPropertyChanged(); } }
    public string? BError { get => _bError; private set { _bError = value; OnPropertyChanged(); } }
    public string? HError { get => _hError; private set { _hError = value; OnPropertyChanged(); } }
    public string? DError { get => _dError; private set { _dError = value; OnPropertyChanged(); } }
    public string? ConcreteError { get => _concreteError; private set { _concreteError = value; OnPropertyChanged(); } }
    public string? RebarError { get => _rebarError; private set { _rebarError = value; OnPropertyChanged(); } }
    public string? ProfileError { get => _profileError; private set { _profileError = value; OnPropertyChanged(); } }
    public string? SteelError { get => _steelError; private set { _steelError = value; OnPropertyChanged(); } }

    /// <summary>Ошибки путей <c>{prefix}.*</c> (сечение балки — section, рамы — columns и beams) — под полями.</summary>
    public void ApplyErrors(IEnumerable<FieldError> errors, string prefix = "section")
    {
        var by = errors.Where(e => e.Path.StartsWith(prefix, StringComparison.Ordinal))
            .GroupBy(e => e.Path).ToDictionary(g => g.Key, g => Join(g.Select(e => e.Message)));
        string? Get(string path) => by.TryGetValue(path, out var m) ? m : null;
        KindError = Get(prefix + ".kind") ?? Get(prefix);
        TagError = Get(prefix + ".tag");
        BError = Get(prefix + ".b");
        HError = Get(prefix + ".h");
        DError = Get(prefix + ".d");
        ConcreteError = Get(prefix + ".concrete");
        RebarError = Get(prefix + ".rebar");
        ProfileError = Get(prefix + ".profile") ?? Get(prefix + ".standard");
        SteelError = Get(prefix + ".steel");
        Error = Join(new[] { KindError, TagError, BError, HError, DError, ConcreteError, RebarError, ProfileError, SteelError }
            .Where(x => x != null)!);
    }
}
