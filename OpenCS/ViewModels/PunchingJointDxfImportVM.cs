using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CScore;
using CScore.Grids;
using CScore.Sp63Punching;
using CScore.Sp63Punching.Plan;
using OpenCS.Services;
using OpenCS.Services.Cad;
using OpenCS.Tasks;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Слой чертежа и его роль в импорте узлов.</summary>
public sealed class PunchingDxfLayerRow(string name, string role, Action changed) : ViewModelBase
{
    string _role = role;
    public string Name { get; } = name;

    /// <summary>Номер роли в <see cref="PunchingDxfRoles.All"/>.</summary>
    public int RoleIndex
    {
        get => Math.Max(0, PunchingDxfRoles.All.ToList().IndexOf(_role));
        set
        {
            var r = value >= 0 && value < PunchingDxfRoles.All.Count ? PunchingDxfRoles.All[value] : PunchingDxfRoles.None;
            if (r == _role) return;
            _role = r;
            OnPropertyChanged();
            changed();
        }
    }

    public string Role => _role;
}

/// <summary>Выбор сетки привязки: сетка проекта, «из этого DXF» или «без привязки».</summary>
public sealed record PunchingDxfGridChoice(int? Id, bool FromDxf, string Name) { public override string ToString() => Name; }

/// <summary>Строка таблицы кандидатов.</summary>
public sealed class PunchingDxfRowVM : ViewModelBase
{
    readonly Action _changed;

    public PunchingDxfRowVM(PunchingJointDxfRow row, CoordinateGrid? grid, Action changed)
    {
        Row = row;
        _changed = changed;
        Title = PunchingJointDxfText.Title(row, grid);
        Kind = PunchingJointDxfText.Kind(row);
        Rotation = PunchingJointDxfText.Rotation(row);
        Edges = PunchingJointDxfText.Edges(row);
        Holes = PunchingJointDxfText.Holes(row);
        Capital = PunchingJointDxfText.Capital(row);
        Rebar = PunchingJointDxfText.Rebar(row);
        WarningsText = PunchingJointDxfText.Warnings(row);
        ExistingText = row.Existing is null ? "" : PunchingJointLabel.Display(row.Existing, grid);
    }

    public PunchingJointDxfRow Row { get; }
    public bool Include { get => Row.Include; set { if (Row.Include == value) return; Row.Include = value; OnPropertyChanged(); _changed(); } }

    /// <summary>0 — заменить, 1 — копией, 2 — пропустить.</summary>
    public int ActionIndex
    {
        get => (int)Row.Action;
        set { if ((int)Row.Action == value || value < 0) return; Row.Action = (PunchingDxfConflict)value; OnPropertyChanged(); _changed(); }
    }

    public string Title { get; }
    public string Kind { get; }
    public string Rotation { get; }
    public string Edges { get; }
    public string Holes { get; }
    public string Capital { get; }
    public string Rebar { get; }
    public string WarningsText { get; }
    public bool HasWarnings => WarningsText.Length > 0;
    public bool HasConflict => Row.Existing is not null;
    public string ExistingText { get; }

    /// <summary>Ключ строки для сохранения выбора при пересчёте: начало узла с точностью до мм.</summary>
    public (long, long) Key => KeyOf(Row.Plan);
    public static (long, long) KeyOf(PunchingPlanJoint p) => ((long)Math.Round(p.Origin.X * 1000), (long)Math.Round(p.Origin.Y * 1000));
}

/// <summary>Фигура плана окна: ломаная в координатах чертежа (м) и роль слоя.</summary>
public sealed record PunchingDxfShape(IReadOnlyList<PlanPoint> Points, bool Closed, string Role);

