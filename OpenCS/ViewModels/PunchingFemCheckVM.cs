using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using CScore;
using CScore.Fem;
using CScore.Fem.Fragment.Masks;
using CScore.Sp63Punching;
using CScore.Sp63Punching.Fem;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Постановка CSfea — источник усилий.</summary>
public sealed record PunchingFemAnalysisItem(int Id, string Label, string Kind);

/// <summary>Строка таблицы найденных узлов окна параметров: включение и переопределения узла.</summary>
public sealed class PunchingFemJointPickVM : INotifyPropertyChanged
{
    bool _include = true, _ownSw;
    double? _ax, _ay;
    string _capitalMode = "auto", _contourMode = "check", _pileShape = "check";
    double? _pileSize;
    double _capBx, _capBy, _capHc;
    double _swDiameter = 8, _swStep = 60;
    int _swCount = 2, _swRows = 5;

    public PunchingFemJointPickVM(PunchingFemJoint joint, PunchingFemJointOverride? o)
    {
        Joint = joint;
        var c = CultureInfo.CurrentCulture;
        Node = joint.NodeTag;
        Section = joint.SectionLabel;
        Slab = joint.SlabLabel.Length > 0 ? string.Format(c, "{0}; h0 = {1:0} " + Loc.S("UnitMm", "мм"), joint.SlabLabel, joint.H0 * 1000) : "";
        if (joint.Capital is { Area: PunchingLoadArea.Rectangle cr } cap)
        {
            CapitalAutoText = string.Format(c, Loc.S("PunchingFemCapitalAuto", "по схеме: {0:0}×{1:0}, hc = {2:0} мм"), cr.Bx * 1000, cr.By * 1000, cap.Hc * 1000);
            _capBx = cr.Bx * 1000; _capBy = cr.By * 1000; _capHc = cap.Hc * 1000;
        }
        else
        {
            CapitalAutoText = Loc.S("PunchingFemCapitalNoneInSchema", "в схеме не найдена");
            // Начальные размеры для «вручную»: как у одиночной задачи.
            _capBx = 1200; _capBy = 1200; _capHc = 150;
        }
        Position = (joint.Edges.Count switch
        {
            0 => Loc.S("PunchingPosition_inside", "внутри плиты"),
            1 => Loc.S("PunchingPosition_edge", "у края"),
            _ => Loc.S("PunchingPosition_corner", "в углу"),
        }) + (joint.Holes.Count > 0 ? string.Format(c, Loc.S("PunchingFemHolesSuffix", ", отверстий {0}"), joint.Holes.Count) : "");
        Checkable = joint.NoCheck == null;
        StatusText = joint.NoCheck == null
            ? (joint.Warnings.Count > 0 ? string.Join("\n", joint.Warnings.Select(w => "• " + w.Text)) : Loc.S("PunchingFemPickReady", "готов к проверке"))
            : PunchingFemStatus.Text("no_check") + " — " + joint.NoCheckText;
        StatusBrush = PunchingFemStatus.Brush(joint.NoCheck == null ? (joint.Warnings.Count > 0 ? "reinforcement" : "concrete") : "no_check", true);
        if (o != null)
        {
            _include = !o.Excluded;
            _ax = o.Ax * 1000;
            _ay = o.Ay * 1000;
            if (o.Capital is "none" or "manual") _capitalMode = o.Capital;
            if (o.CapitalManual is { } cm) { _capBx = cm.Bx * 1000; _capBy = cm.By * 1000; _capHc = cm.Hc * 1000; }
            if (o.Contour is "opencs" or "lira") _contourMode = o.Contour;
            if (o.PileShape is "square" or "circle") _pileShape = o.PileShape;
            if (o.PileSize is > 0) _pileSize = o.PileSize * 1000;
            if (o.Reinforcement is { } r)
            {
                _ownSw = true;
                _swDiameter = r.Diameter * 1000;
                _swCount = r.Count;
                _swStep = r.Step * 1000;
                _swRows = r.RowCount;
            }
        }
    }

    public PunchingFemJoint Joint { get; }
    public string Node { get; }
    /// <summary>Сортировка столбца «Узел» по номеру, а не строкой.</summary>
    public TagSortKey NodeOrder => new(Node);
    public string Section { get; }
    public string Slab { get; }
    public string Position { get; }
    public bool Checkable { get; }
    public string StatusText { get; }
    public Brush StatusBrush { get; }
    public string AxAuto => (Joint.Ax * 1000).ToString("0", CultureInfo.CurrentCulture);
    public string AyAuto => (Joint.Ay * 1000).ToString("0", CultureInfo.CurrentCulture);

    public bool Include { get => _include; set => Set(ref _include, value); }
    /// <summary>Привязка ax узла, мм; null — из сечения плиты.</summary>
    public double? Ax { get => _ax; set => Set(ref _ax, value is > 0 ? value : null); }
    public double? Ay { get => _ay; set => Set(ref _ay, value is > 0 ? value : null); }
    public bool OwnSw { get => _ownSw; set => Set(ref _ownSw, value); }
    public double SwDiameter { get => _swDiameter; set => Set(ref _swDiameter, value); }
    public int SwCount { get => _swCount; set => Set(ref _swCount, value); }
    public double SwStep { get => _swStep; set => Set(ref _swStep, value); }
    /// <summary>Число рядов узла (при раскладке рядами).</summary>
    public int SwRows { get => _swRows; set => Set(ref _swRows, value); }

    /// <summary>Капитель узла: "auto" — по схеме, "none" — без капители, "manual" — размеры строки.</summary>
    public string CapitalMode
    {
        get => _capitalMode;
        set
        {
            string mode = value is "none" or "manual" ? value : "auto";
            if (mode == _capitalMode) return;
            // «По схеме» — размеры снова распознанные (правки «вручную» не остаются висеть в строке).
            if (mode == "auto" && Joint.Capital is { Area: PunchingLoadArea.Rectangle cr } cap)
            {
                _capBx = cr.Bx * 1000; _capBy = cr.By * 1000; _capHc = cap.Hc * 1000;
            }
            Set(ref _capitalMode, mode);
            foreach (var n in new[] { nameof(CapBx), nameof(CapBy), nameof(CapHc) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
    }
    /// <summary>Режимы капители для списка.</summary>
    /// <remarks>Строится при каждом открытии окна — подписи на текущем языке.</remarks>
    public static IReadOnlyList<PunchingChoice> CapitalModes =>
    [
        new("auto", Loc.S("PunchingFemCapital_auto", "по схеме")), new("none", Loc.S("PunchingFemCapital_none", "нет")),
        new("manual", Loc.S("PunchingFemCapital_manual", "вручную")),
    ];
    /// <summary>Что распознано в схеме (подсказка).</summary>
    public string CapitalAutoText { get; } = "";
    /// <summary>Размеры капители, мм; правка переводит узел в режим «вручную».</summary>
    /// <remarks>Пусто, когда капители нет (режим «нет» или «по схеме» без капители в схеме); ввод любого числа, даже
    /// прежнего, переводит узел в «вручную».</remarks>
    public double? CapBx { get => ShowCapital ? _capBx : null; set => SetCapital(ref _capBx, value); }
    public double? CapBy { get => ShowCapital ? _capBy : null; set => SetCapital(ref _capBy, value); }
    public double? CapHc { get => ShowCapital ? _capHc : null; set => SetCapital(ref _capHc, value); }

    /// <summary>
    /// Рабочая высота у колонны для расстановки рядов поперечной арматуры, м: h0 + hc капители узла (по схеме или
    /// вручную), без капители — h0.
    /// </summary>
    public double SwH0 => Joint.H0 + _capitalMode switch
    {
        "none" => 0,
        "manual" => Math.Max(0, _capHc / 1000),
        _ => Joint.Capital?.Hc ?? 0,
    };

    /// <summary>Размеры капители видны: «вручную» или распознанная в схеме при «по схеме».</summary>
    bool ShowCapital => _capitalMode == "manual" || (_capitalMode == "auto" && Joint.Capital != null);

    void SetCapital(ref double field, double? value, [CallerMemberName] string? name = null)
    {
        if (value is not double v) return;
        field = v;
        CapitalMode = "manual";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Changed?.Invoke();
    }

    /// <summary>
    /// Основной контур на h0/2 узла: "check" — по флажку проверки «Контур по ЛИРЕ», "opencs" — всегда OpenCS, "lira" —
    /// контур ЛИРЫ из *.asp.
    /// </summary>
    public string ContourMode
    {
        get => _contourMode;
        set
        {
            if (Set(ref _contourMode, value is "opencs" or "lira" ? value : "check"))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanPickContour)));
        }
    }
    /// <summary>Режимы основного контура для списка.</summary>
    /// <remarks>Строится при каждом открытии окна — подписи на текущем языке.</remarks>
    public static IReadOnlyList<PunchingChoice> ContourModes =>
    [
        new("check", Loc.S("PunchingFemContour_check", "по проверке")), new("opencs", Loc.S("PunchingFemContour_opencs", "OpenCS")),
        new("lira", Loc.S("PunchingFemContour_lira", "ЛИРЫ")),
    ];
    /// <summary>Выбор контура доступен у узлов ЛИРЫ; у прочих — только чтобы вернуть «по проверке».</summary>
    public bool CanPickContour => Lira != null || _contourMode != "check";

