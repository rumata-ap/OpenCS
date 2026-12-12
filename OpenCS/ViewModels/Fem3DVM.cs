using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CScore;
using CScore.Fem;
using CScore.Fem.Combinations;
using CScore.Planar;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Группа стержней одного цвета для 3D-отображения.</summary>
public record BarGroup(string Label, Color Color, Point3DCollection Points, double Thickness = 1.5);

/// <summary>Подпись эпюры на стержнях: вершина ординаты, текст значения, знак.</summary>
public sealed record BarDiagramViewLabel(Point3D Position, string Text, bool Positive);

/// <summary>Подпись значения у глифа результата (стрелки реакции): положение, текст, цвет.</summary>
public sealed record ResultValueLabel(Point3D Position, string Text, Color Color);

/// <summary>Якорь подписи значения КЭ мозаики: центр пластины или первый конец стержня (BarEnd — второй).</summary>
public sealed record MosaicLabelAnchor(string Tag, Point3D Point, Point3D? BarEnd);

/// <summary>Эпюры на стержнях — отдельным слоем 3D-вида: заливка и линии по знаку, ординаты, подписи экстремумов
/// (по убыванию |значения| — порядок отбора без наложения).</summary>
public sealed record BarDiagramView(
    MeshGeometry3D? PositiveFill, MeshGeometry3D? NegativeFill,
    Point3DCollection PositiveOutline, Point3DCollection NegativeOutline,
    Point3DCollection PositiveOrdinates, Point3DCollection NegativeOrdinates,
    IReadOnlyList<BarDiagramViewLabel> Labels);

/// <summary>Источник, по которому в 3D показываются узловые нагрузки.</summary>
public sealed record FemDiagramLoadSource(string Label, FemLoadCase? LoadCase, FemLoadDefinition? Definition);

/// <summary>Один плоский конструктивный элемент (плита/стена) для 3D-отображения — заливка,
/// видимый контур (Hull+Holes) и тег для pick/выделения/контекстного меню.</summary>
/// <param name="IsMeshLocked">Элемент из кБ ЛИРЫ поверх её сетки: рисуется утолщённым контуром без заливки.</param>
public sealed record PlanarRegionVisual(string ElemTag, MeshGeometry3D Mesh, Point3DCollection EdgePoints, bool IsMeshLocked = false);

/// <summary>Действие фрагмента по группе.</summary>
public enum FemFragmentAction { ShowOnly, Hide, Show }

/// <summary>Показ пластин в 3D-виде: обычные, бледной тенью без выбора или скрыты.</summary>
public enum FemShellDisplay { Visible, Ghost, Hidden }

/// <summary>Пластины мозаики одного цвета.</summary>
public sealed record MosaicShellMesh(Color Color, MeshGeometry3D Mesh);

/// <summary>ViewModel 3D-вида расчётной схемы или конструктивного элемента МКЭ.</summary>
public class Fem3DVM : ViewModelBase
{
    static readonly Color[] _palette =
    [
        Colors.SteelBlue, Colors.OrangeRed, Colors.ForestGreen, Colors.DarkOrange,
        Colors.MediumPurple, Colors.Crimson, Colors.Teal, Colors.Goldenrod,
        Colors.SlateBlue, Colors.DarkCyan,
    ];

    readonly int             _schemaId;
    readonly DatabaseService _db;
    readonly FemMemberGroup? _memberOnly;      // показывать только КЭ группы
    readonly FemMemberGroup? _highlightMember; // показывать всю схему, группа подсвечена
    long _meshOverlayRequestVersion;
    IReadOnlyList<FemNode> _diagramNodes = [];
    IReadOnlyList<FemMember> _diagramMembers = [];
    IReadOnlyList<FemLoadCase> _diagramLoadCases = [];
    IReadOnlyList<FemNodeLoad> _diagramNodeLoads = [];
    IReadOnlyList<FemMemberLoad> _diagramMemberLoads = [];
    IReadOnlyList<FemKinematicLoad> _diagramKinematicLoads = [];
    IReadOnlyList<FemElementLoad> _diagramElementLoads = [];
    /// <summary>Сетка схемы для нагрузок на КЭ — читается из БД при первом показе таких нагрузок.</summary>
    CScore.Fem.Loads.FemLoadMeshContext? _loadMesh;

    bool   _isLoading = true;
    bool   _noData;
    string _status    = "";

    public bool   IsLoading { get => _isLoading; private set { _isLoading = value; OnPropertyChanged(); } }
    public bool   NoData    { get => _noData;    private set { _noData    = value; OnPropertyChanged(); } }
    public string Status    { get => _status;    private set { _status    = value; OnPropertyChanged(); } }

    public List<BarGroup>      BarGroups       { get; private set; } = [];
    public MeshGeometry3D?     ShellMesh       { get; private set; }
    public MeshGeometry3D?     HiShellMesh     { get; private set; }
    /// <summary>Мозаика пластин: пластины по цветам полос шкалы (пусто — мозаика пластин выключена).
    /// КЭ без данных остаются в <see cref="ShellMesh"/>. Мозаика стержней идёт через <see cref="BarGroups"/>.</summary>
    public IReadOnlyList<MosaicShellMesh> MosaicShellMeshes { get; private set; } = [];
    /// <summary>Стержни, раскрашенные мозаикой: тег КЭ и концы — для поиска стержня под курсором
    /// (пусто — мозаика стержней выключена).</summary>
    public IReadOnlyList<(string Tag, Point3D P1, Point3D P2)> MosaicBarSegments { get; private set; } = [];
    /// <summary>Якоря подписей текущей мозаики по тегам КЭ (пусто — мозаика выключена).</summary>
    public IReadOnlyList<MosaicLabelAnchor> MosaicLabelAnchors { get; private set; } = [];

    /// <summary>Подписи значений (мозаики, эпюры и реакции, числа узлов продавливания) — флажок «Показать», на сеанс;
    /// общий с <see cref="PunchingJointLayerVM.ShowValues"/>.</summary>
    public bool ShowValueLabels
    {
        get => PunchingJointLayerVM.SessionShowValues;
        set
        {
            if (PunchingJointLayerVM.SessionShowValues == value) return;
            PunchingJointLayerVM.SessionShowValues = value;
            if (_punchingJoints != null) _punchingJoints.ShowValues = value;
            OnPropertyChanged();
        }
    }
    /// <summary>Эпюры текущей мозаики на стержнях (заливка, контур, ординаты, подписи); null — эпюр нет или они
    /// ступенчатые (Кисп — линиями в <see cref="BarGroups"/>).</summary>
    public BarDiagramView? BarDiagram { get; private set; }
    /// <summary>Настройки и легенда мозаики по КЭ: армирование, импортированные усилия, коэффициент использования.</summary>
    public PlateRebarMosaicVM Mosaic { get; } = new();

    public IReadOnlyList<PlanarRegionVisual> PlanarRegionVisuals { get; private set; } = [];
    public Point3DCollection?  ShellEdgePoints { get; private set; }

    bool _showShellEdges;
    Dictionary<string, Point3D>? _edgeNodeMap;
    List<FemMember>? _edgeElements;

    /// <summary>
    /// Рёбра пластин нужны (кнопка «Сетка»). Строятся по требованию: на сетке в сотню тысяч КЭ это ~0,4 с
    /// и ~460 тыс. точек, а линия такого размера пересчитывается при каждом движении камеры (~50 мс).
    /// </summary>
    public bool ShowShellEdges
    {
        get => _showShellEdges;
        set
        {
            if (_showShellEdges == value) return;
            _showShellEdges = value;
            if (value && ShellEdgePoints == null && _edgeNodeMap != null && _edgeElements != null)
            {
                ShellEdgePoints = BuildShellEdges(_edgeNodeMap, _edgeElements);
                OnPropertyChanged(nameof(ShellEdgePoints));
            }
            // Сетка результата — по показанным КЭ на положениях слоя: перестраивается с мозаикой.
            if (IsResultShown) RefreshMosaic();
        }
    }
    public Point3DCollection?  NodePoints      { get; private set; }
    public Point3DCollection?  MeshLinePoints  { get; private set; }
    public Point3DCollection?  MeshNodePoints  { get; private set; }
    /// <summary>Рёбра настоящей Gmsh-сетки (срез 2 дорожной карты Gmsh) регионов с актуальным
    /// расчётным PlanarMeshSnapshot — отдельно от MeshLinePoints (та — дискретизация стержней
    /// из fem_mesh_* таблиц, источник другой). Управляется тем же showGridCheck, что и остальные
    /// слои расчётной сетки.</summary>
    public Point3DCollection?  PlanarRegionMeshEdgePoints { get; private set; }
    public Point3DCollection?  PlanarRegionMeshNodePoints { get; private set; }
    public IReadOnlyList<FemDiagramGlyph> DiagramGlyphs { get; private set; } = [];
    public IReadOnlyList<FemMemberLoadGlyph> MemberLoadGlyphs { get; private set; } = [];
    /// <summary>Глифы нагрузок на КЭ и собственного веса выбранного загружения/определения; null — нет.</summary>
    public CScore.Fem.Loads.FemElementLoadGlyphSet? ElementLoadGlyphs { get; private set; }
    public IReadOnlyList<FemSectionGlyph> SectionGlyphs { get; private set; } = [];

    /// <summary>Знаки направления КонЭ (только в редакторе схемы): у стержня — стрелка от начала к концу посередине, у
    /// пластины — нормаль (верх) из центра области.</summary>
    public IReadOnlyList<FemDirectionGlyph> DirectionGlyphs { get; private set; } = [];
    public List<FemDiagramLoadSource> DiagramLoadSources { get; private set; } = [];
    public IReadOnlyDictionary<int, Point3D> DiagramNodePositions { get; private set; } = new Dictionary<int, Point3D>();

    bool _showSupportGlyphs = true;
    public bool ShowSupportGlyphs
    {
        get => _showSupportGlyphs;
        set { if (_showSupportGlyphs == value) return; _showSupportGlyphs = value; RefreshDiagramGlyphs(); OnPropertyChanged(); }
    }

    bool _showLoadGlyphs = true;
    public bool ShowLoadGlyphs
    {
        get => _showLoadGlyphs;
        set { if (_showLoadGlyphs == value) return; _showLoadGlyphs = value; RefreshDiagramGlyphs(); OnPropertyChanged(); }
    }

    bool _showSpringGlyphs = true;
    /// <summary>Показывать пружины узлов (зигзаг по направлениям с K ≠ 0).</summary>
    public bool ShowSpringGlyphs
    {
        get => _showSpringGlyphs;
        set { if (_showSpringGlyphs == value) return; _showSpringGlyphs = value; OnPropertyChanged(); }
    }

    bool _showHingeGlyphs = true;
    /// <summary>Показывать шарниры концов стержней сетки.</summary>
    public bool ShowHingeGlyphs
    {
        get => _showHingeGlyphs;
        set { if (_showHingeGlyphs == value) return; _showHingeGlyphs = value; OnPropertyChanged(); }
    }

    bool _showRigidBodyGlyphs = true;
    /// <summary>Показывать жёсткие тела (линии от ведущего узла к ведомым, прореженные).</summary>
    public bool ShowRigidBodyGlyphs
    {
        get => _showRigidBodyGlyphs;
        set { if (_showRigidBodyGlyphs == value) return; _showRigidBodyGlyphs = value; OnPropertyChanged(); }
    }

    bool _showFragmentCutGlyphs = true;
    /// <summary>Показывать разрезы фрагмента этажа (концы стержней — точками, кромки стен — линиями).</summary>
    public bool ShowFragmentCutGlyphs
    {
        get => _showFragmentCutGlyphs;
        set { if (_showFragmentCutGlyphs == value) return; _showFragmentCutGlyphs = value; OnPropertyChanged(); }
    }

    /// <summary>Разрезы фрагмента этажа с подсказками режимов DOF (пусто — не фрагмент).</summary>
    public IReadOnlyList<FragmentCutGlyph> FragmentCutGlyphs { get; private set; } = [];
    public bool HasFragmentCuts => FragmentCutGlyphs.Count > 0;

    /// <summary>Разрезы фрагмента изменились (ГУ разрезов, маски) — вид перерисовывает их слой.</summary>
    public void SetFragmentCuts(IReadOnlyList<FragmentCutGlyph> glyphs)
    {
        FragmentCutGlyphs = glyphs;
        OnPropertyChanged(nameof(FragmentCutGlyphs));
        OnPropertyChanged(nameof(HasFragmentCuts));
    }

    /// <summary>Глифы ГУ сеточного уровня (закрепления узлов сетки, пружины, шарниры, жёсткие тела). Закрепления
    /// показываются вместе со знаками опор узлов схемы (<see cref="ShowSupportGlyphs"/>).</summary>
    public FemBoundaryGlyphSet BoundaryGlyphs { get; private set; } = FemBoundaryGlyphSet.Empty;

    /// <summary>Размер знаков линейных связей, м — как у знаков опор узлов схемы.</summary>
    public const double LineGlyphSize = 0.28;

    /// <summary>Глифы линейных связей граней пластин (уровень КонЭ, из сессии редактора — видны до сохранения).</summary>
    public FemLineGlyphSet LineSupportGlyphs { get; private set; } = FemLineGlyphSet.Empty;

    /// <summary>Грани пластинчатых КонЭ сессии по тегу КонЭ — для выбора граней и глифов.</summary>
    public IReadOnlyDictionary<string, List<FemPlateEdge>> PlateEdges { get; private set; } =
        new Dictionary<string, List<FemPlateEdge>>();

    /// <summary>Области схемы (контуры пластинчатых КонЭ), читаются при загрузке вида.</summary>
    List<CScore.Planar.PlanarRegion> _regions = [];

    /// <summary>Перестраивает грани пластин и глифы линейных связей по сессии (без БД).</summary>
    public void RefreshLineSupports(CScore.Fem.Editing.FemSchemaEditSession session)
    {
        PlateEdges = FemLineSupportGeometry.EdgesByMember(session.Members, _regions);
        var items = session.LineSupports
            .Select(s => (Support: s, Edge: FemLineSupportGeometry.Match(s, PlateEdges.GetValueOrDefault(s.MemberTag))))
            .Where(x => x.Edge != null)
            .Select(x => (x.Support, x.Edge!))
            .ToList();
        // Контур перенумерован, грань та же — ключ связи обновляется молча (концы совпадают).
        foreach (var (support, edge) in items)
            if (support.Key != edge.Key) support.AssignEdge(edge);
        LineSupportGlyphs = FemBoundaryGlyphs.BuildLines(items, LineGlyphSize);
        OnPropertyChanged(nameof(PlateEdges));
        OnPropertyChanged(nameof(LineSupportGlyphs));
    }

    /// <summary>Глифы ГУ узлов КонЭ: пружины (из сессии редактора — видны до сохранения) и жёсткие тела на узлах схемы
    /// (АЖТ фрагмента «по точкам», из БД — правке в редакторе не подлежат).</summary>
    public FemBoundaryGlyphSet NodeSpringGlyphs { get; private set; } = FemBoundaryGlyphSet.Empty;

    List<FemRigidBody>? _nodeRigidBodies;

    /// <summary>Перестраивает глифы пружин и тел узлов КонЭ и шарниров концов КонЭ по сессии (тела читаются из БД один
    /// раз).</summary>
    public void RefreshNodeSprings(CScore.Fem.Editing.FemSchemaEditSession session)
    {
        var bodies = _nodeRigidBodies ??= _memberOnly == null ? _db.GetFemNodeRigidBodies(_schemaId) : [];
        // Шарниры КонЭ рисуются как шарниры КЭ: стержень подаётся элементом на узлах схемы.
        var hinged = session.Members.Where(m => m.ElemType == "beam" && !m.IsMeshLocked && m.HasReleases)
            .Select(m => new FemElement
            {
                ElemTag = m.ElemTag, ElemType = "beam", NodeIdsJson = m.NodeIdsJson, ReleaseI = m.ReleaseI, ReleaseJ = m.ReleaseJ,
            })
            .ToList();
        bool needNodes = bodies.Count > 0 || hinged.Count > 0;
        // Тела и шарниры на узлах схемы рисуются как у сетки: узлы схемы подставляются узлами сетки с теми же тегами.
        var asMesh = !needNodes ? [] : session.Nodes.Select(n => new FemMeshNode { NodeTag = n.NodeTag, X = n.X, Y = n.Y, Z = n.Z }).ToList();
        NodeSpringGlyphs = session.NodeSprings.Count == 0 && !needNodes ? FemBoundaryGlyphSet.Empty
            : FemBoundaryGlyphs.Build(session.Nodes, asMesh, hinged, [], session.NodeSprings, bodies, LineGlyphSize);
        OnPropertyChanged(nameof(NodeSpringGlyphs));
    }

