using CScore;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using OpenCS.Gmsh;
using OpenCS.Gmsh.Runtime;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.Views;
using OpenCS.Views.Helpers;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenCS.ViewModels;

/// <summary>ViewModel редактора плоского конструктивного элемента (плита/стена) поверх
/// PlanarRegion с заранее построенным Frame3D (см. FemSchemaEditorVM.BuildPlateFrame и аналоги).
/// Контур берётся только из пула App.Contours — по образцу MaterialAreaVM.</summary>
public partial class PlanarRegionMemberVM : ViewModelBase
{
    readonly AppViewModel _app;
    readonly FemSchema _schema;
    readonly Frame3D _frame;
    readonly FemMember? _existingMember;
    readonly PlanarRegion? _existingRegion;
    PlanarMeshSnapshot? _meshSnapshot;

    public PlanarRegionMemberVM(AppViewModel app, FemSchema schema, Frame3D frame,
        FemMember? existingMember = null, PlanarRegion? existingRegion = null)
    {
        _app = app;
        _schema = schema;
        _frame = frame;
        _existingMember = existingMember;
        _existingRegion = existingRegion;

        Holes = [];
        RebarZones = new ObservableCollection<RebarZoneVM>(
            (existingRegion?.RebarZones ?? []).Select(z => new RebarZoneVM(z, OnZoneChanged, MarkRebarLayoutDirty, app.Armatures)));

        if (existingRegion != null)
        {
            Hull = existingRegion.Hull;
            foreach (var h in existingRegion.Holes) Holes.Add(h);
        }

        LoadMosaicCells();
        LoadYieldLines(existingRegion);

        _plateSectionOwned = RebarZones.Count > 0;
        _rebarSectionGridStep = existingRegion?.RebarSectionGridStep ?? 0.3;
        _meshMaxElementSizeM = existingMember?.TargetMeshLengthM;

        string autoKind = PlanarKindClassifier.Classify(frame, out bool ambiguous);
        KindIsAmbiguous = ambiguous;
        _kind = existingMember?.Kind ?? autoKind;
        KindSource = existingMember?.KindSource ?? "auto";
        PlateSection = existingMember?.PlateSectionId is int psid
            ? app.PlateSections.FirstOrDefault(p => p.Id == psid)
            : null;
        _tag = existingMember?.ElemTag ?? NextDefaultTag();

        SetHullFromPoolCommand = new RelayCommand(o => SetHullFromPool(o as Contour));
        AddHoleCommand = new RelayCommand(o => AddHole(o as Contour));
        RemoveHoleCommand = new RelayCommand(o => RemoveHole(o as Contour));
        AddRebarZoneCommand = new RelayCommand(_ => AddRebarZone());
        DeleteRebarZoneCommand = new RelayCommand(_ => DeleteRebarZone(), _ => SelectedRebarZone != null);
        SetZonePolygonFromPoolCommand = new RelayCommand(o => SetZonePolygonFromPool(o as Contour));
        BatchAddZonesFromSetCommand = new RelayCommand(o => BatchAddZonesFromSet(o as string));
        ComputeSectionCountCommand = new RelayCommand(_ => ComputeSectionCount(), _ => Hull != null && PlateSection != null);
        AddSectionRebarLayerCommand = new RelayCommand(_ => AddSectionRebarLayer(), _ => PlateSection != null);
        DeleteSectionRebarLayerCommand = new RelayCommand(_ => DeleteSectionRebarLayer(), _ => SelectedSectionRebarLayer != null);
        SaveCommand = new RelayCommand(_ => Save());
        DeleteCommand = new RelayCommand(_ => Delete(), _ => _existingMember != null);

        RefreshPlot();
        RefreshFaceFilteredCollections();
        Holes.CollectionChanged += (_, _) => GeometryEditedSinceOpen = true;
        _trackGeometryEdits = true;
    }

    /// <summary>Конструктор заполнил контур — дальнейшие изменения считаются правкой геометрии.</summary>
    readonly bool _trackGeometryEdits;

    string NextDefaultTag()
    {
        string prefix = _kind == "wall" ? "Стена" : "Плита";
        int n = _app.db.GetFemMembers(_schema.Id).Count(m => m.PlanarRegionId != null) + 1;
        return $"{prefix} {n}";
    }

    string _tag;
    public string Tag { get => _tag; set { _tag = value; OnPropertyChanged(); } }

    Contour? _hull;
    public Contour? Hull
    {
        get => _hull;
        set { _hull = value; OnPropertyChanged(); if (_trackGeometryEdits) GeometryEditedSinceOpen = true; RefreshPlot(); }
    }

    public ObservableCollection<Contour> Holes { get; }

    public ObservableCollection<RebarZoneVM> RebarZones { get; }

    public bool HasZones => RebarZones.Count > 0;

    double _rebarSectionGridStep;
    public double RebarSectionGridStep
    {
        get => _rebarSectionGridStep;
        set { _rebarSectionGridStep = value; OnPropertyChanged(); RebarLayoutDirty = true; }
    }

    bool _rebarLayoutDirty;
    /// <summary>Есть ли несохранённые правки, влияющие на резолв раскладки армирования (зоны,
    /// базовая раскладка, шаг сетки). НЕ включает косметические правки (Name зоны).</summary>
    public bool RebarLayoutDirty { get => _rebarLayoutDirty; private set { _rebarLayoutDirty = value; OnPropertyChanged(); } }

