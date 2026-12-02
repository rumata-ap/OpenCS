using System.Collections.ObjectModel;
using System.Globalization;
using CScore.Combinations;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Строка нагрузки фермы: узловая (пояс, узел, Fx, Fz) или погонная на пояс (пояс, q, «в узлы»).</summary>
public sealed class TrussLoadRowVM : FemWizardLoadRowVM
{
    readonly TrussWizardVM _owner;
    TrussLoadKind _kind;
    TrussChord _chord = TrussChord.Top;
    string _node = "all";
    double _q, _fx, _fz;
    bool _toNodes = true;

    public TrussLoadRowVM(TrussWizardVM owner) => _owner = owner;

    public TrussLoadKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsNode));
            OnPropertyChanged(nameof(IsDistributed));
            OnPropertyChanged(nameof(KindLabel));
        }
    }

    public bool IsNode => _kind == TrussLoadKind.Node;
    public bool IsDistributed => _kind == TrussLoadKind.Distributed;
    public override string KindLabel => Loc.S(IsNode ? "WizardAddTrussNodeLoad" : "WizardAddTrussChordLoad");

    /// <summary>Пояс нагрузки; смена меняет список узлов и сбрасывает узел на «Все узлы пояса» (номера поясов разные).</summary>
    public TrussChord Chord
    {
        get => _chord;
        set
        {
            if (_chord == value) return;
            _node = "all";
            if (!Set(ref _chord, value)) return;
            OnPropertyChanged(nameof(NodeOptions));
            OnPropertyChanged(nameof(Node));
        }
    }

    /// <summary>Узлы выбранного пояса (общий список хозяина): «Все узлы пояса» и «Узел {номер на эскизе}».</summary>
    public ObservableCollection<WizardOption<string>> NodeOptions =>
        _chord == TrussChord.Top ? _owner.TopNodeOptions : _owner.BottomNodeOptions;

    // null от списка при его замене игнорируется
    public string? Node { get => _node; set { if (value != null) Set(ref _node, value); } }
    public double Q { get => _q; set => Set(ref _q, value); }
    public bool ToNodes { get => _toNodes; set => Set(ref _toNodes, value); }
    public double Fx { get => _fx; set => Set(ref _fx, value); }
    public double Fz { get => _fz; set => Set(ref _fz, value); }

    public TrussLoadParams ToParams() => new()
    {
        Kind = _kind, Chord = _chord, Node = _node, Q = _q, ToNodes = _toNodes, Fx = _fx, Fz = _fz,
    };

    public static TrussLoadRowVM Create(TrussLoadParams p, TrussWizardVM owner) => new(owner)
    {
        _kind = p.Kind, _chord = p.Chord, _node = p.Node, _q = p.Q, _toNodes = p.ToNodes, _fx = p.Fx, _fz = p.Fz,
    };
}

/// <summary>
/// Мастер фермы в окне: очертание, решётка, пролёт и панели, высоты, опоры, узлы и точечные шарниры (тексты тегов и
/// номеров с эскиза), шаг сетки, сечения поясов и решётки, загружения, пресет «Молодечно» и живой эскиз с номерами
/// узлов и тегами. Проверка — ядром (<see cref="TrussWizardValidator"/>) на каждую правку; сечения проекта и классы —
/// службой (<c>sectionCheck</c>) только при смене вида сечения, имён и классов.
/// </summary>
public sealed class TrussWizardVM : ViewModelBase, IFemWizardPageVM
{
    static readonly HashSet<string> SectionCheckTriggers =
        [nameof(FemWizardSectionVM.Kind), nameof(FemWizardSectionVM.ExistingTag), nameof(FemWizardSectionVM.Concrete),
         nameof(FemWizardSectionVM.Rebar), nameof(FemWizardSectionVM.Steel), nameof(FemWizardSectionVM.Profile),
         nameof(FemWizardSectionVM.Subtype)];

    /// <summary>Пути, при ошибке в которых топология не строится.</summary>
    static readonly HashSet<string> GeometryPaths = ["span", "panels", "height", "ridgeHeight"];