    /// <summary>Свая-точка (опора узла плиты без стержня): сечение задаётся в строке.</summary>
    public bool IsPilePoint => Joint.IsPilePoint;

    /// <summary>Форма сечения сваи-точки узла: "check" — общая из параметров проверки, "square", "circle".</summary>
    public string PileShape
    {
        get => _pileShape;
        set { if (SetPile(ref _pileShape, value is "square" or "circle" ? value : "check")) PileChanged?.Invoke(); }
    }
    /// <summary>Формы сечения сваи-точки для списка.</summary>
    /// <remarks>Строится при каждом открытии окна — подписи на текущем языке.</remarks>
    public static IReadOnlyList<PunchingChoice> PileShapes =>
    [
        new("check", Loc.S("PunchingFemPile_check", "общее")), new("square", Loc.S("PunchingFemPile_square", "квадрат")),
        new("circle", Loc.S("PunchingFemPile_circle", "круг")),
    ];
    /// <summary>Сторона квадрата или диаметр сваи-точки узла, мм; null — общий из параметров проверки.</summary>
    public double? PileSize
    {
        get => _pileSize;
        set { if (SetPile(ref _pileSize, value is > 0 && double.IsFinite(value.Value) ? value : null)) PileChanged?.Invoke(); }
    }

    /// <summary>Размер сваи-точки строкой для поля таблицы: пусто — общий; нечисло не меняет размер.</summary>
    public string PileSizeText
    {
        get => _pileSize is double v ? v.ToString("0.#", CultureInfo.CurrentCulture) : "";
        set
        {
            string t = value?.Trim() ?? "";
            if (t.Length == 0) PileSize = null;
            else if (Pars.ParseAny(t, out double v) && v > 0 && double.IsFinite(v)) PileSize = v;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PileSizeText)));
        }
    }

    /// <summary>Сечение сваи-точки изменено — узлы ищутся заново (от сечения зависят основание пирамиды и края).</summary>
    public event Action? PileChanged;

    /// <summary>Правка сечения сваи — только у свай-точек; без <see cref="Changed"/> (рисунок обновит повторный поиск).</summary>
    bool SetPile<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!IsPilePoint || EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    /// <summary>Узел продавливания ЛИРЫ из приложенного *.asp; null — ЛИРА этот узел не считала или файла нет.</summary>
    public CScore.Import.LiraAspPunching? Lira { get; private set; }
    /// <summary>Результат ЛИРЫ кратко: «Asw 6,08 см²», «Ksw 2,00», «#170»; пусто — нет.</summary>
    public string LiraText { get; private set; } = "";
    /// <summary>Подсказка к результату ЛИРЫ: номер записи, U, классы, сообщение.</summary>
    public string? LiraHint { get; private set; }

    /// <summary>Задать узел ЛИРЫ (после сопоставления с *.asp).</summary>
    public void SetLira(CScore.Import.LiraAspPunching? lira)
    {
        Lira = lira;
        LiraText = PunchingFemLiraText.Short(lira);
        LiraHint = PunchingFemLiraText.Hint(lira);
        foreach (var n in new[] { nameof(Lira), nameof(LiraText), nameof(LiraHint), nameof(CanPickContour) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>Переопределение узла; null — переопределять нечего.</summary>
    public PunchingFemJointOverride? ToOverride(PunchingReinforcementParams common) =>
        _include && _ax == null && _ay == null && !_ownSw && _capitalMode == "auto" && _contourMode == "check" && _pileShape == "check"
        && _pileSize == null ? null : new PunchingFemJointOverride
        {
            Node = Node, Excluded = !_include, Ax = _ax / 1000, Ay = _ay / 1000,
            PileShape = _pileShape == "check" ? null : _pileShape, PileSize = _pileSize / 1000,
            Capital = _capitalMode == "auto" ? null : _capitalMode,
            Contour = _contourMode == "check" ? null : _contourMode,
            CapitalManual = _capitalMode != "manual" ? null : new PunchingCapitalParams
            {
                Enabled = true, Bx = _capBx / 1000, By = _capBy / 1000, D = _capBx / 1000, Hc = _capHc / 1000,
                Dx = Joint.Capital?.Offset.X ?? 0, Dy = Joint.Capital?.Offset.Y ?? 0,
            },
            Reinforcement = _ownSw ? common with { Enabled = true, Diameter = _swDiameter / 1000, Count = _swCount, Step = _swStep / 1000, RowCount = _swRows } : null,
        };

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Changed;

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Changed?.Invoke();
        return true;
    }
}

/// <summary>Поиск узла по номеру в таблицах продавливания по МКЭ.</summary>
public static class PunchingFemNodeSearch
{
    /// <summary>
    /// Узел с номером <paramref name="text"/>; нет точного совпадения — первый по порядку номеров, начинающийся с
    /// введённого; пусто или нет такого — null.
    /// </summary>
    public static T? Find<T>(IEnumerable<T> rows, Func<T, string> node, string? text) where T : class
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0) return null;
        var list = rows as IReadOnlyCollection<T> ?? rows.ToList();
        return list.FirstOrDefault(r => string.Equals(node(r), text, StringComparison.OrdinalIgnoreCase))
               ?? list.Where(r => node(r).StartsWith(text, StringComparison.OrdinalIgnoreCase))
                   .OrderBy(node, FemNodeRigidBodies.TagComparer).FirstOrDefault();
    }
}

/// <summary>Текст результата ЛИРЫ по узлу продавливания (таблица 47) для окон проверки и результата.</summary>
public static class PunchingFemLiraText
{
    /// <summary>Кратко: «#170», «Asw 6,08 см²; Ksw 1,60», «Ksw 2,00»; пусто — нет узла ЛИРЫ.</summary>
    public static string Short(CScore.Import.LiraAspPunching? p) => p == null ? "" : Short(p.ErrorCode, p.Asw, p.Ksw);

