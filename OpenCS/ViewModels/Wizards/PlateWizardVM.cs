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
/// Мастер плиты в окне: контур (<see cref="PlateContourVM"/> — пресет, вершины, отверстия, DXF, пул) и шаг сетки, сечение
/// пластины (проекта или толщина + бетон + арматура), условия сторон контура (таблица и все сразу; при правке контура
/// переносятся — по номерам вершин, иначе по концам), сетка колонн, загружения и живой эскиз плана. Проверка — ядром
/// (<see cref="PlateWizardValidator"/>) на каждую правку; при ошибке эскиз прежний и помечен <see cref="SketchStale"/>.
/// Сечение пластины проекта и классы — службой (<c>plateCheck</c>) только при смене вида, имени и классов.
/// </summary>
public sealed class PlateWizardVM : ViewModelBase, IFemWizardPageVM
{
    static readonly HashSet<string> PlateCheckTriggers =
        [nameof(PlateKind), nameof(PlateTag), nameof(Concrete), nameof(Rebar)];

    static bool IsPlatePath(string path) => path.StartsWith("plate.", StringComparison.Ordinal);

    readonly Func<PlateWizardParams, IEnumerable<FieldError>>? _plateCheck;
    List<FieldError> _plateErrors = [];
    bool _plateDirty = true, _loading, _showNodeLabels = true, _hasColumns, _sketchStale;
    double _meshStepM = 0.25, _h = 0.2, _stepX = 6, _stepY = 6, _x0, _y0;
    int _countX = 2, _countY = 2;
    string? _plateTag;
    string _concrete = "B25", _rebar = "A500";
    FemWizardPlateKind _plateKind = FemWizardPlateKind.New;
    PlateColumnSupport _columnSupport;
    WizardSketch? _sketch;
    PlateSideRowVM? _selectedSide;
    IReadOnlyList<FieldError> _errors = [];
    string? _contourError, _meshStepError, _plateTagError, _hError, _concreteError, _rebarError, _edgesError,
        _columnsError, _sidesWarning;

    public PlateWizardVM(IReadOnlyList<string> existingPlateSections, Sp20GammaDefaults gammaDefaults,
        Func<PlateWizardParams, IEnumerable<FieldError>>? plateCheck = null)
    {
        _plateCheck = plateCheck;
        ExistingPlateTags = existingPlateSections;
        LoadCases = new FemWizardLoadCasesVM(gammaDefaults,
            [new("uniform", Loc.S("WizardAddPlateUniform")), new("point", Loc.S("WizardAddPlatePoint"))], NewLoadRow)
        { LoadsHint = Loc.S("WizardPlateLoadsHint") };
        LoadCases.Edited += _ => Revalidate();
        Contour = new PlateContourVM(() => _meshStepM);
        Contour.Changed += () =>
        {
            if (_loading) return;
            RebuildSides();
            Revalidate();
        };
        RebuildSides();
    }

    /// <summary>Контур плиты: пресет, вершины, отверстия.</summary>
    public PlateContourVM Contour { get; }

    /// <summary>Пул контуров проекта (для «Из пула…»); пусто — кнопка недоступна.</summary>
    public IReadOnlyList<CScore.Contour> PoolContours { get; set; } = [];

    /// <summary>Стороны внешнего контура (номера — как на эскизе) с условиями опирания.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlateSideRowVM> Sides { get; } = [];

