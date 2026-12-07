using System.Globalization;
using CScore.Combinations;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Строка нагрузки плиты: равномерная q по всей плите, сила F в точке (x; y), q по зоне (кПа) или по линии (кН/м).</summary>
public sealed class PlateLoadRowVM : FemWizardLoadRowVM
{
    PlateLoadKind _kind;
    double _q, _x, _y, _f;
    string _zone = "";
    IReadOnlyList<string> _zoneOptions = [];

    public PlateLoadKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsUniform));
            OnPropertyChanged(nameof(IsPoint));
            OnPropertyChanged(nameof(IsZone));
            OnPropertyChanged(nameof(IsLine));
            OnPropertyChanged(nameof(HasQ));
            OnPropertyChanged(nameof(HasZone));
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(QCaption));
        }
    }

    public bool IsUniform => _kind == PlateLoadKind.Uniform;
    public bool IsPoint => _kind == PlateLoadKind.Point;
    public bool IsZone => _kind == PlateLoadKind.Zone;
    public bool IsLine => _kind == PlateLoadKind.Line;
    /// <summary>Есть поле q (равномерная, по зоне, по линии).</summary>
    public bool HasQ => _kind != PlateLoadKind.Point;
    /// <summary>Есть выбор зоны или линии.</summary>
    public bool HasZone => IsZone || IsLine;
    public override string KindLabel => Loc.S(_kind switch
    {
        PlateLoadKind.Uniform => "WizardAddPlateUniform",
        PlateLoadKind.Zone => "WizardAddPlateZone",
        PlateLoadKind.Line => "WizardAddPlateLine",
        _ => "WizardAddPlatePoint",
    });
    /// <summary>Подпись поля q: кПа или кН/м.</summary>
    public string QCaption => Loc.S(IsLine ? "WizardPlateLoadQLine" : "WizardPlateLoadQ");

    public double Q { get => _q; set => Set(ref _q, value); }
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double F { get => _f; set => Set(ref _f, value); }
    /// <summary>Имя зоны или линии; null от списка при его замене игнорируется.</summary>
    public string? Zone
    {
        get => _zone;
        set { if (value != null) Set(ref _zone, value); }
    }

    /// <summary>Имена зон (линий) своего вида — список выбора; задаёт хозяин при правке зон.</summary>
    public IReadOnlyList<string> ZoneOptions
    {
        get => _zoneOptions;
        set
        {
            if (_zoneOptions.SequenceEqual(value)) return;
            _zoneOptions = value;
            OnPropertyChanged();
            // список при замене снимает выбор (null в Zone не пишется); имя снова в списке — вернуть выбор в ячейку,
            // иначе после повторного импорта DXF ячейка пуста при верной ссылке в строке
            OnPropertyChanged(nameof(Zone));
        }
    }

    public PlateLoadParams ToParams() => new() { Kind = _kind, Q = _q, X = _x, Y = _y, F = _f, Zone = HasZone ? _zone : "" };

    public static PlateLoadRowVM Create(PlateLoadParams p) => new() { _kind = p.Kind, _q = p.Q, _x = p.X, _y = p.Y, _f = p.F, _zone = p.Zone ?? "" };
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
    readonly IReadOnlyList<string> _sections;
    readonly ISteelSortament? _sortament;
    readonly IReadOnlyList<CScore.Grids.CoordinateGrid> _grids;
    List<FieldError> _plateErrors = [];
    bool _plateDirty = true, _loading, _showNodeLabels = true, _sketchStale, _zonesBatch;
    double _meshStepM = 0.25, _h = 0.2;
    string? _plateTag;
    string _concrete = "B25", _rebar = "A500";
    FemWizardPlateKind _plateKind = FemWizardPlateKind.New;
    WizardSketch? _sketch;
    PlateSideRowVM? _selectedSide;
    PlateColumnGroupVM? _selectedColumnGroup;
    PlateWallGroupVM? _selectedWall;
    PlateBeamGroupVM? _selectedBeam;
    IReadOnlyList<FieldError> _errors = [];
    string? _contourError, _meshStepError, _plateTagError, _hError, _concreteError, _rebarError, _edgesError,
        _columnsError, _columnsWarning, _sidesWarning, _wallsError, _beamsError, _wallsWarning;

    /// <param name="existingSections">Сечения стержней проекта (колонны «из проекта»).</param>
    /// <param name="sortament">Сортамент стали (стальные колонны); null — нет.</param>
    /// <param name="grids">Сетки осей проекта (колонны «по сетке»).</param>
    public PlateWizardVM(IReadOnlyList<string> existingPlateSections, Sp20GammaDefaults gammaDefaults,
        Func<PlateWizardParams, IEnumerable<FieldError>>? plateCheck = null, IReadOnlyList<string>? existingSections = null,
        ISteelSortament? sortament = null, IReadOnlyList<CScore.Grids.CoordinateGrid>? grids = null)
    {
        _plateCheck = plateCheck;
        _sections = existingSections ?? [];
        _sortament = sortament;
        _grids = grids ?? [];
        ExistingPlateTags = existingPlateSections;
        AddColumnGroupCommand = new RelayCommand(s => AddColumnGroup(s is PlateColumnSource src ? src
            : Enum.TryParse<PlateColumnSource>(s?.ToString(), true, out var v) ? v : PlateColumnSource.Steps));
        RemoveColumnGroupCommand = new RelayCommand(_ => RemoveColumnGroup(), _ => _selectedColumnGroup != null);
        AddWallCommand = new RelayCommand(_ => AddWall());
        RemoveWallCommand = new RelayCommand(_ => RemoveWall(), _ => _selectedWall != null);
        AddBeamCommand = new RelayCommand(_ => AddBeam());
        RemoveBeamCommand = new RelayCommand(_ => RemoveBeam(), _ => _selectedBeam != null);
        LoadCases = new FemWizardLoadCasesVM(gammaDefaults,
            [new("uniform", Loc.S("WizardAddPlateUniform")), new("zone", Loc.S("WizardAddPlateZone")), new("line", Loc.S("WizardAddPlateLine")),
             new("point", Loc.S("WizardAddPlatePoint"))], NewLoadRow)
        { LoadsHint = Loc.S("WizardPlateLoadsHint") };
        LoadCases.Edited += _ => { UpdateZoneOptions(); UpdateDisplacementOptions(); Revalidate(); };
        AddDisplacementCommand = new RelayCommand(_ => AddDisplacement());
        RemoveDisplacementCommand = new RelayCommand(_ => RemoveDisplacement(), _ => _selectedDisplacement != null);
        DisplacementFromResultCommand = new RelayCommand(_ => TakeFromResult(),
            _ => _selectedDisplacement != null && ResultSource != null && ResultPicker != null);
        FitDisplacementCommand = new RelayCommand(_ => FitDisplacement(), _ => _selectedDisplacement is { Points.Count: > 0 });
        Displacements.CollectionChanged += (_, _) => Revalidate();
        AddZoneCommand = new RelayCommand(_ => AddZone(PlateZoneKind.Area));
        AddLoadLineCommand = new RelayCommand(_ => AddZone(PlateZoneKind.Line));
        RemoveZoneCommand = new RelayCommand(_ => RemoveZone(), _ => _selectedZone != null);
        Zones.CollectionChanged += (_, _) =>
        {
            if (_zonesBatch) return;                  // замена пачкой — списки и проверка после неё
            UpdateZoneOptions();
            Revalidate();
        };
        Contour = new PlateContourVM(() => _meshStepM);
        Contour.ColumnsImported += groups =>
        {
            // группы прошлого импорта DXF заменяются, ручные остаются
            foreach (var g in ColumnGroups.Where(g => g.FromDxf).ToList()) ColumnGroups.Remove(g);
            foreach (var g in groups) ColumnGroups.Add(NewGroupVM(g));
            Renumber();
            SelectedColumnGroup = ColumnGroups.FirstOrDefault(g => g.FromDxf) ?? SelectedColumnGroup;
        };
        Contour.WallsImported += groups =>
        {
            foreach (var g in Walls.Where(g => g.FromDxf).ToList()) Walls.Remove(g);
            foreach (var g in groups) Walls.Add(NewWallVM(g));
            RenumberWalls();
            SelectedWall = Walls.FirstOrDefault(g => g.FromDxf) ?? SelectedWall;
        };
        Contour.BeamsImported += groups =>
        {
            foreach (var g in Beams.Where(g => g.FromDxf).ToList()) Beams.Remove(g);
            foreach (var g in groups) Beams.Add(NewBeamVM(g));
            RenumberWalls();
            SelectedBeam = Beams.FirstOrDefault(g => g.FromDxf) ?? SelectedBeam;
        };
        Contour.ZonesImported += zones =>
        {
            // зоны прошлого импорта заменяются (имена «слой-N» те же — ссылки нагрузок сохраняются), ручные остаются.
            // Списки выбора в строках — один раз после замены: по одной зоне список на время теряет имя, и ComboBox
            // строки сбрасывает выбор (в окне ячейка пуста при верной ссылке); при тех же именах список не меняется вовсе
            _zonesBatch = true;
            try
            {
                foreach (var z in Zones.Where(z => z.FromDxf).ToList()) Zones.Remove(z);
                foreach (var z in zones) Zones.Add(NewZoneVM(z));
            }
            finally { _zonesBatch = false; }
            UpdateZoneOptions();
            Revalidate();
            SelectedZone = Zones.FirstOrDefault(z => z.FromDxf) ?? SelectedZone;
        };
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

    /// <summary>Группы колонн.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlateColumnGroupVM> ColumnGroups { get; } = [];

    /// <summary>Группа, открытая в редакторе.</summary>
    public PlateColumnGroupVM? SelectedColumnGroup
    {
        get => _selectedColumnGroup;
        set
        {
            if (_selectedColumnGroup == value) return;
            _selectedColumnGroup = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedColumnGroup));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasSelectedColumnGroup => _selectedColumnGroup != null;

    /// <summary>Добавить группу (параметр — источник: Grid, Steps, Table).</summary>
    public System.Windows.Input.ICommand AddColumnGroupCommand { get; }
    public System.Windows.Input.ICommand RemoveColumnGroupCommand { get; }

    /// <summary>В проекте есть сетки осей.</summary>
    public bool HasGrids => _grids.Count > 0;

    /// <summary>Колонны, пропущенные вне плиты и в отверстиях (замечание, не ошибка).</summary>
    public string? ColumnsWarning { get => _columnsWarning; private set => Set(ref _columnsWarning, value); }

    PlateColumnGroupVM NewGroupVM(PlateColumnGroupParams g)
    {
        var vm = new PlateColumnGroupVM(_sections, _sortament, [.. _grids.Select(x => x.Name)]);
        vm.Load(g);
        vm.Edited += _ => Revalidate();
        return vm;
    }

    void Renumber()
    {
        for (int i = 0; i < ColumnGroups.Count; i++) ColumnGroups[i].Number = i + 1;
        foreach (var g in ColumnGroups) g.Count = g.Count;   // подпись с номером
        Revalidate();
    }

    /// <summary>
    /// Новая группа: шаги — колонны в углах габарита плиты; сетка — первая сетка проекта, все оси; таблица — одна колонна в
    /// центре габарита. Вид — стержень 400 × 400 с бетоном плиты, низ защемлён.
    /// </summary>
    public PlateColumnGroupVM AddColumnGroup(PlateColumnSource source)
    {
        var c = Contour.ToParams();
        var (x0, y0, x1, y1) = c.Hull.Count > 0 ? PlateContourGeometry.Bounds(c) : (0, 0, 6, 6);
        string F(double v) => Math.Round(v, 6).ToString(CultureInfo.InvariantCulture);
        var g = new PlateColumnGroupParams
        {
            Source = source,
            Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.4, H = 0.4, Concrete = _plateKind == FemWizardPlateKind.New ? _concrete : "B25" },
            Steps = source == PlateColumnSource.Steps ? new() { X0 = x0, Y0 = y0, StepsX = F(x1 - x0), StepsY = F(y1 - y0) } : null,
            Grid = source == PlateColumnSource.Grid ? new() { Name = _grids.FirstOrDefault()?.Name ?? "" } : null,
            Points = source == PlateColumnSource.Table ? [new() { X = (x0 + x1) / 2, Y = (y0 + y1) / 2 }] : [],
        };
        var vm = NewGroupVM(g);
        ColumnGroups.Add(vm);
        SelectedColumnGroup = vm;
        Renumber();
        return vm;
    }

    void RemoveColumnGroup()
    {
        if (_selectedColumnGroup is not { } g) return;
        int i = ColumnGroups.IndexOf(g);
        ColumnGroups.Remove(g);
        SelectedColumnGroup = ColumnGroups.Count == 0 ? null : ColumnGroups[Math.Min(i, ColumnGroups.Count - 1)];
        Renumber();
    }

    /// <summary>Группы стен.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlateWallGroupVM> Walls { get; } = [];
    /// <summary>Группы балок.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlateBeamGroupVM> Beams { get; } = [];

    /// <summary>Группа стен в редакторе (выбор снимает выбор балки).</summary>
    public PlateWallGroupVM? SelectedWall
    {
        get => _selectedWall;
        set
        {
            if (_selectedWall == value) return;
            _selectedWall = value;
            if (value != null) SelectedBeam = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedWall));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasSelectedWall => _selectedWall != null;

    /// <summary>Группа балок в редакторе (выбор снимает выбор стены).</summary>
    public PlateBeamGroupVM? SelectedBeam
    {
        get => _selectedBeam;
        set
        {
            if (_selectedBeam == value) return;
            _selectedBeam = value;
            if (value != null) SelectedWall = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedBeam));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasSelectedBeam => _selectedBeam != null;

    public System.Windows.Input.ICommand AddWallCommand { get; }
    public System.Windows.Input.ICommand RemoveWallCommand { get; }
    public System.Windows.Input.ICommand AddBeamCommand { get; }
    public System.Windows.Input.ICommand RemoveBeamCommand { get; }

    /// <summary>Части стен вне плиты и в отверстиях (замечание, не ошибка).</summary>
    public string? WallsWarning { get => _wallsWarning; private set => Set(ref _wallsWarning, value); }
    public string? WallsError { get => _wallsError; private set => Set(ref _wallsError, value); }
    public string? BeamsError { get => _beamsError; private set => Set(ref _beamsError, value); }
    string? _zonesError;
    public string? ZonesError { get => _zonesError; private set => Set(ref _zonesError, value); }

    PlateWallGroupVM NewWallVM(PlateWallGroupParams g)
    {
        var vm = new PlateWallGroupVM(ExistingPlateTags);
        vm.Load(g);
        vm.Edited += _ => Revalidate();
        return vm;
    }

    PlateBeamGroupVM NewBeamVM(PlateBeamGroupParams g)
    {
        var vm = new PlateBeamGroupVM(_sections, _sortament);
        vm.Load(g);
        vm.Edited += _ => Revalidate();
        return vm;
    }

    void RenumberWalls()
    {
        for (int i = 0; i < Walls.Count; i++) Walls[i].Number = i + 1;
        for (int i = 0; i < Beams.Count; i++) Beams[i].Number = i + 1;
        Revalidate();
    }

    /// <summary>Габарит контура и его центр (пустой контур — 6 × 6).</summary>
    (double X0, double Y0, double X1, double Y1) Bounds()
    {
        var c = Contour.ToParams();
        return c.Hull.Count > 0 ? PlateContourGeometry.Bounds(c) : (0, 0, 6, 6);
    }

    /// <summary>Новая группа стен: линейная опора, шарнир, ось по центру габарита вдоль Y; бетон стены-пластины — бетон плиты.</summary>
    public PlateWallGroupVM AddWall()
    {
        var (x0, y0, x1, y1) = Bounds();
        double cx = Math.Round((x0 + x1) / 2, 6);
        var vm = NewWallVM(new PlateWallGroupParams
        {
            Lines = [new() { Points = [[cx, y0], [cx, y1]] }],
            Plate = new() { H = 0.2, Concrete = _plateKind == FemWizardPlateKind.New ? _concrete : "B25", Rebar = _plateKind == FemWizardPlateKind.New ? _rebar : "A500" },
        });
        Walls.Add(vm);
        SelectedWall = vm;
        RenumberWalls();
        return vm;
    }

    /// <summary>Новая группа балок: ЖБ 300 × 600 с бетоном плиты, ось по центру габарита вдоль X.</summary>
    public PlateBeamGroupVM AddBeam()
    {
        var (x0, y0, x1, y1) = Bounds();
        double cy = Math.Round((y0 + y1) / 2, 6);
        var vm = NewBeamVM(new PlateBeamGroupParams
        {
            Lines = [new() { Points = [[x0, cy], [x1, cy]] }],
            Section = new() { Kind = FemWizardSectionKind.RcRectangle, B = 0.3, H = 0.6, Concrete = _plateKind == FemWizardPlateKind.New ? _concrete : "B25" },
        });
        Beams.Add(vm);
        SelectedBeam = vm;
        RenumberWalls();
        return vm;
    }

    void RemoveWall()
    {
        if (_selectedWall is not { } g) return;
        int i = Walls.IndexOf(g);
        Walls.Remove(g);
        SelectedWall = Walls.Count == 0 ? null : Walls[Math.Min(i, Walls.Count - 1)];
        RenumberWalls();
    }

    void RemoveBeam()
    {
        if (_selectedBeam is not { } g) return;
        int i = Beams.IndexOf(g);
        Beams.Remove(g);
        SelectedBeam = Beams.Count == 0 ? null : Beams[Math.Min(i, Beams.Count - 1)];
        RenumberWalls();
    }

    /// <summary>Зоны и линии нагрузок.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlateZoneVM> Zones { get; } = [];

    PlateZoneVM? _selectedZone;
    string? _zonesWarning;

    /// <summary>Зона (линия) в редакторе.</summary>
    public PlateZoneVM? SelectedZone
    {
        get => _selectedZone;
        set
        {
            if (_selectedZone == value) return;
            _selectedZone = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedZone));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasSelectedZone => _selectedZone != null;

    public System.Windows.Input.ICommand AddZoneCommand { get; }
    public System.Windows.Input.ICommand AddLoadLineCommand { get; }
    public System.Windows.Input.ICommand RemoveZoneCommand { get; }

    /// <summary>Зоны и линии вне плиты или частично вне (замечание, не ошибка).</summary>
    public string? ZonesWarning { get => _zonesWarning; private set => Set(ref _zonesWarning, value); }

    PlateZoneVM NewZoneVM(PlateZoneParams z)
    {
        var vm = PlateZoneVM.Create(z);
        vm.Edited += name =>
        {
            if (name == nameof(PlateZoneVM.Name) || name == nameof(PlateZoneVM.Kind)) UpdateZoneOptions();
            Revalidate();
        };
        return vm;
    }

    /// <summary>
    /// Новая зона — прямоугольник в левой нижней четверти габарита плиты, новая линия — отрезок по середине габарита вдоль
    /// X; имя — «Зона N» / «Линия N» (свободное).
    /// </summary>
    public PlateZoneVM AddZone(PlateZoneKind kind)
    {
        var (x0, y0, x1, y1) = Bounds();
        double R(double v) => Math.Round(v, 6);
        double cx = R((x0 + x1) / 2), cy = R((y0 + y1) / 2);
        string prefix = Loc.S(kind == PlateZoneKind.Area ? "WizardPlateZoneNew" : "WizardPlateLoadLineNew");
        int n = 1;
        string name;
        do name = string.Format(CultureInfo.CurrentCulture, prefix, n++);
        while (Zones.Any(z => PlateWizardValidator.SameName(z.Name, name)));
        var vm = NewZoneVM(new PlateZoneParams
        {
            Name = name, Kind = kind,
            Points = kind == PlateZoneKind.Area ? [[R(x0), R(y0)], [cx, R(y0)], [cx, cy], [R(x0), cy]] : [[R(x0), cy], [R(x1), cy]],
        });
        Zones.Add(vm);
        SelectedZone = vm;
        return vm;
    }

    void RemoveZone()
    {
        if (_selectedZone is not { } z) return;
        int i = Zones.IndexOf(z);
        Zones.Remove(z);
        SelectedZone = Zones.Count == 0 ? null : Zones[Math.Min(i, Zones.Count - 1)];
    }

    /// <summary>Списки выбора зон и линий в строках нагрузок (по виду строки).</summary>
    void UpdateZoneOptions()
    {
        var areas = Zones.Where(z => z.Kind == PlateZoneKind.Area && !string.IsNullOrWhiteSpace(z.Name)).Select(z => z.Name.Trim()).ToList();
        var lines = Zones.Where(z => z.Kind == PlateZoneKind.Line && !string.IsNullOrWhiteSpace(z.Name)).Select(z => z.Name.Trim()).ToList();
        foreach (var c in LoadCases.Cases)
            foreach (var r in c.Loads.OfType<PlateLoadRowVM>())
                r.ZoneOptions = r.IsLine ? lines : r.IsZone ? areas : [];
    }

    /// <summary>Поля заданных смещений опор.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PlateDisplacementVM> Displacements { get; } = [];

    PlateDisplacementVM? _selectedDisplacement;
    string? _displacementsWarning, _displacementsError;

    /// <summary>Поле смещений в редакторе.</summary>
    public PlateDisplacementVM? SelectedDisplacement
    {
        get => _selectedDisplacement;
        set
        {
            if (_selectedDisplacement == value) return;
            _selectedDisplacement = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedDisplacement));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasSelectedDisplacement => _selectedDisplacement != null;

    public System.Windows.Input.ICommand AddDisplacementCommand { get; }
    public System.Windows.Input.ICommand RemoveDisplacementCommand { get; }
    public System.Windows.Input.ICommand DisplacementFromResultCommand { get; }
    public System.Windows.Input.ICommand FitDisplacementCommand { get; }

    /// <summary>Источник «из результата» (диалог по БД проекта); null — недоступно (тесты, консоль).</summary>
    public Func<PlateDisplacementResultVM>? ResultSource { get; set; }

    /// <summary>Окно выбора результата (задаёт страница): точки или null — отмена.</summary>
    public Func<PlateDisplacementResultVM, FemDisplacementTable?>? ResultPicker { get; set; }

    /// <summary>Точки смещений без опоры рядом (замечание, не ошибка).</summary>
    public string? DisplacementsWarning { get => _displacementsWarning; private set => Set(ref _displacementsWarning, value); }
    public string? DisplacementsError { get => _displacementsError; private set => Set(ref _displacementsError, value); }

    PlateDisplacementVM NewDisplacementVM(PlateDisplacementParams d)
    {
        var vm = PlateDisplacementVM.Create(d);
        vm.LoadCaseOptions = LoadCaseNames();
        vm.Edited += _ => Revalidate();
        return vm;
    }

    List<string> LoadCaseNames() => [.. LoadCases.Cases.Select(c => c.Tag.Trim()).Where(t => t.Length > 0)];

    void UpdateDisplacementOptions()
    {
        var names = LoadCaseNames();
        foreach (var d in Displacements) d.LoadCaseOptions = names;
    }

    /// <summary>
    /// Новое поле: имя «Смещения N», загружение — выбранное (иначе последнее), одна точка — первая колонна (иначе центр
    /// габарита) с осадкой 10 мм.
    /// </summary>
    public PlateDisplacementVM AddDisplacement()
    {
        int n = 1;
        string name;
        do name = string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateDispNew"), n++);
        while (Displacements.Any(d => PlateWizardValidator.SameName(d.Name, name)));
        var names = LoadCaseNames();
        int sel = LoadCases.SelectedCaseIndex;
        string lc = sel >= 0 && sel < LoadCases.Cases.Count ? LoadCases.Cases[sel].Tag.Trim() : names.LastOrDefault() ?? "";
        var p = ToParams();
        var (x0, y0, x1, y1) = Bounds();
        var (px, py) = (Math.Round((x0 + x1) / 2, 6), Math.Round((y0 + y1) / 2, 6));
        try { if (PlateWizard.Columns(p).FirstOrDefault() is { } c) (px, py) = (c.X, c.Y); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        var vm = NewDisplacementVM(new PlateDisplacementParams
        {
            Name = name, LoadCase = lc, Points = [new PlateDisplacementPoint { X = px, Y = py, Uz = -10 }],
        });
        Displacements.Add(vm);
        SelectedDisplacement = vm;
        return vm;
    }

    void RemoveDisplacement()
    {
        if (_selectedDisplacement is not { } d) return;
        int i = Displacements.IndexOf(d);
        Displacements.Remove(d);
        SelectedDisplacement = Displacements.Count == 0 ? null : Displacements[Math.Min(i, Displacements.Count - 1)];
    }

    void TakeFromResult()
    {
        if (_selectedDisplacement is not { } d || ResultSource == null || ResultPicker == null) return;
        if (ResultPicker(ResultSource()) is { } table) d.SetFromResult(table);
    }

    /// <summary>
    /// «Совместить с опорами»: сдвиг точек поля к опорам мастера (<see cref="PlateWizard.SupportPoints"/>) итерациями
    /// «ближайшая опора → средний сдвиг» (<see cref="CScore.Fem.Fields.FieldAlignmentFit.ByPoints"/>); с Z у всех точек — и по
    /// вертикали. Итог — невязка под кнопкой.
    /// </summary>
    public void FitDisplacement()
    {
        if (_selectedDisplacement is not { Points.Count: > 0 } d) return;
        var p = ToParams();
        List<CScore.Fem.Fields.FieldVec3> targets;
        try { targets = PlateWizard.SupportPoints(p); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { targets = []; }
        if (targets.Count == 0)
        {
            d.FitSummary = Loc.S("WizardPlateDispFitNoSupports");
            return;
        }
        bool hasZ = d.Points.All(q => q.Z != null);
        var source = d.Points.Select(q => new CScore.Fem.Fields.FieldVec3(q.X, q.Y, q.Z ?? p.Contour.Z)).ToList();
        var start = new CScore.Fem.Fields.FieldAlignment(Dx: d.ShiftX, Dy: d.ShiftY, Dz: hasZ ? d.ShiftZ : 0);
        var fit = CScore.Fem.Fields.FieldAlignmentFit.ByPoints(start, source, targets, hasZ);
        double R(double v) => Math.Round(v, 4) + 0.0;
        d.ShiftX = R(fit.Alignment.Dx);
        d.ShiftY = R(fit.Alignment.Dy);
        if (hasZ) d.ShiftZ = R(fit.Alignment.Dz);
        d.FitSummary = string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateDispFitSummary"), fit.Median, fit.Max,
            d.ShiftX, d.ShiftY);
    }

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

    /// <summary>Новая нагрузка: равномерная 5 кПа; по зоне 5 кПа и по линии 3 кН/м — на выбранную (иначе первую) зону
    /// или линию, нет её — создаётся; сила 10 кН в центре габарита плиты.</summary>
    FemWizardLoadRowVM NewLoadRow(string kind)
    {
        if (kind is "zone" or "line")
        {
            var zk = kind == "zone" ? PlateZoneKind.Area : PlateZoneKind.Line;
            var zone = _selectedZone is { } s && s.Kind == zk ? s : Zones.FirstOrDefault(z => z.Kind == zk);
            if (zone == null)
            {
                var keep = _selectedZone;
                zone = AddZone(zk);
                SelectedZone = keep ?? zone;
            }
            var row = new PlateLoadRowVM { Kind = kind == "zone" ? PlateLoadKind.Zone : PlateLoadKind.Line, Q = kind == "zone" ? 5 : 3 };
            row.ZoneOptions = Zones.Where(z => z.Kind == zk && !string.IsNullOrWhiteSpace(z.Name)).Select(z => z.Name.Trim()).ToList();
            row.Zone = zone.Name.Trim();
            return row;
        }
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
        ColumnGroups = [.. ColumnGroups.Select(g => g.ToParams())],
        Walls = [.. Walls.Select(g => g.ToParams())],
        Beams = [.. Beams.Select(g => g.ToParams())],
        Zones = [.. Zones.Select(z => z.ToParams())],
        Displacements = [.. Displacements.Select(d => d.ToParams())],
        Grids = _grids,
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
            (_plateKind, _plateTag, _h, _concrete, _rebar) = (p.Plate.Kind, p.Plate.Tag, p.Plate.H, p.Plate.Concrete, p.Plate.Rebar);
            ColumnGroups.Clear();
            foreach (var g in p.ColumnGroups) ColumnGroups.Add(NewGroupVM(g));
            for (int i = 0; i < ColumnGroups.Count; i++) ColumnGroups[i].Number = i + 1;
            SelectedColumnGroup = ColumnGroups.FirstOrDefault();
            Walls.Clear();
            foreach (var g in p.Walls) Walls.Add(NewWallVM(g));
            Beams.Clear();
            foreach (var g in p.Beams) Beams.Add(NewBeamVM(g));
            for (int i = 0; i < Walls.Count; i++) Walls[i].Number = i + 1;
            for (int i = 0; i < Beams.Count; i++) Beams[i].Number = i + 1;
            SelectedWall = Walls.FirstOrDefault();
            if (Walls.Count == 0) SelectedBeam = Beams.FirstOrDefault();
            Zones.Clear();
            foreach (var z in p.Zones) Zones.Add(NewZoneVM(z));
            SelectedZone = Zones.FirstOrDefault();
            LoadCases.Load(p.LoadCases.Select(lc => LoadCases.Row(lc, lc.Loads.Select(PlateLoadRowVM.Create))).ToList());
            UpdateZoneOptions();
            Displacements.Clear();
            foreach (var d in p.Displacements) Displacements.Add(NewDisplacementVM(d));
            SelectedDisplacement = Displacements.FirstOrDefault();
            foreach (var n in new[] { nameof(MeshStepM), nameof(PlateKind), nameof(IsNewPlate),
                         nameof(IsExistingPlate), nameof(PlateTag), nameof(H), nameof(Concrete), nameof(Rebar) })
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
        ColumnState(p, errors);
        WallBeamState(p, errors);
        ZonesWarning = errors.Any(e => e.Path.StartsWith("contour", StringComparison.Ordinal)) ? null
            : FemWizardFieldVM.Join(FemWizardAuthoring.Localize(PlateWizard.ZoneNotes(p)).Select(e => e.Message));
        DisplacementsWarning = errors.Any(e => e.Path.StartsWith("contour", StringComparison.Ordinal)) ? null
            : FemWizardFieldVM.Join(FemWizardAuthoring.Localize(PlateWizard.DisplacementNotes(p)).Select(e => e.Message));
        bool fresh = !errors.Any(e => !IsPlatePath(e.Path));
        if (fresh)
            Sketch = PlateWizardSketch.Build(p, LoadCases.SelectedCaseIndex);
        SketchStale = !fresh && Sketch != null;
        Changed?.Invoke();
    }

    /// <summary>Число колонн групп в плите и замечания о пропусках (контур верен).</summary>
    void ColumnState(PlateWizardParams p, IReadOnlyList<FieldError> errors)
    {
        if (ColumnGroups.Count == 0 || errors.Any(e => e.Path.StartsWith("contour", StringComparison.Ordinal)))
        {
            foreach (var g in ColumnGroups) g.Count = 0;
            ColumnsWarning = null;
            return;
        }
        var cols = PlateWizard.Columns(p);
        for (int i = 0; i < ColumnGroups.Count; i++) ColumnGroups[i].Count = cols.Count(c => c.Group == i);
        ColumnsWarning = FemWizardFieldVM.Join(FemWizardAuthoring.Localize(PlateWizard.ColumnNotes(p)).Select(e => e.Message));
    }

    /// <summary>Число кусков стен и отрезков балок групп, замечания о частях стен вне плиты (контур верен).</summary>
    void WallBeamState(PlateWizardParams p, IReadOnlyList<FieldError> errors)
    {
        for (int i = 0; i < Beams.Count; i++) Beams[i].Count = p.Beams[i].Lines.Sum(l => Math.Max(0, l.Points.Count - 1));
        if (Walls.Count == 0 || errors.Any(e => e.Path.StartsWith("contour", StringComparison.Ordinal)))
        {
            foreach (var g in Walls) g.Count = 0;
            WallsWarning = null;
            return;
        }
        var pieces = PlateWallLayout.Pieces(p.Contour, p.Walls).Pieces;
        for (int i = 0; i < Walls.Count; i++) Walls[i].Count = pieces.Count(q => q.Group == i);
        WallsWarning = FemWizardFieldVM.Join(FemWizardAuthoring.Localize(PlateWizard.WallNotes(p)).Select(e => e.Message));
    }

    static readonly System.Text.RegularExpressions.Regex WallPath =
        new(@"^walls\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex ZonePath =
        new(@"^zones\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex DisplacementPath =
        new(@"^displacements\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex BeamPath =
        new(@"^beams\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    static readonly System.Text.RegularExpressions.Regex ColumnGroupPath =
        new(@"^columnGroups\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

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
        for (int i = 0; i < ColumnGroups.Count; i++) ColumnGroups[i].ApplyErrors(errors, $"columnGroups[{i}]");
        for (int i = 0; i < Walls.Count; i++) Walls[i].ApplyErrors(errors, $"walls[{i}]");
        for (int i = 0; i < Beams.Count; i++) Beams[i].ApplyErrors(errors, $"beams[{i}]");
        for (int i = 0; i < Zones.Count; i++) Zones[i].ApplyErrors(errors, $"zones[{i}]");
        for (int i = 0; i < Displacements.Count; i++) Displacements[i].ApplyErrors(errors, $"displacements[{i}]");
        foreach (var e in errors)
        {
            if (DisplacementPath.IsMatch(e.Path))
            {
                Add(plain, "displacements", $"{PathLabel(e.Path)}: {e.Message}");
                continue;
            }
            if (ZonePath.IsMatch(e.Path))
            {
                Add(plain, "zones", $"{PathLabel(e.Path)}: {e.Message}");
                continue;
            }
            if (ColumnGroupPath.IsMatch(e.Path))
            {
                Add(plain, "columns", e.Message);
                continue;
            }
            if (WallPath.IsMatch(e.Path) || BeamPath.IsMatch(e.Path))
            {
                Add(plain, WallPath.IsMatch(e.Path) ? "walls" : "beams", $"{PathLabel(e.Path)}: {e.Message}");
                continue;
            }
            var m = IndexedPath.Match(e.Path);
            if (!m.Success)
            {
                // ошибки контура и отверстий — под контуром
                Add(plain, e.Path.StartsWith("contour", StringComparison.Ordinal) ? "contour" : e.Path,
                    e.Path.StartsWith("contour.holes", StringComparison.Ordinal) ? $"{PathLabel(e.Path)}: {e.Message}" : e.Message);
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
        WallsError = P("walls");
        BeamsError = P("beams");
        ZonesError = P("zones");
        DisplacementsError = P("displacements");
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
        "zone" => Loc.S("WizardPlateLoadZone"),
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
            _ when ColumnGroupPath.Match(path) is { Success: true } cg && int.Parse(cg.Groups[1].Value, CultureInfo.InvariantCulture) is var gi
                => $"{Loc.S("WizardPlateColumns")} «{(gi < ColumnGroups.Count ? ColumnGroups[gi].Title : (gi + 1).ToString(CultureInfo.CurrentCulture))}»",
            _ when WallPath.Match(path) is { Success: true } w && int.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture) is var wi
                => $"{Loc.S("WizardPlateWalls")} «{(wi < Walls.Count ? Walls[wi].Title : (wi + 1).ToString(CultureInfo.CurrentCulture))}»",
            _ when BeamPath.Match(path) is { Success: true } b && int.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture) is var bi
                => $"{Loc.S("WizardPlateBeams")} «{(bi < Beams.Count ? Beams[bi].Title : (bi + 1).ToString(CultureInfo.CurrentCulture))}»",
            _ when ZonePath.Match(path) is { Success: true } z && int.Parse(z.Groups[1].Value, CultureInfo.InvariantCulture) is var zi
                => $"{Loc.S("WizardPlateZones")} «{(zi < Zones.Count ? Zones[zi].Name : (zi + 1).ToString(CultureInfo.CurrentCulture))}»",
            _ when DisplacementPath.Match(path) is { Success: true } dm && int.Parse(dm.Groups[1].Value, CultureInfo.InvariantCulture) is var di
                => $"{Loc.S("WizardPlateDisplacements")} «{(di < Displacements.Count ? Displacements[di].Name : (di + 1).ToString(CultureInfo.CurrentCulture))}»",
            "loadCases" => Loc.S("WizardLoadCases"),
            "tag" => Loc.S("WizardSchemaTag"),
            _ => path,
        };
    }
}
