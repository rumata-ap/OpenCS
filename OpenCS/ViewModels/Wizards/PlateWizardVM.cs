using System.Globalization;
using CScore.Combinations;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Строка нагрузки плиты: равномерная q по всей плите или сила F в точке (x; y).</summary>
public sealed class PlateLoadRowVM : FemWizardLoadRowVM
{
    PlateLoadKind _kind;
    double _q, _x, _y, _f;

    public PlateLoadKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsUniform));
            OnPropertyChanged(nameof(IsPoint));
            OnPropertyChanged(nameof(KindLabel));
        }
    }

    public bool IsUniform => _kind == PlateLoadKind.Uniform;
    public bool IsPoint => _kind == PlateLoadKind.Point;
    public override string KindLabel => Loc.S(IsUniform ? "WizardAddPlateUniform" : "WizardAddPlatePoint");

    public double Q { get => _q; set => Set(ref _q, value); }
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double F { get => _f; set => Set(ref _f, value); }

    public PlateLoadParams ToParams() => new() { Kind = _kind, Q = _q, X = _x, Y = _y, F = _f };

    public static PlateLoadRowVM Create(PlateLoadParams p) => new() { _kind = p.Kind, _q = p.Q, _x = p.X, _y = p.Y, _f = p.F };
}

/// <summary>
/// Мастер плиты в окне: размеры и шаг сетки, сечение пластины (проекта или толщина + бетон + арматура), опирание кромок
/// (по одной и все сразу), сетка колонн, загружения и живой эскиз плана. Проверка — ядром
/// (<see cref="PlateWizardValidator"/>) на каждую правку; сечение пластины проекта и классы — службой
/// (<c>plateCheck</c>) только при смене вида, имени и классов.
/// </summary>
public sealed class PlateWizardVM : ViewModelBase, IFemWizardPageVM
{
    static readonly HashSet<string> PlateCheckTriggers =
        [nameof(PlateKind), nameof(PlateTag), nameof(Concrete), nameof(Rebar)];

    static bool IsPlatePath(string path) => path.StartsWith("plate.", StringComparison.Ordinal);

    readonly Func<PlateWizardParams, IEnumerable<FieldError>>? _plateCheck;
    List<FieldError> _plateErrors = [];
    bool _plateDirty = true, _loading, _showNodeLabels = true, _hasColumns;
    double _a = 6, _b = 6, _meshStepM = 0.25, _h = 0.2, _stepX = 6, _stepY = 6, _x0, _y0;
    int _countX = 2, _countY = 2;
    string? _plateTag;
    string _concrete = "B25", _rebar = "A500";
    FemWizardPlateKind _plateKind = FemWizardPlateKind.New;
    PlateEdgeSupport _bottom = PlateEdgeSupport.Pinned, _right = PlateEdgeSupport.Pinned, _top = PlateEdgeSupport.Pinned,
        _left = PlateEdgeSupport.Pinned;
    PlateColumnSupport _columnSupport;
    WizardSketch? _sketch;
    IReadOnlyList<FieldError> _errors = [];
    string? _aError, _bError, _meshStepError, _plateTagError, _hError, _concreteError, _rebarError, _edgesError,
        _columnsError;

    public PlateWizardVM(IReadOnlyList<string> existingPlateSections, Sp20GammaDefaults gammaDefaults,
        Func<PlateWizardParams, IEnumerable<FieldError>>? plateCheck = null)
    {
        _plateCheck = plateCheck;
        ExistingPlateTags = existingPlateSections;
        LoadCases = new FemWizardLoadCasesVM(gammaDefaults,
            [new("uniform", Loc.S("WizardAddPlateUniform")), new("point", Loc.S("WizardAddPlatePoint"))], NewLoadRow)
        { LoadsHint = Loc.S("WizardPlateLoadsHint") };
        LoadCases.Edited += _ => Revalidate();
    }

    public event Action? Changed;

    public FemWizardLoadCasesVM LoadCases { get; }
    /// <summary>Имена сечений пластин проекта.</summary>
    public IReadOnlyList<string> ExistingPlateTags { get; }
    public static IReadOnlyList<string> ConcreteClasses { get; } =
        ["B7,5", "B10", "B12,5", "B15", "B20", "B25", "B30", "B35", "B40", "B45", "B50", "B55", "B60"];
    public static IReadOnlyList<string> RebarClasses { get; } = ["A240", "A400", "A500", "A600", "B500"];