/// <summary>
/// Окно «Импорт узлов продавливания из DXF»: роли слоёв (с догадкой по имени), шаблон, привязка, таблица кандидатов с
/// конфликтами, план и рисунок выбранного узла. Пакетный режим — запись отмеченных строк; одиночный (из окна узла) —
/// геометрия и положение выбранной строки для формы узла.
/// </summary>
public sealed class PunchingJointDxfImportVM : ViewModelBase
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    readonly DatabaseService _db;
    readonly PunchingJointDxfSource _source;
    readonly AcadImportSettings _settings;
    readonly List<CoordinateGrid> _projectGrids;
    readonly PunchingJointGeometry? _single;
    readonly LevelChoice _noLevel = new(null, Loc.S("PunchingJointNotSet", "— не задано —"));
    CoordinateGrid? _grid;
    PunchingDxfGridChoice _gridChoice;
    LevelChoice _level;
    int _unitIndex;
    double _h, _ax, _ay, _hc, _diameter, _step, _rowStep;
    double? _muPercent;
    Material? _concrete, _rebarMaterial;
    PunchingDxfRowVM? _selected;
    string _errorText = "", _fileWarnings = "", _summary = "";
    bool _analyzing, _pending;

    public PunchingJointDxfImportVM(DatabaseService db, PunchingJointDxfSource source, AcadImportSettings settings,
        IEnumerable<Material> materials, IEnumerable<PlateSection> plateSections, PunchingJointGeometry? single = null)
    {
        _db = db;
        _source = source;
        _settings = settings;
        _single = single;
        _projectGrids = db.GetCoordinateGrids(null);
        var mats = materials.ToList();
        Concretes = [.. mats.Where(m => m.Type == MatType.Concrete)];
        RebarMaterials = [.. mats.Where(m => m.Type is MatType.ReSteelF or MatType.ReSteelU)];
        PlateSections = [.. plateSections];
        TemplateJoints = [.. db.GetPunchingJoints()];
        _unitIndex = Math.Max(0, DxfFile.UnitIndexOf(source.MetersPerUnit));

        foreach (var l in source.Layers)
        {
            string role = settings.PunchingDxfLayerRoles.TryGetValue(l, out var r) && PunchingDxfRoles.All.Contains(r) ? r : PunchingDxfRoles.Guess(l);
            Layers.Add(new PunchingDxfLayerRow(l, role, () => { _fitNext = true; Reanalyze(); }));
        }
        RoleNames = [.. PunchingDxfRoles.All.Select(r => Loc.S("PjDxf_Role_" + (r.Length == 0 ? "none" : r)))];

        var t = single is not null ? PunchingJointDxfTemplate.From(single)
            : PunchingJointDxfTemplate.Parse(settings.PunchingDxfTemplateJson) ?? new PunchingJointDxfTemplate();
        SetTemplate(t);

        var grids = new List<PunchingDxfGridChoice> { new(null, false, Loc.S("PjDxf_GridNone")) };
        if (single is null) grids.Add(new(null, true, Loc.S("PjDxf_GridFromDxf")));
        grids.AddRange(_projectGrids.Select(g => new PunchingDxfGridChoice(g.Id, false, g.Name)));
        GridChoices = grids;
        _gridChoice = single is null && PunchingDxfRoles.HasAxes(LayerRoles()) ? grids[1]
            : _projectGrids.Count == 1 ? grids[^1] : grids[0];
        _level = _noLevel;
        Levels.Add(_noLevel);
        Analyze(defaultLevel: true);
    }

    // ── Списки и выбор ───────────────────────────────────────────────────

    public bool IsSingle => _single is not null;
    public bool IsBatch => _single is null;
    public string FileName => System.IO.Path.GetFileName(_source.Path);
    public ObservableCollection<PunchingDxfLayerRow> Layers { get; } = [];
    public IReadOnlyList<string> RoleNames { get; }
    public List<string> Units { get; } = DxfFile.UnitLabels();
    public int UnitIndex { get => _unitIndex; set { if (_unitIndex == value) return; _unitIndex = value; _fitNext = true; OnPropertyChanged(); Reanalyze(); } }
    double MetersPerUnit => DxfFile.UnitMeters[Math.Clamp(_unitIndex, 0, DxfFile.UnitMeters.Length - 1)];

    public IReadOnlyList<Material> Concretes { get; }
    public IReadOnlyList<Material> RebarMaterials { get; }
    public IReadOnlyList<PlateSection> PlateSections { get; }
    public IReadOnlyList<PunchingJoint> TemplateJoints { get; }

    // Поля шаблона — в мм (μ — в %), как в окне узла.
    public double H { get => _h; set => Set(ref _h, value); }
    public double Ax { get => _ax; set => Set(ref _ax, value); }
    public double Ay { get => _ay; set => Set(ref _ay, value); }
    /// <summary>μ, %; пусто — не задан (как у узла без μ).</summary>
    public string MuText
    {
        get => _muPercent is { } v ? v.ToString("0.###", CultureInfo.CurrentCulture) : "";
        set
        {
            string t = (value ?? "").Trim().Replace('.', ',');
            double? v = t.Length == 0 ? null : double.TryParse(t, NumberStyles.Float, Ru, out double d) && d >= 0 ? d : _muPercent;
            if (v == _muPercent) return;
            _muPercent = v;
            OnPropertyChanged();
            Reanalyze();
        }
    }
    public double Hc { get => _hc; set => Set(ref _hc, value); }
    public double Diameter { get => _diameter; set => Set(ref _diameter, value); }
    public double Step { get => _step; set => Set(ref _step, value); }
    public double RowStep { get => _rowStep; set => Set(ref _rowStep, value); }
    public Material? Concrete { get => _concrete; set => Set(ref _concrete, value); }
    public Material? RebarMaterial { get => _rebarMaterial; set => Set(ref _rebarMaterial, value); }

    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
        Reanalyze();
    }

    public IReadOnlyList<PunchingDxfGridChoice> GridChoices { get; }
    public PunchingDxfGridChoice? SelectedGrid
    {
        get => _gridChoice;
        set
        {
            if (value is null || value == _gridChoice) return;
            _gridChoice = value;
            _fitNext = true;
            OnPropertyChanged();
            Analyze(defaultLevel: true);
        }
    }

    /// <summary>Отметки выбранной сетки; первая — «— не задано —» (один и тот же объект, строки меняются на месте).</summary>
    public ObservableCollection<LevelChoice> Levels { get; } = [];
    public LevelChoice? SelectedLevel
    {
        get => _level;
        // null приходит от ComboBox при смене строк списка — не выбор пользователя.
        set { if (value is null || value == _level || !Levels.Contains(value)) return; _level = value; OnPropertyChanged(); Reanalyze(); }
    }

    public ObservableCollection<PunchingDxfRowVM> Rows { get; } = [];
    public PunchingDxfRowVM? SelectedRow
    {
        get => _selected;
        set { if (value == _selected) return; _selected = value; OnPropertyChanged(); OnPropertyChanged(nameof(SelectedScene)); OnPropertyChanged(nameof(SelectedIndex)); PreviewChanged?.Invoke(false); }
    }

    /// <summary>Номер выбранной строки (для плана); −1 — нет.</summary>
    public int SelectedIndex
    {
        get => _selected is null ? -1 : Rows.IndexOf(_selected);
        set => SelectedRow = value >= 0 && value < Rows.Count ? Rows[value] : null;
    }

    public string ErrorText { get => _errorText; private set { _errorText = value; OnPropertyChanged(); } }
    public string FileWarningsText { get => _fileWarnings; private set { _fileWarnings = value; OnPropertyChanged(); } }
    public string Summary { get => _summary; private set { _summary = value; OnPropertyChanged(); } }
    public bool CanAccept => ErrorText.Length == 0 && (IsSingle ? SelectedRow is not null : Rows.Any(r => r.Include));

    /// <summary>Изменился план (сетка, фигуры, кандидаты, выбор).</summary>
    public event Action<bool>? PreviewChanged;

    /// <summary>Следующий показ плана — «показать всё» (сменились сетка, единицы или роли слоёв).</summary>
    bool _fitNext = true;

    /// <summary>Подписи действий при конфликте: заменить, копией, пропустить.</summary>
    public IReadOnlyList<string> ActionNames { get; } = [Loc.S("PjDxf_ActionReplace"), Loc.S("PjDxf_ActionCopy"), Loc.S("PjDxf_ActionSkip")];

    /// <summary>Узлы проекта для шаблона с подписями.</summary>
    public IReadOnlyList<KeyValuePair<string, PunchingJoint>> TemplateJointItems =>
        [.. TemplateJoints.Select(j => new KeyValuePair<string, PunchingJoint>(PunchingJointLabel.Display(j, _projectGrids.FirstOrDefault(g => g.Id == j.GridId)), j))];

    /// <summary>Действие после выхода из текущей записи привязки; окно ставит отложенный вызов диспетчера, тесты — сразу.</summary>
    public Action<Action> DeferUi { get; set; } = a => a();

    // ── Данные плана ─────────────────────────────────────────────────────

    /// <summary>Сетка привязки (для плана; у сетки из DXF Id = 0 или Id заменяемой).</summary>
    public CoordinateGrid? Grid => _grid;

    /// <summary>Фигуры слоёв с ролями в координатах чертежа, м.</summary>
    public IReadOnlyList<PunchingDxfShape> Shapes()
    {
        var roles = LayerRoles();
        double m = MetersPerUnit;
        string Role(string layer) => roles.TryGetValue(layer, out var r) ? r : PunchingDxfRoles.None;
        var list = new List<PunchingDxfShape>();
        foreach (var p in _source.Snapshot.Paths)
            if (Role(p.Layer) is { Length: > 0 } r && r is not (PunchingDxfRoles.Axes or PunchingDxfRoles.Labels or PunchingDxfRoles.Levels))
                list.Add(new([.. p.Points.Select(q => new PlanPoint(q.X * m, q.Y * m))], p.Closed, r));
        foreach (var c in _source.Snapshot.Circles)
            if (Role(c.Layer) is { Length: > 0 } r && r is not (PunchingDxfRoles.Axes or PunchingDxfRoles.Labels or PunchingDxfRoles.Levels))
                list.Add(new(PunchingPlanGeometry.CirclePolygon(new PlanPoint(c.X * m, c.Y * m), c.R * m, 24), true, r));
        return list;
    }

    /// <summary>Рисунок узла выбранной строки (геометрия без расчёта); null — нет строки или геометрия не строится.</summary>
    public PunchingScene? SelectedScene
    {
        get
        {
            if (_selected is null) return null;
            try
            {
                var p = _selected.Row.Joint.Geometry.ApplyTo(new PunchingTaskParams());
                return PunchingScene.FromInput(p.ToInput(1000, 300000));
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }
    }

    // ── Шаблон ───────────────────────────────────────────────────────────

    void SetTemplate(PunchingJointDxfTemplate t)
    {
        _h = Mm(t.Slab.H); _ax = Mm(t.Slab.Ax); _ay = Mm(t.Slab.Ay);
        _muPercent = t.Mu is { } mu ? Math.Round(mu * 100, 6) : null;
        _hc = Mm(t.Hc); _diameter = Mm(t.RebarDiameter); _step = Mm(t.Step); _rowStep = Mm(t.RowStep);
        _concrete = Concretes.FirstOrDefault(c => c.Id == t.Slab.ConcreteMaterialId) ?? (Concretes.Count == 1 ? Concretes[0] : null);
        _rebarMaterial = RebarMaterials.FirstOrDefault(c => c.Id == t.RebarMaterialId) ?? RebarMaterials.FirstOrDefault();
        foreach (var n in new[] { nameof(H), nameof(Ax), nameof(Ay), nameof(MuText), nameof(Hc), nameof(Diameter), nameof(Step), nameof(RowStep), nameof(Concrete), nameof(RebarMaterial) })
            OnPropertyChanged(n);
    }

    /// <summary>Шаблон из полей окна (в м).</summary>
    public PunchingJointDxfTemplate Template()
    {
        var baseSlab = _single?.Slab ?? new PunchingSlabParams();
        return new PunchingJointDxfTemplate
        {
            Slab = baseSlab with { H = M(_h), Ax = M(_ax), Ay = M(_ay), ConcreteMaterialId = _concrete?.Id ?? 0 },
            Mu = _muPercent is { } p ? p / 100 : null,
            Hc = M(_hc),
            RebarMaterialId = _rebarMaterial?.Id ?? 0,
            RebarDiameter = M(_diameter),
            Step = M(_step),
            RowStep = M(_rowStep),
        };
    }

    /// <summary>Шаблон по узлу проекта.</summary>
    public void TakeFromJoint(PunchingJoint joint)
    {
        SetTemplate(PunchingJointDxfTemplate.From(joint.Geometry));
        Reanalyze();
    }

    /// <summary>h, привязки (по верхней арматуре) и бетон из плитного сечения — как в окне узла.</summary>
    public void TakeFromPlateSection(PlateSection s)
    {
        double? Cover(Func<PlateRebarLayer, double> area, Func<PlateRebarLayer, double> z)
        {
            var layers = s.RebarLayers.Where(l => area(l) > 0).ToList();
            return layers.Count == 0 ? null : s.H / 2 - layers.Max(z);
        }
        _h = Mm(s.H);
        if (Cover(l => l.Asx, l => l.Zsx) is double ax && ax > 0) _ax = Mm(ax);
        if (Cover(l => l.Asy, l => l.Zsy) is double ay && ay > 0) _ay = Mm(ay);
        if (Concretes.FirstOrDefault(m => m.Id == s.ConcreteMaterialId) is { } c) _concrete = c;
        foreach (var n in new[] { nameof(H), nameof(Ax), nameof(Ay), nameof(Concrete) }) OnPropertyChanged(n);
        Reanalyze();
    }

    // ── Разбор ───────────────────────────────────────────────────────────

    Dictionary<string, string> LayerRoles() =>
        Layers.Where(l => l.Role.Length > 0).ToDictionary(l => l.Name, l => l.Role, StringComparer.OrdinalIgnoreCase);

    /// <summary>Пересчёт после изменения; из записи привязки — отложенно и один раз.</summary>
    void Reanalyze()
    {
        if (_analyzing || _pending) return;
        _pending = true;
        DeferUi(() => { _pending = false; Analyze(defaultLevel: false); });
    }

    void Analyze(bool defaultLevel)
    {
        _analyzing = true;
        try
        {
            var errors = new List<string>();
            var roles = LayerRoles();
            // Сетка привязки.
            _grid = null;
            if (_gridChoice.FromDxf)
            {
                var (g, issues) = _source.AnalyzeGrid(roles, MetersPerUnit, System.IO.Path.GetFileNameWithoutExtension(_source.Path));
                if (g is null)
                    errors.Add(issues.Count > 0
                        ? string.Join("; ", issues.Select(i => string.Format(Loc.S("GridDxf_" + i.Code, i.Code + " {0}"), i.Arg)))
                        : Loc.S("PjDxf_ErrNoAxisLayers"));
                else _grid = PunchingJointDxfImport.PrepareDxfGrid(_db, g);
            }
            else if (_gridChoice.Id is { } id) _grid = _projectGrids.FirstOrDefault(g => g.Id == id);
            FillLevels(defaultLevel);

            if (!roles.ContainsValue(PunchingDxfRoles.Columns) && !roles.ContainsValue(PunchingDxfRoles.Walls))
                errors.Add(Loc.S("PjDxf_ErrNoSupports"));
            if (IsBatch && _concrete is null) errors.Add(Loc.S("PjDxf_ErrConcrete"));
            if (!(_h > 0) || !(M(_h) - 0.5 * M(_ax + _ay) > 0)) errors.Add(Loc.S("PjDxf_ErrH0"));

            var keep = Rows.ToDictionary(r => r.Key, r => (r.Include, r.ActionIndex));
            var selectedKey = _selected?.Key;
            Rows.Clear();
            _selected = null;
            var fileWarnings = new List<string>();
            if (errors.Count == 0 || errors.All(e => e == Loc.S("PjDxf_ErrConcrete")))
            {
                var t = Template();
                var plan = _source.AnalyzePlan(roles, MetersPerUnit, t, _grid);
                fileWarnings.AddRange(plan.Warnings.Select(w => w.Text));
                if (_source.Snapshot.Warnings.Count > 0) fileWarnings.AddRange(_source.Snapshot.Warnings.Distinct());
                var rows = PunchingJointDxfImport.Rows(_db, plan, t, _grid, _level.Id);
                foreach (var r in rows)
                {
                    var vm = new PunchingDxfRowVM(r, _grid, UpdateSummary);
                    if (keep.TryGetValue(vm.Key, out var k))
                    {
                        r.Include = k.Include;
                        if (r.Existing is not null) r.Action = (PunchingDxfConflict)k.ActionIndex;
                    }
                    Rows.Add(vm);
                }
                if (rows.Count == 0 && errors.Count == 0) errors.Add(Loc.S("PjDxf_ErrNoJoints"));
            }
            ErrorText = string.Join(Environment.NewLine, errors);
            FileWarningsText = string.Join(Environment.NewLine, fileWarnings);
            _selected = Rows.FirstOrDefault(r => r.Key == selectedKey) ?? (Rows.Count == 1 || IsSingle ? Rows.FirstOrDefault() : null);
            OnPropertyChanged(nameof(SelectedRow));
            OnPropertyChanged(nameof(SelectedIndex));
            OnPropertyChanged(nameof(SelectedScene));
            OnPropertyChanged(nameof(Grid));
            UpdateSummary();
        }
        finally { _analyzing = false; }
        PreviewChanged?.Invoke(_fitNext);
        _fitNext = false;
    }

    /// <summary>Отметки сетки: строки меняются на месте, сначала выбор «— не задано —»; по умолчанию — единственная.</summary>
    void FillLevels(bool pickDefault)
    {
        var prev = _level;
        _level = _noLevel;
        OnPropertyChanged(nameof(SelectedLevel));
        while (Levels.Count > 1) Levels.RemoveAt(Levels.Count - 1);
        foreach (var l in _grid?.Levels ?? []) Levels.Add(new LevelChoice(l.Id, l.Name));
        // Сетка из DXF при пересчёте собирается заново (новые Id) — выбор отметки держится по имени.
        _level = Levels.FirstOrDefault(l => l.Id is not null && l.Id == prev.Id)
            ?? (prev.Id is not null ? Levels.FirstOrDefault(l => l.Id is not null && l.Name == prev.Name) : null)
            ?? (pickDefault && Levels.Count == 2 ? Levels[1] : _noLevel);
        OnPropertyChanged(nameof(SelectedLevel));
    }

    void UpdateSummary()
    {
        int create = Rows.Count(r => r.Include && (r.Row.Existing is null || r.Row.Action == PunchingDxfConflict.Copy));
        int replace = Rows.Count(r => r.Include && r.Row.Existing is not null && r.Row.Action == PunchingDxfConflict.Replace);
        int skip = Rows.Count - create - replace;
        Summary = IsSingle ? "" : string.Format(Loc.S("PjDxf_Summary"), create, replace, skip);
        OnPropertyChanged(nameof(CanAccept));
    }

    // ── Итог ─────────────────────────────────────────────────────────────

    bool RebarChosen => Layers.Any(l => l.Role == PunchingDxfRoles.Rebar);

    /// <summary>
    /// Запись отмеченных строк. <paramref name="confirmGridLoss"/> — вопрос о потере привязки узлов при замене сетки
    /// (текст; false — отмена); <paramref name="askResults"/> — вопрос о результатах задач (число и перечень задач; true — удалить,
    /// false — оставить, null — не импортировать). Null — импорт отменён.
    /// </summary>
    public PunchingDxfApplyResult? Apply(Func<string, bool> confirmGridLoss, Func<int, string, bool?> askResults)
    {
        if (!CanAccept || IsSingle) return null;
        var rows = Rows.Select(r => r.Row).ToList();
        bool saveGrid = _gridChoice.FromDxf && _grid is not null;
        IReadOnlyList<PunchingJointRefLoss>? loss = null;
        if (saveGrid && _grid!.Id > 0)
        {
            loss = PunchingJointService.GridRefLoss(_db, _projectGrids.First(g => g.Id == _grid.Id), _grid);
            if (loss.Count > 0 && !confirmGridLoss(PunchingJointService.DescribeLoss(_db, loss))) return null;
        }
        bool deleteResults = false;
        var tasks = PunchingJointDxfImport.AffectedTasks(_db, rows, RebarChosen);
        int affected = tasks.Sum(t => t.Results);
        if (affected > 0)
        {
            if (askResults(affected, PunchingJointDxfImport.DescribeAffected(tasks)) is not { } yes) return null;
            deleteResults = yes;
        }
        SaveSettings();
        return PunchingJointDxfImport.Apply(_db, rows, _grid, saveGrid, loss, RebarChosen, deleteResults);
    }

    /// <summary>Одиночный режим: геометрия выбранной строки и узел с её положением (сетка проекта или без привязки).</summary>
    public (PunchingJointGeometry Geometry, PunchingJoint Position, bool DiameterFromMark)? SingleResult()
    {
        if (_selected is null) return null;
        SaveSettings();
        return (_selected.Row.Joint.Geometry, _selected.Row.Joint, _selected.Row.Plan.Rebar?.Diameter is not null);
    }

    void SaveSettings()
    {
        foreach (var l in Layers)
            if (l.Role.Length > 0) _settings.PunchingDxfLayerRoles[l.Name] = l.Role;
            else _settings.PunchingDxfLayerRoles.Remove(l.Name);
        if (IsBatch) _settings.PunchingDxfTemplateJson = Template().ToJson();
    }

    static double Mm(double m) => Math.Round(m * 1000, 6);
    static double M(double mm) => mm / 1000;
}