    static bool IsSectionPath(string path) =>
        path.StartsWith("chords", StringComparison.Ordinal) || path.StartsWith("web", StringComparison.Ordinal);

    readonly Func<TrussWizardParams, IEnumerable<FieldError>>? _sectionCheck;
    List<FieldError> _sectionErrors = [];
    bool _sectionDirty = true, _loading, _showNodeLabels = true, _showMemberLabels = true;
    TrussOutline _outline;
    TrussLattice _lattice;
    TrussJoints _joints;
    TrussChord _supports;
    double _span = 12, _height = 1.5, _ridgeHeight = 2.5, _meshStepM = 0.5;
    int _panels = 6;
    string _hingedMembersText = "", _hingedNodesText = "";
    WizardSketch? _sketch;
    IReadOnlyList<FieldError> _errors = [];
    string? _spanError, _panelsError, _heightError, _ridgeError, _meshStepError, _hingedMembersError, _hingedNodesError;

    public TrussWizardVM(IReadOnlyList<string> existingSections, ISteelSortament? sortament, Sp20GammaDefaults gammaDefaults,
        Func<TrussWizardParams, IEnumerable<FieldError>>? sectionCheck = null)
    {
        _sectionCheck = sectionCheck;
        Chords = new FemWizardSectionVM(existingSections, sortament);
        Web = new FemWizardSectionVM(existingSections, sortament);
        foreach (var s in new[] { Chords, Web })
            s.Edited += name =>
            {
                if (SectionCheckTriggers.Contains(name)) _sectionDirty = true;
                Revalidate();
            };
        LoadCases = new FemWizardLoadCasesVM(gammaDefaults,
            [new("node", Loc.S("WizardAddTrussNodeLoad")), new("distributed", Loc.S("WizardAddTrussChordLoad"))], NewLoadRow)
        { LoadsHint = Loc.S("WizardTrussLoadsHint") };
        LoadCases.Edited += _ => Revalidate();
        ApplyPresetCommand = new RelayCommand(ApplyPreset, o => PresetSpan(o) != null);
    }

    public event Action? Changed;

    public FemWizardSectionVM Chords { get; }
    public FemWizardSectionVM Web { get; }
    public FemWizardLoadCasesVM LoadCases { get; }
    /// <summary>Узлы верхнего и нижнего поясов для нагрузок (меняются на месте).</summary>
    public ObservableCollection<WizardOption<string>> TopNodeOptions { get; } = [];
    public ObservableCollection<WizardOption<string>> BottomNodeOptions { get; } = [];
    /// <summary>Пресет «Молодечно»: параметр — пролёт (число или строка «18»/«24»/«30»).</summary>
    public RelayCommand ApplyPresetCommand { get; }

    public static IReadOnlyList<WizardOption<TrussOutline>> Outlines =>
    [
        new(TrussOutline.Parallel, Loc.S("WizardTrussOutlineParallel")), new(TrussOutline.Mono, Loc.S("WizardTrussOutlineMono")),
        new(TrussOutline.Gable, Loc.S("WizardTrussOutlineGable")), new(TrussOutline.Triangular, Loc.S("WizardTrussOutlineTriangular")),
    ];
    public static IReadOnlyList<WizardOption<TrussLattice>> Lattices =>
    [
        new(TrussLattice.Diagonal, Loc.S("WizardTrussLatticeDiagonal")),
        new(TrussLattice.TriangularPosts, Loc.S("WizardTrussLatticeTriangularPosts")),
        new(TrussLattice.Triangular, Loc.S("WizardTrussLatticeTriangular")),
    ];
    public static IReadOnlyList<WizardOption<TrussJoints>> JointOptions =>
    [
        new(TrussJoints.Pinned, Loc.S("WizardTrussJointsPinned")), new(TrussJoints.Rigid, Loc.S("WizardTrussJointsRigid")),
        new(TrussJoints.ContinuousChords, Loc.S("WizardTrussJointsContinuous")),
    ];
    public static IReadOnlyList<WizardOption<TrussChord>> SupportOptions =>
        [new(TrussChord.Bottom, Loc.S("WizardTrussSupportsBottom")), new(TrussChord.Top, Loc.S("WizardTrussSupportsTop"))];
    public static IReadOnlyList<WizardOption<TrussChord>> ChordOptions =>
        [new(TrussChord.Top, Loc.S("WizardChordTop")), new(TrussChord.Bottom, Loc.S("WizardChordBottom"))];
    /// <summary>Кнопки пресета: пролёты серии «Молодечно».</summary>
    public static IReadOnlyList<WizardOption<double>> PresetOptions =>
        TrussWizardPresets.MolodechnoSpans
            .Select(s => new WizardOption<double>(s, string.Format(Loc.S("WizardTrussPresetMolodechno"), s.ToString(CultureInfo.CurrentCulture))))
            .ToList();

