using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CScore.Combinations;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Строка нагрузки мастера рамы: на ригели (этаж, участок, q) или узловая (этаж, ось, Fx, Fz, My).</summary>
public sealed class FrameLoadRowVM : FemWizardLoadRowVM
{
    FrameLoadKind _kind;
    string _storey = "all", _span = "all", _axis = "1";
    double _q, _fx, _fz, _my;

    public FrameLoadRowVM(ObservableCollection<WizardOption<string>> storeys, ObservableCollection<WizardOption<string>> spans,
        ObservableCollection<WizardOption<string>> axes)
    {
        StoreyOptions = storeys;
        SpanOptions = spans;
        AxisOptions = axes;
    }

    /// <summary>Этажи, участки ригелей и оси (общие списки хозяина, меняются на месте).</summary>
    public ObservableCollection<WizardOption<string>> StoreyOptions { get; }
    public ObservableCollection<WizardOption<string>> SpanOptions { get; }
    public ObservableCollection<WizardOption<string>> AxisOptions { get; }

    public FrameLoadKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsDistributed));
            OnPropertyChanged(nameof(IsNode));
            OnPropertyChanged(nameof(KindLabel));
        }
    }

    public bool IsDistributed => _kind == FrameLoadKind.Distributed;
    public bool IsNode => _kind == FrameLoadKind.Node;
    public override string KindLabel => Loc.S(IsDistributed ? "WizardAddBeamLoad" : "WizardAddNodeLoad");

    // null от списка при его замене игнорируется
    public string? Storey { get => _storey; set { if (value != null) Set(ref _storey, value); } }
    public string? Span { get => _span; set { if (value != null) Set(ref _span, value); } }
    public string? Axis { get => _axis; set { if (value != null) Set(ref _axis, value); } }
    public double Q { get => _q; set => Set(ref _q, value); }
    public double Fx { get => _fx; set => Set(ref _fx, value); }
    public double Fz { get => _fz; set => Set(ref _fz, value); }
    public double My { get => _my; set => Set(ref _my, value); }

    public FrameLoadParams ToParams() => new()
    {
        Kind = _kind, Storey = _storey, Span = _span, Axis = _axis, Q = _q, Fx = _fx, Fz = _fz, My = _my,
    };

    public static FrameLoadRowVM Create(FrameLoadParams p, FrameWizardVM owner) =>
        new(owner.StoreyOptions, owner.SpanOptions, owner.AxisOptions)
        {
            _kind = p.Kind, _storey = p.Storey, _span = p.Span, _axis = p.Axis, _q = p.Q, _fx = p.Fx, _fz = p.Fz, _my = p.My,
        };
}

/// <summary>
/// Мастер рамы в окне: пролёты, этажи, консоли ригелей, опоры низа колонн и узлы ригелей, шаг сетки, сечения колонн и
/// ригелей, загружения и живой эскиз. Проверка — ядром (<see cref="FrameWizardValidator"/>) на каждую правку; сечения
/// проекта и классы — службой (<c>sectionCheck</c>) только при смене вида сечения, имён и классов.
/// </summary>
public sealed class FrameWizardVM : ViewModelBase, IFemWizardPageVM
{
    static readonly HashSet<string> SectionCheckTriggers =
        [nameof(FemWizardSectionVM.Kind), nameof(FemWizardSectionVM.ExistingTag), nameof(FemWizardSectionVM.Concrete),
         nameof(FemWizardSectionVM.Rebar), nameof(FemWizardSectionVM.Steel), nameof(FemWizardSectionVM.Profile),
         nameof(FemWizardSectionVM.Subtype)];

    static bool IsSectionPath(string path) =>
        path.StartsWith("columns", StringComparison.Ordinal) || path.StartsWith("beams", StringComparison.Ordinal);

