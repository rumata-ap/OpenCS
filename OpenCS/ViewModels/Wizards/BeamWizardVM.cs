using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CScore.Combinations;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;
using static CScore.Fem.Wizards.BeamSupportPresets;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Пресет опоры в окне: шарнирно-неподвижная, шарнирно-подвижная, защемление или своя маска.</summary>
public enum SupportPreset { PinnedFixed, PinnedSliding, Fixed, Custom }

/// <summary>Строка длины (пролёт, этаж): длина, м; подпись — по ключу строки с номером.</summary>
public sealed class SpanRowVM : FemWizardFieldVM
{
    double _length;
    int _index;

    readonly string _titleKey;

    public SpanRowVM(double length, string titleKey = "WizardSpanN")
    {
        _length = length;
        _titleKey = titleKey;
    }

    /// <summary>Номер пролёта с 1.</summary>
    public int Index
    {
        get => _index;
        set
        {
            if (_index == value) return;
            _index = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
        }
    }

    public string Title => string.Format(Loc.S(_titleKey), _index);
    public double Length { get => _length; set => Set(ref _length, value); }
}

/// <summary>Строка опоры: закрепления X Y Z UX UY UZ и пресет; смена пресета ставит флажки, флажков — совпавший пресет.</summary>
public sealed class SupportRowVM : FemWizardFieldVM
{
    int _mask, _index;
    bool _spatial;

    public SupportRowVM(int mask) => _mask = mask;

    /// <summary>Варианты пресета.</summary>
    public static IReadOnlyList<WizardOption<SupportPreset>> Presets =>
    [
        new(SupportPreset.PinnedFixed, Loc.S("WizardPresetPinnedFixed")),
        new(SupportPreset.PinnedSliding, Loc.S("WizardPresetPinnedSliding")),
        new(SupportPreset.Fixed, Loc.S("WizardPresetFixed")),
        new(SupportPreset.Custom, Loc.S("WizardPresetCustom")),
    ];

    /// <summary>Номер опоры с 1.</summary>
    public int Index
    {
        get => _index;
        set
        {
            if (_index == value) return;
            _index = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
        }
    }

    public string Title => string.Format(Loc.S("WizardSupportN"), _index);

    /// <summary>Пространственный режим: в плоском закрепления Y, UX, UZ скрыты и при сравнении с пресетами не учитываются.</summary>
    public bool Spatial
    {
        get => _spatial;
        set
        {
            if (_spatial == value) return;
            _spatial = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Preset));
        }
    }

    /// <summary>Маска закреплений (биты X Y Z UX UY UZ).</summary>
    public int Mask
    {
        get => _mask;
        set
        {
            if (!Set(ref _mask, value)) return;
            foreach (var n in new[] { nameof(Tx), nameof(Ty), nameof(Tz), nameof(Rx), nameof(Ry), nameof(Rz), nameof(Preset) })
                OnPropertyChanged(n);
        }
    }

    bool Get(int bit) => (_mask & bit) != 0;
    void Put(int bit, bool on) => Mask = on ? _mask | bit : _mask & ~bit;

    public bool Tx { get => Get(BeamSupportPresets.Tx); set => Put(BeamSupportPresets.Tx, value); }
    public bool Ty { get => Get(BeamSupportPresets.Ty); set => Put(BeamSupportPresets.Ty, value); }
    public bool Tz { get => Get(BeamSupportPresets.Tz); set => Put(BeamSupportPresets.Tz, value); }
    public bool Rx { get => Get(BeamSupportPresets.Rx); set => Put(BeamSupportPresets.Rx, value); }
    public bool Ry { get => Get(BeamSupportPresets.Ry); set => Put(BeamSupportPresets.Ry, value); }
    public bool Rz { get => Get(BeamSupportPresets.Rz); set => Put(BeamSupportPresets.Rz, value); }

    public SupportPreset Preset
    {
        get
        {
            int Eff(int m) => _spatial ? m : m | PlaneLock;
            if (Eff(_mask) == Eff(PinnedFixed)) return SupportPreset.PinnedFixed;
            if (Eff(_mask) == Eff(PinnedSliding)) return SupportPreset.PinnedSliding;
            if (Eff(_mask) == Eff(Fixed)) return SupportPreset.Fixed;
            return SupportPreset.Custom;
        }
        set
        {
            switch (value)
            {
                case SupportPreset.PinnedFixed: Mask = PinnedFixed; break;
                case SupportPreset.PinnedSliding: Mask = PinnedSliding; break;
                case SupportPreset.Fixed: Mask = Fixed; break;
            }
            OnPropertyChanged();
        }
    }
}