    public TrussOutline Outline
    {
        get => _outline;
        set
        {
            if (!SetAndCheck(ref _outline, value)) return;
            foreach (var n in new[] { nameof(HasHeight), nameof(HasRidge), nameof(HeightLabel), nameof(RidgeLabel) }) OnPropertyChanged(n);
        }
    }
    public TrussLattice Lattice { get => _lattice; set => SetAndCheck(ref _lattice, value); }
    public TrussJoints Joints { get => _joints; set => SetAndCheck(ref _joints, value); }
    public TrussChord Supports { get => _supports; set => SetAndCheck(ref _supports, value); }
    public double Span { get => _span; set => SetAndCheck(ref _span, value); }
    public int Panels { get => _panels; set => SetAndCheck(ref _panels, value); }
    public double Height { get => _height; set => SetAndCheck(ref _height, value); }
    public double RidgeHeight { get => _ridgeHeight; set => SetAndCheck(ref _ridgeHeight, value); }
    public double MeshStepM { get => _meshStepM; set => SetAndCheck(ref _meshStepM, value); }
    /// <summary>Шарниры стержней: теги с эскиза через запятую, точку с запятой или пробел.</summary>
    public string HingedMembersText { get => _hingedMembersText; set => SetAndCheck(ref _hingedMembersText, value ?? ""); }
    /// <summary>Шарниры в узлах: номера с эскиза.</summary>
    public string HingedNodesText { get => _hingedNodesText; set => SetAndCheck(ref _hingedNodesText, value ?? ""); }

    /// <summary>Высота на опоре задаётся (у треугольного очертания её нет).</summary>
    public bool HasHeight => _outline != TrussOutline.Triangular;
    /// <summary>Высота в коньке (у односкатной — справа) задаётся.</summary>
    public bool HasRidge => _outline != TrussOutline.Parallel;
    public string HeightLabel => Loc.S(_outline == TrussOutline.Mono ? "WizardTrussHeightLeft" : "WizardTrussHeight");
    public string RidgeLabel => Loc.S(_outline == TrussOutline.Mono ? "WizardTrussHeightRight" : "WizardTrussRidge");

    /// <summary>Эскиз: номера узлов и теги стержней (не сохраняются).</summary>
    public bool ShowNodeLabels { get => _showNodeLabels; set => Set(ref _showNodeLabels, value); }
    public bool ShowMemberLabels { get => _showMemberLabels; set => Set(ref _showMemberLabels, value); }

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

    public string? SpanError { get => _spanError; private set => SetError(ref _spanError, value); }
    public string? PanelsError { get => _panelsError; private set => SetError(ref _panelsError, value); }
    public string? HeightError { get => _heightError; private set => SetError(ref _heightError, value); }
    public string? RidgeError { get => _ridgeError; private set => SetError(ref _ridgeError, value); }
    public string? MeshStepError { get => _meshStepError; private set => SetError(ref _meshStepError, value); }
    public string? HingedMembersError { get => _hingedMembersError; private set => SetError(ref _hingedMembersError, value); }
    public string? HingedNodesError { get => _hingedNodesError; private set => SetError(ref _hingedNodesError, value); }

    bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    void SetError(ref string? field, string? value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null) =>
        Set(ref field, value, name);

    bool SetAndCheck<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!Set(ref field, value, name)) return false;
        Revalidate();
        return true;
    }

    /// <summary>Новая нагрузка: узловая — верхний пояс, все узлы, Fz = 10 кН; на пояс — верхний, q = 6 кН/м в узлы.</summary>
    FemWizardLoadRowVM NewLoadRow(string kind)
    {
        var row = new TrussLoadRowVM(this);
        if (kind == "distributed")
        {
            row.Kind = TrussLoadKind.Distributed;
            row.Q = 6;
        }
        else row.Fz = 10;
        return row;
    }

    static List<string> Split(string s) =>
        s.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public TrussWizardParams ToParams() => new()
    {
        Outline = _outline, Lattice = _lattice, Joints = _joints, Supports = _supports,
        Span = _span, Panels = _panels, Height = _height, RidgeHeight = _ridgeHeight,
        HingedMembers = Split(_hingedMembersText), HingedNodes = Split(_hingedNodesText),
        Chords = Chords.ToChoice(), Web = Web.ToChoice(), MeshStepM = _meshStepM,
        LoadCases = LoadCases.Cases.Select(c =>
        {
            var lc = c.Header<TrussLoadCaseParams>();
            lc.Loads = c.Loads.OfType<TrussLoadRowVM>().Select(l => l.ToParams()).ToList();
            return lc;
        }).ToList(),
    };

    public void Load(TrussWizardParams p)
    {
        _loading = true;
        try
        {
            _outline = p.Outline;
            _lattice = p.Lattice;
            _joints = p.Joints;
            _supports = p.Supports;
            _span = p.Span;
            _panels = p.Panels;
            _height = p.Height;
            _ridgeHeight = p.RidgeHeight;
            _meshStepM = p.MeshStepM;
            _hingedMembersText = string.Join(", ", p.HingedMembers);
            _hingedNodesText = string.Join(", ", p.HingedNodes);
            Chords.Load(p.Chords);
            Web.Load(p.Web);
            LoadCases.Load(p.LoadCases.Select(c => LoadCases.Row(c, c.Loads.Select(l => TrussLoadRowVM.Create(l, this)))).ToList());
            foreach (var n in new[] { nameof(Outline), nameof(Lattice), nameof(Joints), nameof(Supports), nameof(Span),
                         nameof(Panels), nameof(Height), nameof(RidgeHeight), nameof(MeshStepM), nameof(HingedMembersText),
                         nameof(HingedNodesText), nameof(HasHeight), nameof(HasRidge), nameof(HeightLabel), nameof(RidgeLabel) })
                OnPropertyChanged(n);
        }
        finally { _loading = false; }
        _sectionDirty = true;
        Sketch = null;
        Revalidate();
    }

    static double? PresetSpan(object? o)
    {
        double? span = o switch
        {
            double d => d,
            int i => i,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
            _ => null,
        };
        return span is double v && TrussWizardPresets.MolodechnoSpans.Contains(v) ? v : null;
    }

    /// <summary>Геометрия «Молодечно» поверх текущих параметров: узлы, сечения и загружения остаются.</summary>
    void ApplyPreset(object? o)
    {
        if (PresetSpan(o) is not double span) return;
        var p = ToParams();
        TrussWizardPresets.ApplyMolodechno(p, span);
        Load(p);
    }

    static string N(int i) => i.ToString(CultureInfo.InvariantCulture);

    /// <summary>Узлы поясов для нагрузок: значение — порядковый номер по поясу, подпись — номер узла на эскизе.</summary>
    void SyncNodeOptions(TrussLayout t)
    {
        foreach (var (chord, target) in new[] { (TrussChord.Top, TopNodeOptions), (TrussChord.Bottom, BottomNodeOptions) })
        {
            var want = new List<WizardOption<string>> { new("all", Loc.S("WizardChordNodeAll")) };
            want.AddRange(TrussWizard.ChordNodes(t, chord)
                .Select((idx, k) => new WizardOption<string>(N(k + 1), string.Format(Loc.S("WizardNodeN"), idx + 1))));
            FemWizardPages.Sync(target, want);
        }
    }

    void Revalidate()
    {
        if (_loading) return;
        var p = ToParams();
        var errors = FemWizardAuthoring.Localize(TrussWizardValidator.Validate(p));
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
        // узлы для нагрузок — по любой построимой геометрии, чтобы ошибочную строку можно было исправить выбором
        if (!errors.Any(e => GeometryPaths.Contains(e.Path))) SyncNodeOptions(TrussWizard.Layout(p));
        ApplyErrors(errors);
        if (!errors.Any(e => !IsSectionPath(e.Path)))
            Sketch = TrussWizardSketch.Build(p, LoadCases.SelectedCaseIndex);
        Changed?.Invoke();
    }

    static readonly System.Text.RegularExpressions.Regex IndexedPath =
        new(@"^(\w+)\[(\d+)\](?:\.(\w+)(?:\[(\d+)\]\.(\w+))?)?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public void ApplyErrors(IReadOnlyList<FieldError> errors)
    {
        var listErr = new Dictionary<string, List<string>>();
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
                case "hingedMembers" or "hingedNodes": Add(listErr, m.Groups[1].Value, e.Message); break;
                case "loadCases" when m.Groups[4].Success:
                    Add(loadErr, (i, int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)), FieldLabel(m.Groups[5].Value) + ": " + e.Message);
                    break;
                case "loadCases": Add(caseErr, i, FieldLabel(m.Groups[3].Value) + ": " + e.Message); break;
                default: Add(plain, e.Path, e.Message); break;
            }
        }
        string? P(Dictionary<string, List<string>> d, string key) => d.TryGetValue(key, out var l) ? FemWizardFieldVM.Join(l) : null;
        SpanError = P(plain, "span");
        PanelsError = P(plain, "panels");
        HeightError = P(plain, "height");
        RidgeError = P(plain, "ridgeHeight");
        MeshStepError = P(plain, "meshStepM");
        HingedMembersError = P(listErr, "hingedMembers");
        HingedNodesError = P(listErr, "hingedNodes");
        LoadCases.Error = P(plain, "loadCases");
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
        Chords.ApplyErrors(errors, "chords");
        Web.ApplyErrors(errors, "web");
    }

    static string FieldLabel(string field) => field switch
    {
        "tag" => Loc.S("WizardCaseTag"),
        "gammaF" => Loc.S("WizardGammaF"),
        "node" => Loc.S("WizardLoadNode"),
        "q" => Loc.S("WizardLoadQ"),
        "fx" => Loc.S("WizardLoadFx"),
        "fz" => Loc.S("WizardLoadFz"),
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
                case "hingedMembers": return Loc.S("WizardTrussHingedMembers");
                case "hingedNodes": return Loc.S("WizardTrussHingedNodes");
                case "loadCases":
                    string tag = i < LoadCases.Cases.Count ? LoadCases.Cases[i].Tag : (i + 1).ToString(CultureInfo.CurrentCulture);
                    string field = m.Groups[5].Success ? m.Groups[5].Value : m.Groups[3].Value;
                    return $"{Loc.S("WizardLoadCases")} «{tag}», {FieldLabel(field)}";
            }
        }
        return path switch
        {
            "span" => Loc.S("WizardTrussSpan"),
            "panels" => Loc.S("WizardTrussPanels"),
            "height" => HeightLabel,
            "ridgeHeight" => RidgeLabel,
            "meshStepM" => Loc.S("WizardMeshStep"),
            "loadCases" => Loc.S("WizardLoadCases"),
            "tag" => Loc.S("WizardSchemaTag"),
            _ when path.StartsWith("chords", StringComparison.Ordinal) => Loc.S("WizardChordsSection"),
            _ when path.StartsWith("web", StringComparison.Ordinal) => Loc.S("WizardWebSection"),
            _ => path,
        };
    }
}