    public static string Short(int errorCode, double asw, double ksw)
    {
        var c = CultureInfo.CurrentCulture;
        if (errorCode == 170) return Loc.S("PunchingFemLira170", "не считала (N ≥ 0, #170)");
        if (errorCode != 0) return string.Format(c, Loc.S("PunchingFemLiraCode", "сообщение #{0}"), errorCode);
        return asw > 0
            ? string.Format(c, Loc.S("PunchingFemLiraAswKsw", "Asw {0:0.00} см²; Ksw {1:0.00}"), asw, ksw)
            : string.Format(c, Loc.S("PunchingFemLiraKsw", "Ksw {0:0.00}"), ksw);
    }

    /// <summary>Подсказка: запись, U, классы, сообщение ЛИРЫ.</summary>
    public static string? Hint(CScore.Import.LiraAspPunching? p) => p == null ? null
        : Hint(p.Index, p.Perimeter, p.ConcreteClass, p.RebarClass, p.ErrorText);

    public static string Hint(int index, double perimeter, string concrete, string rebar, string? error)
    {
        var c = CultureInfo.CurrentCulture;
        string s = string.Format(c, Loc.S("PunchingFemLiraHint", "ЛИРА, запись {0} таблицы «Арматура для контуров продавливания»: U = {1:0} мм"),
            index, perimeter * 1000);
        if (concrete.Length + rebar.Length > 0) s += $"; {concrete} / {rebar}";
        return error != null ? s + "\n" + error : s;
    }
}

/// <summary>
/// Окно параметров проверки продавливания по МКЭ (<c>punching_check</c>): схема и расчёт CSfea — источник усилий,
/// способ определения силы, бетон и привязки, поперечная арматура, режимы ядра, поиск узлов с таблицей и
/// переопределениями на узел; живой рисунок выбранного узла (контуры по геометрии из схемы).
/// </summary>
public sealed class PunchingFemCheckVM : ViewModelBase
{
    readonly DatabaseService _db;
    readonly IReadOnlyList<Material> _materials;
    readonly Dictionary<string, PunchingFemJointOverride> _overrides = new(StringComparer.Ordinal);
    FemSchema? _schema;
    string? _keepKind;
    PunchingFemAnalysisItem? _analysis;
    PunchingFemJointPickVM? _selectedJoint;
    bool _loading;
    /// <summary>Имя, подставленное новой проверке; пока пользователь его не менял, смена схемы подбирает свободное заново.</summary>
    string? _autoTag;

    /// <summary>Свободное имя новой проверки в схеме: «Продавливание», иначе «Продавливание (2)»… (как у прочих проверок).</summary>
    string FreeTag(FemSchema? schema) =>
        FemCheckAuthoring.FreeTag(_db.FemChecks, schema?.Id ?? 0, Loc.S("PunchingFemDefaultTag", "Продавливание"));