    /// <summary>Подпись слоя жёстких тел: при прореживании — сколько связей показано.</summary>
    public string RigidBodyGlyphsHeader => BoundaryGlyphs.RigidLinksShown < BoundaryGlyphs.RigidLinksTotal
        ? string.Format(Loc.S("Fem3DShowRigidBodiesThinned"), BoundaryGlyphs.RigidLinksShown, BoundaryGlyphs.RigidLinksTotal)
        : Loc.S("Fem3DShowRigidBodies");

    bool _showSectionGlyphs = true;
    /// <summary>Показывать контуры поперечных сечений и локальные оси стержней.</summary>
    public bool ShowSectionGlyphs
    {
        get => _showSectionGlyphs;
        set { if (_showSectionGlyphs == value) return; _showSectionGlyphs = value; OnPropertyChanged(); }
    }

    bool _showDirectionGlyphs = true;
    /// <summary>Показывать направления КонЭ: начало → конец стержня, нормаль пластины.</summary>
    public bool ShowDirectionGlyphs
    {
        get => _showDirectionGlyphs;
        set { if (_showDirectionGlyphs == value) return; _showDirectionGlyphs = value; OnPropertyChanged(); }
    }

    bool _showLoadValues;
    /// <summary>Показывать текстовые подписи значений нагрузок рядом со стрелками (узловых и на стержнях).</summary>
    public bool ShowLoadValues
    {
        get => _showLoadValues;
        set { if (_showLoadValues == value) return; _showLoadValues = value; OnPropertyChanged(); }
    }

    /// <summary>Показать или скрыть все глифы разом (опоры, пружины, шарниры, жёсткие тела, нагрузки, сечения, значения нагрузок).</summary>
    public void SetAllGlyphs(bool show)
    {
        ShowSupportGlyphs = ShowSpringGlyphs = ShowHingeGlyphs = ShowRigidBodyGlyphs = ShowFragmentCutGlyphs = show;
        ShowLoadGlyphs = ShowSectionGlyphs = ShowLoadValues = ShowDirectionGlyphs = show;
        PunchingJoints.SetShown(show);
    }

    /// <summary>
    /// Вид без глифов (опоры, пружины, шарниры, жёсткие тела, разрезы, нагрузки, сечения, направления, значения) — до
    /// загрузки, без перерисовки: страницы КонЭ и узла показывают только геометрию с подсветкой, независимо от основного
    /// вида схемы; включить слои можно меню глифов.
    /// </summary>
    public Fem3DVM WithoutGlyphs()
    {
        _showSupportGlyphs = _showSpringGlyphs = _showHingeGlyphs = _showRigidBodyGlyphs = _showFragmentCutGlyphs = false;
        _showLoadGlyphs = _showSectionGlyphs = _showDirectionGlyphs = _showLoadValues = false;
        ShowGrids = false;
        PunchingJoints.Disable();
        return this;
    }

    PunchingJointLayerVM? _punchingJoints;

    /// <summary>Слой узлов продавливания проекта (узлы не принадлежат схеме; положение — по сеткам проекта).</summary>
    public PunchingJointLayerVM PunchingJoints => _punchingJoints ??= new(() => PunchingJointGlyphs.Build(_db));