    double? _meshMaxElementSizeM;
    /// <summary>Свой (локальный) размер КЭ пластины, м — <see cref="FemMember.TargetMeshLengthM"/>; null — общий шаг
    /// пластин схемы. Сеттер игнорирует повторную установку того же значения — иначе безусловный
    /// OnPropertyChanged на каждое нажатие клавиши заставляет WPF реформатировать TextBox.Text
    /// через конвертер прямо во время набора и стирать только что введённый разделитель
    /// дробной части («0.» откатывается обратно в «0» раньше, чем пользователь допечатает «3»).</summary>
    public double? MeshMaxElementSizeM
    {
        get => _meshMaxElementSizeM;
        set
        {
            if (value is not > 0) value = null;
            if (_meshMaxElementSizeM == value) return;
            _meshMaxElementSizeM = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MeshSizeHint));
        }
    }

    /// <summary>Размер КЭ, с которым строится сетка: свой, иначе общий шаг пластин схемы, иначе размер из области —
    /// как в «Построить сетку схемы».</summary>
    public double EffectiveMeshSizeM => FemPlanarMeshPlan.MeshSize(
        new FemMember { TargetMeshLengthM = MeshMaxElementSizeM }, _existingRegion ?? new PlanarRegion(),
        _app.db.GetFemSchemaMeshSteps(_schema.Id).Plate);

    /// <summary>Подсказка у поля размера: какой размер действует, если своего нет.</summary>
    public string MeshSizeHint => MeshMaxElementSizeM != null ? "" :
        string.Format(Loc.S("PlanarRegionMeshSizeCommonHint"), EffectiveMeshSizeM.ToString("0.###", CultureInfo.CurrentCulture));

    /// <summary>Построение/показ сетки доступны только для уже сохранённого региона — диалог
    /// закрывается сразу после Save, поэтому свежесозданный регион нужно сначала сохранить и
    /// открыть заново.</summary>
    public bool CanBuildMesh => _existingRegion != null;

    /// <summary>Изменился ли размер элемента сетки относительно последнего сохранённого значения
    /// региона — использованный при последней сборке snapshot размер мог отличаться от того, что
    /// сохранён в БД, если пользователь не нажал «Сохранить». Используется для предупреждения при
    /// закрытии диалога (см. PlanarRegionMemberDialog.Window_Closing).</summary>
    public bool MeshSizeDirty => _existingMember != null && MeshMaxElementSizeM != _existingMember.TargetMeshLengthM;

    bool _showMesh;
    public bool ShowMesh { get => _showMesh; private set { _showMesh = value; OnPropertyChanged(); RefreshGeometryPlotElements(); } }

    void MarkRebarLayoutDirty() { RebarLayoutDirty = true; RefreshRebarPlotElements(); }

    bool _showZoneRebarGlyphs = true;
    /// <summary>Показывать штриховку/подпись слоя армирования у зон доп. армирования.
    /// Состояние вида на сессию, не персистится.</summary>
    public bool ShowZoneRebarGlyphs
    {
        get => _showZoneRebarGlyphs;
        set { _showZoneRebarGlyphs = value; OnPropertyChanged(); RefreshRebarPlotElements(); }
    }

    bool _showBackgroundRebarGlyphs = true;
    /// <summary>Показывать штриховку/подпись фонового (базового) слоя армирования.
    /// Состояние вида на сессию, не персистится.</summary>
    public bool ShowBackgroundRebarGlyphs
    {
        get => _showBackgroundRebarGlyphs;
        set { _showBackgroundRebarGlyphs = value; OnPropertyChanged(); RefreshRebarPlotElements(); }
    }

    RebarFace _activeRebarFace = RebarFace.MinusN;
    public RebarFace ActiveRebarFace
    {
        get => _activeRebarFace;
        set { _activeRebarFace = value; OnPropertyChanged(); RefreshFaceFilteredCollections(); RefreshPlot(); }
    }

    public ObservableCollection<PlateRebarLayerVM> ActiveFaceSectionRebarLayers { get; } = [];
    public ObservableCollection<RebarZoneVM> ActiveFaceRebarZones { get; } = [];

    RebarZoneVM? _selectedRebarZone;
    public RebarZoneVM? SelectedRebarZone
    {
        get => _selectedRebarZone;
        set { _selectedRebarZone = value; OnPropertyChanged(); RefreshPlot(); }
    }

    string _kind;
    public string Kind
    {
        get => _kind;
        set { _kind = value; KindSource = "manual"; OnPropertyChanged(); OnPropertyChanged(nameof(CanDrawYieldLines)); }
    }

    string _kindSource = "auto";
    public string KindSource { get => _kindSource; private set { _kindSource = value; OnPropertyChanged(); } }

    public bool KindIsAmbiguous { get; }

    PlateSection? _plateSection;
    public PlateSection? PlateSection
    {
        get => _plateSection;
        set
        {
            _plateSection = value;
            OnPropertyChanged();
            GeneratedSectionVM = value != null ? new PlateSectionVM(value, _app) : null;
            RefreshSectionRebarLayers();
        }
    }

    PlateSectionVM? _generatedSectionVM;
    public PlateSectionVM? GeneratedSectionVM { get => _generatedSectionVM; private set { _generatedSectionVM = value; OnPropertyChanged(); } }

    public ObservableCollection<PlateRebarLayerVM> SelectedSectionRebarLayers { get; } = [];

    PlateRebarLayerVM? _selectedSectionRebarLayer;
    public PlateRebarLayerVM? SelectedSectionRebarLayer
    {
        get => _selectedSectionRebarLayer;
        set { _selectedSectionRebarLayer = value; OnPropertyChanged(); }
    }

    public InputModeOption[] InputModeOptions { get; } =
    [
        new InputModeOption("diameter_spacing", Loc.S("PlateLayerModeSpacing")),
        new InputModeOption("diameter_count",   Loc.S("PlateLayerModeCount")),
        new InputModeOption("direct",           Loc.S("PlateLayerModeDirect")),
    ];

    IReadOnlyList<FemValidationDiagnostic> _diagnostics = [];
    public IReadOnlyList<FemValidationDiagnostic> Diagnostics
    {
        get => _diagnostics;
        private set { _diagnostics = value; OnPropertyChanged(); }
    }

    public ObservableCollection<Contour> ProjectContours => _app.Contours;
    public ObservableCollection<PlateSection> ProjectPlateSections => _app.PlateSections;
    public ObservableCollection<Material> ProjectArmatures => _app.Armatures;

    IReadOnlyList<PlotElement> _geometryPlotElements = [];
    public IReadOnlyList<PlotElement> GeometryPlotElements { get => _geometryPlotElements; private set { _geometryPlotElements = value; OnPropertyChanged(); } }

    IReadOnlyList<PlotElement> _rebarPlotElements = [];
    public IReadOnlyList<PlotElement> RebarPlotElements { get => _rebarPlotElements; private set { _rebarPlotElements = value; OnPropertyChanged(); } }

    double _geoArea, _geoCentroidX, _geoCentroidY, _geoIx, _geoIy, _geoIxy;
    public double GeoArea { get => _geoArea; private set { _geoArea = value; OnPropertyChanged(); } }
    public double GeoCentroidX { get => _geoCentroidX; private set { _geoCentroidX = value; OnPropertyChanged(); } }
    public double GeoCentroidY { get => _geoCentroidY; private set { _geoCentroidY = value; OnPropertyChanged(); } }
    public double GeoIx { get => _geoIx; private set { _geoIx = value; OnPropertyChanged(); } }
    public double GeoIy { get => _geoIy; private set { _geoIy = value; OnPropertyChanged(); } }
    public double GeoIxy { get => _geoIxy; private set { _geoIxy = value; OnPropertyChanged(); } }

    public ICommand SetHullFromPoolCommand { get; }
    public ICommand AddHoleCommand { get; }
    public ICommand RemoveHoleCommand { get; }
    public ICommand AddRebarZoneCommand { get; }
    public ICommand DeleteRebarZoneCommand { get; }
    public ICommand SetZonePolygonFromPoolCommand { get; }
    public ICommand BatchAddZonesFromSetCommand { get; }
    public ICommand ComputeSectionCountCommand { get; }
    public ICommand AddSectionRebarLayerCommand { get; }
    public ICommand DeleteSectionRebarLayerCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand DeleteCommand { get; }

    public event Action<FemMember>? SaveCompleted;
    public event Action<FemMember>? DeleteCompleted;

    void SetHullFromPool(Contour? contour)
    {
        if (contour == null) return;
        Hull = contour;
    }

    void AddHole(Contour? contour)
    {
        if (contour == null || Holes.Contains(contour)) return;
        Holes.Add(contour);
        RefreshPlot();
    }

    void RemoveHole(Contour? contour)
    {
        if (contour == null) return;
        Holes.Remove(contour);
        RefreshPlot();
    }

    bool _plateSectionOwned;

    /// <summary>Клонирует текущее PlateSection в новую (Id=0) запись при первом появлении зоны —
    /// по аналогии с EnsureGeometryOwned(): пока зон нет, PlateSection может быть общим, разделяемым
    /// с другими элементами сечением; как только регион получает зону, ему нужна собственная копия,
    /// которую можно свободно редактировать не задевая чужие элементы.</summary>
    void EnsurePlateSectionOwned()
    {
        if (_plateSectionOwned) return;
        PlateSection = PlateSection != null ? CloneAsNewSection(PlateSection) : new PlateSection();
        _plateSectionOwned = true;
    }

    static PlateSection CloneAsNewSection(PlateSection source)
    {
        var clone = source.CloneForCalc();
        clone.Id = 0;
        return clone;
    }

    void AddRebarZone() =>
        AddRebarZone(new RebarZone { Name = $"Зона {RebarZones.Count + 1}", Face = ActiveRebarFace });

    void AddRebarZone(RebarZone zone)
    {
        RebarLayoutDirty = true;
        bool wasEmpty = RebarZones.Count == 0;
        var vm = new RebarZoneVM(zone, OnZoneChanged, MarkRebarLayoutDirty, _app.Armatures);
        RebarZones.Add(vm);
        if (wasEmpty) EnsurePlateSectionOwned();
        RefreshFaceFilteredCollections();
        SelectedRebarZone = vm;
        OnPropertyChanged(nameof(HasZones));
    }

    void DeleteRebarZone()
    {
        if (SelectedRebarZone == null) return;
        RebarLayoutDirty = true;
        RebarZones.Remove(SelectedRebarZone);
        if (RebarZones.Count == 0) _plateSectionOwned = false;
        RefreshFaceFilteredCollections();
        SelectedRebarZone = null;
        OnPropertyChanged(nameof(HasZones));
    }

    void SetZonePolygonFromPool(Contour? contour)
    {
        if (contour == null || SelectedRebarZone == null) return;
        SelectedRebarZone.SetPolygon(RebarZonePolygonConverter.FromContour(contour));
    }

    public IReadOnlyList<string> AvailableGeometrySets =>
        [.. ProjectContours
            .Select(c => c.GeometrySet)
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .Distinct()
            .OrderBy(s => s)];

    void BatchAddZonesFromSet(string? geometrySet)
    {
        if (string.IsNullOrEmpty(geometrySet)) return;
        var matches = ProjectContours.Where(c => c.GeometrySet == geometrySet).ToList();
        if (matches.Count == 0) return;
        RebarLayoutDirty = true;
        bool wasEmpty = RebarZones.Count == 0;
        foreach (var contour in matches)
        {
            var zone = new RebarZone
            {
                Name = contour.Tag,
                Face = ActiveRebarFace,
                Polygon = RebarZonePolygonConverter.FromContour(contour),
            };
            RebarZones.Add(new RebarZoneVM(zone, OnZoneChanged, MarkRebarLayoutDirty, _app.Armatures));
        }
        if (wasEmpty) EnsurePlateSectionOwned();
        RefreshFaceFilteredCollections();
        RefreshPlot();
        OnPropertyChanged(nameof(HasZones));
    }

    public OpenCS.Services.IFileDialogService FileDialogService => _app.FileDialogService;

    /// <summary>Прямой DXF-импорт зон армирования (минуя пул App.Contours) — по одной RebarZone
    /// на каждого включённого пользователем кандидата. Face берётся из текущей активной подвкладки
    /// Низ/Верх, как и в существующем BatchAddZonesFromSet.</summary>
    public void ImportDxfZones(IReadOnlyList<Utilites.PlanarDxfPolygonCandidate> candidates)
    {
        if (candidates.Count == 0) return;
        RebarLayoutDirty = true;
        bool wasEmpty = RebarZones.Count == 0;
        foreach (var candidate in candidates)
        {
            var zone = new RebarZone
            {
                Name = candidate.Layer,
                Face = ActiveRebarFace,
                Polygon = [.. candidate.X.Zip(candidate.Y, (x, y) => new RebarZonePoint { U = x, V = y })],
            };
            RebarZones.Add(new RebarZoneVM(zone, OnZoneChanged, MarkRebarLayoutDirty, _app.Armatures));
        }
        if (wasEmpty) EnsurePlateSectionOwned();
        RefreshFaceFilteredCollections();
        RefreshPlot();
        OnPropertyChanged(nameof(HasZones));
    }

    /// <summary>Прямой DXF-импорт геометрии региона (Hull заменяется, Holes добавляются к уже
    /// существующим) — минуя пул App.Contours. Контуры уже приватные, никому не разделяемые —
    /// _geometryOwned выставляется сразу, повторного клонирования при первой трансформации
    /// (EnsureGeometryOwned) не требуется.</summary>
    public void ImportGeometryFromDxf(Utilites.PlanarDxfPolygonCandidate hull, IReadOnlyList<Utilites.PlanarDxfPolygonCandidate> holes)
    {
        Hull = BuildOwnedContour(hull, ContourType.Hull);
        foreach (var h in holes)
            Holes.Add(BuildOwnedContour(h, ContourType.Hole));
        _geometryOwned = true;
        RefreshPlot();
    }

    static Contour BuildOwnedContour(Utilites.PlanarDxfPolygonCandidate candidate, ContourType type)
    {
        var (ox, oy) = PlanarRegionTopologyValidator.NormalizeWinding(candidate.X, candidate.Y, ccw: type == ContourType.Hull);
        var contour = new Contour
        {
            Tag = candidate.Layer,
            Type = type,
            X = [.. ox],
            Y = [.. oy],
        };
        contour.SetWKT();
        return contour;
    }

    public void SelectZoneAtPoint(double x, double y)
    {
        for (int i = ActiveFaceRebarZones.Count - 1; i >= 0; i--)
        {
            var zone = ActiveFaceRebarZones[i];
            if (zone.Model.Polygon.Count < 3) continue;
            var pts = zone.Model.Polygon.Select(p => (p.U, p.V)).ToList();
            if (CSTriangulation.GeometryUtils.PointInPolygon(x, y, pts)) { SelectedRebarZone = zone; return; }
        }
        SelectedRebarZone = null;
    }

    public void ApplyMaterialToSelectedZones(IEnumerable<RebarZoneVM> zones, Material? material)
    {
        foreach (var z in zones) z.Layout.RebarMaterial = material;
    }

    PlateRebarField BuildRebarField() => new(PlateSection!.RebarLayers, [.. RebarZones.Select(z => z.Model)]);

    void ComputeSectionCount()
    {
        if (Hull == null || PlateSection == null) return;
        var combos = PlateRebarFieldGridResolver.Resolve(BuildRebarField(), Hull, Holes, RebarSectionGridStep);
        System.Windows.MessageBox.Show(
            string.Format(Loc.S("PlanarRegionRebarSectionCountResult"), combos.Count),
            Loc.S("PlanarRegionRebarSectionCountTitle"),
            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    void OnZoneChanged()
    {
        RebarLayoutDirty = true;
        RefreshFaceFilteredCollections();
        RefreshPlot();
    }

    void RefreshFaceFilteredCollections()
    {
        ActiveFaceSectionRebarLayers.Clear();
        foreach (var l in SelectedSectionRebarLayers)
            if (l.Model.Face == ActiveRebarFace) ActiveFaceSectionRebarLayers.Add(l);

        ActiveFaceRebarZones.Clear();
        foreach (var z in RebarZones)
            if (z.Model.Face == ActiveRebarFace) ActiveFaceRebarZones.Add(z);

        if (SelectedSectionRebarLayer != null && SelectedSectionRebarLayer.Model.Face != ActiveRebarFace)
            SelectedSectionRebarLayer = null;
        if (SelectedRebarZone != null && SelectedRebarZone.Model.Face != ActiveRebarFace)
            SelectedRebarZone = null;
    }

    void RefreshSectionRebarLayers()
    {
        SelectedSectionRebarLayers.Clear();
        if (_plateSection != null)
            foreach (var l in _plateSection.RebarLayers)
                SelectedSectionRebarLayers.Add(new PlateRebarLayerVM(l, MarkRebarLayoutDirty, _app.Armatures));
        RefreshFaceFilteredCollections();
    }

    void AddSectionRebarLayer()
    {
        if (PlateSection == null) return;
        RebarLayoutDirty = true;
        // Координаты — у грани активной подвкладки: «Верх» (+n) — z > 0, «Низ» — z < 0 (раньше всегда у низа).
        double sign = ActiveRebarFace == RebarFace.PlusN ? 1 : -1;
        var layer = new PlateRebarLayer
        {
            Name = $"Слой {SelectedSectionRebarLayers.Count + 1}",
            InputMode = "diameter_spacing",
            DiameterX = 0.012, DiameterY = 0.012,
            SpacingX = 0.2, SpacingY = 0.2,
            Zsx = sign * (PlateSection.H / 2.0 - 0.03),
            Zsy = sign * (PlateSection.H / 2.0 - 0.04),
            Face = ActiveRebarFace,
        };
        layer.RecalcArea();
        PlateSection.RebarLayers.Add(layer);
        var vm = new PlateRebarLayerVM(layer, MarkRebarLayoutDirty, _app.Armatures);
        SelectedSectionRebarLayers.Add(vm);
        RefreshFaceFilteredCollections();
        SelectedSectionRebarLayer = vm;
    }

    void DeleteSectionRebarLayer()
    {
        if (SelectedSectionRebarLayer == null || PlateSection == null) return;
        RebarLayoutDirty = true;
        PlateSection.RebarLayers.Remove(SelectedSectionRebarLayer.Model);
        SelectedSectionRebarLayers.Remove(SelectedSectionRebarLayer);
        RefreshFaceFilteredCollections();
        SelectedSectionRebarLayer = null;
    }

    /// <summary>Жёсткий сдвиг полигона выбранной зоны на (du, dv) в локальных координатах региона.</summary>
    public void TranslateZoneGeometry(double du, double dv) => SelectedRebarZone?.Translate(du, dv);

    /// <summary>Жёсткое масштабирование полигона выбранной зоны вокруг начала координат (0,0).</summary>
    public void ScaleZoneGeometry(double factor) => SelectedRebarZone?.Scale(factor);

    /// <summary>Жёсткий поворот полигона выбранной зоны вокруг начала координат (0,0), градусы.</summary>
    public void RotateZoneGeometryDegrees(double angleDeg) => SelectedRebarZone?.RotateDegrees(angleDeg);

    bool _geometryOwned;

    /// <summary>Hull/Holes до первой трансформации — те же ссылки, что лежат в пуле App.Contours
    /// (см. SetHullFromPool/AddHole). Клонируем один раз, при первом вызове трансформации,
    /// чтобы не портить контуры пула геометрическими правками, сделанными в этом диалоге.</summary>
    void EnsureGeometryOwned()
    {
        if (_geometryOwned) return;
        if (Hull != null) Hull = CloneContour(Hull);
        for (int i = 0; i < Holes.Count; i++) Holes[i] = CloneContour(Holes[i]);
        _geometryOwned = true;
    }

    static Contour CloneContour(Contour c)
    {
        var clone = new Contour
        {
            Tag = c.Tag,
            Type = c.Type,
            Num = c.Num,
            GeometrySet = c.GeometrySet,
            X = new List<double>(c.X),
            Y = new List<double>(c.Y)
        };
        clone.SetWKT();
        return clone;
    }

    /// <summary>Пересинхронизирует Contour.Points из текущих X/Y сразу после прямой мутации
    /// координат. Обязательно после любой правки X/Y напрямую: EnsurePoints (см. RefreshGeoProps)
    /// пересинхронизирует Points только когда Points.Count не совпадает с X.Count — если Points уже
    /// был построен один раз (например, побочным эффектом сеттера Hull при первом клонировании в
    /// EnsureGeometryOwned, ещё до применения сдвига/масштаба/поворота), количество не меняется, и
    /// GeoProps(Contour) (её конструктор безусловно вызывает contour.PointsToXYs()) молча
    /// перезатирает X/Y устаревшими координатами из Points — сдвиг/масштаб/поворот откатывается
    /// к моменту показа геометрических свойств.</summary>
    static void SyncPointsFromXY(Contour c) => c.Points = c.XYsToPoints();

    /// <summary>Жёсткий сдвиг Hull+Holes на (dx, dy) в локальных координатах контура.</summary>
    public void TranslateGeometry(double dx, double dy)
    {
        EnsureGeometryOwned();
        void Apply(Contour c)
        {
            for (int i = 0; i < c.X.Count; i++) c.X[i] += dx;
            for (int i = 0; i < c.Y.Count; i++) c.Y[i] += dy;
            c.SetWKT();
            SyncPointsFromXY(c);
        }
        if (Hull != null) Apply(Hull);
        foreach (var hole in Holes) Apply(hole);
        RefreshPlot();
    }

    /// <summary>Жёсткое масштабирование Hull+Holes вокруг начала локальных координат (0,0).</summary>
    public void ScaleGeometry(double factor)
    {
        EnsureGeometryOwned();
        void Apply(Contour c)
        {
            for (int i = 0; i < c.X.Count; i++) c.X[i] *= factor;
            for (int i = 0; i < c.Y.Count; i++) c.Y[i] *= factor;
            c.SetWKT();
            SyncPointsFromXY(c);
        }
        if (Hull != null) Apply(Hull);
        foreach (var hole in Holes) Apply(hole);
        RefreshPlot();
    }

    /// <summary>Жёсткий поворот Hull+Holes вокруг начала локальных координат (0,0)
    /// на угол в градусах (против часовой стрелки — стандартная математическая конвенция).</summary>
    public void RotateGeometryDegrees(double angleDeg)
    {
        EnsureGeometryOwned();
        double rad = angleDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        void Apply(Contour c)
        {
            for (int i = 0; i < c.X.Count; i++)
            {
                double x = c.X[i], y = c.Y[i];
                c.X[i] = x * cos - y * sin;
                c.Y[i] = x * sin + y * cos;
            }
            c.SetWKT();
            SyncPointsFromXY(c);
        }
        if (Hull != null) Apply(Hull);
        foreach (var hole in Holes) Apply(hole);
        RefreshPlot();
    }

    void RefreshPlot()
    {
        RefreshGeometryPlotElements();
        RefreshRebarPlotElements();
        if (_stripInitialized) RefreshStripPlot();
        RefreshGeoProps();
    }

    void RefreshGeometryPlotElements()
    {
        var elements = new List<PlotElement>();
        AddSupportUnderlay(elements, neighbors: true);
        if (Hull != null && Hull.X.Count >= 3)
            elements.Add(new PolygonElement { Xs = [.. Hull.X], Ys = [.. Hull.Y], Fill = Brushes.LightSteelBlue, Stroke = Brushes.SteelBlue });
        foreach (var hole in Holes)
            if (hole.X.Count >= 3)
                elements.Add(new PolygonElement { Xs = [.. hole.X], Ys = [.. hole.Y], Fill = Brushes.White, Stroke = Brushes.Gray });
        AddSupportUnderlay(elements, neighbors: false);

        if (ShowMesh && _meshSnapshot != null)
            elements.Add(BuildMeshEdgesPlotElement(_meshSnapshot));

        GeometryPlotElements = elements;
    }

    static PlotElement BuildMeshEdgesPlotElement(PlanarMeshSnapshot snapshot)
    {
        var edges = PlanarMeshEdgeExtractor.ExtractEdges(snapshot);
        var xs = new double[edges.Count * 2];
        var ys = new double[edges.Count * 2];
        for (int i = 0; i < edges.Count; i++)
        {
            var (a, b) = edges[i];
            xs[2 * i] = snapshot.Nodes[a].U; ys[2 * i] = snapshot.Nodes[a].V;
            xs[2 * i + 1] = snapshot.Nodes[b].U; ys[2 * i + 1] = snapshot.Nodes[b].V;
        }
        return new LineSegmentsElement { Xs = xs, Ys = ys, Stroke = Brushes.Gray, StrokeThickness = 0.6 };
    }

    /// <summary>Мозаика по КЭ импортированной сетки этого элемента: армирование (ASP/RBT ЛИРЫ),
    /// импортированные усилия, коэффициент использования из проверок.</summary>
    public PlateRebarMosaicVM Mosaic { get; } = new() { ShellOnly = true };

    /// <summary>У элемента есть КЭ импортированной сетки — мозаика доступна.</summary>
    public bool HasMosaicCells => _mosaicCells.Count > 0;

    List<(string Tag, double[] Xs, double[] Ys)> _mosaicCells = [];

    /// <summary>КЭ импортированной сетки, связанные с элементом (<c>SourceMemberTag</c>), — в локальной
    /// системе пластины. Пока это элементы из кБ ЛИРЫ поверх её сетки.</summary>
    void LoadMosaicCells()
    {
        if (_existingMember is not { IsMeshLocked: true } member) return;
        var db = _app.db;
        var shells = db.GetFemMeshElements(_schema.Id)
            .Where(e => e.ElemType == "shell" && e.SourceMemberTag == member.ElemTag)
            .ToList();
        if (shells.Count == 0) return;
        // Теги узлов импортированной сетки могут совпасть с тегами сгенерированных — импортированный важнее.
        var nodes = db.GetFemMeshNodes(_schema.Id)
            .OrderBy(n => n.Origin == FemMember.MeshSourceImported ? 0 : 1)
            .GroupBy(n => n.NodeTag, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var o = _frame.Origin; var lx = _frame.LocalX; var ly = _frame.LocalY;
        foreach (var e in shells)
        {
            var ids = System.Text.Json.JsonSerializer.Deserialize<int[]>(e.NodeIdsJson) ?? [];
            var pts = ids.Select(id => nodes.TryGetValue(id.ToString(), out var n) ? n : null).ToList();
            if (pts.Count < 3 || pts.Any(n => n == null)) continue;
            // 4-узловой КЭ ЛИРЫ/SCAD: обход n1→n2→n4→n3.
            if (pts.Count >= 4) pts = [pts[0], pts[1], pts[3], pts[2]];
            var xs = new double[pts.Count]; var ys = new double[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                double dx = pts[i]!.X - o.X, dy = pts[i]!.Y - o.Y, dz = pts[i]!.Z - o.Z;
                xs[i] = dx * lx.X + dy * lx.Y + dz * lx.Z;
                ys[i] = dx * ly.X + dy * ly.Y + dz * ly.Z;
            }
            _mosaicCells.Add((e.ElemTag.Trim(), xs, ys));
        }
        if (_mosaicCells.Count == 0) return;
        var tags = _mosaicCells.Select(c => c.Tag).ToHashSet(StringComparer.Ordinal);
        Mosaic.ScopeTags = tags;
        // Проверки самого элемента и групп, в которые входят его КЭ (усилия обычно импортированы на группу кБ).
        Mosaic.CheckFilter = check => check.TargetsElement
            ? check.ElementId == member.Id
            : _schema.MemberGroups.FirstOrDefault(g => g.Id == check.MemberId) is { } group
              && FemCheckScope.GroupTags(group).Overlaps(tags);
        Mosaic.Reader = () => PlateRebarMosaicVM.ReadAll(db, _schema.Id);
        Mosaic.Reload();
        Mosaic.Changed += (_, _) => RefreshRebarPlotElements();
    }

    /// <summary>Показать в легенде мозаики значение КЭ под точкой (локальные координаты пластины).</summary>
    public void HoverMosaicAt(double x, double y)
    {
        if (!Mosaic.IsActive) return;
        foreach (var (tag, xs, ys) in _mosaicCells)
        {
            if (x < xs.Min() || x > xs.Max() || y < ys.Min() || y > ys.Max()) continue;
            var pts = new List<(double, double)>(xs.Length);
            for (int i = 0; i < xs.Length; i++) pts.Add((xs[i], ys[i]));
            if (CSTriangulation.GeometryUtils.PointInPolygon(x, y, pts)) { Mosaic.SetHover(tag); return; }
        }
        Mosaic.SetHover(null);
    }

    void AddMosaicElements(List<PlotElement> elements)
    {
        if (_mosaicCells.Count == 0) return;
        var coloring = Mosaic.Compute(_mosaicCells.Select(c => c.Tag));
        if (coloring == null) return;
        var brushes = new Dictionary<Color, Brush>();
        foreach (var (tag, xs, ys) in _mosaicCells)
        {
            if (!coloring.ColorByTag.TryGetValue(tag, out var c)) continue;
            if (!brushes.TryGetValue(c, out var brush))
            {
                brush = new SolidColorBrush(c);
                brush.Freeze();
                brushes[c] = brush;
            }
            elements.Add(new PolygonElement { Xs = xs, Ys = ys, Fill = brush, Stroke = Brushes.DimGray, StrokeThickness = 0.3 });
        }
    }

    void RefreshRebarPlotElements()
    {
        var elements = new List<PlotElement>();
        // Соседние части плиты — самым нижним слоем, затем мозаика и опоры, контур и зоны армирования поверх.
        AddSupportUnderlay(elements, neighbors: true);
        AddMosaicElements(elements);
        AddSupportUnderlay(elements, neighbors: false);
        if (Hull != null && Hull.X.Count >= 3)
            elements.Add(new PolygonElement { Xs = [.. Hull.X], Ys = [.. Hull.Y], Fill = null, Stroke = Brushes.Gray, StrokeDashArray = [4, 2] });
        foreach (var hole in Holes)
            if (hole.X.Count >= 3)
                elements.Add(new PolygonElement { Xs = [.. hole.X], Ys = [.. hole.Y], Fill = null, Stroke = Brushes.Gray, StrokeDashArray = [4, 2] });

        if (ShowBackgroundRebarGlyphs && Hull != null && Hull.X.Count >= 3)
        {
            double uMin = Hull.X.Min(), uMax = Hull.X.Max();
            double vMin = Hull.Y.Min(), vMax = Hull.Y.Max();
            var bboxPoly = new List<(double U, double V)>
            {
                (uMin, vMin), (uMax, vMin), (uMax, vMax), (uMin, vMax)
            };
            foreach (var lvm in ActiveFaceSectionRebarLayers)
            {
                var glyphs = RebarGlyphBuilder.Build(bboxPoly, lvm.Model, lvm.RebarMaterial);
                // Подпись фона — в угол bbox (со сдвигом внутрь), а не в центр,
                // чтобы не перекрываться с подписями зон.
                for (int i = 0; i < glyphs.Count; i++)
                    if (glyphs[i] is TextElement t)
                        glyphs[i] = t with { X = uMin + (uMax - uMin) * 0.03, Y = vMax - (vMax - vMin) * 0.03 };
                elements.AddRange(glyphs);
            }
        }

        foreach (var zvm in ActiveFaceRebarZones)
        {
            var poly = zvm.Model.Polygon;
            if (poly.Count < 3) continue;
            bool selected = zvm == SelectedRebarZone;
            var fill = zvm.Model.Face == RebarFace.PlusN
                ? new SolidColorBrush(Color.FromArgb(70, 255, 140, 0))
                : new SolidColorBrush(Color.FromArgb(70, 0, 120, 255));
            elements.Add(new PolygonElement
            {
                Xs = [.. poly.Select(p => p.U)],
                Ys = [.. poly.Select(p => p.V)],
                Fill = fill,
                Stroke = selected ? Brushes.Red : Brushes.DimGray,
                StrokeThickness = selected ? 2 : 1
            });

            if (ShowZoneRebarGlyphs)
            {
                var zonePoly = poly.Select(p => (p.U, p.V)).ToList();
                elements.AddRange(RebarGlyphBuilder.Build(zonePoly, zvm.Model.Layout, zvm.Layout.RebarMaterial));
            }
        }
        AddDrawingElements(elements);
        RebarPlotElements = elements;
    }

    void RefreshGeoProps()
    {
        if (Hull == null || Hull.X.Count < 3)
        {
            GeoArea = GeoCentroidX = GeoCentroidY = GeoIx = GeoIy = GeoIxy = 0;
            return;
        }

        // Contour, загруженный из БД (GetPlanarRegions), несёт только X/Y — Points пуст, а
        // GeoProps(Contour) требует Points (внутренний PointsToXYs()). Синхронизируем перед
        // вычислением — тот же приём, что уже используется в PlanarRegion.BuildClosedContour.
        EnsurePoints(Hull);
        foreach (var hole in Holes) EnsurePoints(hole);

        var net = new GeoProps(Hull);
        foreach (var hole in Holes)
            net -= new GeoProps(hole);

        // ВАЖНО: net.Centroid — NaN при e=0 (баг GeoProps: EA=0 у обоих операндов → 0/0).
        // Центроид считаем вручную из Sx/Sy/A.
        GeoArea = net.A;
        GeoCentroidX = net.A > 1e-12 ? net.Sy / net.A : 0;
        GeoCentroidY = net.A > 1e-12 ? net.Sx / net.A : 0;
        GeoIx = net.Ix;
        GeoIy = net.Iy;
        GeoIxy = net.Ixy;
    }

    static void EnsurePoints(Contour contour)
    {
        if (contour.Points.Count != contour.X.Count)
            contour.Points = contour.XYsToPoints();
    }

    void Save()
    {
        if (TrySave(out var member))
            SaveCompleted?.Invoke(member!);
    }

    /// <summary>Сохраняет диалог без обязательного вызова SaveCompleted (которое закрывает окно) —
    /// нужно отдельно от Save() для обработчика Window.Closing, где закрытие уже идёт своим
    /// чередом и повторный Close() не требуется.</summary>
    public bool TrySave(out FemMember? member)
    {
        member = null;
        if (Hull == null)
        {
            Diagnostics = [new FemValidationDiagnostic("planar_region_hull_missing", "Не выбран внешний контур.")];
            return false;
        }

        var (region, diagnostics) = PlanarRegionCreation.TryCreate(Hull, Holes, _frame, Tag);
        Diagnostics = diagnostics;
        if (region == null) return false;

        // Сетка элемента импортирована из ЛИРЫ: контур и имя (по нему КЭ сетки ссылаются на элемент)
        // менять нельзя — только армирование, сечение и тип.
        if (_existingMember is { IsMeshLocked: true } && _existingRegion != null)
        {
            region.BoundarySegments = _existingRegion.BoundarySegments;
            region.ConstraintObjects = _existingRegion.ConstraintObjects;
            region.RecalcFingerprint();
            if (region.GeometryFingerprint != _existingRegion.GeometryFingerprint || Tag != _existingMember.ElemTag)
            {
                Diagnostics = [new FemValidationDiagnostic("planar_member_mesh_locked", Loc.S("FemMemberMeshLockedGeometry"))];
                return false;
            }
        }
        else if (_existingRegion != null)
            KeepRegionObjects(region, _existingRegion);

        region.RebarZones = [.. RebarZones.Select(vm => vm.Model)];
        region.RebarSectionGridStep = RebarSectionGridStep;
        region.YieldLines = YieldLinesModel();
        region.MeshMaxElementSizeM = _existingRegion?.MeshMaxElementSizeM ?? region.MeshMaxElementSizeM;   // запасной размер (нет своего и общего шага)

        if (_existingRegion != null)
        {
            region.Id = _existingRegion.Id;
            _app.db.UpdatePlanarRegion(region, _schema.Id);
        }
        else
        {
            _app.db.AddPlanarRegion(region, _schema.Id);
        }

        if (PlateSection != null)
        {
            if (_plateSectionOwned)
            {
                PlateSection.Tag = Tag;
                if (PlateSection.Num == 0)
                    PlateSection.Num = _app.PlateSections.Count > 0 ? _app.PlateSections.Max(p => p.Num) + 1 : 1;
                PlateSection.GeneratedForRegionId = region.Id;
            }
            _app.db.SavePlateSection(PlateSection);

            if (_plateSectionOwned)
                GenerateRebarSectionCombinations(region, Hull);
        }

        var builtMember = _existingMember ?? new FemMember { SchemaId = _schema.Id, ElemType = "shell", NodeIdsJson = "[]" };
        builtMember.ElemTag = Tag;
        builtMember.PlanarRegionId = region.Id;
        builtMember.Kind = Kind;
        builtMember.KindSource = KindSource;
        builtMember.PlateSectionId = PlateSection?.Id;
        builtMember.TargetMeshLengthM = MeshMaxElementSizeM;
        _app.db.SaveFemMember(builtMember);

        RebarLayoutDirty = false;
        YieldLinesDirty = false;
        member = builtMember;
        return true;
    }

    /// <summary>Область пересоздаётся из контура окна — внутренние объекты прежней области (линии стен мастера с
    /// линейными связями, точки колонн, кривые импорта) переносятся: при той же геометрии — вместе с сегментами
    /// границы (отпечаток не меняется, сетка не устаревает), после правки контура — только ручные (не выведенные).</summary>
    static void KeepRegionObjects(PlanarRegion region, PlanarRegion existing)
    {
        var fresh = region.BoundarySegments;
        region.BoundarySegments = existing.BoundarySegments;
        region.ConstraintObjects = existing.ConstraintObjects;
        region.RecalcFingerprint();
        if (region.GeometryFingerprint == PlanarGeometryFingerprint.Compute(existing.Contours, existing.Frame,
                existing.BoundarySegments, existing.ConstraintObjects)) return;

        region.BoundarySegments = fresh;
        region.ConstraintObjects = [.. existing.ConstraintObjects.Where(o => !o.IsDerived)];
        region.RecalcFingerprint();
    }

    /// <summary>Генерирует/обновляет секции для всех уникальных комбинаций слоёв, кроме фоновой
    /// (та уже сохранена выше как PlateSection среза 3). Matching — по fingerprint только среди
    /// PlateSection этого же региона (GeneratedForRegionId == region.Id), без кросс-региональной
    /// дедупликации. Секции, чья комбинация больше не встречается в текущей сетке, не удаляются —
    /// остаются в дереве как есть.</summary>
    void GenerateRebarSectionCombinations(PlanarRegion region, Contour hull)
    {
        var combos = PlateRebarFieldGridResolver.Resolve(BuildRebarField(), hull, Holes, RebarSectionGridStep);

        string backgroundFingerprint = PlateRebarLayoutFingerprint.Compute(PlateSection!.RebarLayers);
        var others = combos
            .Where(c => c.Fingerprint != backgroundFingerprint)
            .OrderBy(c => c.Fingerprint, StringComparer.Ordinal)
            .ToList();

        var existingForRegion = _app.PlateSections
            .Where(ps => ps.GeneratedForRegionId == region.Id && ps.Id != PlateSection.Id)
            .ToDictionary(ps => PlateRebarLayoutFingerprint.Compute(ps.RebarLayers));

        for (int i = 0; i < others.Count; i++)
        {
            var combo = others[i];
            string tag = $"{Tag} — комбинация {i + 1}";

            if (existingForRegion.TryGetValue(combo.Fingerprint, out var existing))
            {
                existing.RebarLayers = [.. combo.Layers];
                existing.Tag = tag;
                _app.db.SavePlateSection(existing);
            }
            else
            {
                var generated = PlateSection.CloneForCalc();
                generated.Id = 0;
                generated.Tag = tag;
                generated.Num = _app.PlateSections.Count > 0 ? _app.PlateSections.Max(p => p.Num) + 1 : 1;
                generated.RebarLayers = [.. combo.Layers];
                generated.GeneratedForRegionId = region.Id;
                _app.db.SavePlateSection(generated);
            }
        }
    }

    /// <summary>«Удалить»: в базу не пишет — удаляет тот, кто открыл окно (редактор схемы — командой сессии с
    /// отменой, дерево и таблица «Пластины» — службой <c>FemSchemaAuthoring.DeletePlanarMember</c>), с вопросом.</summary>
    void Delete()
    {
        if (_existingMember == null) return;
        RebarLayoutDirty = false;
        DeleteCompleted?.Invoke(_existingMember);
    }

    /// <summary>Состояние-автомат тумблера сетки тулбара (см. PlanarRegionMemberDialog):
    /// повторный клик во время построения — отмена; включение при отсутствующей/нерасчётной
    /// сетке — построение; включение при расчётной сетке — проверка актуальности и, если
    /// устарела, пересборка; выключение — только скрывает оверлей.</summary>
    public async Task ToggleMeshAsync()
    {
        if (!CanBuildMesh) return;
        if (_app.IsBusy) { _app.CancelBusy(); return; }
        // Новый размер КЭ сразу записывается в область: иначе сетка диалога и «Построить сетку схемы» (берёт размер
        // из БД) расходятся по отпечатку и перестраивают друг друга. При изменённом размере — перестроение, не скрытие.
        bool sizeChanged = PersistMeshSize();
        if (ShowMesh && !sizeChanged) { ShowMesh = false; return; }

        var snapshot = _app.db.GetLatestPlanarMeshSnapshot(_existingRegion!.Id);
        bool needsBuild = snapshot == null || !snapshot.IsCalculable;
        if (!needsBuild) needsBuild = await IsStaleAsync(snapshot!);
        if (needsBuild)
        {
            snapshot = await BuildMeshAsync();
            if (snapshot == null || !snapshot.IsCalculable) return;
        }

        _meshSnapshot = snapshot;
        ShowMesh = true;
    }

    /// <summary>Показывает последнюю расчётную сетку области при открытии диалога (построенную здесь или командой
    /// «Построить сетку схемы»), без проверки актуальности — её делает кнопка сетки.</summary>
    public void ShowSavedMesh()
    {
        if (!CanBuildMesh) return;
        if (_app.db.GetLatestPlanarMeshSnapshot(_existingRegion!.Id) is not { IsCalculable: true } snapshot) return;
        _meshSnapshot = snapshot;
        ShowMesh = true;
    }

    /// <summary>Записывает изменённый свой размер КЭ в КонЭ пластины (только его, без прочих несохранённых правок).
    /// Возвращает, был ли размер изменён.</summary>
    bool PersistMeshSize()
    {
        if (!MeshSizeDirty) return false;
        _existingMember!.TargetMeshLengthM = MeshMaxElementSizeM;
        _app.db.SaveFemMember(_existingMember);
        _app.LogService.Info(string.Format(Loc.S("PlanarRegionMeshSizeSaved"), Tag,
            EffectiveMeshSizeM.ToString("0.###", CultureInfo.CurrentCulture)));
        OnPropertyChanged(nameof(MeshSizeDirty));
        return true;
    }

    async Task<bool> IsStaleAsync(PlanarMeshSnapshot snapshot)
    {
        try
        {
            var derivation = BuildRegionConstraints();
            if (derivation.Diagnostics.Any(diagnostic => diagnostic.IsError)) return true;
            var executable = new GmshExecutableResolver().Resolve(_app.GmshSettings.ExecutablePath);
            var version = await GmshProcessRunner.ReadVersionAsync(executable.Path, TimeSpan.FromSeconds(10), CancellationToken.None);
            var settings = new PlanarMeshSettings(EffectiveMeshSizeM, _app.GmshSettings.Algorithm, _app.GmshSettings.ElementMode);
            var provenance = new PlanarMeshProvenance(version, GmshPlanarMesher.GeneratorVersion);
            var fingerprint = PlanarMeshFingerprint.Compute(_existingRegion!, settings, provenance, derivation.SourceFingerprint);
            bool actual = fingerprint == snapshot.InputFingerprint;
            _app.LogService.Info(string.Format(Loc.S(actual ? "PlanarRegionMeshActual" : "PlanarRegionMeshStale"), Tag));
            return !actual;
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidDataException or TimeoutException or OperationCanceledException)
        {
            _app.LogService.Warning(string.Format(Loc.S("PlanarRegionMeshCheckFailed"), ex.Message));
            return false;
        }
    }

    /// <summary>Ограничения сетки области — тот же вход, что у «Построить сетку схемы» (<see cref="FemSchemaMeshService"/>):
    /// иначе отпечатки снимка диалога и схемы расходились бы и сетка перестраивалась бы по кругу.</summary>
    FemPlanarRegionConstraints BuildRegionConstraints() =>
        new FemSchemaMeshService(_app.db, _app.GmshSettings).RegionConstraints(_schema.Id, _existingRegion!);

    async Task<PlanarMeshSnapshot?> BuildMeshAsync()
    {
        var gmshSettings = _app.GmshSettings;
        var options = new GmshPlanarMesherOptions
        {
            ExecutablePath = gmshSettings.ExecutablePath,
            ArtifactRoot = gmshSettings.ResolveArtifactsPath(),
            Timeout = TimeSpan.FromSeconds(gmshSettings.TimeoutSeconds)
        };
        var meshSettings = new PlanarMeshSettings(EffectiveMeshSizeM, gmshSettings.Algorithm, gmshSettings.ElementMode);
        var mesher = new GmshPlanarMesher(options);
        var constraints = BuildRegionConstraints();
        var derived = constraints.Derived;
        _app.LogService.Info(string.Format(
            Loc.S("PlanarRegionConstraintsDerived"),
            Tag,
            derived.SourceNodeCount,
            derived.PointLocusCount,
            derived.CurveLocusCount,
            derived.SourceMemberCount));
        var request = new PlanarMeshingRequest(
            _existingRegion!,
            meshSettings,
            constraints.Constraints,
            constraints.SourceFingerprint,
            constraints.Diagnostics);

        var cts = _app.BeginBusyWithCancellation(string.Format(Loc.S("PlanarRegionMeshBuilding"), Tag), indeterminate: true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var snapshot = await mesher.BuildAsync(request, cts.Token);
            sw.Stop();
            _app.db.SavePlanarMeshSnapshot(snapshot);

            foreach (var diag in snapshot.Diagnostics)
                if (diag.IsError) _app.LogService.Error(diag.Message); else _app.LogService.Warning(diag.Message);

            if (snapshot.IsCalculable)
            {
                int t3 = snapshot.Elements.Count(e => e.Kind == PlanarMeshElementKind.Triangle3);
                int q4 = snapshot.Elements.Count(e => e.Kind == PlanarMeshElementKind.Quadrangle4);
                _app.LogService.Info(string.Format(Loc.S("PlanarRegionMeshBuilt"), snapshot.Nodes.Count, t3, q4, sw.Elapsed.TotalSeconds));
                _app.LogService.Info(Loc.S("PlanarRegionMeshToSchemaHint"));

                if (!gmshSettings.KeepArtifacts && snapshot.Provenance?.ArtifactDirectory is { } dir && Directory.Exists(dir))
                {
                    try { Directory.Delete(dir, recursive: true); }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            else
            {
                _app.LogService.Warning(string.Format(Loc.S("PlanarRegionMeshFailed"), Tag));
            }

            if (snapshot.Provenance?.ArtifactDirectory is { } artifactDir)
                _app.LogService.Info($"{Loc.S("FemResultArtifacts")} {artifactDir}");

            _app.EndBusy(string.Format(Loc.S("PlanarRegionMeshDone"), Tag));
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            _app.LogService.Info(Loc.S("PlanarRegionMeshCancelled"));
            _app.EndBusy(Loc.S("PlanarRegionMeshCancelled"));
            return null;
        }
        catch (Exception ex)
        {
            // Catch-all по образцу AppViewModel.RunFemAnalysis: без него необработанное
            // исключение (например, сбой SavePlanarMeshSnapshot) оставит _app.IsBusy залипшим
            // навсегда и уронит async void обработчик клика в PlanarRegionMemberDialog.
            _app.LogService.Error(ex.Message);
            _app.EndBusy();
            return null;
        }
    }
}