    public PunchingFemCheckVM(DatabaseService db, FemCheck? existing, FemSchema? schema = null)
    {
        _db = db;
        _materials = db.Materials.ToList();
        Concretes = [.. _materials.Where(m => m.Type == MatType.Concrete)];
        Rebars = [.. _materials.Where(m => m.Type is MatType.ReSteelF or MatType.ReSteelU)];
        Schemas = [.. db.FemSchemas];
        Existing = existing;
        var p = PunchingFemCheckParams.Parse(existing?.ParamsJson);
        bool isNew = existing == null;
        if (isNew)
            p = p with
            {
                ConcreteMaterialId = Concretes.FirstOrDefault()?.Id ?? 0,
                Reinforcement = p.Reinforcement with { MaterialId = Rebars.FirstOrDefault()?.Id ?? 0 },
            };
        foreach (var o in p.Overrides) _overrides[o.Node] = o;

        _loading = true;
        _schema = existing != null ? Schemas.FirstOrDefault(s => s.Id == existing.SchemaId) : schema ?? Schemas.FirstOrDefault();
        // Имя правимой проверки — как сохранено (пустое — ошибка при записи), у новой — свободное в схеме.
        _autoTag = isNew ? FreeTag(_schema) : null;
        Tag = existing?.Tag ?? _autoTag!;
        _keepKind = existing != null ? p.SourceKind : null;
        RefreshAnalyses(p.SourceRef);
        if (existing != null) KeepMissingSource(p);
        Method = p.Method;
        MomentsAreMloc = p.MomentsAreMloc;
        ConcreteFromSchema = p.ConcreteFromSchema;
        // Сохранённый материал не найден — поле пустое (служба скажет, если он нужен), а не молча первый в списке.
        Concrete = Concretes.FirstOrDefault(m => m.Id == p.ConcreteMaterialId) ?? (isNew ? Concretes.FirstOrDefault() : null);
        RbtManual = p.RbtOverride is not null;
        RbtManualValue = (p.RbtOverride ?? 1050) / 1000;
        DefaultAx = p.DefaultAx * 1000;
        DefaultAy = p.DefaultAy * 1000;
        var r = p.Reinforcement;
        SwEnabled = r.Enabled;
        Rebar = Rebars.FirstOrDefault(m => m.Id == r.MaterialId) ?? (isNew ? Rebars.FirstOrDefault() : null);
        Diameter = r.Diameter * 1000;
        Count = r.Count;
        Step = r.Step * 1000;
        ZoneEnabled = r.ZoneExtent is not null;
        Zone = (r.ZoneExtent ?? 0.3) * 1000;
        SwLayout = r.IsCross ? "cross" : "uniform";
        SwByRows = r.ByRows;
        FirstRow = (r.FirstRow ?? 0.07) * 1000; RowStep = r.RowStep * 1000; RowCount = r.RowCount;
        CrossXLines = r.CrossX.Lines; CrossXStep = r.CrossX.Step * 1000; CrossXPos = r.CrossX.Positive; CrossXNeg = r.CrossX.Negative;
        CrossYLines = r.CrossY.Lines; CrossYStep = r.CrossY.Step * 1000; CrossYPos = r.CrossY.Positive; CrossYNeg = r.CrossY.Negative;
        RswManual = r.RswOverride is not null;
        RswManualValue = (r.RswOverride ?? 170000) / 1000;
        var opt = p.Options;
        EccentricityX = opt.EccentricityX;
        EccentricityY = opt.EccentricityY;
        Wb = opt.Wb;
        Pylon = opt.Pylon;
        WallFigure = opt.WallFigure == "amd2" ? "amd2" : "amd1";
        HoleInfluence = opt.HoleInfluence;
        PylonReduced = opt.PylonReduced;
        AngleDeg = p.AngleDeg;
        EdgeInfluence = p.EdgeInfluence;
        WallRatio = p.WallRatio;
        LiraContour = p.LiraContour;
        PileShape = p.PileShape == "circle" ? "circle" : "square";
        PileSize = p.PileSize * 1000;
        _loading = false;

        FindJointsCommand = new RelayCommand(_ => FindJoints(), _ => _schema != null && !IsFinding);
        IncludeAllCommand = new RelayCommand(_ => { foreach (var j in Joints) j.Include = true; });
        ExcludeAllCommand = new RelayCommand(_ => { foreach (var j in Joints) j.Include = false; });
        LiraOnlyCommand = new RelayCommand(_ => { foreach (var j in Joints) j.Include = j.Lira != null; }, _ => HasLiraJoints);
        AttachAspCommand = new RelayCommand(_ =>
        {
            if (_schema != null && AttachLiraAsp?.Invoke(_schema) == true) StartFind(reloadAsp: true);
        }, _ => _schema != null && AttachLiraAsp != null && !_isFragment);
        CreateBarSectionsCommand = new RelayCommand(_ =>
        {
            if (_schema != null && CreateBarSections?.Invoke(_schema) == true) StartFind(reloadModel: true);
        }, _ => _schema != null && CreateBarSections != null && IsImportedSchema);
        LiraSetsCommand = new RelayCommand(async _ =>
        {
            if (_schema == null || CreateLiraForceSets == null || _liraBusy) return;
            _liraBusy = true;
            CommandManager.InvalidateRequerySuggested();
            try { await CreateLiraForceSets(_schema, ToParams(), LiraSetJoints()); }
            finally
            {
                _liraBusy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }, _ => _schema != null && CreateLiraForceSets != null && !_liraBusy && !IsFinding && !_isFragment && _analysis is { Id: < 0, Kind: FragmentMaskSet.SourceLira }
               && LiraSetJoints().Count > 0);
        if (_schema != null) FindJoints();
    }

    public FemCheck? Existing { get; }
    /// <summary>Схему можно выбрать только у новой проверки.</summary>
    public bool CanChangeSchema => Existing == null;
    public IReadOnlyList<FemSchema> Schemas { get; }
    public IReadOnlyList<Material> Concretes { get; }
    public IReadOnlyList<Material> Rebars { get; }
    public ObservableCollection<PunchingFemAnalysisItem> Analyses { get; } = [];
    public ObservableCollection<PunchingFemJointPickVM> Joints { get; } = [];

    public IReadOnlyList<PunchingChoice> Methods { get; } =
    [
        new("auto", Loc.S("PunchingFemMethodAuto", "авто: CSfea — разрез, импорт — колонны")),
        new("contour", Loc.S("PunchingFemMethodContour", "по разрезу основания (силы КЭ)")),
        new("column", Loc.S("PunchingFemMethodColumn", "по колоннам минус нагрузка основания")),
    ];
    public IReadOnlyList<PunchingChoice> EccentricityModes { get; } =
    [
        new("loading", Loc.S("PunchingEcc_loading", "догружающий")), new("unloading", Loc.S("PunchingEcc_unloading", "разгружающий")),
        new("auto", Loc.S("PunchingEcc_auto", "по знаку")), new("ignore", Loc.S("PunchingEcc_ignore", "не учитывать"))
    ];
    public IReadOnlyList<PunchingChoice> WbModes { get; } =
        [new("minimum", Loc.S("PunchingWb_minimum", "наименьший")), new("stress_side", Loc.S("PunchingWb_stress_side", "по стороне напряжений"))];
    public IReadOnlyList<PunchingChoice> PylonModes { get; } =
        [new("auto", Loc.S("PunchingPylon_auto", "автоматически (Lmax > 2Lmin + h0)")), new("off", Loc.S("PunchingPylon_off", "не рассматривать"))];
    /// <summary>Редакция рис. 6.2 СП 430 для углов стен.</summary>
    public IReadOnlyList<PunchingChoice> WallFigures { get; } =
    [
        new("amd1", Loc.S("PunchingWallFigure_amd1", "СП 430 с Изм. № 1 (действующая)")),
        new("amd2", Loc.S("PunchingWallFigure_amd2", "проект Изм. № 2 (справочно)"))
    ];

    // ── Поля ───────────────────────────────────────────────────────────────

    string _tag = "", _method = "auto", _eccX = "loading", _eccY = "loading", _wb = "minimum", _pylon = "auto", _wallFigure = "amd1";
    bool _mloc = true, _concreteFromSchema = true, _rbtManual, _swEnabled, _zoneEnabled, _rswManual, _pylonReduced;
    double _rbtManualValue, _defaultAx, _defaultAy, _diameter, _step, _zone, _rswManualValue, _holeInfluence = 6, _angle = 10, _edgeInfluence = 6, _wallRatio = 4;
    int _count = 2;
    Material? _concrete, _rebar;

    public string Tag { get => _tag; set => SetField(ref _tag, value); }

    public FemSchema? Schema
    {
        get => _schema;
        set
        {
            if (!SetField(ref _schema, value)) return;
            if (_autoTag != null && Tag == _autoTag) Tag = _autoTag = FreeTag(value);
            RefreshAnalyses(null);
            Joints.Clear();
            if (value != null) FindJoints();
        }
    }

    public PunchingFemAnalysisItem? Analysis { get => _analysis; set => SetField(ref _analysis, value); }
    public bool HasNoAnalyses => !Analyses.Any(a => a.Id != 0);

    public string Method { get => _method; set => SetField(ref _method, value); }
    public bool MomentsAreMloc { get => _mloc; set => SetField(ref _mloc, value); }
    public bool ConcreteFromSchema { get => _concreteFromSchema; set { if (SetField(ref _concreteFromSchema, value)) Preview(); } }
    public Material? Concrete { get => _concrete; set { if (SetField(ref _concrete, value)) Preview(); } }
    public bool RbtManual { get => _rbtManual; set { if (SetField(ref _rbtManual, value)) Preview(); } }
    /// <summary>Rbt вручную, МПа.</summary>
    public double RbtManualValue { get => _rbtManualValue; set { if (SetField(ref _rbtManualValue, value)) Preview(); } }
    /// <summary>Привязки по умолчанию, мм.</summary>
    public double DefaultAx { get => _defaultAx; set { if (SetField(ref _defaultAx, value)) Refind(); } }
    public double DefaultAy { get => _defaultAy; set { if (SetField(ref _defaultAy, value)) Refind(); } }
    public bool SwEnabled { get => _swEnabled; set { if (SetField(ref _swEnabled, value)) Preview(); } }
    public Material? Rebar { get => _rebar; set { if (SetField(ref _rebar, value)) Preview(); } }
    public double Diameter { get => _diameter; set { if (SetField(ref _diameter, value)) Preview(); } }
    public int Count { get => _count; set { if (SetField(ref _count, value)) Preview(); } }
    public double Step { get => _step; set { if (SetField(ref _step, value)) Preview(); } }
    public bool ZoneEnabled { get => _zoneEnabled; set { if (SetField(ref _zoneEnabled, value)) Preview(); } }
    public double Zone { get => _zone; set { if (SetField(ref _zone, value)) Preview(); } }
    public bool RswManual { get => _rswManual; set { if (SetField(ref _rswManual, value)) Preview(); } }

    /// <summary>Раскладки поперечной арматуры.</summary>
    public IReadOnlyList<PunchingChoice> SwLayouts { get; } =
    [
        new("uniform", Loc.S("PunchingSwLayout_uniform", "равномерно вдоль контура")),
        new("cross", Loc.S("PunchingSwLayout_cross", "крестообразно у осей площадки (рис. 8.11г)"))
    ];
    string _swLayout = "uniform";
    bool _swByRows, _crossXPos = true, _crossXNeg = true, _crossYPos = true, _crossYNeg = true;
    double _firstRow = 70, _rowStep = 60, _crossXStep = 100, _crossYStep = 100;
    int _rowCount = 5, _crossXLines = 3, _crossYLines = 3;
    public string SwLayout { get => _swLayout; set { if (SetField(ref _swLayout, value)) { OnPropertyChanged(nameof(IsSwCross)); OnPropertyChanged(nameof(IsSwUniform)); Preview(); } } }
    public bool IsSwCross => SwLayout == "cross";
    public bool IsSwUniform => !IsSwCross;
    /// <summary>Ряды поперёк контура (проверка п. 10.3.17); при включении — по h0 выбранного узла (с капителью — h0 + hc).</summary>
    public bool SwByRows
    {
        get => _swByRows;
        set
        {
            if (value && !_swByRows && !_loading)
            {
                var (s1, sd, nr) = PunchingParamsVM.DefaultRows(_selectedJoint?.SwH0 ?? 0.2);
                _firstRow = s1 * 1000; _rowStep = sd * 1000; _rowCount = nr;
                OnPropertyChanged(nameof(FirstRow)); OnPropertyChanged(nameof(RowStep)); OnPropertyChanged(nameof(RowCount));
            }
            if (SetField(ref _swByRows, value)) { OnPropertyChanged(nameof(SwLegacy)); Preview(); }
        }
    }
    public bool SwLegacy => !SwByRows;
    /// <summary>s1, sd, мм; число рядов.</summary>
    public double FirstRow { get => _firstRow; set { if (SetField(ref _firstRow, value)) Preview(); } }
    public double RowStep { get => _rowStep; set { if (SetField(ref _rowStep, value)) Preview(); } }
    public int RowCount { get => _rowCount; set { if (SetField(ref _rowCount, value)) Preview(); } }
    /// <summary>Лучи креста вдоль осей узла (местные оси сечения колонны): линии, шаг (мм), стороны.</summary>
    public int CrossXLines { get => _crossXLines; set { if (SetField(ref _crossXLines, value)) { OnPropertyChanged(nameof(CrossXWidthText)); Preview(); } } }
    public double CrossXStep { get => _crossXStep; set { if (SetField(ref _crossXStep, value)) { OnPropertyChanged(nameof(CrossXWidthText)); Preview(); } } }
    public bool CrossXPos { get => _crossXPos; set { if (SetField(ref _crossXPos, value)) Preview(); } }
    public bool CrossXNeg { get => _crossXNeg; set { if (SetField(ref _crossXNeg, value)) Preview(); } }
    public int CrossYLines { get => _crossYLines; set { if (SetField(ref _crossYLines, value)) { OnPropertyChanged(nameof(CrossYWidthText)); Preview(); } } }
    public double CrossYStep { get => _crossYStep; set { if (SetField(ref _crossYStep, value)) { OnPropertyChanged(nameof(CrossYWidthText)); Preview(); } } }
    public bool CrossYPos { get => _crossYPos; set { if (SetField(ref _crossYPos, value)) Preview(); } }
    public bool CrossYNeg { get => _crossYNeg; set { if (SetField(ref _crossYNeg, value)) Preview(); } }
    public string CrossXWidthText => string.Format(CultureInfo.CurrentCulture, Loc.S("PunchingCrossWidth", "Lsw = {0:0} мм"), Math.Max(0, CrossXLines - 1) * CrossXStep);
    public string CrossYWidthText => string.Format(CultureInfo.CurrentCulture, Loc.S("PunchingCrossWidth", "Lsw = {0:0} мм"), Math.Max(0, CrossYLines - 1) * CrossYStep);
    public double RswManualValue { get => _rswManualValue; set { if (SetField(ref _rswManualValue, value)) Preview(); } }
    public string EccentricityX { get => _eccX; set => SetField(ref _eccX, value); }
    public string EccentricityY { get => _eccY; set => SetField(ref _eccY, value); }
    public string Wb { get => _wb; set => SetField(ref _wb, value); }
    public string Pylon { get => _pylon; set { if (SetField(ref _pylon, value)) Preview(); } }
    /// <summary>Редакция рис. 6.2 у углов стен: "amd1" | "amd2"; меняет основание пирамиды узла — поиск заново.</summary>
    public string WallFigure { get => _wallFigure; set { if (SetField(ref _wallFigure, value)) Refind(); } }
    public double HoleInfluence { get => _holeInfluence; set { if (SetField(ref _holeInfluence, value)) Refind(); } }
    public bool PylonReduced { get => _pylonReduced; set => SetField(ref _pylonReduced, value); }
    public double AngleDeg { get => _angle; set { if (SetField(ref _angle, value)) Refind(); } }
    public double EdgeInfluence { get => _edgeInfluence; set { if (SetField(ref _edgeInfluence, value)) Refind(); } }
    public double WallRatio { get => _wallRatio; set { if (SetField(ref _wallRatio, value)) Refind(); } }

    string _pileShape = "square";
    double _pileSize = 300;
    /// <summary>Формы сечения свай-точек.</summary>
    public IReadOnlyList<PunchingChoice> PileShapes { get; } =
        [new("square", Loc.S("PunchingFemPile_square", "квадрат")), new("circle", Loc.S("PunchingFemPile_circle", "круг"))];
    /// <summary>Сечение свай-точек (опора узла плиты без стержня): "square" | "circle"; меняет грузовую площадь — поиск заново.</summary>
    public string PileShape { get => _pileShape; set { if (SetField(ref _pileShape, value == "circle" ? "circle" : "square")) Refind(); } }
    /// <summary>Сторона квадрата или диаметр свай-точек, мм.</summary>
    public double PileSize { get => _pileSize; set { if (SetField(ref _pileSize, value) && value > 0) Refind(); } }

    bool _liraContour;
    /// <summary>
    /// Основной контур на h0/2 — контур ЛИРЫ из приложенного *.asp (узлам без записи ЛИРЫ — контур OpenCS); узлу можно
    /// задать своё в столбце «Контур».
    /// </summary>
    public bool LiraContour { get => _liraContour; set { if (SetField(ref _liraContour, value)) { OnPropertyChanged(nameof(CanLiraContour)); Preview(); } } }
    /// <summary>Флажок доступен, когда есть узлы ЛИРЫ; включённый — всегда, чтобы его можно было снять.</summary>
    public bool CanLiraContour => HasLiraJoints || _liraContour;

    public PunchingFemJointPickVM? SelectedJoint { get => _selectedJoint; set { if (SetField(ref _selectedJoint, value)) Preview(); } }

    /// <summary>Сводка поиска узлов.</summary>
    public string JointsSummary { get; private set; } = "";
    /// <summary>Сцена живого рисунка выбранного узла (без усилий — только контуры).</summary>
    public PunchingScene? Scene { get; private set; }
    /// <summary>Пояснение к рисунку или ошибка исходных данных узла.</summary>
    public string PreviewText { get; private set; } = "";
    public string ErrorText { get; private set; } = "";
    public bool HasErrors => ErrorText.Length > 0;

    public ICommand FindJointsCommand { get; }
    public ICommand IncludeAllCommand { get; }
    public ICommand ExcludeAllCommand { get; }
    /// <summary>Включить в проверку только узлы, которые считала ЛИРА (по приложенному *.asp).</summary>
    public ICommand LiraOnlyCommand { get; }
    /// <summary>Приложить к схеме *.asp ЛИРЫ (та же загрузка, что в меню схемы).</summary>
    public ICommand AttachAspCommand { get; }

    /// <summary>Загрузка *.asp к схеме (окно выбора файла и сверка, как в меню схемы); true — файл приложен.</summary>
    public Func<FemSchema, bool>? AttachLiraAsp { get; set; }

    /// <summary>
    /// Наборы усилий продавливания из открытой ЛИРЫ (РСУ, РСН, загружения) и пакетные задачи для включённых узлов с
    /// колоннами; источник проверки — снимок результатов ЛИРЫ.
    /// </summary>
    public ICommand LiraSetsCommand { get; }

    /// <summary>Создание наборов из ЛИРЫ: схема, параметры формы, узлы.</summary>
    public Func<FemSchema, PunchingFemCheckParams, IReadOnlyList<PunchingFemJoint>, Task>? CreateLiraForceSets { get; set; }

    /// <summary>Идёт чтение ЛИРЫ и создание наборов.</summary>
    bool _liraBusy;

    /// <summary>Включённые проверяемые узлы со стержнями колонн.</summary>
    List<PunchingFemJoint> LiraSetJoints() => Joints.Where(j => j.Include && j.Checkable && j.Joint.Bars.Count > 0).Select(j => j.Joint).ToList();

    /// <summary>Сечения стержней импортной схемы по жёсткостям (меню схемы «Создать сечения стержней по данным …»); true — назначены.</summary>
    public Func<FemSchema, bool>? CreateBarSections
    {
        get => _createBarSections;
        set { _createBarSections = value; OnPropertyChanged(nameof(CanOfferBarSections)); }
    }
    Func<FemSchema, bool>? _createBarSections;
    /// <summary>Создать сечения стержней импортной схемы и найти узлы заново.</summary>
    public ICommand CreateBarSectionsCommand { get; }

    /// <summary>Схема импортирована из ЛИРЫ или SCAD (сечения стержней можно создать по жёсткостям).</summary>
    bool IsImportedSchema => _schema?.SourceType is "lira" or "scad";

    /// <summary>
    /// Узлы, где у стержней нет бетонного сечения с контуром: пояснение, что делать (у импортной схемы — создать сечения
    /// по жёсткостям, у своей — назначить сечение); пусто — таких узлов нет.
    /// </summary>
    public string BarSectionsHint { get; private set; } = "";
    public bool HasBarSectionsHint => BarSectionsHint.Length > 0;
    /// <summary>Кнопка «Создать сечения стержней…» видна у импортной схемы.</summary>
    public bool CanOfferBarSections => HasBarSectionsHint && IsImportedSchema && CreateBarSections != null;

    void UpdateBarSectionsHint(IReadOnlyList<PunchingFemJoint> joints)
    {
        int n = joints.Count(j => j.NoCheck == PunchingFemNoCheck.AreaUnknown);
        var c = CultureInfo.CurrentCulture;
        BarSectionsHint = n == 0 ? ""
            : IsImportedSchema
                ? string.Format(c, Loc.S("PunchingFemBarSectionsHintImport",
                    "У колонн {0} узлов нет бетонных сечений — грузовая площадь неизвестна, узлы не проверяются. У импортной схемы стержни несут только жёсткости: создайте сечения по ним кнопкой «Создать сечения стержней…» (то же, что пункт меню схемы «{1}»). Назначать колоннам сечение вручную не нужно — размеры возьмутся из жёсткостей."),
                    n, Loc.S(_schema!.SourceType == "scad" ? "FemSchemaCreateScadBarSections" : "FemSchemaCreateLiraBarSections").TrimEnd('…'))
                : string.Format(c, Loc.S("PunchingFemBarSectionsHintOwn",
                    "У колонн {0} узлов нет бетонных сечений — грузовая площадь неизвестна, узлы не проверяются. Назначьте сечение стержням колонн в схеме."), n);
        OnPropertyChanged(nameof(BarSectionsHint));
        OnPropertyChanged(nameof(HasBarSectionsHint));
        OnPropertyChanged(nameof(CanOfferBarSections));
    }

    /// <summary>Строка о *.asp ЛИРЫ: файл и сколько узлов сопоставлено, или подсказка приложить.</summary>
    public string LiraAspText { get; private set; } = "";
    /// <summary>В найденных узлах есть узлы ЛИРЫ.</summary>
    public bool HasLiraJoints => Joints.Any(j => j.Lira != null);

    // ── Логика ─────────────────────────────────────────────────────────────

    void RefreshAnalyses(string? keepRef)
    {
        Analyses.Clear();
        if (_schema != null)
            foreach (var a in _db.GetFemAnalyses(_schema.Id).Where(a => a.Kind is FemCsfeaRunner.LinearAnalysisKind or FemCsfeaRunner.AnalysisKind))
                Analyses.Add(new PunchingFemAnalysisItem(a.Id,
                    a.Tag + (a.ResultId == null ? " " + Loc.S("PunchingFemAnalysisNoResult", "(не рассчитана)") : "")
                         + (a.Kind == FemCsfeaRunner.LinearAnalysisKind ? " — " + Loc.S("PunchingFemLinear", "линейный") : " — " + Loc.S("PunchingFemSecant", "секущий")),
                    a.Kind));
        // Снимки результатов программ (вложения схемы) — источник для импортированных схем.
        if (_schema != null)
            foreach (var (kind, label) in new[] { (FragmentMaskSet.SourceLira, "ЛИРА-САПР"), (FragmentMaskSet.SourceScad, "SCAD") })
                if (_db.GetFemSchemaSourceFile(_schema.Id, StoreyFragmentMaskService.SnapshotFileKind(kind)) is { } file)
                    Analyses.Add(new PunchingFemAnalysisItem(kind == FragmentMaskSet.SourceLira ? -1 : -2,
                        string.Format(CultureInfo.CurrentCulture, Loc.S("PunchingFemSnapshotSource", "Снимок результатов {0} ({1})"), label,
                            file.ImportedAt.Replace('T', ' ')), kind));
        Analysis = Analyses.FirstOrDefault(a => a.Kind == _keepKind && (a.Id < 0 || a.Id.ToString(CultureInfo.InvariantCulture) == keepRef))
                   ?? Analyses.FirstOrDefault(a => a.Id.ToString(CultureInfo.InvariantCulture) == keepRef)
                   ?? Analyses.FirstOrDefault(a => !a.Label.Contains('(') || a.Id < 0) ?? Analyses.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoAnalyses));
    }

    /// <summary>
    /// Источник правимой проверки не найден (постановку удалили, снимок не приложен): в списке — строка «не найден» и она
    /// выбрана; иначе окно молча подставило бы другой расчёт, и любая правка сменила бы источник. Запись с ней — ошибка.
    /// </summary>
    void KeepMissingSource(PunchingFemCheckParams p)
    {
        bool found = p.IsCsfea
            ? Analyses.Any(a => a.Id > 0 && a.Id.ToString(CultureInfo.InvariantCulture) == p.SourceRef)
            : Analyses.Any(a => a.Id < 0 && a.Kind == p.SourceKind);
        if (found) return;
        var missing = new PunchingFemAnalysisItem(0, Loc.S("PunchingFemSourceMissing"), p.SourceKind);
        Analyses.Insert(0, missing);
        Analysis = missing;
        OnPropertyChanged(nameof(HasNoAnalyses));
    }

    void Refind()
    {
        if (!_loading && _schema != null) FindJoints();
    }

    /// <summary>Поиск узлов схемы с текущими настройками; включение и переопределения узлов сохраняются.</summary>
    /// <remarks>Не ждёт окончания: поиск идёт в фоне (<see cref="Finding"/>).</remarks>
    public void FindJoints() => StartFind();

    /// <summary>Последний запущенный поиск узлов (для ожидания в тестах и перед действиями с узлами).</summary>
    public Task Finding { get; private set; } = Task.CompletedTask;

    void StartFind(bool reloadModel = false, bool reloadAsp = false) => Finding = FindJointsAsync(reloadModel, reloadAsp);

    /// <summary>Модель сетки схемы <see cref="_cacheSchemaId"/> — без перечитывания при смене настроек поиска.</summary>
    PunchingFemModel? _cachedModel;
    /// <summary>Подбор ЛИРЫ (*.asp) схемы <see cref="_cacheSchemaId"/>; <see cref="_aspCached"/> — уже прочитан (в т. ч. «нет файла»).</summary>
    (string FileName, CScore.Import.LiraAspFile? File, string? Error)? _cachedAsp;
    bool _aspCached;
    int _cacheSchemaId;
    /// <summary>Номер последнего запроса поиска: результат устаревшего запроса отбрасывается.</summary>
    int _findVersion;

    /// <summary>Идёт поиск узлов (в фоне).</summary>
    public bool IsFinding { get; private set; }

    /// <summary>
    /// Поиск узлов в фоне: сетка схемы и *.asp ЛИРЫ читаются один раз на схему, при смене настроек поиска — только
    /// поиск по готовой модели. Пока идёт поиск, сводка — «Поиск узлов…»; результат устаревшего запроса отбрасывается.
    /// </summary>
    /// <param name="reloadModel">Перечитать сетку (после создания сечений стержней).</param>
    /// <param name="reloadAsp">Перечитать *.asp (после «Приложить *.asp…»).</param>
    async Task FindJointsAsync(bool reloadModel, bool reloadAsp)
    {
        if (_schema is not { } schema) return;
        foreach (var j in Joints) if (j.ToOverride(Common()) is { } o) _overrides[j.Node] = o; else _overrides.Remove(j.Node);
        if (_cacheSchemaId != schema.Id) { _cacheSchemaId = schema.Id; reloadModel = reloadAsp = true; }
        if (reloadModel) _cachedModel = null;
        if (reloadAsp) { _cachedAsp = null; _aspCached = false; }
        int version = ++_findVersion;
        SetFinding(true);
        var options = ToParams().FinderOptions;
        var model = _cachedModel;
        bool aspCached = _aspCached;
        var cachedAsp = _cachedAsp;
        PunchingFemSchemaData data;
        (string FileName, CScore.Import.LiraAspFile? File, string? Error)? asp;
        bool isFragment;
        try
        {
            (data, asp, isFragment) = await Task.Run(() =>
            {
                var m = model ?? PunchingFemService.BuildModel(_db, schema.Id);
                var d = PunchingFemService.Load(schema, m, options);
                var a = aspCached ? cachedAsp : PunchingFemService.LoadLiraAsp(_db, schema.Id);
                return (d, a, _db.GetFemSchemaFragmentSource(schema.Id).IsFragment);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version != _findVersion) return;
            SetFinding(false);
            JointsSummary = string.Format(CultureInfo.CurrentCulture, Loc.S("PunchingFemFindError", "Узлы не найдены: {0}"), ex.Message);
            OnPropertyChanged(nameof(JointsSummary));
            return;
        }
        if (version != _findVersion || !ReferenceEquals(schema, _schema)) return;
        _cachedModel = data.Model;
        _cachedAsp = asp;
        _aspCached = true;
        _isFragment = isFragment;

        // Правки строк, сделанные во время поиска, не теряются.
        foreach (var j in Joints) if (j.ToOverride(Common()) is { } o) _overrides[j.Node] = o; else _overrides.Remove(j.Node);
        string? keep = _selectedJoint?.Node;
        Joints.Clear();
        foreach (var joint in data.Joints)
        {
            var row = new PunchingFemJointPickVM(joint, _overrides.GetValueOrDefault(joint.NodeTag));
            row.Changed += () => { if (row == _selectedJoint) Preview(); };
            row.PileChanged += Refind;
            Joints.Add(row);
        }
        int noCheck = data.Joints.Count(j => j.NoCheck != null);
        JointsSummary = data.Joints.Count == 0
            ? Loc.S("PunchingFemNoJoints", "Узлов «колонна — плита» не найдено: нужен стержень под углом к горизонтальной плите с концом в её узле или в теле АЖТ.")
            : string.Format(CultureInfo.CurrentCulture, Loc.S("PunchingFemJointsFound", "Найдено узлов: {0}, из них не проверяются по геометрии: {1}, плит: {2}. При расчёте без проверки останутся и узлы без усилий в результате."),
                data.Joints.Count, noCheck, data.Slabs.Count(s => data.Joints.Any(j => j.SlabIndex == s.Index)));
        UpdateBarSectionsHint(data.Joints);
        MatchLira(data.Joints, asp);
        SetFinding(false);
        OnPropertyChanged(nameof(JointsSummary));
        SelectedJoint = Joints.FirstOrDefault(j => j.Node == keep) ?? Joints.FirstOrDefault(j => j.Checkable) ?? Joints.FirstOrDefault();
        if (_nodeSearch.Length > 0) ApplyNodeSearch();
    }

    void SetFinding(bool value)
    {
        IsFinding = value;
        OnPropertyChanged(nameof(IsFinding));
        if (value)
        {
            JointsSummary = Loc.S("PunchingFemFinding", "Поиск узлов «колонна — плита»…");
            OnPropertyChanged(nameof(JointsSummary));
        }
        CommandManager.InvalidateRequerySuggested();
    }

    // ── Поиск узла по номеру ───────────────────────────────────────────────

    string _nodeSearch = "";
    /// <summary>Номер узла для перехода в таблице: точное совпадение, иначе первый узел, начинающийся с введённого.</summary>
    public string NodeSearch
    {
        get => _nodeSearch;
        set { if (SetField(ref _nodeSearch, (value ?? "").Trim())) ApplyNodeSearch(); }
    }
    /// <summary>Введённого номера нет среди найденных узлов.</summary>
    public bool NodeSearchMissing { get; private set; }

    void ApplyNodeSearch()
    {
        var hit = PunchingFemNodeSearch.Find(Joints, j => j.Node, _nodeSearch);
        if (hit != null) SelectedJoint = hit;
        NodeSearchMissing = _nodeSearch.Length > 0 && hit == null && !IsFinding;
        OnPropertyChanged(nameof(NodeSearchMissing));
    }

    bool _isFragment;

    /// <summary>Сопоставить найденные узлы с узлами продавливания ЛИРЫ из *.asp схемы.</summary>
    void MatchLira(IReadOnlyList<PunchingFemJoint> joints, (string FileName, CScore.Import.LiraAspFile? File, string? Error)? asp)
    {
        var c = CultureInfo.CurrentCulture;
        var match = PunchingFemService.MatchLira(asp?.File, joints);
        foreach (var j in Joints) j.SetLira(match.ByNode.GetValueOrDefault(j.Node));
        LiraAspText = asp switch
        {
            null => _isFragment
                ? Loc.S("PunchingFemLiraNoAspFragment", "Подбор ЛИРЫ (*.asp) не приложен к исходной схеме фрагмента — сверки с ЛИРОЙ нет.")
                : Loc.S("PunchingFemLiraNoAsp", "Подбор ЛИРЫ (*.asp) к схеме не приложен — приложите его, чтобы сверить узлы с ЛИРОЙ."),
            { Error: { } e } => string.Format(c, Loc.S("PunchingFemLiraAspError", "Подбор ЛИРЫ {0} не прочитан: {1}"), asp.Value.FileName, e),
            { File.Punching.Count: 0 } => string.Format(c, Loc.S("PunchingFemLiraAspNoPunching", "В подборе ЛИРЫ {0} нет узлов продавливания."), asp.Value.FileName),
            _ => string.Format(c, Loc.S("PunchingFemLiraAspMatched", "ЛИРА ({0}): узлов продавливания {1}, сопоставлено {2}{3}."),
                asp.Value.FileName, asp.Value.File!.Punching.Count, match.ByNode.Count,
                match.Unmatched.Count > 0 ? string.Format(c, Loc.S("PunchingFemLiraAspUnmatched", ", без пары {0}"), match.Unmatched.Count) : ""),
        };
        OnPropertyChanged(nameof(LiraAspText));
        OnPropertyChanged(nameof(HasLiraJoints));
        OnPropertyChanged(nameof(CanLiraContour));
        CommandManager.InvalidateRequerySuggested();
    }

    PunchingReinforcementParams Common() => new()
    {
        Enabled = SwEnabled, MaterialId = Rebar?.Id ?? 0, Diameter = Diameter / 1000, Count = Count, Step = Step / 1000,
        ZoneExtent = ZoneEnabled ? Zone / 1000 : null, RswOverride = RswManual ? RswManualValue * 1000 : null,
        Layout = SwLayout, FirstRow = SwByRows ? FirstRow / 1000 : null, RowStep = RowStep / 1000, RowCount = RowCount,
        CrossX = new PunchingCrossArmParams { Lines = CrossXLines, Step = CrossXStep / 1000, Positive = CrossXPos, Negative = CrossXNeg },
        CrossY = new PunchingCrossArmParams { Lines = CrossYLines, Step = CrossYStep / 1000, Positive = CrossYPos, Negative = CrossYNeg },
    };

    /// <summary>Параметры проверки по форме.</summary>
    public PunchingFemCheckParams ToParams()
    {
        var common = Common();
        var overrides = new Dictionary<string, PunchingFemJointOverride>(_overrides, StringComparer.Ordinal);
        foreach (var j in Joints)
            if (j.ToOverride(common) is { } o) overrides[j.Node] = o;
            else overrides.Remove(j.Node);
        return new PunchingFemCheckParams
        {
            SourceKind = _analysis?.Kind switch
            {
                FemCsfeaRunner.AnalysisKind => FragmentMaskSet.SourceCsfeaSecant,
                FragmentMaskSet.SourceLira => FragmentMaskSet.SourceLira,
                FragmentMaskSet.SourceScad => FragmentMaskSet.SourceScad,
                _ => FragmentMaskSet.SourceCsfeaLinear,
            },
            SourceRef = _analysis is { Id: > 0 } a ? a.Id.ToString(CultureInfo.InvariantCulture) : "",
            Method = Method, MomentsAreMloc = MomentsAreMloc, ConcreteFromSchema = ConcreteFromSchema,
            ConcreteMaterialId = Concrete?.Id ?? 0, RbtOverride = RbtManual ? RbtManualValue * 1000 : null,
            DefaultAx = DefaultAx / 1000, DefaultAy = DefaultAy / 1000, Reinforcement = common,
            Options = new PunchingOptionParams
            {
                EccentricityX = EccentricityX, EccentricityY = EccentricityY, Wb = Wb, Pylon = Pylon, HoleInfluence = HoleInfluence,
                PylonReduced = PylonReduced, WallFigure = WallFigure,
            },
            AngleDeg = AngleDeg, EdgeInfluence = EdgeInfluence, WallRatio = WallRatio, LiraContour = LiraContour,
            PileShape = PileShape, PileSize = PileSize / 1000,
            Overrides = overrides.Values.OrderBy(o => o.Node, FemNodeRigidBodies.TagComparer).ToList(),
        };
    }

    /// <summary>
    /// Проверка черновика службой (<see cref="FemCheckAuthoring.Validate"/>) с путями полей документа; без схемы —
    /// одна ошибка <c>schema</c>.
    /// </summary>
    public List<FieldError> Validate(FemCheck draft) => _schema == null
        ? [new FieldError("schema", Loc.S("PunchingFemErrNoSchema", "Не выбрана схема."))]
        : FemCheckAuthoring.Validate(FemCheckRefs.Of(_db, _schema), draft);

    /// <summary>
    /// Черновик проверки по форме: копия правимой (Id, результат) или новая. Сохранённую проверку окно не меняет —
    /// запись и сброс результата делает <see cref="FemCheckAuthoring.Save"/>.
    /// </summary>
    public FemCheck BuildDraft()
    {
        var d = Existing != null ? FemCheckAuthoring.Copy(Existing) : new FemCheck();
        d.SchemaId = _schema?.Id ?? d.SchemaId;
        d.MemberId = 0;
        d.ElementId = null;
        d.NormCode = PunchingFemCheckParams.NormCode;
        d.Tag = Tag.Trim();
        d.ParamsJson = ToParams().ToJson();
        d.ForceSetIdsJson = "[]";
        return d;
    }

    /// <summary>Живой рисунок выбранного узла: контуры по геометрии узла с параметрами формы, без усилий.</summary>
    void Preview()
    {
        if (_loading) return;
        Scene = null;
        ErrorText = "";
        PreviewText = "";
        if (_selectedJoint is not { } pick)
        {
            Raise();
            return;
        }
        var joint = pick.Joint;
        if (joint.NoCheck != null)
        {
            ErrorText = pick.StatusText;
            Raise();
            return;
        }
        var p = ToParams();
        var zero = new PunchingFemForces(0, PunchingLoadSide.FromBelow, 0, 0, PunchingFemForceMethod.Column, null, null, null);
        var tp = PunchingFemService.TaskParams(joint, zero, p, _schema?.Tag ?? "", "");
        // Основной контур по ЛИРЕ — как в расчёте: контур пользователя «ЛИРА» вместо контуров OpenCS на h0/2.
        string contourLine = "";
        if (p.UsesLiraContour(joint.NodeTag))
        {
            var (liraContour, warning) = PunchingFemCheckRunner.LiraMainContour(joint, pick.Lira);
            if (liraContour != null) tp = PunchingFemCheckRunner.WithLiraContour(tp, liraContour);
            else if (warning != null) contourLine = "\n" + Loc.S("PunchingFemPreviewContourOpenCs", "Основной контур — OpenCS:") + " " + warning.Text;
        }
        var errors = tp.Validate();
        var strengths = PunchingRunner.ResolveStrengths(tp, _materials, CalcType.C, out var materialErrors,
            _db.LoadCalcSettings().PunchingSwClass);
        errors.AddRange(materialErrors);
        if (errors.Count > 0)
            ErrorText = string.Join("\n", errors.Distinct().Select(code => Loc.S("PunchingErr_" + code, code)));
        try
        {
            var input = tp.ToInput(Math.Max(strengths.Rbt, 1), strengths.Rsw);
            // Контуры ядра по геометрии узла без усилий: Кисп неизвестен до проверки — NaN (нейтральный цвет, без Кисп в подсказке).
            var check = PunchingChecker.Check(input, includeTrace: false);
            var geometryOnly = PunchingScene.From(input, check);
            Scene = geometryOnly with { Variants = geometryOnly.Variants.Select(v => v with { Utilization = double.NaN, Governs = false }).ToList() };
            var c = CultureInfo.CurrentCulture;
            if (tp.Options.CustomReplacesMain
                && check.Variants.FirstOrDefault(v => v.Variant.Kind == PunchingVariantKind.Custom && v.Variant.Zone == PunchingZone.Main) is { } lv)
                contourLine = "\n" + string.Format(c, Loc.S("PunchingFemPreviewContourLira", "Основной контур — ЛИРЫ (*.asp): u = {0:0} мм; контуры OpenCS на h0/2 не строятся."),
                    lv.Geometry.U * 1000);
            PreviewText = string.Format(c, Loc.S("PunchingFemPreview",
                    "Узел {0}: {1}, h = {2:0} мм, h0 = {3:0.#} мм, ax = {4:0}, ay = {5:0} мм{6}; бетон {7}. Усилия — из расчёта, Кисп — в результате проверки."),
                joint.NodeTag, joint.SectionLabel, tp.Slab.H * 1000, tp.H0 * 1000, tp.Slab.Ax * 1000, tp.Slab.Ay * 1000,
                joint.CoverDefault && pick.Ax == null ? " " + Loc.S("PunchingFemCoverDefault", "(по умолчанию)") : "",
                strengths.ConcreteTag.Length > 0 ? strengths.ConcreteTag : RbtManual ? Loc.S("PunchingManualValue", "задано вручную") : "—")
                + contourLine;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
        Raise();
    }

    bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    void Raise()
    {
        OnPropertyChanged(nameof(Scene));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasErrors));
    }
}