    readonly Func<FrameWizardParams, IEnumerable<FieldError>>? _sectionCheck;
    List<FieldError> _sectionErrors = [];
    bool _sectionDirty = true, _loading;
    bool _hasConsoleLeft, _hasConsoleRight;
    double _consoleLeft = 1, _consoleRight = 1, _meshStepM = 0.5;
    FrameBaseSupport _baseSupport;
    FrameJoints _joints;
    WizardSketch? _sketch;
    IReadOnlyList<FieldError> _errors = [];
    string? _spansError, _storeysError, _consoleLeftError, _consoleRightError, _meshStepError, _jointsError;

    public FrameWizardVM(IReadOnlyList<string> existingSections, ISteelSortament? sortament, Sp20GammaDefaults gammaDefaults,
        Func<FrameWizardParams, IEnumerable<FieldError>>? sectionCheck = null)
    {
        _sectionCheck = sectionCheck;
        Columns = new FemWizardSectionVM(existingSections, sortament);
        Beams = new FemWizardSectionVM(existingSections, sortament);
        foreach (var s in new[] { Columns, Beams })
            s.Edited += name =>
            {
                if (SectionCheckTriggers.Contains(name)) _sectionDirty = true;
                Revalidate();
            };
        LoadCases = new FemWizardLoadCasesVM(gammaDefaults,
            [new("distributed", Loc.S("WizardAddBeamLoad")), new("node", Loc.S("WizardAddNodeLoad"))], NewLoadRow)
        { LoadsHint = Loc.S("WizardFrameLoadsHint") };
        LoadCases.Edited += _ => Revalidate();
        foreach (var rows in new[] { Spans, Storeys })
            rows.CollectionChanged += (_, e) =>
            {
                if (e.NewItems != null) foreach (SpanRowVM s in e.NewItems) s.Edited += OnEdited;
                if (e.OldItems != null) foreach (SpanRowVM s in e.OldItems) s.Edited -= OnEdited;
            };
        AddSpanCommand = new RelayCommand(_ => AddRow(Spans, "WizardSpanN", 6));
        RemoveSpanCommand = new RelayCommand(p => RemoveRow(Spans, p as SpanRowVM), p => p is SpanRowVM && Spans.Count > 1);
        AddStoreyCommand = new RelayCommand(_ => AddRow(Storeys, "WizardStoreyN", 3.3));
        RemoveStoreyCommand = new RelayCommand(p => RemoveRow(Storeys, p as SpanRowVM), p => p is SpanRowVM && Storeys.Count > 1);
    }

    void OnEdited(string _) => Revalidate();

    public event Action? Changed;

    public ObservableCollection<SpanRowVM> Spans { get; } = [];
    public ObservableCollection<SpanRowVM> Storeys { get; } = [];
    /// <summary>Этажи, участки ригелей и оси для нагрузок (меняются на месте).</summary>
    public ObservableCollection<WizardOption<string>> StoreyOptions { get; } = [];
    public ObservableCollection<WizardOption<string>> SpanOptions { get; } = [];
    public ObservableCollection<WizardOption<string>> AxisOptions { get; } = [];
    public FemWizardSectionVM Columns { get; }
    public FemWizardSectionVM Beams { get; }
    public FemWizardLoadCasesVM LoadCases { get; }
    public RelayCommand AddSpanCommand { get; }
    public RelayCommand RemoveSpanCommand { get; }
    public RelayCommand AddStoreyCommand { get; }
    public RelayCommand RemoveStoreyCommand { get; }

    /// <summary>Варианты опор низа колонн и узлов ригелей.</summary>
    public static IReadOnlyList<WizardOption<FrameBaseSupport>> BaseSupports =>
        [new(FrameBaseSupport.Fixed, Loc.S("WizardBaseFixed")), new(FrameBaseSupport.Pinned, Loc.S("WizardBasePinned"))];
    public static IReadOnlyList<WizardOption<FrameJoints>> JointOptions =>
        [new(FrameJoints.Rigid, Loc.S("WizardJointsRigid")), new(FrameJoints.Pinned, Loc.S("WizardJointsPinned"))];