    /// <summary>
    /// Следить за узлами, сетками проекта и результатами задач продавливания; результат — отписка. Вызывается видом,
    /// пока он на экране (как <see cref="WatchGrids"/>). Результаты пишутся в потоке UI.
    /// </summary>
    public Action WatchPunchingJoints(Action changed)
    {
        void Reload() { PunchingJoints.Reload(); changed(); }
        void Joints() => Reload();
        void Grids(int? owner) { if (owner is null) Reload(); }
        void Results(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            static bool Punching(System.Collections.IList? items) => items?.OfType<CalcResult>()
                .Any(r => OpenCS.Tasks.PunchingBatchRunner.IsPunchingKind(r.TaskKind)) == true;
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset || Punching(e.NewItems) || Punching(e.OldItems))
                Reload();
        }
        _db.PunchingJointsChanged += Joints;
        _db.CoordinateGridsChanged += Grids;
        _db.CalcResults.CollectionChanged += Results;
        return () =>
        {
            _db.PunchingJointsChanged -= Joints;
            _db.CoordinateGridsChanged -= Grids;
            _db.CalcResults.CollectionChanged -= Results;
        };
    }

    List<CScore.Grids.CoordinateGrid>? _grids;

    /// <summary>Показывать сетки осей схемы (страницы КонЭ и узла — без них).</summary>
    public bool ShowGrids { get; private set; } = true;

    /// <summary>Видимые сетки схемы.</summary>
    public IReadOnlyList<CScore.Grids.CoordinateGrid> Grids
        => !ShowGrids || _schemaId == 0 ? [] : _grids ??= [.. _db.GetCoordinateGrids(_schemaId).Where(g => g.Visible)];

    /// <summary>Перечитать сетки при следующем обращении.</summary>
    public void ReloadGrids() => _grids = null;

    /// <summary>Следить за изменениями сеток схемы; результат — отписка.</summary>
    public Action WatchGrids(Action changed)
    {
        void Handler(int? owner)
        {
            if (owner != _schemaId) return;
            ReloadGrids();
            changed();
        }
        _db.CoordinateGridsChanged += Handler;
        return () => _db.CoordinateGridsChanged -= Handler;
    }

    FemDiagramLoadSource? _selectedDiagramLoadSource;
    public FemDiagramLoadSource? SelectedDiagramLoadSource
    {
        get => _selectedDiagramLoadSource;
        set { _selectedDiagramLoadSource = value; RefreshDiagramGlyphs(); OnPropertyChanged(); }
    }

    public FemSchemaSelectionVM? Selection { get; set; }
    public bool EditMode { get; set; }

    /// <summary>Точка, отмеченная на виде (узел, выбранный в дереве схемы); null — без метки.</summary>
    public Point3D? MarkerPoint { get; init; }

    /// <summary>
    /// Сессия редактирования схемы (страница схемы): вид строится по ней, а не по БД. <see cref="LoadAsync"/>
    /// читает сетку-подложку в фоне и строит вид один раз (раньше страница строила его синхронно, а
    /// LoadAsync — ещё раз по БД: на сетке в 120 тыс. КЭ это 2,3 с замирания и ещё ~5 с). Схема без
    /// конструктивного слоя строится по сетке, как в режиме просмотра.
    /// </summary>
    public Func<CScore.Fem.Editing.FemSchemaEditSession>? SessionSource { get; init; }

    /// <summary>Тег узла и его позиция — для построения кликабельных прокси в режиме редактирования.</summary>
    public List<(string Tag, Point3D Position)> NodeProxies { get; private set; } = [];
    /// <summary>Тег элемента и его концы — для построения кликабельных прокси в режиме редактирования.</summary>
    public List<(string Tag, Point3D P1, Point3D P2)> BarProxies { get; private set; } = [];

    public static Color ShellColor   => Color.FromArgb(180, 160, 190, 210);
    public static Color ShellBgColor => Color.FromArgb(100, 180, 180, 190);
    public static Color ShellHiColor => Color.FromArgb(210, 255, 100,  50);
    public static Color PlanarRegionMeshColor => Color.FromArgb(150, 100, 149, 237);
    /// <summary>Цвет элементов из кБ ЛИРЫ, нарисованных поверх её сетки.</summary>
    public static Color LockedMemberColor => Colors.DarkOrange;

    /// <summary>Режим схемы — показывает все КЭ, раскрашенные по жёсткости.</summary>
    public Fem3DVM(FemSchema schema, DatabaseService db)
    {
        _schemaId = schema.Id;
        _db       = db;
        Status    = Loc.S("Fem3DLoading");
        Mosaic.Changed += (_, _) => RefreshMosaic();
        Mosaic.Reader = () => PlateRebarMosaicVM.ReadAll(_db, _schemaId);
        InitFragment();
        // Результаты расчёта постановок — только в виде всей схемы.
        Mosaic.ResultLoader = LoadResultLayer;
    }

    /// <summary>Режим конструктивного элемента — показывает только КЭ этой группы.</summary>
    public Fem3DVM(FemMemberGroup member, DatabaseService db)
    {
        _schemaId   = member.SchemaId;
        _db         = db;
        _memberOnly = member;
        // Мозаика считается по КЭ сетки: у группы КонЭ — по КЭ её элементов.
        Mosaic.ScopeTags = member.IsMeshGroup
            ? FemCheckScope.GroupTags(member)
            : db.GetFemCheckScope(member).Elements.Select(e => e.Element.ElemTag).ToHashSet(StringComparer.Ordinal);
        Status      = Loc.S("Fem3DLoading");
        Mosaic.Changed += (_, _) => RefreshMosaic();
        Mosaic.Reader = () => PlateRebarMosaicVM.ReadAll(_db, _schemaId);
        InitFragment();
    }

    /// <summary>Режим схемы с подсветкой — все КЭ схемы, КЭ группы выделены красным
    /// (при включённой мозаике пластин вместо подсветки — мозаика по всей схеме).</summary>
    public Fem3DVM(FemMemberGroup member, DatabaseService db, bool highlightOnSchema)
    {
        _schemaId        = member.SchemaId;
        _db              = db;
        _highlightMember = highlightOnSchema ? member : null;
        Status           = Loc.S("Fem3DLoading");
        Mosaic.Changed += (_, _) => RefreshMosaic();
        Mosaic.Reader = () => PlateRebarMosaicVM.ReadAll(_db, _schemaId);
        InitFragment();
    }

    // ------------------------------------------------------------------------- фрагмент

    /// <summary>Фрагмент вида: скрытые КонЭ и КЭ сетки. Фильтр стоит до мозаики — шкалы и эпюры по видимому.</summary>
    public FemViewFragment Fragment { get; } = new();

    /// <summary>Фрагмент изменился и вид перестроен: сцену нужно собрать заново (вписать — если <c>true</c>).</summary>
    public event Action<bool>? FragmentApplied;

    /// <summary>Подпись фрагмента («показано N из M»); пусто — ничего не скрыто.</summary>
    public string FragmentText { get; private set; } = "";

    public bool IsFragmentActive => Fragment.IsActive;

    /// <summary>Тень скрытых: стержни (линии) и пластины, без выбора и наведения.</summary>
    public Point3DCollection? HiddenGhostLines { get; private set; }
    public IReadOnlyList<MeshGeometry3D> HiddenGhostShells { get; private set; } = [];

    // ------------------------------------------------------------------------- показ пластин

    static FemShellDisplay s_shellDisplay = FemShellDisplay.Visible;

    /// <summary>Показ пластин — общий для 3D-видов сеанса (как проекция камеры). Смена перестраивает вид;
    /// скрытые и тени пластин не выбираются.</summary>
    public FemShellDisplay ShellDisplay
    {
        get => s_shellDisplay;
        set
        {
            if (s_shellDisplay == value) return;
            s_shellDisplay = value;
            OnPropertyChanged();
            OnFragmentChanged();
        }
    }

    /// <summary>Пластины, убранные показом «тенью»: заливка тени (рисуется всегда, без выбора).</summary>
    public IReadOnlyList<MeshGeometry3D> ShellDisplayGhost { get; private set; } = [];

    IReadOnlyList<MeshGeometry3D> _topologyShellGhost = [];

    /// <summary>Пластина для показа: КЭ-пластина или плоский элемент (область).</summary>
    static bool IsShellLike(FemMember e) => e.ElemType == "shell" || e.PlanarRegionId.HasValue;

    /// <summary>Убирает пластины из видимых по <see cref="ShellDisplay"/>; при «тенью» — строит их тень.</summary>
    List<FemMember> FilterShells(List<FemMember> elements, Dictionary<string, Point3D> nodeMap, bool withRegions)
    {
        ShellDisplayGhost = [];
        if (s_shellDisplay == FemShellDisplay.Visible) return elements;
        var shells = elements.Where(IsShellLike).ToList();
        if (shells.Count == 0) return elements;
        if (s_shellDisplay == FemShellDisplay.Ghost)
            ShellDisplayGhost = BuildGhost(nodeMap, shells, withRegions).Shells;
        return elements.Where(e => !IsShellLike(e)).ToList();
    }

    // ------------------------------------------------------------------------- область страницы элемента

    /// <summary>Стержни элемента страницы (вид группы или подсветка): для ПКМ по нему в виде без редактирования.</summary>
    public IReadOnlyList<(string Tag, Point3D P1, Point3D P2)> ScopeBarSegments { get; private set; } = [];

    HashSet<string>? _scopeShellTags;

    /// <summary>Пластина <paramref name="tag"/> — элемента страницы: в виде группы — любая, на схеме — подсвеченная.</summary>
    /// <summary>Вид «Вся схема» с подсвеченной группой (страницы КонЭ, узла, группы).</summary>
    public bool IsHighlightMode => _highlightMember != null;

    public bool IsScopeShell(string tag) => _memberOnly != null || _scopeShellTags?.Contains(tag.Trim()) == true;

    (Point3DCollection? Lines, IReadOnlyList<MeshGeometry3D> Shells, int Visible, int Total) _topologyGhost = (null, [], 0, 0);
    (List<FemNode> Nodes, List<FemMember> Elements)? _lastTopology;

    /// <summary>Узлы показанной топологии (пусто — ещё не загружена).</summary>
    public IReadOnlyList<FemNode> TopologyNodes => _lastTopology?.Nodes ?? [];
    /// <summary>Фрагмент, заказанный до загрузки вида (из дерева проекта) — применяется после неё.</summary>
    Action? _pendingFragment;
    bool _zoomOnFragment;

    void InitFragment()
    {
        Fragment.SetMeshSource(() => _db.GetFemMeshElements(_schemaId));
        Fragment.Changed += (_, _) => OnFragmentChanged();
    }

    void OnFragmentChanged()
    {
        if (_lastTopology is { } t) ApplyTopology(t.Nodes, t.Elements);
        if (_meshOverlaySnapshot is { } snapshot) ApplyMeshOverlay(snapshot.Nodes, snapshot.Elements, notify: false);
        OnPropertyChanged(nameof(IsFragmentActive));
        if (IsLoading) return;   // сцену соберёт конец загрузки
        bool zoom = _zoomOnFragment;
        _zoomOnFragment = false;
        FragmentApplied?.Invoke(zoom);
    }

    /// <summary>Отображаемый элемент — КЭ сетки (сетка схемы без конструктивного слоя или подложка ЛИРЫ).</summary>
    bool IsMeshElement(FemMember element) => _meshIsSchema || _bgSet.Contains(element);

    bool IsFragmentVisible(FemMember element) => IsMeshElement(element)
        ? Fragment.IsMeshVisible(element.ElemTag)
        : Fragment.IsMemberVisible(element.ElemTag);

    /// <summary>Атомы фрагмента выбранного в 3D: КонЭ (у схемы без конструктивного слоя — КЭ) и КЭ сетки.</summary>
    public List<string> SelectionAtoms()
    {
        if (ResultSelection is { } result) return FemViewFragment.AtomsOfMesh(result.Elements).ToList();
        if (Selection == null) return [];
        var atoms = FemViewFragment.AtomsOfMesh(Selection.SelectedMeshElemTags).ToList();
        atoms.AddRange(_meshIsSchema
            ? FemViewFragment.AtomsOfMesh(Selection.SelectedElemTags)
            : Fragment.AtomsOfMembers(Selection.SelectedElemTags));
        return atoms;
    }

    public bool HasSelection => ResultSelection is { } result
        ? result.Elements.Count > 0
        : Selection is { } s && s.SelectedElemTags.Count + s.SelectedMeshElemTags.Count > 0;

    /// <summary>Выбор в показанном результате расчёта; null — результат не показан.</summary>
    public FemResult.FemResultSelection? ResultSelection => IsResultShown ? Mosaic.ActiveResult?.Selection : null;

    /// <summary>Выбор в показанном результате изменился (или показан другой результат, или результат скрыт).</summary>
    public event Action? ResultSelectionChanged;

    FemResult.FemResultLayer? _selectionLayer;

    void TrackResultSelection(FemResult.FemResultLayer? layer)
    {
        if (ReferenceEquals(layer, _selectionLayer)) return;
        if (_selectionLayer != null) _selectionLayer.Selection.Changed -= OnResultSelectionChanged;
        _selectionLayer = layer;
        if (layer != null)
        {
            layer.Selection.Changed += OnResultSelectionChanged;
            layer.Selection.IsVisible = Fragment.IsMeshVisible;
        }
        ResultSelectionChanged?.Invoke();
    }

    void OnResultSelectionChanged() => ResultSelectionChanged?.Invoke();

    /// <summary>Показать только выбранное (вид вписывается в фрагмент).</summary>
    public bool ShowOnlySelection()
    {
        _zoomOnFragment = true;
        bool done = Fragment.ShowOnly(SelectionAtoms());
        _zoomOnFragment = false;
        return done;
    }

    /// <summary>Скрыть выбранное; выбор снимается — скрытое не выбирается.</summary>
    public bool HideSelection()
    {
        if (!Fragment.Hide(SelectionAtoms())) return false;
        Selection?.Clear();
        ResultSelection?.Clear();
        return true;
    }

    /// <summary>Фрагмент по элементам из меню 3D-вида: КонЭ (у схемы без конструктивного слоя — КЭ) или КЭ сетки.</summary>
    public bool FragmentElements(IReadOnlyCollection<string> tags, bool meshElements, FemFragmentAction action)
    {
        var atoms = meshElements || _meshIsSchema ? FemViewFragment.AtomsOfMesh(tags).ToList() : Fragment.AtomsOfMembers(tags).ToList();
        _zoomOnFragment = action == FemFragmentAction.ShowOnly;
        bool done = action switch
        {
            FemFragmentAction.ShowOnly => Fragment.ShowOnly(atoms),
            FemFragmentAction.Hide => Fragment.Hide(atoms),
            _ => Fragment.Show(atoms),
        };
        _zoomOnFragment = false;
        if (done && action == FemFragmentAction.Hide) { Selection?.Clear(); ResultSelection?.Clear(); }
        return done;
    }

    public bool InvertFragment() => Fragment.Invert();

    public bool ShowAllFragment() => Fragment.ShowAll();

    /// <summary>Группы схемы для меню фрагмента.</summary>
    public IReadOnlyList<FemMemberGroup> FragmentGroups =>
        _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId)?.MemberGroups.ToList() ?? [];

    /// <summary>Фрагмент по группе; пока вид грузится — после загрузки.</summary>
    public void ApplyGroupFragment(FemMemberGroup group, FemFragmentAction action) =>
        WhenLoaded(() => DoFragment(Fragment.AtomsOfGroup(group).ToList(), action));

    /// <summary>Фрагмент по КонЭ (из дерева проекта); пока вид грузится — после загрузки.</summary>
    public void ApplyMembersFragment(IReadOnlyCollection<string> memberTags, FemFragmentAction action) =>
        WhenLoaded(() => FragmentElements(memberTags, meshElements: false, action));

    void WhenLoaded(Action apply)
    {
        if (IsLoading || _lastTopology == null) { _pendingFragment = apply; return; }
        apply();
    }

    void DoFragment(IReadOnlyCollection<string> atoms, FemFragmentAction action)
    {
        _zoomOnFragment = action == FemFragmentAction.ShowOnly;
        _ = action switch
        {
            FemFragmentAction.ShowOnly => Fragment.ShowOnly(atoms),
            FemFragmentAction.Hide => Fragment.Hide(atoms),
            _ => Fragment.Show(atoms),
        };
        _zoomOnFragment = false;
    }

    void ApplyPendingFragment()
    {
        if (_pendingFragment is not { } pending) return;
        _pendingFragment = null;
        if (_lastTopology != null) pending();
    }

    /// <summary>Видимые и скрытые фрагментом элементы; без фрагмента — все видимы.</summary>
    (List<FemMember> Visible, List<FemMember> Hidden) SplitByFragment(List<FemMember> elements)
    {
        if (!Fragment.IsActive) return (elements, []);
        var visible = new List<FemMember>(elements.Count);
        var hidden = new List<FemMember>();
        foreach (var e in elements) (IsFragmentVisible(e) ? visible : hidden).Add(e);
        return (visible, hidden);
    }

    /// <summary>Тень скрытых: стержни линиями, пластины и плоские элементы — заливкой (без тегов выбора).</summary>
    (Point3DCollection? Lines, IReadOnlyList<MeshGeometry3D> Shells) BuildGhost(Dictionary<string, Point3D> nodeMap,
        List<FemMember> hidden, bool withRegions)
    {
        if (hidden.Count == 0) return (null, []);
        var lines = BuildLinePoints(nodeMap, hidden.Where(e => e.ElemType == "beam"));
        var shells = new List<MeshGeometry3D>();
        if (BuildShellMesh(nodeMap, hidden, register: false) is { } mesh) shells.Add(mesh);
        if (withRegions)
            foreach (var pv in BuildPlanarRegionVisuals(hidden))
            {
                shells.Add(pv.Mesh);
                foreach (var p in pv.EdgePoints) lines.Add(p);
            }
        return (lines.Count > 0 ? lines : null, shells);
    }

    void SetFragmentText(int visible, int total)
    {
        string text = Fragment.IsActive ? string.Format(Loc.S("Fem3DFragmentShown"), visible, total) : "";
        if (text == FragmentText) return;
        FragmentText = text;
        OnPropertyChanged(nameof(FragmentText));
    }

    public async Task LoadAsync()
    {
        IsLoading = true;
        _resultMesh = null;   // сетку могли перестроить
        Fragment.SetMeshSource(() => _db.GetFemMeshElements(_schemaId));
        NoData    = false;
        Status    = Loc.S("Fem3DLoading");

        // Схема без конструктивного слоя (импорт ЛИРЫ/SCAD) — обычным путём: сетка и есть схема, её КЭ
        // выбираются кликом. По сессии сетка импорта была бы лишь подложкой.
        if (SessionSource?.Invoke() is { } session && (session.Nodes.Count > 0 || session.Members.Count > 0))
        {
            await LoadSessionAsync(SessionSource);
            return;
        }

        try
        {
            var allNodes    = await Task.Run(() => _db.GetFemNodes(_schemaId));
            var allElements = await Task.Run(() => _db.GetFemMembers(_schemaId));

            // Схемы, импортированные из ЛИРА/SCAD, пишут топологию сразу в mesh-слой и не создают
            // конструктивный слой (FemNode/FemMember) — тогда источником геометрии для 3D-вида
            // (сплошная заливка пластин, полные рёбра, группировка стержней по сечению) служит
            // именно mesh-слой, а не одна лишь тонкая оверлейная сетка.
            bool constructiveEmpty = allNodes.Count == 0 && allElements.Count == 0;
            _meshIsSchema = constructiveEmpty;
            bool importedBackground = false;
            // Глифы нагрузок и опор строятся только по конструктивному слою: у подложки из сетки ЛИРЫ
            // свои Id (другая таблица), они пересекаются с Id элементов и узлов слоя.
            var ownNodes = allNodes;
            var ownElements = allElements;
            List<FemElement>? meshElements = null;
            if (constructiveEmpty)
            {
                var meshNodes    = await Task.Run(() => _db.GetFemMeshNodes(_schemaId));
                meshElements = await Task.Run(() => _db.GetFemMeshElements(_schemaId));
                var fragmentMesh = meshElements;
                Fragment.SetMeshSource(() => fragmentMesh);
                allNodes    = meshNodes.Select(ToFemNode).ToList();
                allElements = meshElements.Select(ToFemMember).ToList();
                _meshSchemaImported = new HashSet<FemMember>(
                    allElements.Where((_, i) => meshElements[i].Origin == FemMember.MeshSourceImported),
                    ReferenceEqualityComparer.Instance);
            }
            else if (await Task.Run(LoadImportedBackground))
            {
                // Схема ЛИРЫ с элементами из кБ: сетка ЛИРЫ — подложка, поверх неё элементы
                // утолщённым контуром (см. ApplyTopology/BuildPlanarRegionVisuals).
                importedBackground = true;
                allNodes    = MergeNodes(_bgNodes!, allNodes);
                allElements = [.. _bgElements!, .. allElements];
            }

            Mosaic.Apply((await Task.Run(() => PlateRebarMosaicVM.Read(_db, _schemaId, meshElements ?? Interlocked.Exchange(ref _meshElementsForMosaic, null)))).WithProject(_db, _schemaId));
            ApplyTopology(allNodes, allElements);
            _diagramNodes = importedBackground ? ownNodes : allNodes;
            _diagramMembers = importedBackground ? ownElements : allElements;
            _diagramLoadCases = _db.GetFemLoadCases(_schemaId);
            _diagramNodeLoads = _db.GetFemNodeLoads(_schemaId);
            _diagramMemberLoads = _db.GetFemMemberLoads(_schemaId);
            _diagramKinematicLoads = _db.GetFemKinematicLoads(_schemaId);
            _diagramElementLoads = _db.GetFemElementLoads(_schemaId);
            _loadMesh = null;
            _programBarRotations = null;
            RefreshDiagramSources(_diagramLoadCases, []);
            if (_memberOnly == null && _highlightMember == null && !constructiveEmpty && !importedBackground)
                await LoadMeshOverlayAsync();
            if (constructiveEmpty) _boundaryMesh = (await Task.Run(() => _db.GetFemMeshNodes(_schemaId)), meshElements!);
            await LoadBoundaryAsync();
            ApplyPendingFragment();
        }
        finally
        {
            IsLoading = false;
            Status    = "";
        }
    }

    async Task LoadSessionAsync(Func<CScore.Fem.Editing.FemSchemaEditSession> source)
    {
        try
        {
            bool importedBackground = await Task.Run(LoadImportedBackground);
            _regions = await Task.Run(() => _db.GetPlanarRegions(_schemaId));
            var session = source();
            ApplySession(session);
            var meshElements = Interlocked.Exchange(ref _meshElementsForMosaic, null);
            Mosaic.Apply((await Task.Run(() => PlateRebarMosaicVM.Read(_db, _schemaId, meshElements))).WithProject(_db, _schemaId));
            if (!importedBackground)
                await LoadMeshOverlayAsync();
            await LoadBoundaryAsync();
            ApplyPendingFragment();
        }
        finally
        {
            IsLoading = false;
            Status    = "";
        }
    }

    /// <summary>Сетка, уже прочитанная видом (схема без конструктивного слоя), — чтобы глифы ГУ не читали её снова.</summary>
    (List<FemMeshNode> Nodes, List<FemElement> Elements)? _boundaryMesh;

    /// <summary>
    /// ГУ сетки изменились вне редактора (поля из таблиц): глифы ГУ и мозаика (C1, пружины) перечитываются в фоне.
    /// </summary>
    public async Task ReloadBoundaryAsync()
    {
        await LoadBoundaryAsync();
        if (Mosaic.Reader is { } read) Mosaic.Apply(await Task.Run(read));
    }

    /// <summary>
    /// Читает ГУ сеточного уровня и строит их глифы (в фоне). Сетка читается, только если ГУ есть. В режиме
    /// конструктивного элемента ГУ не показываются.
    /// </summary>
    async Task LoadBoundaryAsync()
    {
        if (_memberOnly != null) return;
        var cached = _boundaryMesh;
        _boundaryMesh = null;
        // Шарниры родных КонЭ рисуются из сессии (NodeSpringGlyphs: видны до сетки и сразу после правки) — у их КЭ
        // сетки не повторяются (иначе у конца два кружка разного размера, а после правки — устаревший).
        var sessionMembers = SessionSource?.Invoke() is { } session
            ? session.Members.Where(m => !m.IsMeshLocked).Select(m => m.ElemTag).ToHashSet(StringComparer.Ordinal)
            : null;
        BoundaryGlyphs = await Task.Run(() =>
        {
            var supports = _db.GetFemMeshNodeSupports(_schemaId);
            // Пружины узлов КонЭ — из сессии редактора (NodeSpringGlyphs), здесь только узлов сетки.
            var springs = FemFieldService.EffectiveSprings(_db, _schemaId).Where(s => s.TargetKind != FemSpringTargetKinds.Node).ToList();
            var bodies = _db.GetFemRigidBodies(_schemaId);
            if (supports.Count == 0 && springs.Count == 0 && bodies.Count == 0 && !_db.HasFemElementReleases(_schemaId))
                return FemBoundaryGlyphSet.Empty;
            var (meshNodes, elements) = cached ?? (_db.GetFemMeshNodes(_schemaId), _db.GetFemMeshElements(_schemaId));
            var hingeSource = sessionMembers is { Count: > 0 }
                ? elements.Where(e => e.SourceMemberTag is not { } src || !sessionMembers.Contains(src)).ToList()
                : elements;
            return FemBoundaryGlyphs.Build([], meshNodes, hingeSource, supports, springs, bodies,
                FemBoundaryGlyphs.GlyphSize(meshNodes, elements));
        });
        OnPropertyChanged(nameof(BoundaryGlyphs));
        OnPropertyChanged(nameof(RigidBodyGlyphsHeader));
    }

    readonly object _bgLock = new();
    // Все КЭ сетки, прочитанные для подложки, — чтобы мозаика не читала их второй раз (один раз).
    List<FemElement>? _meshElementsForMosaic;
    List<FemNode>? _bgNodes;
    List<FemMember>? _bgElements;
    HashSet<FemMember> _bgSet = new(ReferenceEqualityComparer.Instance);
    HashSet<string> _bgOnlyNodeTags = new(StringComparer.Ordinal);

    /// <summary>Загружает (один раз) импортированную сетку схемы как подложку вида. False — сетки ЛИРЫ нет.</summary>
    bool LoadImportedBackground()
    {
        // Вызывается и из фонового потока (LoadSessionAsync), и из UI-потока (LoadFromSession после правок).
        lock (_bgLock)
        {
            if (_bgElements == null)
            {
                if (_db.HasImportedMesh(_schemaId))
                {
                    _bgNodes = _db.GetFemMeshNodes(_schemaId).Where(n => n.Origin == FemMember.MeshSourceImported).Select(ToFemNode).ToList();
                    var meshElements = _db.GetFemMeshElements(_schemaId);
                    _meshElementsForMosaic = meshElements;
                    _bgElements = meshElements.Where(e => e.Origin == FemMember.MeshSourceImported).Select(ToFemMember).ToList();
                }
                else
                {
                    _bgNodes = [];
                    _bgElements = [];
                }
                _bgSet = new HashSet<FemMember>(_bgElements, ReferenceEqualityComparer.Instance);
            }
            return _bgElements.Count > 0;
        }
    }

    /// <summary>Узлы подложки и конструктивного слоя без повторов тегов (узел слоя важнее: он редактируется).</summary>
    List<FemNode> MergeNodes(List<FemNode> background, List<FemNode> own)
    {
        var ownTags = own.Select(n => n.NodeTag).ToHashSet(StringComparer.Ordinal);
        _bgOnlyNodeTags = background.Select(n => n.NodeTag).Where(t => !ownTags.Contains(t)).ToHashSet(StringComparer.Ordinal);
        return [.. background.Where(n => !ownTags.Contains(n.NodeTag)), .. own];
    }

    static FemNode ToFemNode(FemMeshNode n) => new()
    {
        NodeTag = n.NodeTag, X = n.X, Y = n.Y, Z = n.Z,
    };

    static FemMember ToFemMember(FemElement e) => new()
    {
        Id = e.Id,
        ElemTag = e.ElemTag, ElemType = e.ElemType, NodeIdsJson = e.NodeIdsJson,
        SectionTag = e.SectionTag, MaterialTag = e.MaterialTag, ThicknessM = e.ThicknessM,
    };

    public async Task LoadMeshOverlayAsync()
    {
        var requestVersion = Interlocked.Increment(ref _meshOverlayRequestVersion);
        var snapshot = await Task.Run(() =>
        {
            var nodes = _db.GetFemMeshNodes(_schemaId);
            var elements = _db.GetFemMeshElements(_schemaId);
            return (nodes, elements);
        });

        if (requestVersion != Volatile.Read(ref _meshOverlayRequestVersion)) return;
        // Сетка прочитана — она же источник КЭ для фрагмента (после дискретизации номера КЭ новые).
        _meshOverlaySnapshot = (snapshot.nodes, snapshot.elements);
        Fragment.SetMeshSource(() => snapshot.elements);
        // Глифы нагрузок на КЭ/КонЭ и собственного веса строятся по сетке (_loadMesh): после сборки сетки прежняя
        // (у фрагмента без сохранения сетки — пустая) устарела — без сброса нагрузки на плите не видны до переоткрытия.
        _programBarRotations = null;
        if (_loadMesh != null)
        {
            _loadMesh = null;
            if (ShowLoadGlyphs) RefreshDiagramGlyphs();
        }
        // Сетка схемы могла только что принять пластины областей — их снимки больше не рисуются отдельно.
        if (_edgeElements != null)
        {
            (PlanarRegionMeshEdgePoints, PlanarRegionMeshNodePoints) = BuildPlanarRegionMeshOverlay(_edgeElements);
            OnPropertyChanged(nameof(PlanarRegionMeshEdgePoints));
            OnPropertyChanged(nameof(PlanarRegionMeshNodePoints));
        }
        ApplyMeshOverlay(snapshot.nodes, snapshot.elements);
    }

    (List<FemMeshNode> Nodes, List<FemElement> Elements)? _meshOverlaySnapshot;

    /// <summary>Рёбра и узлы сетки дискретизации — без КЭ, скрытых фрагментом.</summary>
    void ApplyMeshOverlay(List<FemMeshNode> nodes, List<FemElement> elements, bool notify = true)
    {
        var nodeMap = new Dictionary<int, Point3D>();
        var meshNodePoints = new Point3DCollection();
        bool filtered = Fragment.IsActive;
        HashSet<int>? usedNodes = filtered ? [] : null;
        if (filtered)
            foreach (var element in elements)
                if (Fragment.IsMeshVisible(element.ElemTag))
                    try { usedNodes!.UnionWith(NodeIds(element.NodeIdsJson)); } catch (JsonException) { }
        // Пластины «тенью / скрыты»: рёбра КЭ-пластин сетки не рисуются (узлы — как есть).
        bool skipShells = s_shellDisplay != FemShellDisplay.Visible;
        foreach (var node in nodes)
        {
            if (usedNodes != null && (!int.TryParse(node.NodeTag, out var used) || !usedNodes.Contains(used))) continue;
            meshNodePoints.Add(new Point3D(node.X, node.Y, node.Z));
            if (!int.TryParse(node.NodeTag, out var nodeTag)) continue;
            nodeMap.TryAdd(nodeTag, new Point3D(node.X, node.Y, node.Z));
        }

        var linePoints = new Point3DCollection();
        var seenEdges = new HashSet<(int, int)>();

        foreach (var element in elements)
        {
            if (filtered && !Fragment.IsMeshVisible(element.ElemTag)) continue;
            int[] nodeIds;
            try
            {
                nodeIds = NodeIds(element.NodeIdsJson);
            }
            catch (JsonException)
            {
                continue;
            }

            if (nodeIds.Length < 2) continue;
            if (skipShells && nodeIds.Length > 2) continue;
            // Пластина — весь контур (Q4 хранится «1 2 4 3»), общие рёбра соседних КЭ — один раз.
            int[] contour = nodeIds.Length == 4 ? [nodeIds[0], nodeIds[1], nodeIds[3], nodeIds[2]] : nodeIds;
            int edgeCount = contour.Length == 2 ? 1 : contour.Length;
            for (int i = 0; i < edgeCount; i++)
            {
                int a = contour[i], b = contour[(i + 1) % contour.Length];
                if (contour.Length > 2 && !seenEdges.Add(a < b ? (a, b) : (b, a))) continue;
                if (!nodeMap.TryGetValue(a, out var first) || !nodeMap.TryGetValue(b, out var second)) continue;
                linePoints.Add(first);
                linePoints.Add(second);
            }
        }

        if (linePoints.Count > 0)
            linePoints.Freeze();
        if (meshNodePoints.Count > 0)
            meshNodePoints.Freeze();
        MeshLinePoints = linePoints.Count > 0 ? linePoints : null;
        MeshNodePoints = meshNodePoints.Count > 0 ? meshNodePoints : null;
        if (!notify) return;   // смена фрагмента: сцену соберёт FragmentApplied
        OnPropertyChanged(nameof(MeshLinePoints));
        OnPropertyChanged(nameof(MeshNodePoints));
    }

    /// <summary>Синхронно перестраивает геометрию из живой сессии редактирования (без БД).
    /// Используется в режиме редактирования, чтобы созданные/изменённые узлы и стержни
    /// сразу отражались в 3D без ожидания сохранения.</summary>
    public void LoadFromSession(CScore.Fem.Editing.FemSchemaEditSession session)
    {
        LoadImportedBackground();
        ApplySession(session);
        IsLoading = false;
        Status    = "";
    }

    void ApplySession(CScore.Fem.Editing.FemSchemaEditSession session)
    {
        _meshIsSchema = _bgElements!.Count > 0 && session.Nodes.Count == 0 && session.Members.Count == 0;
        if (_bgElements.Count > 0)
            ApplyTopology(MergeNodes(_bgNodes!, session.Nodes), [.. _bgElements!, .. session.Members]);
        else
            ApplyTopology(session.Nodes, session.Members);
        _diagramNodes = session.Nodes;
        _diagramMembers = session.Members;
        _diagramLoadCases = session.LoadCases;
        _diagramNodeLoads = session.NodeLoads;
        _diagramMemberLoads = session.MemberLoads;
        _diagramKinematicLoads = session.KinematicLoads;
        _diagramElementLoads = session.ElementLoads;
        DiagramNodePositions = session.Nodes.ToDictionary(node => node.Id, node => new Point3D(node.X, node.Y, node.Z));
        RefreshDiagramSources(session.LoadCases, session.LoadDefinitions);
        RefreshDiagramGlyphs();
        RefreshLineSupports(session);
        RefreshNodeSprings(session);
    }

    void RefreshDiagramSources(
        IReadOnlyList<FemLoadCase> loadCases,
        IReadOnlyList<FemLoadDefinition> definitions)
    {
        var selectedLoadCaseId = SelectedDiagramLoadSource?.LoadCase?.Id;
        var selectedDefinitionId = SelectedDiagramLoadSource?.Definition?.Id;
        DiagramLoadSources = loadCases
            .Select(loadCase => new FemDiagramLoadSource(loadCase.Tag, loadCase, null))
            .Concat(definitions.Select(definition => new FemDiagramLoadSource(definition.Tag, null, definition)))
            .ToList();
        // Первый показ — активное загружение схемы (запомненное), иначе прежний выбор или первое загружение.
        var preferred = SelectedDiagramLoadSource == null && PreferredLoadCaseTag is { } tag
            ? DiagramLoadSources.FirstOrDefault(source => source.LoadCase?.Tag == tag)
            : null;
        // Прежний выбор — по виду источника: у загружения Definition = null, и «null == null» уводил выбор на первое
        // загружение после любой правки нагрузок.
        SelectedDiagramLoadSource = preferred ?? DiagramLoadSources.FirstOrDefault(source =>
            selectedLoadCaseId is int lcId ? source.LoadCase?.Id == lcId
            : selectedDefinitionId is int defId && source.Definition?.Id == defId)
            ?? DiagramLoadSources.FirstOrDefault(source => source.LoadCase != null);
        OnPropertyChanged(nameof(DiagramLoadSources));
    }

    /// <summary>Активное загружение схемы (имя) — источник глифов при первом показе.</summary>
    public string? PreferredLoadCaseTag { get; set; }

    /// <summary>Показывает нагрузки комбинации (определения) по имени; активное загружение не меняется.</summary>
    public void SelectDiagramDefinition(string tag)
    {
        if (DiagramLoadSources.FirstOrDefault(source => source.Definition?.Tag == tag) is { } source)
            SelectedDiagramLoadSource = source;
    }

    /// <summary>Выбирает исходное загружение как источник глифов в 3D-виде.</summary>
    public void SelectDiagramLoadCase(FemLoadCase loadCase)
    {
        ArgumentNullException.ThrowIfNull(loadCase);
        SelectedDiagramLoadSource = DiagramLoadSources.FirstOrDefault(source => source.LoadCase?.Id == loadCase.Id);
    }

    void RefreshDiagramGlyphs()
    {
        var resolved = SelectedDiagramLoadSource switch
        {
            { LoadCase: { } loadCase } => FemLoadExpressionResolver.Resolve(
                new FemLoadExpression { Mode = FemLoadExpressionMode.Single, LoadCaseIds = [loadCase.Id] },
                [loadCase], _diagramNodeLoads, _diagramMemberLoads, _diagramKinematicLoads),
            { Definition: { } definition } => FemLoadExpressionResolver.Resolve(
                definition.GetExpression(), _diagramLoadCases, _diagramNodeLoads, _diagramMemberLoads, _diagramKinematicLoads),
            _ => new FemResolvedLoads([], [], [])
        };
        var displayNodeLoads = resolved.NodeLoads
            .Where(load => load.Fx != 0 || load.Fy != 0 || load.Fz != 0 ||
                           load.Mx != 0 || load.My != 0 || load.Mz != 0)
            .Select(load => new FemResolvedNodeLoad(
                load.NodeId, load.Fx, load.Fy, load.Fz, load.Mx, load.My, load.Mz))
            .ToArray();
        var displayKinematicLoads = resolved.KinematicLoads.Where(load => load.Value != 0).ToArray();
        DiagramGlyphs = FemDiagramGlyphFactory.Create(
            _diagramNodes, displayNodeLoads, displayKinematicLoads, ShowSupportGlyphs, ShowLoadGlyphs);
        MemberLoadGlyphs = ShowLoadGlyphs
            ? FemMemberLoadGlyphFactory.Create(_diagramMembers, _diagramNodes, resolved.MemberLoads)
            : [];
        ElementLoadGlyphs = ShowLoadGlyphs ? BuildElementLoadGlyphs() : null;
        OnPropertyChanged(nameof(DiagramGlyphs));
        OnPropertyChanged(nameof(MemberLoadGlyphs));
        OnPropertyChanged(nameof(ElementLoadGlyphs));
    }

    /// <summary>Глифы нагрузок на КЭ и собственного веса по выбранному источнику; сетка читается лениво.</summary>
    CScore.Fem.Loads.FemElementLoadGlyphSet? BuildElementLoadGlyphs()
    {
        var terms = SelectedDiagramLoadSource switch
        {
            { LoadCase: { } loadCase } => [(loadCase, 1.0)],
            { Definition: { } definition } => FemLoadExpressionResolver.Terms(definition.GetExpression(), _diagramLoadCases),
            _ => (IReadOnlyList<(FemLoadCase, double)>)[],
        };
        var ids = terms.Select(t => t.Item1.Id).ToHashSet();
        if (!terms.Any(t => t.Item1.SelfWeightFactor is { } k && k != 0) &&
            !_diagramElementLoads.Any(l => ids.Contains(l.LoadCaseId))) return null;
        _loadMesh ??= new CScore.Fem.Loads.FemLoadMeshContext(_db.GetFemMeshNodes(_schemaId), _db.GetFemMeshElements(_schemaId),
            _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId)?.MemberGroups.ToList(),
            Services.FemSelfWeightSourceFactory.Create(_db, _schemaId),
            _db.GetFemMembers(_schemaId).GroupBy(m => m.ElemTag, StringComparer.Ordinal)
               .ToDictionary(g => g.Key, g => g.First().RotationDeg, StringComparer.Ordinal));
        return CScore.Fem.Loads.FemElementLoadGlyphs.Build(terms, _diagramElementLoads, _loadMesh);
    }

    /// <summary>Отображаемый элемент входит в группу: у группы КЭ — КЭ сетки (сетка схемы без конструктивного
    /// слоя или подложка) с номером из состава; у группы КонЭ — конструктивный элемент с тегом из состава.
    /// Номер КЭ сетки может совпасть с тегом конструктивного элемента, поэтому слой проверяется явно.</summary>
    bool InGroup(FemMember element, FemMemberGroup group, HashSet<string> tags) =>
        tags.Contains(element.ElemTag.Trim()) && group.IsMeshGroup == (_meshIsSchema || _bgSet.Contains(element));

    /// <summary>Конструктивного слоя нет — отображаемые элементы и есть КЭ сетки (импорт ЛИРЫ/SCAD).</summary>
    bool _meshIsSchema;

    /// <summary>Импортированные КЭ среди отображаемых, когда сетка и есть схема.</summary>
    HashSet<FemMember> _meshSchemaImported = new(ReferenceEqualityComparer.Instance);

    /// <summary>КЭ импортированной сетки — выбираются в 3D в режиме «КЭ сетки» (у КЭ дискретизации номера
    /// меняются при пересетке, в группы КЭ они не входят).</summary>
    bool IsPickableMesh(FemMember element) => _bgSet.Contains(element) || _meshSchemaImported.Contains(element);

    Dictionary<string, FemMember> _meshPickByTag = new(StringComparer.Ordinal);

    /// <summary>В схеме есть КЭ импортированной сетки, которые можно выбрать в 3D.</summary>
    public List<(string Tag, Point3D Position)> MeshNodeProxies { get; private set; } = [];

    public bool HasPickableMesh => _meshPickByTag.Count > 0;

    /// <summary>Сетка и есть схема (нет конструктивного слоя, импорт ЛИРЫ/SCAD).</summary>
    public bool MeshIsSchema => _meshIsSchema;

    /// <summary>Стержни импортированной сетки для выбора щелчком (по расстоянию до проекции на экране).</summary>
    public IReadOnlyList<(string Tag, Point3D P1, Point3D P2)> MeshPickBars { get; private set; } = [];

    void ApplyTopology(List<FemNode> allNodes, List<FemMember> allElements)
    {
        _lastTopology = (allNodes, allElements);
        _meshMosaic = null;
        Fragment.SetMembers(allElements.Where(e => !IsMeshElement(e)).Select(e => e.ElemTag));
        // В режиме члена — фильтруем только нужные КЭ
        List<FemMember> elements;
        if (_memberOnly != null)
        {
            var tags = FemCheckScope.GroupTags(_memberOnly);
            elements = allElements.Where(e => InGroup(e, _memberOnly, tags)).ToList();
        }
        else
        {
            elements = allElements;
        }

        // В режиме просмотра пустая схема — это нормальный повод показать «нет данных».
        // В режиме редактирования оверлей перекрывал бы клики по пустому 3D-виду, где как раз
        // и создаётся самый первый узел, поэтому там он никогда не показывается.
        if (!EditMode && (allNodes.Count == 0 || elements.Count == 0))
        {
            BarGroups        = [];
            BarDiagram       = null;
            ShellMesh        = null;
            HiShellMesh      = null;
            PlanarRegionVisuals = [];
            ShellEdgePoints  = null;
            _edgeElements    = null;
            NodePoints       = null;
            PlanarRegionMeshEdgePoints = null;
            PlanarRegionMeshNodePoints = null;
            MeshNodeProxies = [];
            NodeProxies      = [];
            BarProxies       = [];
            SectionGlyphs    = [];
            DirectionGlyphs  = [];
            NoData           = true;
            OnPropertyChanged(nameof(BarGroups));
            OnPropertyChanged(nameof(ShellMesh));
            OnPropertyChanged(nameof(HiShellMesh));
            OnPropertyChanged(nameof(PlanarRegionVisuals));
            OnPropertyChanged(nameof(ShellEdgePoints));
            OnPropertyChanged(nameof(NodePoints));
            OnPropertyChanged(nameof(PlanarRegionMeshEdgePoints));
            OnPropertyChanged(nameof(PlanarRegionMeshNodePoints));
            OnPropertyChanged(nameof(SectionGlyphs));
            OnPropertyChanged(nameof(DirectionGlyphs));
            return;
        }
        NoData = false;

        if (EditMode && elements.Count == 0)
        {
            BarGroups        = [];
            BarDiagram       = null;
            ShellMesh        = null;
            HiShellMesh      = null;
            PlanarRegionVisuals = [];
            ShellEdgePoints  = null;
            _edgeElements    = null;
            NodePoints       = new Point3DCollection(allNodes.Select(n => new Point3D(n.X, n.Y, n.Z)));
            PlanarRegionMeshEdgePoints = null;
            PlanarRegionMeshNodePoints = null;
            MeshNodeProxies = [];
            NodeProxies      = allNodes.Select(n => (n.NodeTag, new Point3D(n.X, n.Y, n.Z))).ToList();
            BarProxies       = [];
            SectionGlyphs    = [];
            DirectionGlyphs  = [];
            OnPropertyChanged(nameof(BarGroups));
            OnPropertyChanged(nameof(ShellMesh));
            OnPropertyChanged(nameof(HiShellMesh));
            OnPropertyChanged(nameof(PlanarRegionVisuals));
            OnPropertyChanged(nameof(ShellEdgePoints));
            OnPropertyChanged(nameof(NodePoints));
            OnPropertyChanged(nameof(PlanarRegionMeshEdgePoints));
            OnPropertyChanged(nameof(PlanarRegionMeshNodePoints));
            OnPropertyChanged(nameof(SectionGlyphs));
            OnPropertyChanged(nameof(DirectionGlyphs));
            return;
        }

        var nodeMap = allNodes.ToDictionary(n => n.NodeTag, n => new Point3D(n.X, n.Y, n.Z));

        // Фрагмент: дальше всё строится по видимым; скрытые — тенью.
        var shownAndHidden = elements;
        (elements, var hiddenElements) = SplitByFragment(elements);
        var ghost = BuildGhost(nodeMap, hiddenElements, withRegions: true);
        _topologyGhost = (ghost.Lines, ghost.Shells, elements.Count, shownAndHidden.Count);
        // Показ пластин «тенью / скрыты» — после фрагмента: подпись фрагмента считает их видимыми.
        elements = FilterShells(elements, nodeMap, withRegions: true);
        _topologyShellGhost = ShellDisplayGhost;
        _scopeShellTags = null;
        ScopeBarSegments = _memberOnly != null
            ? BarSegments(nodeMap, elements.Where(e => e.ElemType == "beam").ToList())
            : [];

        if (_highlightMember != null)
        {
            var hiTags  = FemCheckScope.GroupTags(_highlightMember);
            var hiElems = elements.Where(e => InGroup(e, _highlightMember, hiTags)).ToList();
            var bgElems = elements.Where(e => !InGroup(e, _highlightMember, hiTags)).ToList();

            var hiBars = hiElems.Where(e => e.ElemType == "beam").ToList();
            var bgBars = bgElems.Where(e => e.ElemType == "beam").ToList();
            ScopeBarSegments = BarSegments(nodeMap, hiBars);
            _scopeShellTags = hiElems.Where(IsShellLike).Select(e => e.ElemTag.Trim()).ToHashSet(StringComparer.Ordinal);

            var bars = new List<BarGroup>();
            if (bgBars.Count > 0)
                bars.Add(new BarGroup("", Colors.LightGray, BuildLinePoints(nodeMap, bgBars), 0.8));
            if (hiBars.Count > 0)
                bars.Add(new BarGroup(_highlightMember.Tag, Colors.OrangeRed, BuildLinePoints(nodeMap, hiBars), 3.0));
            // Группа подсвечена, пока мозаика выключена; включённая мозаика красит всю схему.
            _baseBarGroups = bars;
            _highlightShells = hiElems;
            _highlightBackground = bgElems;
            _mosaicNodeMap = nodeMap;
            _mosaicShells  = elements.Where(e => e.ElemType == "shell").ToList();
            _mosaicBars    = elements.Where(e => e.ElemType == "beam" && !e.IsMeshLocked).ToList();
            ApplyMosaic();
        }
        else
        {
            var allBars = elements.Where(e => e.ElemType == "beam" && !e.IsMeshLocked).ToList();
            _baseBarGroups = BuildSectionColoredBars(nodeMap, allBars);
            // Стержни из кБ ЛИРЫ — утолщённой линией поверх своих КЭ.
            var lockedBars = elements.Where(e => e.ElemType == "beam" && e.IsMeshLocked).ToList();
            if (lockedBars.Count > 0 && BuildLinePoints(nodeMap, lockedBars) is { Count: > 0 } lockedPoints)
                _baseBarGroups = [.. _baseBarGroups, new BarGroup(Loc.S("FemLockedMembersLegend"), LockedMemberColor, lockedPoints, 3.5)];
            _mosaicNodeMap = nodeMap;
            _mosaicShells  = elements.Where(e => e.ElemType == "shell").ToList();
            _mosaicBars    = allBars;
            ApplyMosaic();
        }
        _edgeNodeMap = nodeMap;
        _edgeElements = elements;
        ShellEdgePoints  = _showShellEdges ? BuildShellEdges(nodeMap, elements) : null;
        PlanarRegionVisuals = BuildPlanarRegionVisuals(elements);
        (PlanarRegionMeshEdgePoints, PlanarRegionMeshNodePoints) = BuildPlanarRegionMeshOverlay(elements);
        SectionGlyphs = FemSectionGlyphFactory.Create(elements, _db.CrossSections, nodeMap);
        DirectionGlyphs = EditMode ? BuildDirectionGlyphs(elements, nodeMap) : [];

        // Узлы: в режиме просмотра — только реально используемые отображаемыми КЭ (меньше шума
        // для импортированных схем); в режиме редактирования — все, включая ещё не связанные стержнем.
        var usedNodeKeys = elements
            .SelectMany(e => NodeIds(e.NodeIdsJson))
            .Select(id => id.ToString())
            .ToHashSet();
        // При фрагменте в редактировании видны узлы видимых КЭ и свободные узлы (ещё не связанные стержнем).
        HashSet<string>? hiddenOnlyNodes = null;
        if (EditMode && hiddenElements.Count > 0)
        {
            hiddenOnlyNodes = hiddenElements.SelectMany(e => NodeIds(e.NodeIdsJson)).Select(id => id.ToString()).ToHashSet();
            hiddenOnlyNodes.ExceptWith(usedNodeKeys);
        }
        var visibleNodes = EditMode
            ? hiddenOnlyNodes == null ? allNodes : allNodes.Where(n => !hiddenOnlyNodes.Contains(n.NodeTag)).ToList()
            : allNodes.Where(n => usedNodeKeys.Contains(n.NodeTag)).ToList();
        NodePoints = new Point3DCollection(visibleNodes.Select(n => new Point3D(n.X, n.Y, n.Z)));

        if (EditMode)
        {
            // Подложка из сетки ЛИРЫ только рисуется: выбирать и править можно лишь конструктивный слой.
            NodeProxies = visibleNodes
                .Where(n => !_bgOnlyNodeTags.Contains(n.NodeTag))
                .Select(n => (n.NodeTag, new Point3D(n.X, n.Y, n.Z)))
                .ToList();
            MeshNodeProxies = MeshIsSchema && _bgNodes == null ? NodeProxies : (_bgNodes ?? [])
                .Where(n => hiddenOnlyNodes?.Contains(n.NodeTag) != true)
                .Select(n => (n.NodeTag, new Point3D(n.X, n.Y, n.Z))).ToList();
            BarProxies = elements
                .Where(e => e.ElemType == "beam" && !_bgSet.Contains(e))
                .Select(e => (Tag: e.ElemTag, Pair: GetBarPoints(nodeMap, e)))
                .Where(x => x.Pair.HasValue)
                .Select(x => (x.Tag, x.Pair!.Value.p1, x.Pair.Value.p2))
                .ToList();
            _meshPickByTag = new Dictionary<string, FemMember>(StringComparer.Ordinal);
            foreach (var e in elements.Where(IsPickableMesh)) _meshPickByTag.TryAdd(e.ElemTag.Trim(), e);
            MeshPickBars = _meshPickByTag.Values
                .Where(e => e.ElemType == "beam")
                .Select(e => (Tag: e.ElemTag.Trim(), Pair: GetBarPoints(nodeMap, e)))
                .Where(x => x.Pair.HasValue)
                .Select(x => (x.Tag, x.Pair!.Value.p1, x.Pair.Value.p2))
                .ToList();
        }

        OnPropertyChanged(nameof(BarGroups));
        OnPropertyChanged(nameof(ShellMesh));
        OnPropertyChanged(nameof(HiShellMesh));
        OnPropertyChanged(nameof(MosaicShellMeshes));
        OnPropertyChanged(nameof(PlanarRegionVisuals));
        OnPropertyChanged(nameof(ShellEdgePoints));
        OnPropertyChanged(nameof(NodePoints));
        OnPropertyChanged(nameof(PlanarRegionMeshEdgePoints));
        OnPropertyChanged(nameof(PlanarRegionMeshNodePoints));
        OnPropertyChanged(nameof(SectionGlyphs));
            OnPropertyChanged(nameof(DirectionGlyphs));
    }

    // -------------------------------------------------------------------------

    Dictionary<string, Point3D> _mosaicNodeMap = [];
    List<FemMember> _mosaicShells = [];
    List<FemMember> _mosaicBars = [];
    List<BarGroup> _baseBarGroups = [];
    List<FemMember> _highlightShells = [];
    List<FemMember> _highlightBackground = [];

    /// <summary>Пересчитать мозаику при смене настроек: меняются только заливки пластин
    /// (<see cref="ShellMesh"/> и <see cref="MosaicShellMeshes"/>) и цвета стержней (<see cref="BarGroups"/>),
    /// камера не сбрасывается.</summary>
    void RefreshMosaic()
    {
        if (_mosaicShells.Count == 0 && _mosaicBars.Count == 0 && Mosaic.ActiveResult == null) { Mosaic.Compute([]); return; }
        ApplyMosaic();
        OnPropertyChanged(nameof(IsResultShown));
        OnPropertyChanged(nameof(ResultOriginalLines));
        OnPropertyChanged(nameof(MosaicShellMeshes));
    }

    /// <summary>Раскрасить пластины или стержни по текущим настройкам мозаики.</summary>
    void ApplyMosaic()
    {
        BarDiagram = null;
        if (Mosaic.ActiveResult is { } result) { ApplyResultMosaic(result); return; }
        IsResultShown = false;
        TrackResultSelection(null);
        ResultOriginalLines = null;
        ResultMeshLines = null;
        ResultCrackLines = null;
        ResultReactionLines = null;
        ResultReactionLabels = [];
        (HiddenGhostLines, HiddenGhostShells, int visible, int total) = _topologyGhost;
        ShellDisplayGhost = _topologyShellGhost;
        SetFragmentText(visible, total);
        // C1 и пружины родной схемы лежат на КЭ сетки, а вид показывает пластины-КонЭ (области): красится сетка
        // показанных областей, заливка областей на это время скрыта (как при показе результата).
        var (mosaicShells, mosaicNodeMap) = (_mosaicShells, _mosaicNodeMap);
        bool meshLevel = false;
        if (Mosaic.IsActive && Mosaic.IsMeshLevelKind && MeshMosaicShells() is { Shells.Count: > 0 } meshShells)
        {
            (mosaicShells, mosaicNodeMap) = meshShells;
            meshLevel = true;
        }
        if (IsMeshMosaicShown != meshLevel)
        {
            IsMeshMosaicShown = meshLevel;
            OnPropertyChanged(nameof(IsMeshMosaicShown));
        }
        var coloring = Mosaic.Compute(mosaicShells.Select(e => e.ElemTag.Trim()), _mosaicBars.Select(e => e.ElemTag.Trim()));
        BarGroups = coloring is { Bars: true } ? BuildMosaicBars(coloring, _mosaicNodeMap, _mosaicBars) : _baseBarGroups;
        MosaicBarSegments = coloring is { Bars: true } ? BarSegments(_mosaicNodeMap, _mosaicBars) : [];
        if (MosaicBarSegments.Count > 0)
            BarGroups = [.. BarGroups, .. BuildBarDiagrams()];
        var shellColoring = coloring is { Bars: false, ColorByTag.Count: > 0 } ? coloring : null;
        if (_highlightMember != null && shellColoring == null)
        {
            HiShellMesh = BuildShellMesh(_mosaicNodeMap, _highlightShells);
            ShellMesh   = BuildShellMesh(_mosaicNodeMap, _highlightBackground);
            MosaicShellMeshes = [];
        }
        else
        {
            HiShellMesh = null;
            (ShellMesh, MosaicShellMeshes) = BuildMosaicShells(shellColoring, mosaicNodeMap, mosaicShells);
        }
        // Пластины мозаики по сетке могут лежать на своей карте узлов (C1/пружины по КЭ сетки), стержни — на карте схемы.
        MosaicLabelAnchors = [
            .. shellColoring != null && MosaicShellMeshes.Count > 0 ? BuildLabelAnchors(mosaicNodeMap, mosaicShells, []) : [],
            .. coloring is { Bars: true } ? BuildLabelAnchors(_mosaicNodeMap, [], _mosaicBars) : []];
    }

    /// <summary>Мозаика C1/пружин родной схемы нарисована по КЭ сетки, заливка плоских областей скрыта.</summary>
    public bool IsMeshMosaicShown { get; private set; }

    /// <summary>КЭ-пластины сетки с исходным КонЭ и узлы сетки; сбрасывается при каждом чтении схемы.</summary>
    (List<(FemMember Elem, string? Source)> Shells, Dictionary<string, Point3D> NodeMap)? _meshMosaic;

    /// <summary>
    /// КЭ сетки пластинчатых областей, показанных сейчас (по исходному КонЭ), — для мозаики величин сетки у родной
    /// схемы; null — показанных областей нет (импортная схема красит свои КЭ напрямую) или сетка не построена.
    /// </summary>
    (List<FemMember> Shells, Dictionary<string, Point3D> NodeMap)? MeshMosaicShells()
    {
        var regionTags = _mosaicShells.Where(e => e.PlanarRegionId.HasValue).Select(e => e.ElemTag.Trim())
            .ToHashSet(StringComparer.Ordinal);
        if (regionTags.Count == 0) return null;
        if (_meshMosaic == null)
        {
            var nodes = _db.GetFemMeshNodes(_schemaId)
                .ToDictionary(n => n.NodeTag, n => new Point3D(n.X, n.Y, n.Z), StringComparer.Ordinal);
            var shells = _db.GetFemMeshElements(_schemaId).Where(e => e.ElemType == "shell")
                .Select(e => (ToFemMember(e), e.SourceMemberTag?.Trim())).ToList();
            _meshMosaic = (shells, nodes);
        }
        var (all, map) = _meshMosaic.Value;
        return (all.Where(s => s.Source != null && regionTags.Contains(s.Source)).Select(s => s.Elem).ToList(), map);
    }

    // ------------------------------------------------------------------------- результат расчёта

    /// <summary>Показан результат расчёта: вместо элементов схемы рисуется сетка результата на деформированной геометрии.</summary>
    public bool IsResultShown { get; private set; }

    /// <summary>Рёбра исходной сетки под деформированной; null — деформированная схема не показана.</summary>
    public Point3DCollection? ResultOriginalLines { get; private set; }

    /// <summary>Рёбра показанных пластин результата на положениях узлов слоя (кнопка «Сетка»); null — сетка выключена.</summary>
    public Point3DCollection? ResultMeshLines { get; private set; }

    /// <summary>Штрихи линий трещин у показанных пластин при мозаике ширины раскрытия; null — мозаика другая.</summary>
    public Point3DCollection? ResultCrackLines { get; private set; }

    /// <summary>Стрелки сил реакций опор показанного шага (флажок слоя); null — выключены или реакций нет.</summary>
    public Point3DCollection? ResultReactionLines { get; private set; }

    /// <summary>Подписи |R| у стрелок реакций (по убыванию силы); пусто — значения выключены или стрелок нет.</summary>
    public IReadOnlyList<ResultValueLabel> ResultReactionLabels { get; private set; } = [];

    /// <summary>Цвет стрелок и подписей реакций.</summary>
    public static Color ReactionColor => Color.FromRgb(0, 140, 60);

    /// <summary>Сетка схемы для результатов (читается при первом показе результата, сбрасывается при перезагрузке вида).</summary>
    FemResult.FemResultMesh? _resultMesh;
    (FemResult.FemResultMesh Mesh, List<FemMember> Shells, List<FemMember> Bars)? _resultMembers;

    FemResult.LimitPlateResultLayer? _limitResult;
    FemResult.FrameLimitResultLayer? _frameLimitResult;

    /// <summary>Показанный результат МПР балок и рам.</summary>
    public FemResult.FrameLimitResultLayer? FrameLimitResult
    {
        get => _frameLimitResult;
        private set { if (ReferenceEquals(_frameLimitResult, value)) return; _frameLimitResult = value; OnPropertyChanged(); }
    }

    /// <summary>Показывает стержневой МПР и проверяет, соответствует ли он текущей схеме.</summary>
    public bool ShowFrameLimitResult(int analysisId)
    {
        var analysis = _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId)?.Analyses.FirstOrDefault(a => a.Id == analysisId);
        if (analysis is not { Kind: Services.Limit.FemFrameLimitRunner.AnalysisKind, ResultId: int id }) return false;
        if (_db.GetCalcResultById(id) is not { } result) return false;
        HideLimitResult();
        var summary = Services.Limit.FemFrameLimitRunner.Current(_db, analysis, _db.LoadCalcSettings(), result);
        FrameLimitResult = new FemResult.FrameLimitResultLayer(analysis, summary);
        return true;
    }

    public void HideFrameLimitResult() => FrameLimitResult = null;

    /// <summary>Показанная схема излома результата МПР плит; null — не показана.</summary>
    public FemResult.LimitPlateResultLayer? LimitResult
    {
        get => _limitResult;
        private set { if (ReferenceEquals(_limitResult, value)) return; _limitResult = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// Схема излома постановки МПР плит; false — постановка не МПР или результата нет (показ — обычным путём мозаики).
    /// </summary>
    public bool ShowLimitResult(int analysisId)
    {
        var analysis = _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId)?.Analyses.FirstOrDefault(a => a.Id == analysisId);
        if (analysis is not { Kind: Services.Limit.FemPlateLimitRunner.AnalysisKind, ResultId: int id }) return false;
        if (Services.Limit.FemPlateLimitSummary.Parse(_db.GetCalcResultById(id)?.DataJson) is not { } summary) return false;
        LimitResult = new FemResult.LimitPlateResultLayer(analysis, summary);
        return true;
    }

    public void HideLimitResult() => LimitResult = null;

    /// <summary>Скрыть схему излома, если её постановка удалена или результат сброшен либо заменён.</summary>
    public void DropStaleLimitResult()
    {
        if (FrameLimitResult is { } frame)
        {
            var a = _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId)?.Analyses.FirstOrDefault(x => x.Id == frame.AnalysisId);
            if (a?.ResultId is not int frameId || frameId != frame.ResultId) FrameLimitResult = null;
        }
        if (LimitResult is not { } layer) return;
        var analysis = _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId)?.Analyses.FirstOrDefault(a => a.Id == layer.Analysis.Id);
        if (analysis?.ResultId is not int id || id != layer.ResultId) LimitResult = null;
    }

    /// <summary>Показ результата постановки: результат из БД, VM прежнего окна результата, сетка схемы.</summary>
    FemResult.FemResultLayer? LoadResultLayer(FemAnalysis analysis)
    {
        if (analysis.ResultId is not int id || _db.GetCalcResultById(id) is not { } result) return null;
        if (_db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId) is not { } schema) return null;
        _resultMesh ??= new FemResult.FemResultMesh(_db.GetFemMeshNodes(_schemaId), _db.GetFemMeshElements(_schemaId),
            _db.GetFemMembers(_schemaId).Select(m => m.ElemTag.Trim()).ToHashSet(StringComparer.Ordinal));
        FemResult.IFemResultSteps steps = result.TaskKind switch
        {
            Services.FemCsfeaRunner.TaskKind => new FemResult.CsfeaResultSteps(new FemCsfeaResultVM(result, _db, schema, analysis)),
            Services.FemBucklingRunner.TaskKind => new FemResult.BucklingResultSteps(
                Services.FemBucklingSummary.Parse(result.DataJson) ?? new Services.FemBucklingSummary(),
                n => _db.GetFemResultStep(id, n)),
            _ => new FemResult.OpenSeesResultSteps(new FemAnalysisResultVM(result, _db, schema)),
        };
        string? program = schema.SourceType is "lira" or "scad" ? schema.SourceType
            : schema.ParentSourceType is "lira" or "scad" ? schema.ParentSourceType : null;
        return new FemResult.FemResultLayer(analysis, analysis.Tag, steps, _resultMesh)
        {
            ImportedProgram = program,
            ImportedFragmentBars = program != null && schema.ParentSchemaId != null ? FragmentPairedBars(schema.Id) : null,
        };
    }

    /// <summary>Раскраска результата: пластины и стержни сетки на положениях узлов слоя (деформированных, если показаны).</summary>
    void ApplyResultMosaic(FemResult.FemResultLayer result)
    {
        if (_resultMembers?.Mesh != result.Mesh)
        {
            var members = result.Mesh.Elements.Select(e =>
            {
                var m = ToFemMember(e);
                m.ElemTag = int.Parse(e.ElemTag, System.Globalization.CultureInfo.InvariantCulture)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
                return m;
            }).ToList();
            _resultMembers = (result.Mesh, members.Where(m => m.ElemType == "shell").ToList(),
                members.Where(m => m.ElemType != "shell").ToList());
            _resultMemberByTag = members.GroupBy(m => m.ElemTag, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        }
        var (_, allShells, allBars) = _resultMembers.Value;
        // Предложенный масштаб деформаций — по КЭ фрагмента (до чтения положений узлов: может их пересчитать).
        result.SetScaleScope(Fragment.IsActive
            ? allShells.Concat(allBars).Where(e => Fragment.IsMeshVisible(e.ElemTag)).Select(e => e.ElemTag)
            : null);
        var nodeMap = new Dictionary<string, Point3D>(result.NodeMap, StringComparer.Ordinal);
        // Фрагмент: КЭ сетки скрытых КонЭ и групп — тенью; шкала, эпюры и экстремум — по видимым.
        var shells = allShells;
        var bars = allBars;
        List<FemMember> hidden = [];
        if (Fragment.IsActive)
        {
            shells = allShells.Where(e => Fragment.IsMeshVisible(e.ElemTag)).ToList();
            bars = allBars.Where(e => Fragment.IsMeshVisible(e.ElemTag)).ToList();
            hidden = [.. allShells.Where(e => !Fragment.IsMeshVisible(e.ElemTag)), .. allBars.Where(e => !Fragment.IsMeshVisible(e.ElemTag))];
        }
        // Деформированная схема — только у фрагмента: скрытые КЭ тенью в исходном положении, контур исходной
        // сетки — у видимых.
        var originalMap = result.DeformedShown && Fragment.IsActive
            ? result.Mesh.UsedNodes.ToDictionary(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                n => result.Mesh.Nodes[n], StringComparer.Ordinal)
            : null;
        (HiddenGhostLines, HiddenGhostShells) = BuildGhost(originalMap ?? nodeMap, hidden, withRegions: false);
        SetFragmentText(shells.Count + bars.Count, allShells.Count + allBars.Count);
        shells = FilterShells(shells, nodeMap, withRegions: false);
        var coloring = Mosaic.Compute(shells.Select(e => e.ElemTag), bars.Select(e => e.ElemTag));
        // Стержни, не окрашенные величиной (поле пластин или эпюры усилий своим списком), — ровной линией.
        // Форма потери устойчивости: стержни — ломаной через точки дробления.
        Func<string, IReadOnlyList<Point3D>?>? curve = result.IsBuckling && result.DeformedShown ? result.BarCurve : null;
        BarGroups = coloring is { } c && (c.Bars || c.Both)
            ? BuildMosaicBars(coloring, nodeMap, bars, curve)
            : [new BarGroup("", Colors.SteelBlue, BuildLinePoints(nodeMap, bars, curve), 1.5)];
        MosaicBarSegments = BarSegments(nodeMap, bars);
        // Эпюры усилий стержней — на положениях узлов слоя (деформированных, если показаны).
        if (MosaicBarSegments.Count > 0)
            BarGroups = [.. BarGroups, .. BuildBarDiagrams()];
        HiShellMesh = null;
        (ShellMesh, MosaicShellMeshes) = BuildMosaicShells(coloring, nodeMap, shells);
        MosaicLabelAnchors = coloring == null ? []
            : BuildLabelAnchors(nodeMap, shells, coloring.Bars || coloring.Both ? bars : []);
        ResultOriginalLines = !result.DeformedShown || !result.ShowOriginal ? null
            : originalMap == null ? result.OriginalLines
            : FragmentOriginalLines(originalMap, shells, bars);
        ResultMeshLines = _showShellEdges ? BuildShellEdges(nodeMap, shells) : null;
        ResultCrackLines = result.CrackStrokes(shells.Select(e => e.ElemTag));
        // Реакции — у узлов видимых КЭ фрагмента; без фрагмента — все (и ведущие узлы жёстких тел без КЭ).
        HashSet<int>? shownNodes = Fragment.IsActive ? [.. shells.Concat(bars).SelectMany(e => NodeIds(e.NodeIdsJson))] : null;
        var (arrows, labels) = result.ReactionGlyphs(nodeMap, shownNodes == null ? null : shownNodes.Contains);
        ResultReactionLines = arrows;
        ResultReactionLabels = labels.Select(l => new ResultValueLabel(l.Position, l.Text, ReactionColor)).ToList();
        _resultNodeMap = nodeMap;
        _resultVisible = [.. shells, .. bars];
        _resultPickNodes = null;
        IsResultShown = true;
        TrackResultSelection(result);
    }

    /// <summary>Рёбра исходной сетки у видимых КЭ фрагмента — фоном под деформированной.</summary>
    Point3DCollection FragmentOriginalLines(Dictionary<string, Point3D> originalMap, List<FemMember> shells, List<FemMember> bars)
    {
        var pts = BuildLinePoints(originalMap, bars);
        if (BuildShellEdges(originalMap, shells) is { } edges)
            foreach (var pt in edges) pts.Add(pt);
        pts.Freeze();
        return pts;
    }

    Dictionary<string, FemMember> _resultMemberByTag = new(StringComparer.Ordinal);
    Dictionary<string, Point3D> _resultNodeMap = [];
    List<FemMember> _resultVisible = [];
    List<(int Node, Point3D Position)>? _resultPickNodes;

    /// <summary>Узлы видимых КЭ результата на положениях слоя — для выбора узла щелчком.</summary>
    public IReadOnlyList<(int Node, Point3D Position)> ResultPickNodes => _resultPickNodes ??= _resultVisible
        .SelectMany(e => NodeIds(e.NodeIdsJson)).Distinct()
        .Select(id => (Node: id, Found: _resultNodeMap.TryGetValue(id.ToString(System.Globalization.CultureInfo.InvariantCulture), out var p), Position: p))
        .Where(x => x.Found).Select(x => (x.Node, x.Position)).ToList();

    /// <summary>
    /// Опорные узлы (с реакциями) видимых КЭ при показанных реакциях — выбираются щелчком в любом режиме выбора (карточка
    /// узла с итогом линейной связи); реакции скрыты — пусто.
    /// </summary>
    public IReadOnlyList<(int Node, Point3D Position)> ResultReactionPickNodes =>
        IsResultShown && Mosaic.ActiveResult is { ShowReactions: true, HasReactions: true, Csfea: { } csfea }
            ? ResultPickNodes.Where(n => csfea.Reaction(n.Node) != null).ToList()
            : [];

    /// <summary>Положение узла результата на виде; null — узла нет среди видимых.</summary>
    public Point3D? ResultNodePosition(int node) =>
        _resultNodeMap.TryGetValue(node.ToString(System.Globalization.CultureInfo.InvariantCulture), out var p) ? p : null;

    /// <summary>Подсветка выбранных КЭ результата на положениях слоя (на деформированной схеме, если она показана).</summary>
    public (Point3DCollection Bars, MeshGeometry3D? Shells, Point3DCollection Outlines) ResultSelectionGeometry(
        IEnumerable<string> tags, double offset) =>
        SelectionGeometry(tags.Select(t => _resultMemberByTag.GetValueOrDefault(t)).OfType<FemMember>(), _resultNodeMap, offset);

    static List<(string Tag, Point3D P1, Point3D P2)> BarSegments(Dictionary<string, Point3D> nodeMap, List<FemMember> bars) => bars
        .Select(e => (Tag: e.ElemTag.Trim(), Pair: GetBarPoints(nodeMap, e)))
        .Where(x => x.Pair.HasValue)
        .Select(x => (x.Tag, x.Pair!.Value.p1, x.Pair.Value.p2))
        .ToList();

    /// <summary>Цвет положительной части эпюр на стержнях.</summary>
    public static Color BarDiagramPositiveColor => Color.FromRgb(190, 40, 40);
    /// <summary>Цвет отрицательной части эпюр на стержнях.</summary>
    public static Color BarDiagramNegativeColor => Color.FromRgb(40, 70, 170);

    /// <summary>Наибольшая ордината эпюры на стержнях — доля диагонали габарита стержней вида (× множитель мозаики).</summary>
    const double BarDiagramSizeRatio = 0.05;
    /// <summary>Шаг прореживания ординат эпюры — доля диагонали габарита стержней вида.</summary>
    const double BarDiagramOrdinateSpacingRatio = 0.015;

    /// <summary>Эпюры текущей мозаики на стержнях: ординаты по сечениям КЭ в местных осях, общий масштаб на вид —
    /// по показанным (видимым) стержням. Знакопеременные — сценой <see cref="BarDiagram"/>, ступени Кисп — линиями
    /// (результат метода). Пусто — эпюры выключены, ступенчатых нет или у мозаики нет значений по сечениям.</summary>
    /// <summary>Стержни фрагмента с парой в опорной сетке родителя (сопоставление, по которому фрагмент берёт жёсткости программы).</summary>
    HashSet<string> FragmentPairedBars(int schemaId)
    {
        var bars = _db.GetFemMeshElements(schemaId).Where(e => e.ElemType == "beam").ToList();
        if (bars.Count == 0) return [];
        var nodes = new Dictionary<string, FemMeshNode>(StringComparer.Ordinal);
        foreach (var n in _db.GetFemMeshNodes(schemaId)) nodes.TryAdd(n.NodeTag, n);
        var map = CScore.Fem.Fragment.FragmentParentMap.Build(bars, nodes,
            new CScore.Fem.Fragment.ParentMeshMapper(_db.GetFragmentRefElements(schemaId)));
        return map.ByTag.Keys.ToHashSet(StringComparer.Ordinal);
    }

    Dictionary<string, double>? _programBarRotations;

    /// <summary>
    /// Ось ординат эпюры мозаики в осях программы-источника по повороту КЭ сетки импорта ЛИРЫ/SCAD (у фрагмента такой
    /// схемы — по повороту КонЭ, если у КЭ своего нет); null — схема не импортная или поворот неизвестен (правило ЛИРЫ
    /// при нулевом угле, <see cref="BarDiagramGeometry.LocalAxes"/>).
    /// </summary>
    (double X, double Y, double Z)? ProgramDiagramAxis(string tag, Point3D p1, Point3D p2, BarDiagramPlane plane)
    {
        if (_programBarRotations == null)
        {
            _programBarRotations = new Dictionary<string, double>(StringComparer.Ordinal);
            var schema = _db.FemSchemas.FirstOrDefault(s => s.Id == _schemaId);
            if (schema != null && (schema.SourceType is "lira" or "scad" || schema.ParentSourceType is "lira" or "scad"))
            {
                var members = _db.GetFemMembers(_schemaId).GroupBy(m => m.ElemTag, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First().RotationDeg, StringComparer.Ordinal);
                foreach (var e in _db.GetFemMeshElements(_schemaId).Where(e => e.ElemType == "beam"))
                {
                    double? rot = e.BeamRotationDeg
                                  ?? (e.SourceMemberTag is { } m && members.TryGetValue(m, out double r) ? r : null);
                    if (rot is double value) _programBarRotations.TryAdd(e.ElemTag.Trim(), value);
                }
            }
        }
        return _programBarRotations.TryGetValue(tag, out double deg)
            ? BarDiagramGeometry.ProgramAxis((p1.X, p1.Y, p1.Z), (p2.X, p2.Y, p2.Z), deg, plane)
            : null;
    }

    List<BarGroup> BuildBarDiagrams()
    {
        BarDiagram = null;
        var profiles = Mosaic.BarProfiles(MosaicBarSegments.Select(s => s.Tag), out var plane);
        if (profiles == null || profiles.Count == 0) return [];
        // Огибающая результата: вторая ветвь (min) — своей сценой в общем масштабе.
        var minProfiles = Mosaic.BarEnvelopeMinProfiles(MosaicBarSegments.Select(s => s.Tag));
        double max = profiles.Values.SelectMany(p => p).Concat(minProfiles?.Values.SelectMany(p => p) ?? []).Max(p => Math.Abs(p.V));
        if (!(max > 0)) return [];

        var bounds = new Rect3D(MosaicBarSegments[0].P1, new Size3D());
        foreach (var (_, p1, p2) in MosaicBarSegments) { bounds.Union(p1); bounds.Union(p2); }
        double diagonal = Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ);
        double scale = diagonal * BarDiagramSizeRatio * Mosaic.BarDiagramScale / max;

        var positive = new List<BarDiagramLine>();
        var negative = new List<BarDiagramLine>();

        // Коэффициент использования: ступени эпюры (сечения КЭ) окрашены шкалой мозаики — видно, какое сечение не прошло.
        if (Mosaic.UtilizationColor(0) != null)
        {
            var byColor = new Dictionary<Color, List<BarDiagramLine>>();
            foreach (var (tag, p1, p2) in MosaicBarSegments)
            {
                if (!profiles.TryGetValue(tag, out var profile)) continue;
                for (int i = 0; i + 1 < profile.Count; i += 2)
                {
                    var color = Mosaic.UtilizationColor(profile[i].V) ?? BarDiagramPositiveColor;
                    if (!byColor.TryGetValue(color, out var lines)) byColor[color] = lines = [];
                    BarDiagramGeometry.AddBar(lines, negative, (p1.X, p1.Y, p1.Z), (p2.X, p2.Y, p2.Z),
                        [profile[i], profile[i + 1]], plane, scale, ProgramDiagramAxis(tag, p1, p2, plane));
                }
            }
            return byColor.Select(kv => new BarGroup("", kv.Key, Points(kv.Value), 2.0)).ToList();
        }

        BarDiagramScene Scene(Dictionary<string, IReadOnlyList<(double T, double V)>> byTag)
        {
            var inputs = new List<BarDiagramInput>(byTag.Count);
            foreach (var (tag, p1, p2) in MosaicBarSegments)
                if (byTag.TryGetValue(tag, out var profile))
                    inputs.Add(new BarDiagramInput(tag, (p1.X, p1.Y, p1.Z), (p2.X, p2.Y, p2.Z), profile,
                        Mosaic.BarDiagramAxis(tag) is { } d ? (d.X, d.Y, d.Z) : ProgramDiagramAxis(tag, p1, p2, plane)));
            return BarDiagramScene.Build(inputs, plane, scale, diagonal * BarDiagramOrdinateSpacingRatio);
        }

        var scene = Scene(profiles);
        if (minProfiles is { Count: > 0 })
        {
            var second = Scene(minProfiles);
            scene.PositiveFill.AddRange(second.PositiveFill);
            scene.NegativeFill.AddRange(second.NegativeFill);
            scene.PositiveOutline.AddRange(second.PositiveOutline);
            scene.NegativeOutline.AddRange(second.NegativeOutline);
            scene.PositiveOrdinates.AddRange(second.PositiveOrdinates);
            scene.NegativeOrdinates.AddRange(second.NegativeOrdinates);
            // Подписи обеих ветвей — по убыванию |значения| (порядок отбора без наложения).
            var labels = scene.Labels.Concat(second.Labels).OrderByDescending(l => Math.Abs(l.Value)).ToList();
            scene.Labels.Clear();
            scene.Labels.AddRange(labels);
        }
        if (!scene.IsEmpty)
            BarDiagram = new BarDiagramView(Mesh(scene.PositiveFill), Mesh(scene.NegativeFill),
                Points(scene.PositiveOutline), Points(scene.NegativeOutline),
                Points(scene.PositiveOrdinates), Points(scene.NegativeOrdinates),
                Mosaic.ShowBarDiagramLabels
                    ? scene.Labels.Select(l => new BarDiagramViewLabel(new Point3D(l.Position.X, l.Position.Y, l.Position.Z),
                        PlateRebarMosaicVM.FormatDiagramValue(l.Value), l.Value > 0)).ToList()
                    : []);
        return [];

        static MeshGeometry3D? Mesh(List<BarDiagramTriangle> triangles)
        {
            if (triangles.Count == 0) return null;
            var mesh = new MeshGeometry3D();
            var positions = new Point3DCollection(triangles.Count * 3);
            var indices = new System.Windows.Media.Int32Collection(triangles.Count * 3);
            foreach (var (a, b, c) in triangles)
            {
                indices.Add(positions.Count); positions.Add(new Point3D(a.X, a.Y, a.Z));
                indices.Add(positions.Count); positions.Add(new Point3D(b.X, b.Y, b.Z));
                indices.Add(positions.Count); positions.Add(new Point3D(c.X, c.Y, c.Z));
            }
            mesh.Positions = positions;
            mesh.TriangleIndices = indices;
            mesh.Freeze();
            return mesh;
        }
    }

    static Point3DCollection Points(List<BarDiagramLine> lines)
    {
        var points = new Point3DCollection(lines.Count * 2);
        foreach (var l in lines)
        {
            points.Add(new Point3D(l.A.X, l.A.Y, l.A.Z));
            points.Add(new Point3D(l.B.X, l.B.Y, l.B.Z));
        }
        return points;
    }

    /// <summary>Стержни по цветам полос шкалы; стержни без данных — тонкой серой линией.</summary>
    List<BarGroup> BuildMosaicBars(PlateRebarMosaicColoring coloring, Dictionary<string, Point3D> nodeMap, List<FemMember> mosaicBars,
        Func<string, IReadOnlyList<Point3D>?>? curve = null)
    {
        var rest = new List<FemMember>();
        var byColor = new Dictionary<Color, List<FemMember>>();
        foreach (var e in mosaicBars)
        {
            if (!coloring.ColorByTag.TryGetValue(e.ElemTag.Trim(), out var c)) { rest.Add(e); continue; }
            if (!byColor.TryGetValue(c, out var list)) byColor[c] = list = [];
            list.Add(e);
        }
        var result = new List<BarGroup>();
        if (rest.Count > 0 && BuildLinePoints(nodeMap, rest, curve) is { Count: > 0 } restPoints)
            result.Add(new BarGroup("", Colors.LightGray, restPoints, 0.8));
        foreach (var (color, bars) in byColor)
            if (BuildLinePoints(nodeMap, bars, curve) is { Count: > 0 } points)
                result.Add(new BarGroup("", color, points, 3.0));
        return result;
    }

    (MeshGeometry3D? Uncolored, IReadOnlyList<MosaicShellMesh> Colored) BuildMosaicShells(PlateRebarMosaicColoring? coloring,
        Dictionary<string, Point3D> nodeMap, List<FemMember> mosaicShells)
    {
        if (coloring == null || coloring.ColorByTag.Count == 0)
            return (BuildShellMesh(nodeMap, mosaicShells), []);

        var rest = new List<FemMember>();
        var byColor = new Dictionary<Color, List<FemMember>>();
        foreach (var e in mosaicShells)
        {
            if (!coloring.ColorByTag.TryGetValue(e.ElemTag.Trim(), out var c)) { rest.Add(e); continue; }
            if (!byColor.TryGetValue(c, out var list)) byColor[c] = list = [];
            list.Add(e);
        }
        var colored = byColor
            .Select(kv => (kv.Key, Mesh: BuildShellMesh(nodeMap, kv.Value)))
            .Where(x => x.Mesh != null)
            .Select(x => new MosaicShellMesh(x.Key, x.Mesh!))
            .ToList();
        return (rest.Count > 0 ? BuildShellMesh(nodeMap, rest) : null, colored);
    }

    List<BarGroup> BuildSectionColoredBars(Dictionary<string, Point3D> nodeMap, List<FemMember> bars)
    {
        var grouped = bars.GroupBy(e => e.SectionTag ?? "").OrderBy(g => g.Key).ToList();
        var result  = new List<BarGroup>(grouped.Count);

        for (int i = 0; i < grouped.Count; i++)
        {
            var g      = grouped[i];
            var color  = _palette[i % _palette.Length];
            var points = BuildLinePoints(nodeMap, g);
            if (points.Count > 0)
                result.Add(new BarGroup(g.Key, color, points));
        }

        return result;
    }

    List<PlanarRegionVisual> BuildPlanarRegionVisuals(List<FemMember> elements)
    {
        var result = new List<PlanarRegionVisual>();
        var regionMembers = elements.Where(e => e.PlanarRegionId.HasValue).ToList();
        if (regionMembers.Count == 0) return result;

        var regionIds = regionMembers.Select(e => e.PlanarRegionId!.Value).ToHashSet();
        var regionsById = _db.GetPlanarRegions(_schemaId)
            .Where(r => regionIds.Contains(r.Id))
            .ToDictionary(r => r.Id);

        foreach (var member in regionMembers)
        {
            if (!regionsById.TryGetValue(member.PlanarRegionId!.Value, out var region)) continue;

            var o  = region.Frame.Origin;
            var lx = region.Frame.LocalX;
            var ly = region.Frame.LocalY;
            Point3D ToWorld(double x, double y) => new(
                o.X + lx.X * x + ly.X * y,
                o.Y + lx.Y * x + ly.Y * y,
                o.Z + lx.Z * x + ly.Z * y);

            var (vertices, triangles) = PlanarRegionTriangulation.Triangulate(region);
            var positions = new Point3DCollection();
            foreach (var (x, y) in vertices) positions.Add(ToWorld(x, y));
            var indices = new Int32Collection();
            foreach (var (a, b, c) in triangles) { indices.Add(a); indices.Add(b); indices.Add(c); }
            var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };

            var edgePoints = new Point3DCollection();
            void AddLoop(Contour contour)
            {
                int n = contour.X.Count - 1; // открытая форма — без дублирующей замыкающей вершины
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    edgePoints.Add(ToWorld(contour.X[i], contour.Y[i]));
                    edgePoints.Add(ToWorld(contour.X[j], contour.Y[j]));
                }
            }
            AddLoop(region.RequireHull());
            foreach (var hole in region.Holes) AddLoop(hole);

            result.Add(new PlanarRegionVisual(member.ElemTag, mesh, edgePoints, member.IsMeshLocked));
        }

        return result;
    }

    /// <summary>Строит оверлей настоящей Gmsh-сетки (рёбра+узлы) для всех регионов схемы, у
    /// которых есть последний расчётный (IsCalculable) PlanarMeshSnapshot. Координаты берутся
    /// напрямую из PlanarMeshNode.X/Y/Z — они уже в глобальной системе (см.
    /// GmshPlanarMesher.ParseMsh22), пересчёт через Frame не нужен. Области, уже материализованные в сетку
    /// схемы, пропускаются: их КЭ рисует оверлей сетки схемы (<see cref="MeshLinePoints"/>) — иначе двойные рёбра
    /// и узлы, а при устаревшей сетке схемы — две разные сетки поверх друг друга.</summary>
    (Point3DCollection? Edges, Point3DCollection? Nodes) BuildPlanarRegionMeshOverlay(List<FemMember> elements)
    {
        if (!elements.Any(e => e.PlanarRegionId.HasValue)) return (null, null);
        var materialized = _db.GetFemMeshGeneratedShellMemberTags(_schemaId);
        var regionIds = elements
            .Where(e => e.PlanarRegionId.HasValue && !materialized.Contains(e.ElemTag))
            .Select(e => e.PlanarRegionId!.Value)
            .Distinct()
            .ToList();
        if (regionIds.Count == 0) return (null, null);

        var edgePoints = new Point3DCollection();
        var nodePoints = new Point3DCollection();

        foreach (var regionId in regionIds)
        {
            var snapshot = _db.GetPlanarMeshSnapshots(regionId).LastOrDefault(s => s.IsCalculable);
            if (snapshot == null) continue;

            foreach (var (a, b) in CScore.Planar.PlanarMeshEdgeExtractor.ExtractEdges(snapshot))
            {
                var na = snapshot.Nodes[a];
                var nb = snapshot.Nodes[b];
                edgePoints.Add(new Point3D(na.X, na.Y, na.Z));
                edgePoints.Add(new Point3D(nb.X, nb.Y, nb.Z));
            }
            foreach (var node in snapshot.Nodes)
                nodePoints.Add(new Point3D(node.X, node.Y, node.Z));
        }

        if (edgePoints.Count == 0) return (null, null);
        return (edgePoints, nodePoints);
    }

    MeshGeometry3D? BuildShellMesh(Dictionary<string, Point3D> nodeMap, List<FemMember> elements, bool register = true)
    {
        var shells = elements.Where(e => e.ElemType == "shell").ToList();
        if (shells.Count == 0) return null;

        var positions = new Point3DCollection(shells.Count * 4);
        var indices   = new Int32Collection(shells.Count * 6);
        var tags      = new List<string>(shells.Count * 4);
        var pickable  = new List<bool>(shells.Count * 4);
        int idx       = 0;

        foreach (var e in shells)
        {
            var ids = NodeIds(e.NodeIdsJson);
            var pts = ids.Select(id =>
                          nodeMap.TryGetValue(id.ToString(), out var p) ? p : (Point3D?)null)
                         .Where(p => p.HasValue)
                         .Select(p => p!.Value)
                         .ToArray();

            bool isMesh = IsPickableMesh(e);
            if (pts.Length == 3)
            {
                foreach (var p in pts) { positions.Add(p); tags.Add(e.ElemTag.Trim()); pickable.Add(isMesh); }
                indices.Add(idx); indices.Add(idx + 1); indices.Add(idx + 2);
                idx += 3;
            }
            else if (pts.Length >= 4)
            {
                // ЛИРА хранит узлы как [n1,n2,n3,n4], геометрический обход: n1→n2→n4→n3
                for (int k = 0; k < 4; k++) { positions.Add(pts[k]); tags.Add(e.ElemTag.Trim()); pickable.Add(isMesh); }
                indices.Add(idx); indices.Add(idx + 1); indices.Add(idx + 3);
                indices.Add(idx); indices.Add(idx + 3); indices.Add(idx + 2);
                idx += 4;
            }
        }

        var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
        if (!register) return mesh;   // тень скрытых: не выбирается и не наводится
        _shellMeshTags.AddOrUpdate(mesh, [.. tags]);
        if (pickable.Contains(true)) _shellMeshPickable.AddOrUpdate(mesh, [.. pickable]);
        return mesh;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeshGeometry3D, bool[]> _shellMeshPickable = new();

    /// <summary>Номер пластинчатого КЭ импортированной сетки по вершине заливки; null — не КЭ сетки
    /// (конструктивный элемент или сетка не из заливок пластин).</summary>
    public string? MeshShellTagAt(MeshGeometry3D mesh, int vertexIndex) =>
        _shellMeshPickable.TryGetValue(mesh, out var pickable) && vertexIndex >= 0 && vertexIndex < pickable.Length
            && pickable[vertexIndex] ? ShellTagAt(mesh, vertexIndex) : null;

    /// <summary>
    /// Подсветка выбранных КЭ сетки: линии стержней, заливка пластин (две копии, сдвинутые по нормали в обе
    /// стороны, — в плоскости подложки заливка мерцала бы) и контуры пластин.
    /// </summary>
    /// <remarks>КЭ, которых нет среди выбираемых щелчком (выбор из дерева: шарниры стержней, вошедших в кБ или КонЭ), —
    /// по прочитанной сетке схемы.</remarks>
    public (Point3DCollection Bars, MeshGeometry3D? Shells, Point3DCollection Outlines) MeshSelectionGeometry(
        IEnumerable<string> tags, double offset)
    {
        var picked = new List<FemMember>();
        var missing = new List<string>();
        foreach (var tag in tags)
        {
            if (_meshPickByTag.TryGetValue(tag, out var element)) picked.Add(element);
            else missing.Add(FemViewFragment.CanonicalTag(tag));
        }
        var result = SelectionGeometry(picked, _edgeNodeMap ?? [], offset);
        if (missing.Count == 0 || OverlayLookup() is not { } overlay) return result;
        var extra = SelectionGeometry(missing.Select(t => overlay.Elements.GetValueOrDefault(t)).OfType<FemMember>(),
            overlay.Nodes, offset);
        foreach (var p in extra.Bars) result.Bars.Add(p);
        foreach (var p in extra.Outlines) result.Outlines.Add(p);
        return (result.Bars, MergeMeshes(result.Shells, extra.Shells), result.Outlines);
    }

    object? _overlayLookupSource;
    (Dictionary<string, Point3D> Nodes, Dictionary<string, FemMember> Elements)? _overlayLookup;

    /// <summary>Узлы и КЭ сетки схемы по тегу (для выбора из дерева): прочитанная сетка дискретизации или подложка
    /// импортированной сетки (в т. ч. КЭ, вошедшие в кБ и КонЭ); null — сетка ещё не прочитана.</summary>
    (Dictionary<string, Point3D> Nodes, Dictionary<string, FemMember> Elements)? OverlayLookup()
    {
        object? source = _meshOverlaySnapshot is { } snapshot ? snapshot.Elements
            : _bgElements is { Count: > 0 } bg ? bg : null;
        if (source == null) return null;
        if (_overlayLookup != null && ReferenceEquals(_overlayLookupSource, source)) return _overlayLookup;
        var nodes = new Dictionary<string, Point3D>(StringComparer.Ordinal);
        var elements = new Dictionary<string, FemMember>(StringComparer.Ordinal);
        if (_meshOverlaySnapshot is { } overlay)
        {
            foreach (var n in overlay.Nodes) nodes.TryAdd(FemViewFragment.CanonicalTag(n.NodeTag), new Point3D(n.X, n.Y, n.Z));
            foreach (var e in overlay.Elements) elements.TryAdd(FemViewFragment.CanonicalTag(e.ElemTag), ToFemMember(e));
        }
        else
        {
            foreach (var n in _bgNodes ?? []) nodes.TryAdd(FemViewFragment.CanonicalTag(n.NodeTag), new Point3D(n.X, n.Y, n.Z));
            foreach (var e in _bgElements!) elements.TryAdd(FemViewFragment.CanonicalTag(e.ElemTag), e);
        }
        _overlayLookupSource = source;
        _overlayLookup = (nodes, elements);
        return _overlayLookup;
    }

    static MeshGeometry3D? MergeMeshes(MeshGeometry3D? a, MeshGeometry3D? b)
    {
        if (a == null || b == null) return a ?? b;
        var positions = new Point3DCollection(a.Positions);
        var indices = new Int32Collection(a.TriangleIndices);
        foreach (var p in b.Positions) positions.Add(p);
        foreach (int i in b.TriangleIndices) indices.Add(i + a.Positions.Count);
        var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
        mesh.Freeze();
        return mesh;
    }

    /// <summary>Положения выбранных узлов сетки (ГУ сеточного уровня из дерева): по прочитанной сетке схемы, иначе —
    /// по узлам вида (подложка импортированной сетки).</summary>
    public Point3DCollection MeshNodeSelectionPoints(IEnumerable<string> tags)
    {
        var overlayMap = OverlayLookup()?.Nodes;
        var points = new Point3DCollection();
        foreach (var tag in tags)
            if (overlayMap?.TryGetValue(FemViewFragment.CanonicalTag(tag), out var p) == true || _edgeNodeMap?.TryGetValue(tag, out p) == true)
                points.Add(p);
        return points;
    }

    static (Point3DCollection Bars, MeshGeometry3D? Shells, Point3DCollection Outlines) SelectionGeometry(
        IEnumerable<FemMember> elements, Dictionary<string, Point3D> nodeMap, double offset)
    {
        var bars = new Point3DCollection();
        var outlines = new Point3DCollection();
        var positions = new Point3DCollection();
        var indices = new Int32Collection();
        foreach (var e in elements)
        {
            if (e.ElemType != "shell")
            {
                if (GetBarPoints(nodeMap, e) is { } pair) { bars.Add(pair.p1); bars.Add(pair.p2); }
                continue;
            }
            var ids = NodeIds(e.NodeIdsJson);
            var pts = new List<Point3D>(4);
            foreach (int id in ids)
                if (nodeMap.TryGetValue(id.ToString(), out var p)) pts.Add(p);
            // Обход контура: у четырёхузлового КЭ узлы хранятся «1 2 4 3».
            Point3D[] loop = pts.Count switch
            {
                3 => [pts[0], pts[1], pts[2]],
                >= 4 => [pts[0], pts[1], pts[3], pts[2]],
                _ => [],
            };
            if (loop.Length == 0) continue;
            var normal = Vector3D.CrossProduct(loop[1] - loop[0], loop[^1] - loop[0]);
            if (normal.Length > 1e-12) normal.Normalize();
            for (int i = 0; i < loop.Length; i++) { outlines.Add(loop[i]); outlines.Add(loop[(i + 1) % loop.Length]); }
            foreach (double side in (double[])[offset, -offset])
            {
                int b = positions.Count;
                foreach (var p in loop) positions.Add(p + normal * side);
                for (int k = 1; k + 1 < loop.Length; k++) { indices.Add(b); indices.Add(b + k); indices.Add(b + k + 1); }
            }
        }
        var shells = positions.Count > 0 ? new MeshGeometry3D { Positions = positions, TriangleIndices = indices } : null;
        return (bars, shells, outlines);
    }

    // Вершины у каждого КЭ свои, поэтому вершина однозначно называет КЭ. Слабая таблица —
    // сетки пересоздаются при каждой смене мозаики.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeshGeometry3D, string[]> _shellMeshTags = new();

    /// <summary>Тег пластинчатого КЭ по вершине его заливки; null — сетка не из заливок пластин.</summary>
    /// <summary>Схема вида.</summary>
    public int SchemaId => _schemaId;

    /// <summary>КЭ сетки конструктивного элемента <paramref name="tag"/>; не КонЭ (схема без конструктивного слоя) —
    /// сам тег как КЭ сетки.</summary>
    public IReadOnlyList<string> MeshElementsOf(string tag)
    {
        var own = _db.GetFemMeshElements(_schemaId).Where(e => e.SourceMemberTag == tag).Select(e => e.ElemTag).ToList();
        return own.Count > 0 ? own : [tag];
    }

    /// <summary>КонЭ, к которому относится КЭ сетки, и все его КЭ; null — КЭ не из конструктивного элемента.</summary>
    public (string MemberTag, IReadOnlyList<string> ElemTags)? MemberOfMeshElement(string elemTag)
    {
        var mesh = _db.GetFemMeshElements(_schemaId);
        if (mesh.FirstOrDefault(e => e.ElemTag == elemTag)?.SourceMemberTag is not { Length: > 0 } member) return null;
        return (member, mesh.Where(e => e.SourceMemberTag == member).Select(e => e.ElemTag).ToList());
    }

    public string? ShellTagAt(MeshGeometry3D mesh, int vertexIndex) =>
        _shellMeshTags.TryGetValue(mesh, out var tags) && vertexIndex >= 0 && vertexIndex < tags.Length
            ? tags[vertexIndex] : null;

    Point3DCollection? BuildShellEdges(Dictionary<string, Point3D> nodeMap, List<FemMember> elements)
    {
        var shells = elements.Where(e => e.ElemType == "shell").ToList();
        if (shells.Count == 0) return null;

        var seen = new HashSet<(int, int)>();
        var pts  = new Point3DCollection(shells.Count * 4);

        void AddEdge(int id1, int id2, Point3D p1, Point3D p2)
        {
            if (!seen.Add(id1 < id2 ? (id1, id2) : (id2, id1))) return;
            pts.Add(p1);
            pts.Add(p2);
        }

        foreach (var e in shells)
        {
            var ids = NodeIds(e.NodeIdsJson);
            var corners = ids
                .Select(id => nodeMap.TryGetValue(id.ToString(), out var p)
                    ? (nodeId: id, pos: p)
                    : (nodeId: -1, pos: default(Point3D)))
                .Where(x => x.nodeId >= 0)
                .ToArray();

            if (corners.Length == 3)
            {
                AddEdge(corners[0].nodeId, corners[1].nodeId, corners[0].pos, corners[1].pos);
                AddEdge(corners[1].nodeId, corners[2].nodeId, corners[1].pos, corners[2].pos);
                AddEdge(corners[2].nodeId, corners[0].nodeId, corners[2].pos, corners[0].pos);
            }
            else if (corners.Length >= 4)
            {
                // ЛИРА: геометрический обход n1→n2→n4→n3
                AddEdge(corners[0].nodeId, corners[1].nodeId, corners[0].pos, corners[1].pos);
                AddEdge(corners[1].nodeId, corners[3].nodeId, corners[1].pos, corners[3].pos);
                AddEdge(corners[3].nodeId, corners[2].nodeId, corners[3].pos, corners[2].pos);
                AddEdge(corners[2].nodeId, corners[0].nodeId, corners[2].pos, corners[0].pos);
            }
        }

        return pts.Count > 0 ? pts : null;
    }

    // -------------------------------------------------------------------------

    /// <param name="curve">Ломаная стержня по тегу КЭ (форма потери устойчивости); null или null из неё — отрезок.</param>
    Point3DCollection BuildLinePoints(Dictionary<string, Point3D> nodeMap, IEnumerable<FemMember> elems,
        Func<string, IReadOnlyList<Point3D>?>? curve = null)
    {
        var pts = new Point3DCollection();
        foreach (var e in elems)
        {
            if (curve?.Invoke(e.ElemTag.Trim()) is { Count: > 1 } polyline)
            {
                for (int k = 1; k < polyline.Count; k++) { pts.Add(polyline[k - 1]); pts.Add(polyline[k]); }
                continue;
            }
            var pair = GetBarPoints(nodeMap, e);
            if (pair.HasValue) { pts.Add(pair.Value.p1); pts.Add(pair.Value.p2); }
        }
        return pts;
    }

    /// <summary>Якоря подписей: пластина — среднее узлов, стержень — концы; КЭ с неизвестным узлом пропускается.</summary>
    internal static List<MosaicLabelAnchor> BuildLabelAnchors(Dictionary<string, Point3D> nodeMap,
        IEnumerable<FemMember> shells, IEnumerable<FemMember> bars)
    {
        static string Key(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var result = new List<MosaicLabelAnchor>();
        foreach (var e in shells)
        {
            var ids = NodeIds(e.NodeIdsJson);
            if (ids.Length == 0) continue;
            double x = 0, y = 0, z = 0;
            bool ok = true;
            foreach (int id in ids)
            {
                if (!nodeMap.TryGetValue(Key(id), out var p)) { ok = false; break; }
                x += p.X; y += p.Y; z += p.Z;
            }
            if (ok) result.Add(new(e.ElemTag.Trim(), new Point3D(x / ids.Length, y / ids.Length, z / ids.Length), null));
        }
        foreach (var e in bars)
        {
            var ids = NodeIds(e.NodeIdsJson);
            if (ids.Length >= 2 && nodeMap.TryGetValue(Key(ids[0]), out var a) && nodeMap.TryGetValue(Key(ids[^1]), out var b))
                result.Add(new(e.ElemTag.Trim(), a, b));
        }
        return result;
    }

    /// <summary>
    /// Кандидаты в подписи 3D-вида: узлы продавливания (заголовок всегда, числа — по <see cref="ShowValueLabels"/>;
    /// подпись обходит габарит контуров узла), при включённом флажке — эпюры и реакции, мозаика (стержни с показанной
    /// эпюрой подписи мозаики не получают — у них подписи эпюры).
    /// </summary>
    public IReadOnlyList<ValueLabelCandidate> ValueLabelCandidates()
    {
        var result = new List<ValueLabelCandidate>();
        if (_punchingJoints is { Mode: not PunchingJointDisplayMode.Hidden } layer)
            foreach (var g in layer.Glyphs.Glyphs)
            {
                var avoid = g.Lines.SelectMany(l => l.Points).Select(p => new Point3D(p.X, p.Y, p.Z)).ToList();
                result.Add(new(new Point3D(g.LabelAnchor.X, g.LabelAnchor.Y, g.LabelAnchor.Z), layer.Label(g),
                    Colors.Black, LabelGroup.Punching, FontSize: 11, Avoid: avoid));
            }
        if (!ShowValueLabels) return result;
        foreach (var l in BarDiagram?.Labels ?? [])
            result.Add(new(l.Position, l.Text, l.Positive ? BarDiagramPositiveColor : BarDiagramNegativeColor, LabelGroup.Diagram));
        if (IsResultShown)
            foreach (var l in ResultReactionLabels)
                result.Add(new(l.Position, l.Text, l.Color, LabelGroup.Diagram));
        if (!Mosaic.IsActive || MosaicLabelAnchors.Count == 0) return result;
        var anchors = new Dictionary<string, MosaicLabelAnchor>(StringComparer.Ordinal);
        foreach (var a in MosaicLabelAnchors) anchors[a.Tag] = a;
        bool barDiagram = BarDiagram != null;
        foreach (var m in Mosaic.ValueLabels())
        {
            if (!anchors.TryGetValue(m.Tag, out var a) || m.Bar && barDiagram) continue;
            var group = m.Failure ? LabelGroup.MosaicFailure : LabelGroup.Mosaic;
            if (a.BarEnd is { } end)
            {
                var mid = new Point3D((a.Point.X + end.X) / 2, (a.Point.Y + end.Y) / 2, (a.Point.Z + end.Z) / 2);
                result.Add(new(mid, m.Text, m.Color, group, Value: m.Value, BarStart: a.Point, BarEnd: end));
            }
            else result.Add(new(a.Point, m.Text, m.Color, group, Value: m.Value));
        }
        return result;
    }

    /// <summary>
    /// Номера узлов КЭ из <c>NodeIdsJson</c> (<c>[1,2,3,4]</c>). Разбор вручную: JsonSerializer на сетках
    /// в сотни тысяч КЭ занимал заметную долю загрузки вида. Нестандартная запись — через JsonSerializer.
    /// </summary>
    public static int[] NodeIds(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        var s = json.AsSpan().Trim();
        if (s.Length < 2 || s[0] != '[' || s[^1] != ']') return JsonSerializer.Deserialize<int[]>(json) ?? [];
        s = s[1..^1];
        if (s.IsWhiteSpace()) return [];
        int count = s.Count(',') + 1;
        var ids = new int[count];
        int k = 0;
        foreach (var range in s.Split(','))
        {
            if (!int.TryParse(s[range].Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out ids[k++]))
                return JsonSerializer.Deserialize<int[]>(json) ?? [];
        }
        return ids;
    }

    /// <summary>Знаки направления: стержни — по узлам КонЭ (I → J), пластины с областью — нормаль области из центра
    /// внешнего контура; размер — по размеру КонЭ (стержень — 15 % длины, нормаль — 30 % стороны области), в пределах
    /// 0,15…1,5 м, чтобы знак был виден и на раме в десятки метров.</summary>
    List<FemDirectionGlyph> BuildDirectionGlyphs(List<FemMember> elements, Dictionary<string, Point3D> nodeMap)
    {
        var result = new List<FemDirectionGlyph>();
        static double Clamp(double v) => Math.Clamp(v, 0.15, 1.5);
        foreach (var e in elements.Where(e => e.ElemType is "beam" or "truss"))
        {
            if (GetBarPoints(nodeMap, e) is not { } pair) continue;
            var d = pair.p2 - pair.p1;
            double length = d.Length;
            if (length < 1e-9) continue;
            d /= length;
            result.Add(new FemDirectionGlyph(pair.p1 + (pair.p2 - pair.p1) * 0.5, d, Clamp(0.15 * length), false));
        }
        var shells = elements.Where(e => e.ElemType == "shell" && e.PlanarRegionId != null).ToList();
        if (shells.Count == 0) return result;
        var regions = _db.GetPlanarRegions(_schemaId).ToDictionary(r => r.Id);
        foreach (var m in shells)
        {
            if (!regions.TryGetValue(m.PlanarRegionId!.Value, out var region) || region.Hull is not { } hull) continue;
            var (x, y) = PlanarRegionTopologyValidator.ToOpenLoop(hull.X, hull.Y);
            if (x.Length < 3) continue;
            double u = x.Average(), v = y.Average();
            double size = Math.Sqrt(Math.Max(0, (x.Max() - x.Min()) * (y.Max() - y.Min())));
            var f = region.Frame;
            var c = f.Origin + f.LocalX * u + f.LocalY * v;
            var n = f.LocalZ;
            result.Add(new FemDirectionGlyph(new Point3D(c.X, c.Y, c.Z), new Vector3D(n.X, n.Y, n.Z),
                Clamp(0.3 * size), true));
        }
        return result;
    }

    static (Point3D p1, Point3D p2)? GetBarPoints(Dictionary<string, Point3D> nodeMap, FemMember e)
    {
        var ids = NodeIds(e.NodeIdsJson);
        if (ids.Length < 2) return null;
        if (!nodeMap.TryGetValue(ids[0].ToString(), out var p1)) return null;
        if (!nodeMap.TryGetValue(ids[1].ToString(), out var p2)) return null;
        return (p1, p2);
    }
}

/// <summary>Знак направления КонЭ в 3D: точка, единичное направление, размер; <paramref name="IsNormal"/> — нормаль пластины
/// (стрелка из точки), иначе — направление стержня (наконечник посередине).</summary>
public sealed record FemDirectionGlyph(Point3D At, Vector3D Direction, double Size, bool IsNormal);