    /// <summary>Выбранная сторона: подсвечена на эскизе; щелчок по стороне на эскизе выбирает её.</summary>
    public PlateSideRowVM? SelectedSide
    {
        get => _selectedSide;
        set
        {
            if (_selectedSide == value) return;
            _selectedSide = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedSideNumber));
        }
    }

    /// <summary>Номер выбранной стороны (0 — нет) — для эскиза.</summary>
    public int SelectedSideNumber
    {
        get => _selectedSide?.Number ?? 0;
        set => SelectedSide = Sides.FirstOrDefault(s => s.Number == value);
    }

    /// <summary>Все стороны сразу: значение, если у всех одно, иначе null; выбор ставит его всем.</summary>
    public PlateEdgeSupport? AllSides
    {
        get => Sides.Count > 0 && Sides.All(s => s.Support == Sides[0].Support) ? Sides[0].Support : null;
        set
        {
            if (value is not { } v) return;
            SidesWarning = null;                      // условия заданы заново — замечание о потерянных снято
            if (AllSides == v) return;
            _loading = true;
            try { foreach (var s in Sides) s.Support = v; }
            finally { _loading = false; }
            OnPropertyChanged(nameof(AllSides));
            Revalidate();
        }
    }

    /// <summary>Эскиз не обновлён: параметры с ошибкой, показан последний верный.</summary>
    public bool SketchStale { get => _sketchStale; private set => Set(ref _sketchStale, value); }

    /// <summary>Условия сторон, потерянные при правке контура (предупреждение, не ошибка).</summary>
    public string? SidesWarning { get => _sidesWarning; private set => Set(ref _sidesWarning, value); }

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

    public string? ContourError { get => _contourError; private set => Set(ref _contourError, value); }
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

    /// <summary>
    /// Стороны по текущему контуру с переносом условий: одно у всех прежних сторон — на все новые; иначе при том же
    /// числе вершин — по номерам вершин концов (правка координат не теряет условий), иначе по совпадению концов.
    /// Потерянные — <see cref="SidesWarning"/>.
    /// </summary>
    void RebuildSides() => SetSides(Sides.Select(s => s.ToParams()).ToList(), Sides.Select(s => s.Side).ToList(), _sidesVertexCount);

    int _sidesVertexCount;

    void SetSides(List<PlateSideParams> old, List<PlateSide> oldSides, int oldVertexCount)
    {
        var hull = Contour.Hull.Select(v => v.ToArray()).ToList();
        List<PlateSide> split;
        try { split = hull.Count >= 3 ? PlateContourSides.Split(hull) : []; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { split = []; }
        int selected = SelectedSideNumber;
        var rows = new List<PlateSideRowVM>();
        int lost = 0;
        // одно условие у всех прежних сторон (правка контура, не загрузка параметров) — на все новые стороны
        var uniform = oldSides.Count > 0 ? PlateContourSides.Uniform(old.Select(s => s.Support)) : null;
        var byEnds = PlateContourSides.Reassign(old, split, out var lostIdx, uniform);
        for (int i = 0; i < split.Count; i++)
        {
            var s = split[i];
            int k = uniform == null && hull.Count == oldVertexCount
                ? oldSides.FindIndex(o => o.StartVertex == s.StartVertex && o.EndVertex == s.EndVertex) : -1;
            rows.Add(new PlateSideRowVM(s, k >= 0 ? old[k].Support : byEnds[i].Support));
        }
        // потеряны условия, не доставшиеся ни одной стороне
        for (int i = 0; i < old.Count && uniform == null; i++)
        {
            if (old[i].Support == PlateEdgeSupport.Free) continue;
            bool kept = hull.Count == oldVertexCount && i < oldSides.Count
                ? split.Any(s => s.StartVertex == oldSides[i].StartVertex && s.EndVertex == oldSides[i].EndVertex)
                : !lostIdx.Contains(i);
            if (!kept) lost++;
        }
        foreach (var r in Sides) r.PropertyChanged -= OnSideChanged;
        Sides.Clear();
        foreach (var r in rows)
        {
            r.PropertyChanged += OnSideChanged;
            Sides.Add(r);
        }
        _sidesVertexCount = hull.Count;
        SidesWarning = lost > 0 ? string.Format(Loc.S("WizardErrPlateSideLost"), lost) : null;
        SelectedSide = Sides.FirstOrDefault(s => s.Number == selected);
        OnPropertyChanged(nameof(AllSides));
    }

    void OnSideChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_loading) return;
        // замечание о потерянных условиях — до первой правки сторон: пользователь их уже задаёт заново
        SidesWarning = null;
        OnPropertyChanged(nameof(AllSides));
        Revalidate();
    }

    /// <summary>Новая нагрузка: равномерная 5 кПа; сила 10 кН в центре габарита плиты.</summary>
    FemWizardLoadRowVM NewLoadRow(string kind)
    {
        if (kind != "point") return new PlateLoadRowVM { Q = 5 };
        double cx = 0, cy = 0;
        if (Contour.Hull.Count > 0)
            (cx, cy) = ((Contour.Hull.Min(v => v.X) + Contour.Hull.Max(v => v.X)) / 2, (Contour.Hull.Min(v => v.Y) + Contour.Hull.Max(v => v.Y)) / 2);
        return new PlateLoadRowVM { Kind = PlateLoadKind.Point, X = cx, Y = cy, F = 10 };
    }

    public PlateWizardParams ToParams() => new()
    {
        MeshStepM = _meshStepM,
        Contour = Contour.ToParams(),
        Source = Contour.Source,
        Plate = new() { Kind = _plateKind, Tag = _plateTag, H = _h, Concrete = _concrete, Rebar = _rebar },
        Sides = [.. Sides.Select(s => s.ToParams())],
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
            _meshStepM = p.MeshStepM;
            Contour.Load(p.Contour, p.Source);
            var (x0, y0, x1, y1) = PlateContourGeometry.Bounds(p.Contour);
            (_plateKind, _plateTag, _h, _concrete, _rebar) = (p.Plate.Kind, p.Plate.Tag, p.Plate.H, p.Plate.Concrete, p.Plate.Rebar);
            _hasColumns = p.Columns != null;
            var c = p.Columns ?? new PlateColumnsParams { StepX = x1 - x0, StepY = y1 - y0, X0 = x0, Y0 = y0 };
            (_countX, _countY, _stepX, _stepY, _x0, _y0, _columnSupport) = (c.CountX, c.CountY, c.StepX, c.StepY, c.X0, c.Y0, c.Support);
            LoadCases.Load(p.LoadCases.Select(lc => LoadCases.Row(lc, lc.Loads.Select(PlateLoadRowVM.Create))).ToList());
            foreach (var n in new[] { nameof(MeshStepM), nameof(PlateKind), nameof(IsNewPlate),
                         nameof(IsExistingPlate), nameof(PlateTag), nameof(H), nameof(Concrete), nameof(Rebar), nameof(HasColumns),
                         nameof(CountX), nameof(CountY), nameof(StepX), nameof(StepY), nameof(X0), nameof(Y0), nameof(ColumnSupport) })
                OnPropertyChanged(n);
        }
        finally { _loading = false; }
        // стороны — заново по контуру, условия — по концам из параметров
        SetSides(p.Sides, [], -1);
        SidesWarning = null;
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
        bool fresh = !errors.Any(e => !IsPlatePath(e.Path));
        if (fresh)
            Sketch = PlateWizardSketch.Build(p, LoadCases.SelectedCaseIndex);
        SketchStale = !fresh && Sketch != null;
        Changed?.Invoke();
    }

    static readonly System.Text.RegularExpressions.Regex HolePath =
        new(@"^contour\.holes\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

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
                // ошибки полей колонн — одной строкой под блоком колонн; контура и отверстий — под контуром
                Add(plain, e.Path.StartsWith("columns", StringComparison.Ordinal) ? "columns"
                    : e.Path.StartsWith("contour", StringComparison.Ordinal) ? "contour" : e.Path,
                    e.Path.StartsWith("columns.", StringComparison.Ordinal) || e.Path.StartsWith("contour.holes", StringComparison.Ordinal)
                        ? $"{PathLabel(e.Path)}: {e.Message}" : e.Message);
                continue;
            }
            int i = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (m.Groups[3].Success)
                Add(loadErr, (i, int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)), FieldLabel(m.Groups[4].Value) + ": " + e.Message);
            else Add(caseErr, i, FieldLabel(m.Groups[2].Value) + ": " + e.Message);
        }
        string? P(string key) => plain.TryGetValue(key, out var l) ? FemWizardFieldVM.Join(l) : null;
        ContourError = P("contour");
        MeshStepError = P("meshStepM");
        PlateTagError = P("plate.tag");
        HError = P("plate.h");
        ConcreteError = P("plate.concrete");
        RebarError = P("plate.rebar");
        EdgesError = P("sides");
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
            "contour.hull" => Loc.S("WizardPlateContour"),
            _ when HolePath.Match(path) is { Success: true } h => string.Format(Loc.S("WizardPlateHoleN"),
                int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture) + 1),
            "meshStepM" => Loc.S("WizardPlateMeshStep"),
            "plate.tag" => Loc.S("WizardPlateExistingTag"),
            "plate.h" => Loc.S("WizardPlateH"),
            "plate.concrete" => Loc.S("WizardConcrete"),
            "plate.rebar" => Loc.S("WizardRebar"),
            "sides" => Loc.S("WizardPlateEdges"),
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