    public static IReadOnlyList<WizardOption<FemWizardPlateKind>> PlateKinds =>
        [new(FemWizardPlateKind.New, Loc.S("WizardPlateKindNew")), new(FemWizardPlateKind.Existing, Loc.S("WizardPlateKindExisting"))];
    public static IReadOnlyList<WizardOption<PlateEdgeSupport>> EdgeOptions =>
    [
        new(PlateEdgeSupport.Free, Loc.S("WizardPlateEdgeFree")), new(PlateEdgeSupport.Pinned, Loc.S("WizardPlateEdgePinned")),
        new(PlateEdgeSupport.Fixed, Loc.S("WizardPlateEdgeFixed")),
    ];
    public static IReadOnlyList<WizardOption<PlateColumnSupport>> ColumnSupportOptions =>
        [new(PlateColumnSupport.Pinned, Loc.S("WizardPlateColumnPinned")), new(PlateColumnSupport.Fixed, Loc.S("WizardPlateColumnFixed"))];

    public double A { get => _a; set => SetAndCheck(ref _a, value); }
    public double B { get => _b; set => SetAndCheck(ref _b, value); }
    public double MeshStepM { get => _meshStepM; set => SetAndCheck(ref _meshStepM, value); }

    public FemWizardPlateKind PlateKind
    {
        get => _plateKind;
        set
        {
            if (!SetAndCheck(ref _plateKind, value)) return;
            OnPropertyChanged(nameof(IsNewPlate));
            OnPropertyChanged(nameof(IsExistingPlate));
        }
    }
    public bool IsNewPlate => _plateKind == FemWizardPlateKind.New;
    public bool IsExistingPlate => _plateKind == FemWizardPlateKind.Existing;
    public string? PlateTag { get => _plateTag; set => SetAndCheck(ref _plateTag, value); }
    public double H { get => _h; set => SetAndCheck(ref _h, value); }
    public string Concrete { get => _concrete; set => SetAndCheck(ref _concrete, value ?? ""); }
    public string Rebar { get => _rebar; set => SetAndCheck(ref _rebar, value ?? ""); }

    public PlateEdgeSupport Bottom { get => _bottom; set => SetEdge(ref _bottom, value); }
    public PlateEdgeSupport Right { get => _right; set => SetEdge(ref _right, value); }
    public PlateEdgeSupport Top { get => _top; set => SetEdge(ref _top, value); }
    public PlateEdgeSupport Left { get => _left; set => SetEdge(ref _left, value); }

    /// <summary>Все кромки сразу: значение, если у всех одно, иначе null; выбор ставит его всем четырём.</summary>
    public PlateEdgeSupport? AllEdges
    {
        get => _bottom == _right && _right == _top && _top == _left ? _bottom : null;
        set
        {
            if (value is not { } v || AllEdges == v) return;
            (_bottom, _right, _top, _left) = (v, v, v, v);
            foreach (var n in new[] { nameof(Bottom), nameof(Right), nameof(Top), nameof(Left), nameof(AllEdges) }) OnPropertyChanged(n);
            Revalidate();
        }
    }

    public bool HasColumns { get => _hasColumns; set => SetAndCheck(ref _hasColumns, value); }
    public int CountX { get => _countX; set => SetAndCheck(ref _countX, value); }
    public int CountY { get => _countY; set => SetAndCheck(ref _countY, value); }
    public double StepX { get => _stepX; set => SetAndCheck(ref _stepX, value); }
    public double StepY { get => _stepY; set => SetAndCheck(ref _stepY, value); }
    public double X0 { get => _x0; set => SetAndCheck(ref _x0, value); }
    public double Y0 { get => _y0; set => SetAndCheck(ref _y0, value); }
    public PlateColumnSupport ColumnSupport { get => _columnSupport; set => SetAndCheck(ref _columnSupport, value); }

    /// <summary>Эскиз: номера узлов (не сохраняется).</summary>
    public bool ShowNodeLabels { get => _showNodeLabels; set => Set(ref _showNodeLabels, value); }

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