    public bool HasConsoleLeft { get => _hasConsoleLeft; set => SetAndCheck(ref _hasConsoleLeft, value); }
    public double ConsoleLeft { get => _consoleLeft; set => SetAndCheck(ref _consoleLeft, value); }
    public bool HasConsoleRight { get => _hasConsoleRight; set => SetAndCheck(ref _hasConsoleRight, value); }
    public double ConsoleRight { get => _consoleRight; set => SetAndCheck(ref _consoleRight, value); }
    public double MeshStepM { get => _meshStepM; set => SetAndCheck(ref _meshStepM, value); }
    public FrameBaseSupport BaseSupport { get => _baseSupport; set => SetAndCheck(ref _baseSupport, value); }
    public FrameJoints Joints { get => _joints; set => SetAndCheck(ref _joints, value); }

    public WizardSketch? Sketch
    {
        get => _sketch;
        private set
        {
            _sketch = value;
            OnPropertyChanged();
        }
    }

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
    public string? StoreysError { get => _storeysError; private set => SetError(ref _storeysError, value); }
    public string? ConsoleLeftError { get => _consoleLeftError; private set => SetError(ref _consoleLeftError, value); }
    public string? ConsoleRightError { get => _consoleRightError; private set => SetError(ref _consoleRightError, value); }
    public string? MeshStepError { get => _meshStepError; private set => SetError(ref _meshStepError, value); }
    /// <summary>Изменяемость (шарнирные узлы на шарнирных опорах) — под «Узлы ригелей».</summary>
    public string? JointsError { get => _jointsError; private set => SetError(ref _jointsError, value); }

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
        if (name is nameof(HasConsoleLeft) or nameof(HasConsoleRight)) SyncOptions();
        Revalidate();
    }

    /// <summary>Новая нагрузка: на ригели — все этажи, все участки, q = 10 кН/м; узловая — все этажи, ось 1, Fx = 5 кН.</summary>
    FemWizardLoadRowVM NewLoadRow(string kind)
    {
        var row = new FrameLoadRowVM(StoreyOptions, SpanOptions, AxisOptions);
        if (kind == "node")
        {
            row.Kind = FrameLoadKind.Node;
            row.Fx = 5;
        }
        else row.Q = 10;
        return row;
    }

    public FrameWizardParams ToParams() => new()
    {
        Spans = Spans.Select(s => s.Length).ToList(),
        Storeys = Storeys.Select(s => s.Length).ToList(),
        ConsoleLeft = HasConsoleLeft ? ConsoleLeft : null,
        ConsoleRight = HasConsoleRight ? ConsoleRight : null,
        BaseSupport = BaseSupport,
        Joints = Joints,
        Columns = Columns.ToChoice(),
        Beams = Beams.ToChoice(),
        MeshStepM = MeshStepM,
        LoadCases = LoadCases.Cases.Select(c =>
        {
            var lc = c.Header<FrameLoadCaseParams>();
            lc.Loads = c.Loads.OfType<FrameLoadRowVM>().Select(l => l.ToParams()).ToList();
            return lc;
        }).ToList(),
    };

    public void Load(FrameWizardParams p)
    {
        _loading = true;
        try
        {
            Spans.Clear();
            foreach (double s in p.Spans) Spans.Add(new SpanRowVM(s));
            Storeys.Clear();
            foreach (double s in p.Storeys) Storeys.Add(new SpanRowVM(s, "WizardStoreyN"));
            _hasConsoleLeft = p.ConsoleLeft != null;
            _consoleLeft = p.ConsoleLeft ?? 1;
            _hasConsoleRight = p.ConsoleRight != null;
            _consoleRight = p.ConsoleRight ?? 1;
            _meshStepM = p.MeshStepM;
            _baseSupport = p.BaseSupport;
            _joints = p.Joints;
            Renumber();
            SyncOptions();
            Columns.Load(p.Columns);
            Beams.Load(p.Beams);
            LoadCases.Load(p.LoadCases.Select(c => LoadCases.Row(c, c.Loads.Select(l => FrameLoadRowVM.Create(l, this)))).ToList());
            foreach (var n in new[] { nameof(HasConsoleLeft), nameof(ConsoleLeft), nameof(HasConsoleRight), nameof(ConsoleRight),
                         nameof(MeshStepM), nameof(BaseSupport), nameof(Joints) })
                OnPropertyChanged(n);
        }
        finally { _loading = false; }
        _sectionDirty = true;
        Sketch = null;
        Revalidate();
    }

    void AddRow(ObservableCollection<SpanRowVM> rows, string titleKey, double length)
    {
        _loading = true;
        rows.Add(new SpanRowVM(rows.Count > 0 ? rows[^1].Length : length, titleKey));
        Renumber();
        SyncOptions();
        _loading = false;
        Revalidate();
    }

    void RemoveRow(ObservableCollection<SpanRowVM> rows, SpanRowVM? row)
    {
        if (row == null || rows.Count <= 1) return;
        _loading = true;
        rows.Remove(row);
        Renumber();
        SyncOptions();
        _loading = false;
        Revalidate();
    }

    void Renumber()
    {
        for (int i = 0; i < Spans.Count; i++) Spans[i].Index = i + 1;
        for (int i = 0; i < Storeys.Count; i++) Storeys[i].Index = i + 1;
    }

    static string N(int i) => i.ToString(CultureInfo.InvariantCulture);

    void SyncOptions()
    {
        var storeys = new List<WizardOption<string>> { new("all", Loc.S("WizardStoreyAll")) };
        for (int i = 1; i <= Storeys.Count; i++) storeys.Add(new(N(i), string.Format(Loc.S("WizardStoreyN"), i)));
        FemWizardPages.Sync(StoreyOptions, storeys);

        var spans = new List<WizardOption<string>> { new("all", Loc.S("WizardSpanAll")) };
        if (HasConsoleLeft) spans.Add(new("left", Loc.S("WizardSpanLeft")));
        for (int i = 1; i <= Spans.Count; i++) spans.Add(new(N(i), string.Format(Loc.S("WizardSpanN"), i)));
        if (HasConsoleRight) spans.Add(new("right", Loc.S("WizardSpanRight")));
        FemWizardPages.Sync(SpanOptions, spans);

        var axes = new List<WizardOption<string>> { new("all", Loc.S("WizardAxisAll")) };
        if (HasConsoleLeft) axes.Add(new("left", Loc.S("WizardAxisLeft")));
        for (int i = 1; i <= Spans.Count + 1; i++) axes.Add(new(N(i), string.Format(Loc.S("WizardAxisN"), i)));
        if (HasConsoleRight) axes.Add(new("right", Loc.S("WizardAxisRight")));
        FemWizardPages.Sync(AxisOptions, axes);
    }

    void Revalidate()
    {
        if (_loading) return;
        var p = ToParams();
        var errors = FemWizardAuthoring.Localize(FrameWizardValidator.Validate(p));
        bool sectionOk = !errors.Any(e => IsSectionPath(e.Path));
        if (_sectionCheck != null && sectionOk)
        {
            if (_sectionDirty)
            {
                _sectionErrors = _sectionCheck(p).Where(e => IsSectionPath(e.Path)).ToList();
                _sectionDirty = false;
            }
            errors.AddRange(_sectionErrors);
        }
        else if (!sectionOk) _sectionDirty = true;
        Errors = errors;
        ApplyErrors(errors);
        if (!errors.Any(e => !IsSectionPath(e.Path)))
            Sketch = FrameWizardSketch.Build(p, LoadCases.SelectedCaseIndex);
        Changed?.Invoke();
    }

    static readonly Regex IndexedPath = new(@"^(\w+)\[(\d+)\](?:\.(\w+)(?:\[(\d+)\]\.(\w+))?)?$", RegexOptions.Compiled);

    public void ApplyErrors(IReadOnlyList<FieldError> errors)
    {
        var rowErr = new Dictionary<(string, int), List<string>>();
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
                case "spans" or "storeys": Add(rowErr, (m.Groups[1].Value, i), e.Message); break;
                case "loadCases" when m.Groups[4].Success:
                    Add(loadErr, (i, int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)), FieldLabel(m.Groups[5].Value) + ": " + e.Message);
                    break;
                case "loadCases": Add(caseErr, i, FieldLabel(m.Groups[3].Value) + ": " + e.Message); break;
                default: Add(plain, e.Path, e.Message); break;
            }
        }
        string? P(string key) => plain.TryGetValue(key, out var l) ? FemWizardFieldVM.Join(l) : null;
        SpansError = P("spans");
        StoreysError = P("storeys");
        ConsoleLeftError = P("consoleLeft");
        ConsoleRightError = P("consoleRight");
        MeshStepError = P("meshStepM");
        JointsError = P("joints");
        LoadCases.Error = P("loadCases");
        for (int i = 0; i < Spans.Count; i++) Spans[i].Error = rowErr.TryGetValue(("spans", i), out var l) ? FemWizardFieldVM.Join(l) : null;
        for (int i = 0; i < Storeys.Count; i++) Storeys[i].Error = rowErr.TryGetValue(("storeys", i), out var l) ? FemWizardFieldVM.Join(l) : null;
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
        Columns.ApplyErrors(errors, "columns");
        Beams.ApplyErrors(errors, "beams");
    }

    static string FieldLabel(string field) => field switch
    {
        "tag" => Loc.S("WizardCaseTag"),
        "gammaF" => Loc.S("WizardGammaF"),
        "storey" => Loc.S("WizardLoadStorey"),
        "span" => Loc.S("WizardLoadSpan"),
        "axis" => Loc.S("WizardLoadAxis"),
        "q" => Loc.S("WizardLoadQ"),
        "fx" => Loc.S("WizardLoadFx"),
        "fz" => Loc.S("WizardLoadFz"),
        "my" => Loc.S("WizardLoadMy"),
        _ => field,
    };

    public string PathLabel(string path)
    {
        var m = IndexedPath.Match(path);
        if (m.Success)
        {
            int i = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            switch (m.Groups[1].Value)
            {
                case "spans": return string.Format(Loc.S("WizardSpanN"), i + 1);
                case "storeys": return string.Format(Loc.S("WizardStoreyN"), i + 1);
                case "loadCases":
                    string tag = i < LoadCases.Cases.Count ? LoadCases.Cases[i].Tag : (i + 1).ToString(CultureInfo.CurrentCulture);
                    string field = m.Groups[5].Success ? m.Groups[5].Value : m.Groups[3].Value;
                    return $"{Loc.S("WizardLoadCases")} «{tag}», {FieldLabel(field)}";
            }
        }
        return path switch
        {
            "spans" => Loc.S("WizardSpans"),
            "storeys" => Loc.S("WizardStoreys"),
            "consoleLeft" => Loc.S("WizardFrameConsoleLeft"),
            "consoleRight" => Loc.S("WizardFrameConsoleRight"),
            "meshStepM" => Loc.S("WizardMeshStep"),
            "joints" => Loc.S("WizardJoints"),
            "loadCases" => Loc.S("WizardLoadCases"),
            "tag" => Loc.S("WizardSchemaTag"),
            _ when path.StartsWith("columns", StringComparison.Ordinal) => Loc.S("WizardColumnsSection"),
            _ when path.StartsWith("beams", StringComparison.Ordinal) => Loc.S("WizardBeamsSection"),
            _ => path,
        };
    }
}