/// <summary>
/// Мастер балки в окне: пролёты, консоли, режим, опоры, поворот сечения, шаг сетки, сечение, загружения и живой эскиз.
/// Любая правка — проверка ядром (<see cref="BeamWizardValidator"/>, быстро и без БД) и ошибки под полями; без ошибок
/// геометрии и нагрузок — новый эскиз, иначе остаётся последний верный. Существование сечения и классов проверяет
/// <c>sectionCheck</c> (служба) — только при смене вида сечения, имён и классов.
/// </summary>
public sealed class BeamWizardVM : ViewModelBase, IFemWizardPageVM
{
    static readonly HashSet<string> SectionCheckTriggers =
        [nameof(FemWizardSectionVM.Kind), nameof(FemWizardSectionVM.ExistingTag), nameof(FemWizardSectionVM.Concrete),
         nameof(FemWizardSectionVM.Rebar), nameof(FemWizardSectionVM.Steel), nameof(FemWizardSectionVM.Profile),
         nameof(FemWizardSectionVM.Subtype)];

    readonly Func<BeamWizardParams, IEnumerable<FieldError>>? _sectionCheck;
    List<FieldError> _sectionErrors = [];
    bool _sectionDirty = true, _loading;
    bool _hasConsoleLeft, _hasConsoleRight, _spatial;
    double _consoleLeft = 1, _consoleRight = 1, _rotationDeg, _meshStepM = 0.5;
    SketchView _view = SketchView.XZ;
    WizardSketch? _sketch;
    IReadOnlyList<FieldError> _errors = [];
    string? _spansError, _consoleLeftError, _consoleRightError, _meshStepError, _rotationError, _supportsError;