    public string? AError { get => _aError; private set => Set(ref _aError, value); }
    public string? BError { get => _bError; private set => Set(ref _bError, value); }
    public string? MeshStepError { get => _meshStepError; private set => Set(ref _meshStepError, value); }
    public string? PlateTagError { get => _plateTagError; private set => Set(ref _plateTagError, value); }
    public string? HError { get => _hError; private set => Set(ref _hError, value); }
    public string? ConcreteError { get => _concreteError; private set => Set(ref _concreteError, value); }
    public string? RebarError { get => _rebarError; private set => Set(ref _rebarError, value); }
    public string? EdgesError { get => _edgesError; private set => Set(ref _edgesError, value); }
    public string? ColumnsError { get => _columnsError; private set => Set(ref _columnsError, value); }

    bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    bool SetAndCheck<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!Set(ref field, value, name)) return false;
        if (name != null && PlateCheckTriggers.Contains(name)) _plateDirty = true;
        Revalidate();
        return true;
    }

    void SetEdge(ref PlateEdgeSupport field, PlateEdgeSupport value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!Set(ref field, value, name)) return;
        OnPropertyChanged(nameof(AllEdges));
        Revalidate();
    }

    /// <summary>Новая нагрузка: равномерная 5 кПа; сила 10 кН в центре плиты.</summary>
    FemWizardLoadRowVM NewLoadRow(string kind) => kind == "point"
        ? new PlateLoadRowVM { Kind = PlateLoadKind.Point, X = _a / 2, Y = _b / 2, F = 10 }
        : new PlateLoadRowVM { Q = 5 };

    public PlateWizardParams ToParams() => new()
    {
        MeshStepM = _meshStepM,
        Contour = new()
        {
            Hull = [[0, 0], [_a, 0], [_a, _b], [0, _b]],
            Preset = new() { Kind = PlateContourPresetKind.Rect, A = _a, B = _b },
        },
        Plate = new() { Kind = _plateKind, Tag = _plateTag, H = _h, Concrete = _concrete, Rebar = _rebar },
        Sides = PlateContourPresets.RectSides(_a, _b, _bottom, _right, _top, _left),
        Columns = _hasColumns
            ? new() { CountX = _countX, CountY = _countY, StepX = _stepX, StepY = _stepY, X0 = _x0, Y0 = _y0, Support = _columnSupport }
            : null,
        LoadCases = LoadCases.Cases.Select(c =>
        {
            var lc = c.Header<PlateLoadCaseParams>();
            lc.Loads = c.Loads.OfType<PlateLoadRowVM>().Select(l => l.ToParams()).ToList();
            return lc;
        }).ToList(),
    };

    public void Load(PlateWizardParams p)
    {
        _loading = true;
        try
        {
            var (a, b) = PlateWizard.Size(p);
            (_a, _b, _meshStepM) = (a, b, p.MeshStepM);
            (_plateKind, _plateTag, _h, _concrete, _rebar) = (p.Plate.Kind, p.Plate.Tag, p.Plate.H, p.Plate.Concrete, p.Plate.Rebar);
            var edges = PlateWizard.RectSupports(p);
            (_bottom, _right, _top, _left) = (edges[0], edges[1], edges[2], edges[3]);
            _hasColumns = p.Columns != null;
            var c = p.Columns ?? new PlateColumnsParams { StepX = a, StepY = b };
            (_countX, _countY, _stepX, _stepY, _x0, _y0, _columnSupport) = (c.CountX, c.CountY, c.StepX, c.StepY, c.X0, c.Y0, c.Support);
            LoadCases.Load(p.LoadCases.Select(lc => LoadCases.Row(lc, lc.Loads.Select(PlateLoadRowVM.Create))).ToList());
            foreach (var n in new[] { nameof(A), nameof(B), nameof(MeshStepM), nameof(PlateKind), nameof(IsNewPlate),
                         nameof(IsExistingPlate), nameof(PlateTag), nameof(H), nameof(Concrete), nameof(Rebar), nameof(Bottom),
                         nameof(Right), nameof(Top), nameof(Left), nameof(AllEdges), nameof(HasColumns), nameof(CountX),
                         nameof(CountY), nameof(StepX), nameof(StepY), nameof(X0), nameof(Y0), nameof(ColumnSupport) })
                OnPropertyChanged(n);
        }
        finally { _loading = false; }
        _plateDirty = true;
        Sketch = null;
        Revalidate();
    }

    void Revalidate()
    {
        if (_loading) return;
        var p = ToParams();
        var errors = FemWizardAuthoring.Localize(PlateWizardValidator.Validate(p));
        bool plateOk = !errors.Any(e => IsPlatePath(e.Path));
        if (_plateCheck != null && plateOk)
        {
            if (_plateDirty)
            {
                _plateErrors = _plateCheck(p).Where(e => IsPlatePath(e.Path)).ToList();
                _plateDirty = false;
            }
            errors.AddRange(_plateErrors);
        }
        else if (!plateOk) _plateDirty = true;
        Errors = errors;
        ApplyErrors(errors);
        if (!errors.Any(e => !IsPlatePath(e.Path)))
            Sketch = PlateWizardSketch.Build(p, LoadCases.SelectedCaseIndex);
        Changed?.Invoke();
    }

    static readonly System.Text.RegularExpressions.Regex IndexedPath =
        new(@"^loadCases\[(\d+)\](?:\.(\w+)(?:\[(\d+)\]\.(\w+))?)?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public void ApplyErrors(IReadOnlyList<FieldError> errors)
    {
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
                // ошибки полей колонн — одной строкой под блоком колонн
                Add(plain, e.Path.StartsWith("columns", StringComparison.Ordinal) ? "columns" : e.Path,
                    e.Path.StartsWith("columns.", StringComparison.Ordinal) ? $"{PathLabel(e.Path)}: {e.Message}" : e.Message);
                continue;
            }
            int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (m.Groups[3].Success)
                Add(loadErr, (i, int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)), FieldLabel(m.Groups[4].Value) + ": " + e.Message);
            else Add(caseErr, i, FieldLabel(m.Groups[2].Value) + ": " + e.Message);
        }
        string? P(string key) => plain.TryGetValue(key, out var l) ? FemWizardFieldVM.Join(l) : null;
        AError = P("a");
        BError = P("b");
        MeshStepError = P("meshStepM");
        PlateTagError = P("plate.tag");
        HError = P("plate.h");
        ConcreteError = P("plate.concrete");
        RebarError = P("plate.rebar");
        EdgesError = P("edges");
        ColumnsError = P("columns");
        LoadCases.Error = P("loadCases");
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
    }

    static string FieldLabel(string field) => field switch
    {
        "tag" => Loc.S("WizardCaseTag"),
        "gammaF" => Loc.S("WizardGammaF"),
        "q" => Loc.S("WizardPlateLoadQ"),
        "x" => Loc.S("WizardPlateLoadX"),
        "y" => Loc.S("WizardPlateLoadY"),
        "f" => Loc.S("WizardPlateLoadF"),
        _ => field,
    };

    public string PathLabel(string path)
    {
        var m = IndexedPath.Match(path);
        if (m.Success)
        {
            int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            string tag = i < LoadCases.Cases.Count ? LoadCases.Cases[i].Tag : (i + 1).ToString(CultureInfo.CurrentCulture);
            string field = m.Groups[4].Success ? m.Groups[4].Value : m.Groups[2].Value;
            return $"{Loc.S("WizardLoadCases")} «{tag}», {FieldLabel(field)}";
        }
        return path switch
        {
            "a" => Loc.S("WizardPlateA"),
            "b" => Loc.S("WizardPlateB"),
            "meshStepM" => Loc.S("WizardPlateMeshStep"),
            "plate.tag" => Loc.S("WizardPlateExistingTag"),
            "plate.h" => Loc.S("WizardPlateH"),
            "plate.concrete" => Loc.S("WizardConcrete"),
            "plate.rebar" => Loc.S("WizardRebar"),
            "edges" => Loc.S("WizardPlateEdges"),
            "columns" => Loc.S("WizardPlateColumns"),
            "columns.countX" => Loc.S("WizardPlateCountX"),
            "columns.countY" => Loc.S("WizardPlateCountY"),
            "columns.stepX" => Loc.S("WizardPlateStepX"),
            "columns.stepY" => Loc.S("WizardPlateStepY"),
            "columns.x0" => Loc.S("WizardPlateX0"),
            "columns.y0" => Loc.S("WizardPlateY0"),
            "loadCases" => Loc.S("WizardLoadCases"),
            "tag" => Loc.S("WizardSchemaTag"),
            _ => path,
        };
    }
}