    public BeamWizardVM(IReadOnlyList<string> existingSections, ISteelSortament? sortament, Sp20GammaDefaults gammaDefaults,
        Func<BeamWizardParams, IEnumerable<FieldError>>? sectionCheck = null)
    {
        _sectionCheck = sectionCheck;
        Section = new FemWizardSectionVM(existingSections, sortament);
        Section.Edited += name =>
        {
            if (SectionCheckTriggers.Contains(name)) _sectionDirty = true;
            Revalidate();
        };
        LoadCases = new FemWizardLoadCasesVM(gammaDefaults,
            [new("distributed", Loc.S("WizardAddDistributed")), new("point", Loc.S("WizardAddPoint"))], NewLoadRow, () => _spatial)
        { LoadsHint = Loc.S("WizardLoadsHint") };
        LoadCases.Edited += _ => Revalidate();
        Spans.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (SpanRowVM s in e.NewItems) s.Edited += OnEdited;
            if (e.OldItems != null) foreach (SpanRowVM s in e.OldItems) s.Edited -= OnEdited;
        };
        Supports.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (SupportRowVM s in e.NewItems) s.Edited += OnEdited;
            if (e.OldItems != null) foreach (SupportRowVM s in e.OldItems) s.Edited -= OnEdited;
        };
        AddSpanCommand = new RelayCommand(_ => AddSpan());
        RemoveSpanCommand = new RelayCommand(p => RemoveSpan(p as SpanRowVM), p => CanRemoveSpan(p as SpanRowVM));
    }

    void OnEdited(string _) => Revalidate();

    /// <summary>Параметры поменялись (после проверки).</summary>
    public event Action? Changed;

    public ObservableCollection<SpanRowVM> Spans { get; } = [];
    public ObservableCollection<SupportRowVM> Supports { get; } = [];
    /// <summary>Участки для нагрузок (меняются на месте при смене пролётов и консолей).</summary>
    public ObservableCollection<WizardOption<string>> SpanOptions { get; } = [];
    public FemWizardSectionVM Section { get; }
    public FemWizardLoadCasesVM LoadCases { get; }

    /// <summary>Новая нагрузка балки: распределённая — по всем участкам 10 кН/м; сосредоточенная — в первом пролёте
    /// (участок «все» для неё недопустим), Fz = 10 кН.</summary>
    FemWizardLoadRowVM NewLoadRow(string kind)
    {
        bool point = kind == "point";
        var row = new BeamLoadRowVM(SpanOptions) { Spatial = _spatial };
        row.Kind = point ? BeamLoadKind.Point : BeamLoadKind.Distributed;
        row.Span = point
            ? SpanOptions.Select(o => o.Value).FirstOrDefault(v => v is not ("all" or "left" or "right"))
              ?? SpanOptions.Select(o => o.Value).FirstOrDefault(v => v != "all") ?? "1"
            : "all";
        if (point) row.Fz = 10; else row.Q1 = 10;
        return row;
    }
    public RelayCommand AddSpanCommand { get; }
    public RelayCommand RemoveSpanCommand { get; }

    public bool HasConsoleLeft { get => _hasConsoleLeft; set => SetAndCheck(ref _hasConsoleLeft, value); }
    public double ConsoleLeft { get => _consoleLeft; set => SetAndCheck(ref _consoleLeft, value); }
    public bool HasConsoleRight { get => _hasConsoleRight; set => SetAndCheck(ref _hasConsoleRight, value); }
    public double ConsoleRight { get => _consoleRight; set => SetAndCheck(ref _consoleRight, value); }
    public double RotationDeg { get => _rotationDeg; set => SetAndCheck(ref _rotationDeg, value); }
    public double MeshStepM { get => _meshStepM; set => SetAndCheck(ref _meshStepM, value); }

    /// <summary>Пространственная схема: нагрузки и закрепления по Y, кручение, вид XY.</summary>
    public bool Spatial
    {
        get => _spatial;
        set
        {
            if (_spatial == value) return;
            _spatial = value;
            OnPropertyChanged();
            foreach (var s in Supports) s.Spatial = value;
            LoadCases.SetSpatial(value);
            if (!value && _view == SketchView.XY)
            {
                _view = SketchView.XZ;
                OnPropertyChanged(nameof(SketchView));
                OnPropertyChanged(nameof(ViewXZ));
                OnPropertyChanged(nameof(ViewXY));
            }
            Revalidate();
        }
    }

    /// <summary>Плоскость эскиза; XY — только в пространственном режиме.</summary>
    public SketchView SketchView
    {
        get => _view;
        set
        {
            if (value == SketchView.XY && !_spatial) value = SketchView.XZ;
            if (_view == value)
            {
                OnPropertyChanged();
                return;
            }
            _view = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ViewXZ));
            OnPropertyChanged(nameof(ViewXY));
            Revalidate();
        }
    }

    public bool ViewXZ { get => _view == SketchView.XZ; set { if (value) SketchView = SketchView.XZ; } }
    public bool ViewXY { get => _view == SketchView.XY; set { if (value) SketchView = SketchView.XY; } }

    /// <summary>Последний верный эскиз.</summary>
    public WizardSketch? Sketch
    {
        get => _sketch;
        private set
        {
            _sketch = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Ошибки текущих параметров (с подставленными текстами).</summary>
    public IReadOnlyList<FieldError> Errors
    {
        get => _errors;
        private set
        {
            _errors = value;
            OnPropertyChanged();
        }
    }

    public string? SpansError { get => _spansError; private set => SetError(ref _spansError, value); }
    public string? ConsoleLeftError { get => _consoleLeftError; private set => SetError(ref _consoleLeftError, value); }
    public string? ConsoleRightError { get => _consoleRightError; private set => SetError(ref _consoleRightError, value); }
    public string? MeshStepError { get => _meshStepError; private set => SetError(ref _meshStepError, value); }
    public string? RotationError { get => _rotationError; private set => SetError(ref _rotationError, value); }
    /// <summary>Изменяемость схемы — над таблицей опор.</summary>
    public string? SupportsError { get => _supportsError; private set => SetError(ref _supportsError, value); }

    void SetError(ref string? field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        OnPropertyChanged(name);
    }

    void SetAndCheck<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
        if (name is nameof(HasConsoleLeft) or nameof(HasConsoleRight)) SyncSpanOptions();
        Revalidate();
    }

    public BeamWizardParams ToParams() => new()
    {
        Spans = Spans.Select(s => s.Length).ToList(),
        ConsoleLeft = HasConsoleLeft ? ConsoleLeft : null,
        ConsoleRight = HasConsoleRight ? ConsoleRight : null,
        Spatial = Spatial,
        Supports = Supports.Select(s => s.Mask).ToList(),
        RotationDeg = RotationDeg,
        MeshStepM = MeshStepM,
        Section = Section.ToChoice(),
        LoadCases = LoadCases.Cases.Select(c =>
        {
            var lc = c.Header<BeamLoadCaseParams>();
            lc.Loads = c.Loads.OfType<BeamLoadRowVM>().Select(l => l.ToParams()).ToList();
            return lc;
        }).ToList(),
    };

    /// <summary>Заполняет окно параметрами (недостающие маски опор — по умолчанию).</summary>
    public void Load(BeamWizardParams p)
    {
        _loading = true;
        try
        {
            Spans.Clear();
            foreach (double s in p.Spans) Spans.Add(new SpanRowVM(s));
            _hasConsoleLeft = p.ConsoleLeft != null;
            _consoleLeft = p.ConsoleLeft ?? 1;
            _hasConsoleRight = p.ConsoleRight != null;
            _consoleRight = p.ConsoleRight ?? 1;
            _spatial = p.Spatial;
            _rotationDeg = p.RotationDeg;
            _meshStepM = p.MeshStepM;
            _view = SketchView.XZ;
            Supports.Clear();
            for (int i = 0; i < p.Spans.Count + 1; i++)
                Supports.Add(new SupportRowVM(i < p.Supports.Count ? p.Supports[i] : BeamSupportPresets.Default(i)) { Spatial = _spatial });
            Renumber();
            SyncSpanOptions();
            Section.Load(p.Section);
            LoadCases.Load(p.LoadCases.Select(c =>
                LoadCases.Row(c, c.Loads.Select(l => BeamLoadRowVM.Create(l, SpanOptions, _spatial)))).ToList());
            foreach (var n in new[] { nameof(HasConsoleLeft), nameof(ConsoleLeft), nameof(HasConsoleRight), nameof(ConsoleRight),
                         nameof(Spatial), nameof(RotationDeg), nameof(MeshStepM), nameof(SketchView), nameof(ViewXZ), nameof(ViewXY) })
                OnPropertyChanged(n);
        }
        finally { _loading = false; }
        _sectionDirty = true;
        Sketch = null;
        Revalidate();
    }

    void AddSpan()
    {
        _loading = true;
        Spans.Add(new SpanRowVM(Spans.Count > 0 ? Spans[^1].Length : 6));
        Supports.Add(new SupportRowVM(BeamSupportPresets.Default(Supports.Count)) { Spatial = _spatial });
        Renumber();
        SyncSpanOptions();
        _loading = false;
        Revalidate();
    }

    bool CanRemoveSpan(SpanRowVM? row) => row != null && (Spans.Count > 1 || HasConsoleLeft || HasConsoleRight);

    void RemoveSpan(SpanRowVM? row)
    {
        if (!CanRemoveSpan(row)) return;
        _loading = true;
        int i = Spans.IndexOf(row!);
        Spans.RemoveAt(i);
        // уходит опора справа от пролёта (у последнего пролёта — крайняя правая)
        Supports.RemoveAt(Math.Min(i + 1, Supports.Count - 1));
        Renumber();
        SyncSpanOptions();
        _loading = false;
        Revalidate();
    }

    void Renumber()
    {
        for (int i = 0; i < Spans.Count; i++) Spans[i].Index = i + 1;
        for (int i = 0; i < Supports.Count; i++) Supports[i].Index = i + 1;
    }

    /// <summary>Список участков нагрузок — на месте: строки с выбранным участком не теряют значение.</summary>
    void SyncSpanOptions()
    {
        var want = new List<WizardOption<string>> { new("all", Loc.S("WizardSpanAll")) };
        if (HasConsoleLeft) want.Add(new("left", Loc.S("WizardSpanLeft")));
        for (int i = 1; i <= Spans.Count; i++)
            want.Add(new(i.ToString(CultureInfo.InvariantCulture), string.Format(Loc.S("WizardSpanN"), i)));
        if (HasConsoleRight) want.Add(new("right", Loc.S("WizardSpanRight")));
        for (int i = SpanOptions.Count - 1; i >= 0; i--)
            if (!want.Contains(SpanOptions[i])) SpanOptions.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
            if (i >= SpanOptions.Count || SpanOptions[i] != want[i]) SpanOptions.Insert(i, want[i]);
    }

    void Revalidate()
    {
        if (_loading) return;
        var p = ToParams();
        var errors = FemWizardAuthoring.Localize(BeamWizardValidator.Validate(p));
        bool sectionOk = !errors.Any(e => e.Path.StartsWith("section", StringComparison.Ordinal));
        if (_sectionCheck != null && sectionOk)
        {
            if (_sectionDirty)
            {
                _sectionErrors = _sectionCheck(p).Where(e => e.Path.StartsWith("section", StringComparison.Ordinal)).ToList();
                _sectionDirty = false;
            }
            errors.AddRange(_sectionErrors);
        }
        else if (!sectionOk) _sectionDirty = true;
        Errors = errors;
        ApplyErrors(errors);
        if (!errors.Any(e => !e.Path.StartsWith("section", StringComparison.Ordinal)))
            Sketch = BeamWizardSketch.Build(p, LoadCases.SelectedCaseIndex, _view);
        Changed?.Invoke();
    }

    static readonly Regex IndexedPath = new(@"^(\w+)\[(\d+)\](?:\.(\w+)(?:\[(\d+)\]\.(\w+))?)?$", RegexOptions.Compiled);

    /// <summary>Раскладывает ошибки по полям и строкам (пути — как в JSON-параметрах).</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors)
    {
        var spanErr = new Dictionary<int, List<string>>();
        var supportErr = new Dictionary<int, List<string>>();
        var caseErr = new Dictionary<int, List<string>>();
        var loadErr = new Dictionary<(int, int), List<string>>();
        var plain = new Dictionary<string, List<string>>();
        static void Add<TK>(Dictionary<TK, List<string>> d, TK k, string m) where TK : notnull
        {
            if (!d.TryGetValue(k, out var l)) d[k] = l = [];
            l.Add(m);
        }
        foreach (var e in errors)
        {
            var m = IndexedPath.Match(e.Path);
            if (!m.Success)
            {
                Add(plain, e.Path, e.Message);
                continue;
            }
            int i = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            switch (m.Groups[1].Value)
            {
                case "spans": Add(spanErr, i, e.Message); break;
                case "supports": Add(supportErr, i, e.Message); break;
                case "loadCases" when m.Groups[4].Success:
                    Add(loadErr, (i, int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)), FieldLabel(m.Groups[5].Value) + ": " + e.Message);
                    break;
                case "loadCases": Add(caseErr, i, FieldLabel(m.Groups[3].Value) + ": " + e.Message); break;
                default: Add(plain, e.Path, e.Message); break;
            }
        }
        string? P(string key) => plain.TryGetValue(key, out var l) ? FemWizardFieldVM.Join(l) : null;
        SpansError = P("spans");
        ConsoleLeftError = P("consoleLeft");
        ConsoleRightError = P("consoleRight");
        MeshStepError = P("meshStepM");
        RotationError = P("rotationDeg");
        SupportsError = P("supports");
        LoadCases.Error = P("loadCases");
        for (int i = 0; i < Spans.Count; i++) Spans[i].Error = spanErr.TryGetValue(i, out var l) ? FemWizardFieldVM.Join(l) : null;
        for (int i = 0; i < Supports.Count; i++) Supports[i].Error = supportErr.TryGetValue(i, out var l) ? FemWizardFieldVM.Join(l) : null;
        for (int i = 0; i < LoadCases.Cases.Count; i++)
        {
            var c = LoadCases.Cases[i];
            c.Error = caseErr.TryGetValue(i, out var l) ? FemWizardFieldVM.Join(l) : null;
            bool any = false;
            for (int j = 0; j < c.Loads.Count; j++)
            {
                c.Loads[j].Error = loadErr.TryGetValue((i, j), out var ll) ? FemWizardFieldVM.Join(ll) : null;
                any |= c.Loads[j].HasError;
            }
            c.HasLoadErrors = any;
        }
        Section.ApplyErrors(errors);
    }

    static string FieldLabel(string field) => field switch
    {
        "tag" => Loc.S("WizardCaseTag"),
        "gammaF" => Loc.S("WizardGammaF"),
        "span" => Loc.S("WizardLoadSpan"),
        "q1" => Loc.S("WizardLoadQ1"),
        "q2" => Loc.S("WizardLoadQ2"),
        "from" => Loc.S("WizardLoadFrom"),
        "to" => Loc.S("WizardLoadTo"),
        "x" => Loc.S("WizardLoadX"),
        "fx" => Loc.S("WizardLoadFx"),
        "fy" => Loc.S("WizardLoadFy"),
        "fz" => Loc.S("WizardLoadFz"),
        "mx" => Loc.S("WizardLoadMx"),
        "my" => Loc.S("WizardLoadMy"),
        "mz" => Loc.S("WizardLoadMz"),
        _ => field,
    };

    /// <summary>Подпись поля по пути ошибки — для подсказки у кнопки «Создать».</summary>
    public string PathLabel(string path)
    {
        var m = IndexedPath.Match(path);
        if (m.Success)
        {
            int i = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            switch (m.Groups[1].Value)
            {
                case "spans": return string.Format(Loc.S("WizardSpanN"), i + 1);
                case "supports": return string.Format(Loc.S("WizardSupportN"), i + 1);
                case "loadCases":
                    string tag = i < LoadCases.Cases.Count ? LoadCases.Cases[i].Tag : (i + 1).ToString(CultureInfo.CurrentCulture);
                    string field = m.Groups[5].Success ? m.Groups[5].Value : m.Groups[3].Value;
                    return $"{Loc.S("WizardLoadCases")} «{tag}», {FieldLabel(field)}";
            }
        }
        return path switch
        {
            "spans" => Loc.S("WizardSpans"),
            "consoleLeft" => Loc.S("WizardConsoleLeft"),
            "consoleRight" => Loc.S("WizardConsoleRight"),
            "meshStepM" => Loc.S("WizardMeshStep"),
            "rotationDeg" => Loc.S("WizardRotation"),
            "supports" => Loc.S("WizardSupports"),
            "loadCases" => Loc.S("WizardLoadCases"),
            "tag" => Loc.S("WizardSchemaTag"),
            _ when path.StartsWith("section", StringComparison.Ordinal) => Loc.S("WizardSection"),
            _ => path,
        };
    }
}
