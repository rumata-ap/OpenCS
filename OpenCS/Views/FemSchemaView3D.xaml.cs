using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CScore.Fem;
using CScore.Fem.Fragment;
using HelixToolkit.Wpf;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using OpenCS.ViewModels.FemResult;
using OpenCS.Views.Helpers;

namespace OpenCS.Views;

public partial class FemSchemaView3D : UserControl
{
    /// <summary>Редактор схемы: источник команд и режимов единого тулбара 3D-вида.</summary>
    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
        nameof(Editor), typeof(FemSchemaEditorVM), typeof(FemSchemaView3D));

    public FemSchemaEditorVM? Editor
    {
        get => (FemSchemaEditorVM?)GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    Fem3DVM? VM => DataContext as Fem3DVM;

    Fem3DVM?        _activeVm;
    PointsVisual3D? _nodesVisual;
    LinesVisual3D?  _shellEdgesVisual;
    LinesVisual3D?  _meshVisual;
    LinesVisual3D?  _meshNodeGlyphVisual;
    LinesVisual3D?  _planarMeshEdgesVisual;
    LinesVisual3D?  _planarMeshNodeGlyphVisual;

    readonly Dictionary<Visual3D, (bool IsNode, string Tag)> _pickTargets = new();
    readonly Dictionary<Visual3D, string> _planarRegionPickTargets = new();
    readonly Dictionary<Visual3D, (bool IsNodeLoad, string Tag)> _loadPickTargets = new();
    readonly Dictionary<Visual3D, (string NodeTag, int Dof)> _kinematicPickTargets = new();
    PointsVisual3D? _editNodesVisual;
    string? _contextMenuTargetTag;
    (bool IsNodeLoad, string Tag)? _contextMenuLoadTarget;
    (string NodeTag, int Dof)? _contextMenuKinematicTarget;

    bool _createNodeMode;
    bool _createBarMode, _createPlateMode, _createWallMode, _createSpatialPlateMode;
    string? _pendingBarFirstNode;
    readonly List<string> _pendingFrameNodes = [];
    ModelVisual3D? _groundPlaneVisual;
    LinesVisual3D? _rubberBandVisual;

    public event Action<Point3D>? NodeCreateRequested;
    public event Action<string, string>? BarCreateRequested;
    public event Action<string>? PlateFrameRequested;
    public event Action<string, string>? WallFrameRequested;
    public event Action<string, string, string>? SpatialPlateFrameRequested;
    public event Action<string>? PlanarRegionEditRequested;
    public event Action<string>? PlanarRegionDeleteRequested;

    int RequiredFrameNodeCount =>
        _createPlateMode ? 1 : _createWallMode ? 2 : _createSpatialPlateMode ? 3 : 0;

    public void SetCreatePlateMode(bool value) { _createPlateMode = value; _pendingFrameNodes.Clear(); UpdateGroundPlane(); }
    public void SetCreateWallMode(bool value) { _createWallMode = value; _pendingFrameNodes.Clear(); UpdateGroundPlane(); }
    public void SetCreateSpatialPlateMode(bool value) { _createSpatialPlateMode = value; _pendingFrameNodes.Clear(); UpdateGroundPlane(); }

    /// <summary>Плоскость клика/наведения нужна и для создания узла, и для резиновой линии стержня.</summary>
    bool NeedsGroundPlane => _createNodeMode || (_createBarMode && _pendingBarFirstNode != null)
        || _createPlateMode || _createWallMode || _createSpatialPlateMode;

    public void SetCreateNodeMode(bool value)
    {
        _createNodeMode = value;
        _pendingBarFirstNode = null;
        UpdateGroundPlane();
        ClearRubberBand();
        createNodePanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetCreateBarMode(bool value)
    {
        _createBarMode = value;
        _pendingBarFirstNode = null;
        UpdateGroundPlane();
        ClearRubberBand();
        BuildEditProxies();
        createBarPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateGroundPlane()
    {
        if (NeedsGroundPlane && _groundPlaneVisual == null)
        {
            const double half = 200;
            var mesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection(
                [
                    new Point3D(-half, -half, 0), new Point3D(half, -half, 0),
                    new Point3D(half, half, 0),   new Point3D(-half, half, 0)
                ]),
                TriangleIndices = new Int32Collection([0, 1, 2, 0, 2, 3])
            };
            var mat = new DiffuseMaterial(new SolidColorBrush(Colors.Transparent));
            _groundPlaneVisual = new ModelVisual3D { Content = new GeometryModel3D(mesh, mat) { BackMaterial = mat } };
            viewport.Children.Add(_groundPlaneVisual);
        }
        else if (NeedsGroundPlane && _groundPlaneVisual != null && !viewport.Children.Contains(_groundPlaneVisual))
        {
            // BuildVisuals() успел очистить Children (например, после LoadFromSession) — вернуть плоскость.
            viewport.Children.Add(_groundPlaneVisual);
        }
        else if (!NeedsGroundPlane && _groundPlaneVisual != null)
        {
            viewport.Children.Remove(_groundPlaneVisual);
            _groundPlaneVisual = null;
        }
    }

    void ClearRubberBand()
    {
        if (_rubberBandVisual == null) return;
        viewport.Children.Remove(_rubberBandVisual);
        _rubberBandVisual = null;
    }

    /// <summary>Пересекает луч клика/наведения с плоскостью Z=0 (та же плоскость, что используется
    /// для создания узла). Возвращает false, если плоскость сейчас не показана или промах.</summary>
    bool TryHitGroundPlane(Point screenPosition, out Point3D worldPoint)
    {
        Point3D? hit = null;
        HitTestResultBehavior Callback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult meshHit && meshHit.VisualHit == _groundPlaneVisual)
            {
                var mesh = meshHit.MeshHit;
                var p1 = mesh.Positions[meshHit.VertexIndex1];
                var p2 = mesh.Positions[meshHit.VertexIndex2];
                var p3 = mesh.Positions[meshHit.VertexIndex3];
                hit = new Point3D(
                    p1.X * meshHit.VertexWeight1 + p2.X * meshHit.VertexWeight2 + p3.X * meshHit.VertexWeight3,
                    p1.Y * meshHit.VertexWeight1 + p2.Y * meshHit.VertexWeight2 + p3.Y * meshHit.VertexWeight3,
                    p1.Z * meshHit.VertexWeight1 + p2.Z * meshHit.VertexWeight2 + p3.Z * meshHit.VertexWeight3);
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(screenPosition));
        worldPoint = hit ?? default;
        return hit.HasValue;
    }

    public FemSchemaView3D()
    {
        InitializeComponent();
        Loaded             += OnLoaded;
        Unloaded           += (_, _) => { WatchGrids(null); WatchPunchingJoints(null); StopLimitTimer(); };
        DataContextChanged += OnDataContextChanged;
        viewport.PreviewMouseLeftButtonDown += StartNodeBox;
        viewport.PreviewMouseMove += MoveNodeBox;
        viewport.PreviewMouseLeftButtonUp += FinishNodeBox;
        viewport.LostMouseCapture += (_, _) => CancelNodeBox();
        viewport.MouseLeftButtonDown += Viewport_MouseLeftButtonDown;
        viewport.MouseMove           += Viewport_MouseMove;
        viewport.MouseLeave          += Viewport_MouseLeave;
        PreviewMouseRightButtonDown += FemSchemaView3D_PreviewMouseRightButtonDown;
        viewport.KeyDown              += Viewport_KeyDown;
        PreviewTextInput             += TransformPreviewTextInput;
        viewport.Focusable = true;
        // Подписи эпюр переставляются по экрану — при движении камеры и смене размера вида.
        viewport.CameraChanged += (_, _) => ScheduleValueLabels();
        viewport.SizeChanged += (_, _) => ScheduleValueLabels();
        InitCamera();
        UpdateResultPickButtons();
    }

    // ── Камера: проекция и угол обзора общие для всех 3D-видов сеанса ───────────────────────

    static bool s_orthographic = true;   // по умолчанию — ортогональная проекция
    static double s_fieldOfView = 45;

    void InitCamera()
    {
        viewport.Orthographic = s_orthographic;
        orthographicCheck.IsChecked = s_orthographic;
        showGridCheck.IsChecked = s_showGrid;
        fieldOfViewSlider.Value = s_fieldOfView;
        if (viewport.Camera is PerspectiveCamera camera) camera.FieldOfView = s_fieldOfView;
        // Обработчики — после начальных значений: иначе они сработали бы ещё до настройки вида.
        orthographicCheck.Click += (_, _) =>
        {
            s_orthographic = orthographicCheck.IsChecked == true;
            viewport.Orthographic = s_orthographic;
        };
        fieldOfViewSlider.ValueChanged += (_, e) => SetFieldOfView(e.NewValue);
        fieldOfViewSlider.ToolTip = FieldOfViewTip();
    }

    /// <summary>
    /// Меняет угол обзора перспективы, сохраняя видимый размер схемы у точки, на которую смотрит
    /// камера: камера отъезжает или приближается вдоль направления взгляда (иначе при уменьшении угла
    /// схема бы «наезжала»).
    /// </summary>
    void SetFieldOfView(double degrees)
    {
        s_fieldOfView = degrees;
        fieldOfViewSlider.ToolTip = FieldOfViewTip();
        if (viewport.Camera is not PerspectiveCamera camera || camera.FieldOfView == degrees) return;
        double scale = Math.Tan(camera.FieldOfView * Math.PI / 360) / Math.Tan(degrees * Math.PI / 360);
        var target = camera.Position + camera.LookDirection;
        var look = camera.LookDirection * scale;
        camera.FieldOfView = degrees;
        camera.Position = target - look;
        camera.LookDirection = look;
    }

    string FieldOfViewTip() =>
        string.Format(CultureInfo.CurrentCulture, (string)FindResource("Fem3DFieldOfViewValue"), s_fieldOfView);

    /// <summary>Перехватывает ПКМ до контроллера камеры Helix: только попадание в редактируемый объект
    /// открывает меню, а клик по пустому месту остаётся жестом вращения модели.</summary>
    void FemSchemaView3D_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Во время «Переместить» / «Копировать» ПКМ — только вращение вида, без меню.
        if (IsTransformActive) return;
        if (_createBarMode && _pendingBarFirstNode != null)
        {
            _pendingBarFirstNode = null;
            UpdateGroundPlane();
            ClearRubberBand();
            BuildEditProxies();
            return;
        }

        ShowContextMenuAt(e);
    }

    void Viewport_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_boxStart != null || nodeBox.IsChecked == true))
        {
            CancelNodeBox();
            nodeBox.IsChecked = false;
            e.Handled = true;
            return;
        }
        if (HandleTransformKey(e)) { e.Handled = true; return; }
        if (HandleEdgePickKey(e)) { e.Handled = true; return; }
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None &&
            Editor?.Selection?.SelectedNodeTags is { Count: > 0 } selectedNodes)
        {
            NodeDeleteRequested?.Invoke(selectedNodes.ToArray());
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape) return;
        if (PickableResult?.Selection is { IsEmpty: false } resultSelection)
        {
            resultSelection.Clear();
            e.Handled = true;
            return;
        }
        if (_createBarMode && _pendingBarFirstNode != null)
        {
            _pendingBarFirstNode = null;
            UpdateGroundPlane();
            ClearRubberBand();
            BuildEditProxies();
            e.Handled = true;
        }
        else if (Editor?.Selection is { } selection &&
                 selection.SelectedNodeTags.Count + selection.SelectedElemTags.Count + selection.SelectedMeshElemTags.Count + selection.SelectedMeshNodeTags.Count > 0)
        {
            selection.Clear();
            e.Handled = true;
        }
    }

    Action? _unwatchGrids;
    readonly List<Visual3D> _gridVisuals = [];

    /// <summary>Подписка на изменения сеток — только пока вид на экране (иначе БД удерживала бы закрытые страницы).</summary>
    void WatchGrids(Fem3DVM? vm)
    {
        _unwatchGrids?.Invoke();
        _unwatchGrids = vm?.WatchGrids(UpdateGridVisuals);
    }

    void UpdateGridVisuals()
    {
        foreach (var v in _gridVisuals) viewport.Children.Remove(v);
        _gridVisuals.Clear();
        if (VM is null) return;
        _gridVisuals.AddRange(GridVisualBuilder.Build(VM.Grids));
        foreach (var v in _gridVisuals) viewport.Children.Add(v);
    }

    Action? _unwatchPunchingJoints;
    readonly List<Visual3D> _punchingVisuals = [];
    PunchingJointLayerVM? _watchedPunchingLayer;

    /// <summary>Подписка на узлы продавливания, сетки проекта и результаты — только пока вид на экране.</summary>
    void WatchPunchingJoints(Fem3DVM? vm)
    {
        _unwatchPunchingJoints?.Invoke();
        // Перерисовка — по PropertyChanged слоя: Reload уведомляет о Mode.
        _unwatchPunchingJoints = vm?.WatchPunchingJoints(static () => { });
        if (_watchedPunchingLayer is not null) _watchedPunchingLayer.PropertyChanged -= OnPunchingLayerChanged;
        _watchedPunchingLayer = vm?.PunchingJoints;
        if (_watchedPunchingLayer is not null) _watchedPunchingLayer.PropertyChanged += OnPunchingLayerChanged;
    }

    void OnPunchingLayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PunchingJointLayerVM.Mode) or nameof(PunchingJointLayerVM.ShowValues))
            UpdatePunchingJointVisuals();
    }

    /// <summary>Узлы продавливания: линии по цветам (определяющий контур — толще); подписи у опор ставит общий отбор
    /// (<see cref="UpdateValueLabels"/>) — в свободном от контуров месте с выноской.</summary>
    void UpdatePunchingJointVisuals()
    {
        foreach (var v in _punchingVisuals) viewport.Children.Remove(v);
        _punchingVisuals.Clear();
        UpdateValueLabels();
        if (VM?.PunchingJoints is not { Mode: not PunchingJointDisplayMode.Hidden } layer) return;
        var byStyle = new Dictionary<(Color Color, bool Thick), Point3DCollection>();
        foreach (var g in layer.Glyphs.Glyphs)
        {
            foreach (var line in g.Lines)
            {
                bool thick = layer.IsEmphasized(g, line)
                    || layer.Mode == PunchingJointDisplayMode.Contours && line.Kind == PunchingGlyphLineKind.Contour;
                var key = (layer.LineColor(g, line), thick);
                if (!byStyle.TryGetValue(key, out var pts)) byStyle[key] = pts = [];
                for (int i = 0; i + 1 < line.Points.Count; i++)
                {
                    pts.Add(new Point3D(line.Points[i].X, line.Points[i].Y, line.Points[i].Z));
                    pts.Add(new Point3D(line.Points[i + 1].X, line.Points[i + 1].Y, line.Points[i + 1].Z));
                }
            }
        }
        foreach (var ((color, thick), pts) in byStyle)
            _punchingVisuals.Insert(0, new LinesVisual3D { Points = pts, Color = color, Thickness = thick ? 2.5 : 1 });
        foreach (var v in _punchingVisuals) viewport.Children.Add(v);
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (VM is not { } vm) return;
        if (vm == _activeVm)
        {
            // Пока вид был скрыт, сетки могли измениться.
            vm.ReloadGrids();
            WatchGrids(vm);
            // …а также узлы продавливания и результаты их задач.
            vm.PunchingJoints.Reload();
            WatchPunchingJoints(vm);
            // Повторный показ той же VM (например, вернулись со вкладки «Узлы») — TabControl
            // удаляет и заново подключает содержимое неактивной вкладки, вызывая Loaded заново.
            // Не дёргаем БД/сессию повторно — просто перерисовываем уже посчитанное состояние.
            BuildVisuals();
            return;
        }
        await ActivateVmAsync(vm);
    }

    async void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsLoaded) return; // OnLoaded обработает при первом показе
        if (e.NewValue is Fem3DVM vm && vm != _activeVm)
            await ActivateVmAsync(vm);
    }

    async Task ActivateVmAsync(Fem3DVM vm)
    {
        if (_activeVm != null)
        {
            _activeVm.PropertyChanged -= OnVMPropertyChanged;
            _activeVm.FragmentApplied -= OnFragmentApplied;
            _activeVm.ResultSelectionChanged -= OnResultSelectionChanged;
            if (_activeVm.Selection != null) _activeVm.Selection.Changed -= OnSelectionChanged;
            _activeVm.Mosaic.PropertyChanged -= OnMosaicPropertyChanged;
        }

        _activeVm         = vm;
        WatchGrids(vm);
        WatchPunchingJoints(vm);
        _nodesVisual      = null;
        _shellEdgesVisual = null;
        _meshVisual       = null;
        _meshNodeGlyphVisual = null;
        _planarMeshEdgesVisual = null;
        _planarMeshNodeGlyphVisual = null;
        viewport.Children.Clear();

        vm.PropertyChanged += OnVMPropertyChanged;
        vm.FragmentApplied += OnFragmentApplied;
        vm.ResultSelectionChanged += OnResultSelectionChanged;
        if (vm.Selection != null) vm.Selection.Changed += OnSelectionChanged;
        vm.Mosaic.PropertyChanged += OnMosaicPropertyChanged;
        vm.ShowShellEdges = s_showGrid;
        await vm.LoadAsync();
        UpdateEditBar();
        UpdateFragmentButtons();
    }

    void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (VM is { IsLoading: false }) BuildEditProxies();
        UpdateFragmentButtons();
        UpdateEdgeSelectionVisual();
    }

    void OnVMPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((e.PropertyName == nameof(Fem3DVM.IsLoading) && VM is { IsLoading: false }) ||
            e.PropertyName == nameof(Fem3DVM.MeshLinePoints) ||
            e.PropertyName == nameof(Fem3DVM.MeshNodePoints) ||
            e.PropertyName == nameof(Fem3DVM.DiagramGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.MemberLoadGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ElementLoadGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.BoundaryGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.LineSupportGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.NodeSpringGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowSpringGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowHingeGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowRigidBodyGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.FragmentCutGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowFragmentCutGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowSectionGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowDirectionGlyphs) ||
            e.PropertyName == nameof(Fem3DVM.ShowLoadValues))
            BuildVisuals();
        else if (e.PropertyName == nameof(Fem3DVM.MosaicShellMeshes) && VM is { IsLoading: false })
            ReplaceMosaicVisuals();
        else if (e.PropertyName is nameof(Fem3DVM.LimitResult) or nameof(Fem3DVM.FrameLimitResult))
            UpdateLimitVisuals();
        else if (e.PropertyName == nameof(Fem3DVM.ShowValueLabels))
            UpdateValueLabels();
        else if (e.PropertyName == nameof(Fem3DVM.IsResultShown))
        {
            UpdateEditBar();
            UpdateFragmentButtons();
        }
    }

    // ── Строка редактирования: сворачивается кнопкой и сама при показе результата расчёта ────

    /// <summary>Выбор пользователя в этом сеансе (true — свёрнута); null — по показу результата расчёта.</summary>
    static bool? s_editBarCollapsed;

    void CollapseEditBar_Click(object sender, RoutedEventArgs e) { s_editBarCollapsed = true; UpdateEditBar(); }

    void ExpandEditBar_Click(object sender, RoutedEventArgs e) { s_editBarCollapsed = false; UpdateEditBar(); }

    // ── Строка мозаик: сворачивается кнопкой и сама при просмотре схемы (нет результата и мозаики) ──

    /// <summary>Выбор пользователя в этом сеансе (true — свёрнута); null — по показу результата и мозаики.</summary>
    static bool? s_mosaicBarCollapsed;

    void CollapseMosaicBar_Click(object sender, RoutedEventArgs e) { s_mosaicBarCollapsed = true; UpdateEditBar(); }

    void ExpandMosaicBar_Click(object sender, RoutedEventArgs e) { s_mosaicBarCollapsed = false; UpdateEditBar(); }

    /// <summary>
    /// Мозаику выключили («Нет») при видимой строке мозаик — строка остаётся, пока открыт этот вид: выбор делали в ней, и
    /// исчезновение строки из-под мыши выглядит как сбой (вернуть её можно было только кнопкой или «Показать на схеме»).
    /// </summary>
    bool _keepMosaicBar;

    void OnMosaicPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlateRebarMosaicVM.IsActive)) return;
        if (VM?.Mosaic.IsActive != true && mosaicBar.Visibility == Visibility.Visible) _keepMosaicBar = true;
        UpdateEditBar();
    }

    /// <summary>Видимость строк редактирования и мозаик (кнопка развернуть строку редактирования — в строке мозаик,
    /// поэтому при свёрнутой строке редактирования строка мозаик видна всегда).</summary>
    void UpdateEditBar()
    {
        bool collapsed = s_editBarCollapsed ?? VM?.IsResultShown == true;
        bool mosaicCollapsed = !collapsed
            && (s_mosaicBarCollapsed ?? (VM?.IsResultShown != true && VM?.Mosaic.IsActive != true && !_keepMosaicBar));
        mosaicBar.Visibility = mosaicCollapsed ? Visibility.Collapsed : Visibility.Visible;
        expandMosaicBarButton.Visibility = mosaicCollapsed ? Visibility.Visible : Visibility.Collapsed;
        collapseMosaicBarButton.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        editToolBar.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        expandEditBarButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        // Кнопок режимов создания не видно — режимы не должны оставаться включёнными.
        if (collapsed && Editor is { } editor)
        {
            editor.CreateNodeMode = false;
            editor.CreateBarMode = false;
            editor.CreatePlateMode = false;
            editor.CreateWallMode = false;
            editor.CreateSpatialPlateMode = false;
        }
    }

    // ── Слой результата расчёта ───────────────────────────────────────────────────────────────

    readonly List<Visual3D> _planarVisuals = [];
    LinesVisual3D? _resultOriginalVisual;

    /// <summary>При показе результата: заливки плоских элементов схемы скрыты (результат рисуется по сетке),
    /// исходная сетка — светлыми линиями под деформированной.</summary>
    void UpdateResultOverlay()
    {
        if (VM is not { } vm) return;
        // Мозаика C1/пружин родной схемы — тоже по сетке: заливка областей закрыла бы её.
        bool hidePlanar = vm.IsResultShown || vm.IsMeshMosaicShown;
        foreach (var v in _planarVisuals)
        {
            bool attached = viewport.Children.Contains(v);
            if (hidePlanar && attached) viewport.Children.Remove(v);
            else if (!hidePlanar && !attached) viewport.Children.Add(v);
        }
        // Один объект на показ результата, меняются только точки: экранные линии Helix строят геометрию на кадре
        // отрисовки, и пересозданный объект при неподвижной камере мог остаться пустым (исходная схема не возвращалась).
        if (vm.IsResultShown)
        {
            _resultOriginalVisual ??= new LinesVisual3D { Color = Colors.Gray, Thickness = 1 };
            if (!viewport.Children.Contains(_resultOriginalVisual)) viewport.Children.Add(_resultOriginalVisual);
            _resultOriginalVisual.Points = vm.ResultOriginalLines is { Count: > 0 } lines ? lines : new Point3DCollection();
        }
        else if (_resultOriginalVisual != null)
        {
            viewport.Children.Remove(_resultOriginalVisual);
            _resultOriginalVisual = null;
        }
        // «Сетка» при показе результата — рёбра КЭ результата (на деформированной геометрии, если она показана),
        // а не элементов схемы.
        if (_resultGridVisual != null) viewport.Children.Remove(_resultGridVisual);
        _resultGridVisual = vm.IsResultShown && vm.ResultMeshLines is { Count: > 0 } grid
            ? new LinesVisual3D { Points = grid, Color = Colors.DimGray, Thickness = 0.5 }
            : null;
        if (_resultGridVisual != null) viewport.Children.Add(_resultGridVisual);
        if (_resultCrackVisual != null) viewport.Children.Remove(_resultCrackVisual);
        _resultCrackVisual = vm.IsResultShown && vm.ResultCrackLines is { Count: > 0 } cracks
            ? new LinesVisual3D { Points = cracks, Color = Colors.Black, Thickness = 1.5, DepthOffset = 1e-4 }
            : null;
        if (_resultCrackVisual != null) viewport.Children.Add(_resultCrackVisual);
        if (_resultReactionVisual != null) viewport.Children.Remove(_resultReactionVisual);
        _resultReactionVisual = vm.IsResultShown && vm.ResultReactionLines is { Count: > 0 } arrows
            ? new LinesVisual3D { Points = arrows, Color = Fem3DVM.ReactionColor, Thickness = 2, DepthOffset = 1e-4 }
            : null;
        if (_resultReactionVisual != null) viewport.Children.Add(_resultReactionVisual);
        UpdateValueLabels();
        UpdateResultSelectionVisuals();
    }

    // ── Выбор в показанном результате: «КонЭ / КЭ», подсветка, карточка значений, меню ──────────

    /// <summary>Режим выбора в результате (на сеанс): по умолчанию — конструктивные элементы целиком.</summary>
    static FemResultPickMode s_resultPickMode = FemResultPickMode.Members;

    readonly List<Visual3D> _resultSelectionVisuals = [];

    /// <summary>Щелчки идут в результат: он показан и не включён режим создания элементов схемы.</summary>
    FemResultLayer? PickableResult =>
        VM is { IsResultShown: true } vm && !_createNodeMode && !_createBarMode && !_createPlateMode && !_createWallMode
            && !_createSpatialPlateMode ? vm.Mosaic.ActiveResult : null;

    void OnResultSelectionChanged()
    {
        UpdateResultSelectionVisuals();
        UpdateFragmentButtons();
    }

    void UpdateResultPickButtons()
    {
        resultPickMembers.IsChecked = s_resultPickMode == FemResultPickMode.Members;
        resultPickElements.IsChecked = s_resultPickMode == FemResultPickMode.Elements;
    }

    void ResultPickMode_Click(object sender, RoutedEventArgs e)
    {
        s_resultPickMode = ReferenceEquals(sender, resultPickElements) ? FemResultPickMode.Elements : FemResultPickMode.Members;
        UpdateResultPickButtons();
    }

    void ResultCardClose_Click(object sender, RoutedEventArgs e) => VM?.ResultSelection?.Clear();

    /// <summary>Подсветка выбранного в результате: КЭ — как выбор КЭ сетки, узел — оранжевой точкой.</summary>
    void UpdateResultSelectionVisuals()
    {
        foreach (var v in _resultSelectionVisuals) viewport.Children.Remove(v);
        _resultSelectionVisuals.Clear();
        if (VM is not { } vm || vm.ResultSelection is not { IsEmpty: false } selection) return;
        if (selection.Node is int node && vm.ResultNodePosition(node) is { } p)
            _resultSelectionVisuals.Add(new PointsVisual3D { Points = [p], Color = Colors.OrangeRed, Size = 9 });
        if (selection.Elements.Count > 0)
        {
            var (bars, shells, outlines) = vm.ResultSelectionGeometry(selection.Elements, MeshSelectionOffset);
            if (shells != null)
            {
                var material = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(110, 255, 69, 0)));
                _resultSelectionVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(shells, material) { BackMaterial = material } });
            }
            if (outlines.Count > 0)
                _resultSelectionVisuals.Add(new LinesVisual3D { Points = outlines, Color = Colors.OrangeRed, Thickness = 2.5 });
            if (bars.Count > 0)
                _resultSelectionVisuals.Add(new LinesVisual3D { Points = bars, Color = Colors.OrangeRed, Thickness = 5 });
        }
        foreach (var v in _resultSelectionVisuals) viewport.Children.Add(v);
    }

    /// <summary>
    /// Что под курсором в результате: узел рядом с курсором (в режиме КЭ — любой, при показанных реакциях — опорный в любом
    /// режиме), стержень рядом, пластина под лучом.
    /// </summary>
    (string? Element, int? Node) ResultTargetAt(Fem3DVM vm, Point position)
    {
        var nodes = s_resultPickMode == FemResultPickMode.Elements ? vm.ResultPickNodes : vm.ResultReactionPickNodes;
        if (nodes.Count > 0 && NodeNear(nodes, position) is int node)
            return (null, node);
        if (SegmentTagNear(vm.MosaicBarSegments, position) is { } bar) return (bar, null);
        string? shell = null;
        HitTestResultBehavior Callback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult hit && vm.ShellTagAt(hit.MeshHit, hit.VertexIndex1) is { } found)
            {
                shell = found;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(position));
        return (shell, null);
    }

    /// <summary>Узел, ближайший к курсору на экране (не дальше нескольких пикселей); null — рядом нет.</summary>
    int? NodeNear(IReadOnlyList<(int Node, Point3D Position)> nodes, Point cursor)
    {
        const double tolerance = 6;
        var transform = Viewport3DHelper.GetTotalTransform(viewport.Viewport);
        int? best = null;
        double bestDistance = tolerance;
        foreach (var (node, p) in nodes)
        {
            var q = transform.Transform(new Point4D(p.X, p.Y, p.Z, 1));
            if (q.W <= 1e-9) continue;   // точка за камерой
            double distance = (cursor - new Point(q.X / q.W, q.Y / q.W)).Length;
            if (distance <= bestDistance) { bestDistance = distance; best = node; }
        }
        return best;
    }

    /// <summary>ЛКМ при показанном результате: выбор КЭ (в режиме КонЭ — его КонЭ) или узла; Ctrl — добавить или убрать;
    /// пустое место — снять выбор.</summary>
    void PickResult(Fem3DVM vm, FemResultLayer layer, Point position)
    {
        bool additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var (element, node) = ResultTargetAt(vm, position);
        if (node is int n) layer.Selection.PickNode(n);
        else if (element != null) layer.Selection.PickElement(element, s_resultPickMode, additive);
        else if (!additive) layer.Selection.Clear();
    }

    /// <summary>ПКМ по КЭ или узлу результата: невыбранный сначала выбирается; пункты прежнего окна OpenSees, фрагмент,
    /// снять выделение. По пустому месту — жест вращения.</summary>
    bool ShowResultContextMenu(Fem3DVM vm, FemResultLayer layer, MouseButtonEventArgs e)
    {
        var (element, node) = ResultTargetAt(vm, e.GetPosition(viewport));
        var selection = layer.Selection;
        if (node is int n) { if (selection.Node != n) selection.PickNode(n); }
        else if (element != null) { if (!selection.Contains(element)) selection.PickElement(element, s_resultPickMode, additive: false); }
        else return false;

        var menu = new ContextMenu { PlacementTarget = viewport };
        if (layer.Card is { } card)
            menu.Items.Add(new MenuItem { Header = card.Title, IsEnabled = false, FontWeight = FontWeights.SemiBold });
        var app = Application.Current?.MainWindow?.DataContext as AppViewModel;
        if (layer.OpenSees is { } openSees && app != null)
        {
            void Add(string key, string header, Action action, bool enabled = true)
            {
                var item = CommandIcons.Apply(new MenuItem { Header = header, IsEnabled = enabled }, key);
                item.Click += (_, _) => { app.EnsureFemResultVmEvents(openSees); action(); };
                menu.Items.Add(item);
            }
            if (node is int nodeTag)
                Add("FemResultNodeValues", Loc.S("FemResultNodeValues"),
                    () => openSees.RequestShowNodeValues(nodeTag.ToString(CultureInfo.InvariantCulture)));
            else if (selection.Members is [var owner] && selection.Elements.All(layer.Mesh.IsBar)
                     && selection.Elements.All(t => layer.Mesh.OwnerOf(t) == owner))
            {
                menu.Items.Add(new Separator());
                Add("FemResultMenuMember2D", string.Format(Loc.S("FemResultMenuMember2D"), owner),
                    () => openSees.RequestShowMemberForce(owner));
                Add("FemResultMenuMemberSection", string.Format(Loc.S("FemResultMenuMemberSection"), owner),
                    () => openSees.RequestShowMemberSection(owner));
                Add("FemResultMenuMemberForceSet", string.Format(Loc.S("FemResultMenuMemberForceSet"), owner),
                    () => openSees.RequestCreateMemberForceSet(owner), openSees.CanCreateMemberForceSet(owner));
            }
        }
        if (layer.Csfea is { } csfea && selection.Elements.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(CsfeaSelectedForceSetsItem(csfea, layer, app));
            if (csfea.IsBatch) menu.Items.Add(CsfeaBatchForceSetsItem(csfea, layer, app, selected: true));
            // Детальные эпюры НДС сечений вдоль выбранных стержней.
            if (app != null && selection.Elements.All(layer.Mesh.IsBar))
            {
                var detail = CommandIcons.Apply(new MenuItem { Header = Loc.S("FemCsfeaDetailMenu"), IsEnabled = !layer.IsEnvelope }, "FemResultMenuMember2D");
                var tags = selection.Elements.ToList();
                detail.Click += (_, _) => app.OpenCsfeaBarDetail(csfea, tags);
                menu.Items.Add(detail);
            }
            // НДС сечения одного стержня: точка i, ½ или j (без записанных деформаций — пояснение по щелчку).
            if (app != null && selection.Elements.Count == 1 && selection.Elements.First() is var barTag && layer.Mesh.IsBar(barTag))
            {
                var state = SectionStateItem(layer, csfea.HasBeamStrains, "FemCsfeaSectionNoBeamStrainsTip");
                foreach (var (point, key) in new[] { (0, "FemCsfeaSectionPointI"), (1, "FemCsfeaSectionPointMid"), (2, "FemCsfeaSectionPointJ") })
                {
                    var item = new MenuItem { Header = Loc.S(key) };
                    item.Click += (_, _) => app.OpenCsfeaBarSectionState(csfea, barTag, point);
                    state.Items.Add(item);
                }
                menu.Items.Add(state);
            }
            // НДС сечения одной пластины — в центре КЭ.
            else if (app != null && selection.Elements.Count == 1 && selection.Elements.First() is var plateTag)
            {
                var state = SectionStateItem(layer, csfea.HasSectionStrains, "FemCsfeaSectionNoShellStrainsTip");
                state.Click += (_, _) => app.OpenCsfeaPlateSectionState(csfea, plateTag);
                menu.Items.Add(state);
            }
        }
        if (selection.Elements.Count > 0 && CheckRowTaskMenu(vm, [.. selection.Elements]) is { } checkTask)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(checkTask);
        }
        if (selection.Elements.Count > 0)
            AppendFragmentItems(menu, [.. selection.Elements], meshElements: true);
        menu.Items.Add(new Separator());
        var clear = CommandIcons.Item("Fem3DClearSelection");
        clear.Click += (_, _) => selection.Clear();
        menu.Items.Add(clear);
        menu.IsOpen = true;
        e.Handled = true;
        return true;
    }

    /// <summary>
    /// «НДС сечения»: без деформаций в полях показанного шага или у огибающей — неактивен, причина в подсказке
    /// (раньше пункт был активен и по щелчку выдавал предупреждение).
    /// </summary>
    static MenuItem SectionStateItem(FemResultLayer layer, bool hasStrains, string noStrainsTip)
    {
        var item = CommandIcons.Apply(new MenuItem
        {
            Header = Loc.S("FemCsfeaSectionStateMenu"), IsEnabled = !layer.IsEnvelope && hasStrains,
        }, "FemResultMenuMemberSection");
        if (!item.IsEnabled)
        {
            item.ToolTip = Loc.S(layer.IsEnvelope ? "FemCsfeaSectionEnvelopeTip" : noStrainsTip);
            ToolTipService.SetShowOnDisabled(item, true);
        }
        return item;
    }

    LinesVisual3D? _resultGridVisual;
    LinesVisual3D? _resultCrackVisual;
    LinesVisual3D? _resultReactionVisual;

    List<ModelVisual3D> _shellVisuals = [];
    List<LinesVisual3D> _barVisuals = [];

    /// <summary>Сдвиг глубины линий стержней и контура эпюр: поверх заливки эпюры в той же плоскости, без z-fighting.</summary>
    const double LineDepthOffset = 1e-4;

    /// <summary>Линии стержней: по сечениям либо по цветам мозаики.</summary>
    List<LinesVisual3D> CreateBarVisuals() => VM == null ? [] : VM.BarGroups
        .Select(group => new LinesVisual3D { Points = group.Points, Color = group.Color, Thickness = group.Thickness, DepthOffset = LineDepthOffset })
        .ToList();

    // ── Эпюры на стержнях: отдельный слой — заливка, контур, ординаты, подписи без наложения ──────────

    /// <summary>Заливка положительной части эпюры — светлый тон цвета знака (непрозрачная).</summary>
    static readonly Color DiagramPositiveFill = Color.FromRgb(246, 190, 186);
    /// <summary>Заливка отрицательной части эпюры.</summary>
    static readonly Color DiagramNegativeFill = Color.FromRgb(184, 198, 238);

    readonly List<Visual3D> _diagramVisuals = [];
    readonly List<Visual3D> _valueLabelVisuals = [];
    System.Windows.Threading.DispatcherTimer? _valueLabelTimer;

    /// <summary>Перестроить слой эпюр по <see cref="Fem3DVM.BarDiagram"/>.</summary>
    void UpdateDiagramVisuals()
    {
        foreach (var v in _diagramVisuals) viewport.Children.Remove(v);
        _diagramVisuals.Clear();
        if (VM?.BarDiagram is { } d)
        {
            void Fill(MeshGeometry3D? mesh, Color color)
            {
                if (mesh == null) return;
                // Без освещения: чёрный рассеянный слой (непрозрачность) + свечение цветом заливки — одинаковый тон с
                // обеих сторон плоскости эпюры при любом положении камеры (с рассеянным материалом обратная сторона
                // уходила от источника света и казалась серой).
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                var material = new MaterialGroup { Children = { new DiffuseMaterial(Brushes.Black), new EmissiveMaterial(brush) } };
                material.Freeze();
                _diagramVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(mesh, material) { BackMaterial = material } });
            }
            void Lines(Point3DCollection points, Color color, double thickness)
            {
                if (points.Count >= 2)
                    _diagramVisuals.Add(new LinesVisual3D { Points = points, Color = color, Thickness = thickness, DepthOffset = LineDepthOffset });
            }
            Fill(d.PositiveFill, DiagramPositiveFill);
            Fill(d.NegativeFill, DiagramNegativeFill);
            Lines(d.PositiveOrdinates, Fem3DVM.BarDiagramPositiveColor, 0.7);
            Lines(d.NegativeOrdinates, Fem3DVM.BarDiagramNegativeColor, 0.7);
            Lines(d.PositiveOutline, Fem3DVM.BarDiagramPositiveColor, 1.4);
            Lines(d.NegativeOutline, Fem3DVM.BarDiagramNegativeColor, 1.4);
        }
        foreach (var v in _diagramVisuals) viewport.Children.Add(v);
        UpdateValueLabels();
    }

    /// <summary>
    /// Подписи значений 3D-вида (эпюры и реакции, мозаика) одним отбором без наложения (<see cref="ScreenLabelPlacer"/>):
    /// кандидаты проецируются одной матрицей, поставленная подпись — на плоскости через якорь, перпендикулярной взгляду
    /// камеры. Пересчитываются при повороте и зуме камеры (<see cref="ScheduleValueLabels"/>).
    /// </summary>
    void UpdateValueLabels()
    {
        foreach (var v in _valueLabelVisuals) viewport.Children.Remove(v);
        _valueLabelVisuals.Clear();
        if (VM is not { } vm || viewport.ActualWidth <= 0 || viewport.Camera is not { } camera) return;
        var candidates = vm.ValueLabelCandidates();
        if (candidates.Count == 0) return;
        var toScreen = Viewport3DHelper.GetTotalTransform(viewport.Viewport);
        (Point P, double Depth)? Project(Point3D p)
        {
            var q = toScreen.Transform(new Point4D(p.X, p.Y, p.Z, 1));
            return q.W <= 1e-9 ? null : (new Point(q.X / q.W, q.Y / q.W), q.Z / q.W);
        }
        var projected = new List<ProjectedLabel>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (Project(c.Anchor) is not { } a) continue;
            Vector? dir = null;
            if (c.BarStart is { } s && c.BarEnd is { } e && Project(s) is { } ps && Project(e) is { } pe) dir = pe.P - ps.P;
            Rect? avoid = null;
            if (c.Avoid is { Count: > 0 } pts)
            {
                var r = Rect.Empty;
                foreach (var p in pts) if (Project(p) is { } pp) r.Union(pp.P);
                if (!r.IsEmpty) avoid = r;
            }
            projected.Add(new ProjectedLabel(i, a.P, a.Depth, ScreenLabelPlacer.TextSize(c.Text, c.FontSize), c.Group,
                c.Value, dir, avoid));
        }
        var placed = ScreenLabelPlacer.Place(projected, new Size(viewport.ActualWidth, viewport.ActualHeight),
            vm.Mosaic.LabelsDiverging);
        var look = camera.LookDirection;
        var background = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));
        background.Freeze();
        var brushes = new Dictionary<Color, SolidColorBrush>();
        var leaders = new Point3DCollection();
        foreach (var p in placed)
        {
            var c = candidates[p.Index];
            var center = new Point(p.Box.X + p.Box.Width / 2, p.Box.Y + p.Box.Height / 2);
            var ray = Viewport3DHelper.Point2DtoRay3D(viewport.Viewport, center);
            if (ray == null || !ray.PlaneIntersection(c.Anchor, look, out var at)) continue;
            if (!brushes.TryGetValue(c.Color, out var brush))
            {
                brushes[c.Color] = brush = new SolidColorBrush(c.Color);
                brush.Freeze();
            }
            _valueLabelVisuals.Add(new BillboardTextVisual3D
            {
                Position = at, Text = c.Text, FontSize = c.FontSize,
                Foreground = brush, Background = background,
                DepthOffset = LineDepthOffset,
            });
            if (p.Leader) { leaders.Add(c.Anchor); leaders.Add(at); }
        }
        if (leaders.Count > 0)
            _valueLabelVisuals.Add(new LinesVisual3D { Points = leaders, Color = PunchingJointLayerVM.NeutralColor, Thickness = 1 });
        // Раньше заливки пластин: полупрозрачная подложка остальных плит (при мозаике) пишет глубину и, нарисованная
        // первой, скрыла бы подписи нижней плиты (вид сверху на несколько этажей); после подписей она ложится на них
        // полупрозрачно. Непрозрачные пластины мозаики не перекрывают подпись своего КЭ — она ближе на DepthOffset.
        int index = _shellVisuals.Count > 0 ? viewport.Children.IndexOf(_shellVisuals[0]) : -1;
        if (index < 0) index = viewport.Children.Count;
        for (int i = 0; i < _valueLabelVisuals.Count; i++)
            viewport.Children.Insert(index + i, _valueLabelVisuals[i]);
    }

    /// <summary>Камера или размер вида изменились — подписи переставить, когда движение утихнет (150 мс).</summary>
    void ScheduleValueLabels()
    {
        if (VM == null) return;
        if (_valueLabelTimer == null)
        {
            _valueLabelTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _valueLabelTimer.Tick += (_, _) => { _valueLabelTimer.Stop(); UpdateValueLabels(); };
        }
        _valueLabelTimer.Stop();
        _valueLabelTimer.Start();
    }

    /// <summary>Заливка пластин: мозаика (по цветам) и остальные КЭ — обычным цветом
    /// (при включённой мозаике — полупрозрачной подложкой).</summary>
    List<ModelVisual3D> CreateShellVisuals(bool isHighlight)
    {
        var result = new List<ModelVisual3D>();
        if (VM == null) return result;
        static ModelVisual3D Visual(MeshGeometry3D mesh, Color color)
        {
            var mat = new DiffuseMaterial(new SolidColorBrush(color));
            return new ModelVisual3D { Content = new GeometryModel3D(mesh, mat) { BackMaterial = mat } };
        }
        // Непрозрачные — раньше полупрозрачной подложки, иначе она перекроет их в z-буфере.
        foreach (var m in VM.MosaicShellMeshes)
            result.Add(Visual(m.Mesh, m.Color));
        if (VM.ShellMesh is { } bgMesh)
            result.Add(Visual(bgMesh, isHighlight || VM.MosaicShellMeshes.Count > 0 ? Fem3DVM.ShellBgColor : Fem3DVM.ShellColor));
        if (VM.HiShellMesh is { } hiMesh)
            result.Add(Visual(hiMesh, Fem3DVM.ShellHiColor));
        return result;
    }

    /// <summary>Заменить только заливку пластин и линии стержней (смена мозаики) — без перестройки сцены
    /// и сброса камеры.</summary>
    void ReplaceMosaicVisuals()
    {
        if (VM == null) return;
        int barIndex = _barVisuals.Count > 0 ? viewport.Children.IndexOf(_barVisuals[0]) : -1;
        foreach (var v in _barVisuals) viewport.Children.Remove(v);
        _barVisuals = CreateBarVisuals();
        if (barIndex < 0 || barIndex > viewport.Children.Count) barIndex = Math.Min(1, viewport.Children.Count);
        for (int i = 0; i < _barVisuals.Count; i++)
            viewport.Children.Insert(barIndex + i, _barVisuals[i]);

        int index = _shellVisuals.Count > 0 ? viewport.Children.IndexOf(_shellVisuals[0]) : -1;
        foreach (var v in _shellVisuals) viewport.Children.Remove(v);
        _shellVisuals = CreateShellVisuals(VM.HiShellMesh != null);
        if (index < 0 || index > viewport.Children.Count) index = Math.Min(1 + _barVisuals.Count, viewport.Children.Count);
        for (int i = 0; i < _shellVisuals.Count; i++)
            viewport.Children.Insert(index + i, _shellVisuals[i]);
        UpdateResultOverlay();
        ApplyGridVisuals();   // сетка схемы скрыта, пока показан результат
        AddGhostVisuals();
        UpdateDiagramVisuals();
    }

    void BuildVisuals(bool zoom = true)
    {
        viewport.Children.Clear();
        _ghostVisuals.Clear();
        _planarVisuals.Clear();
        _resultOriginalVisual = null;
        _resultGridVisual = null;
        _resultCrackVisual = null;
        _resultReactionVisual = null;
        _meshVisual = null;
        _meshNodeGlyphVisual = null;
        _planarMeshEdgesVisual = null;
        _planarMeshNodeGlyphVisual = null;
        _loadPickTargets.Clear();
        _kinematicPickTargets.Clear();
        viewport.Children.Add(new DefaultLights());

        if (VM == null) return;

        _gridVisuals.Clear();
        UpdateGridVisuals();
        _punchingVisuals.Clear();
        UpdatePunchingJointVisuals();
        _limitVisuals.Clear();
        UpdateLimitVisuals();

        _barVisuals = CreateBarVisuals();
        foreach (var v in _barVisuals) viewport.Children.Add(v);

        bool isHighlight = VM.HiShellMesh != null;

        _shellVisuals = CreateShellVisuals(isHighlight);
        foreach (var v in _shellVisuals) viewport.Children.Add(v);
        // Сцена очищена целиком — слой эпюр и подписи заново. Список подписей не очищать: UpdatePunchingJointVisuals
        // выше уже поставил их в сцену, UpdateValueLabels сам уберёт прежние (иначе они остаются в сцене навсегда).
        _diagramVisuals.Clear();
        UpdateDiagramVisuals();

        foreach (var pv in VM.PlanarRegionVisuals)
        {
            if (pv.IsMeshLocked)
            {
                // Плита/стена из кБ ЛИРЫ: под ней уже залита сетка ЛИРЫ — только утолщённый контур
                // (своя заливка ложится в ту же плоскость и накладывается некрасиво).
                _planarVisuals.Add(new LinesVisual3D { Points = pv.EdgePoints, Color = Fem3DVM.LockedMemberColor, Thickness = 3.5 });
                continue;
            }
            // «Вся схема» с подсветкой: пластины группы — цветом подсветки и толстым контуром, остальные — фоном
            // (как КЭ сетки и стержни в этом режиме); иначе — обычный цвет областей.
            bool highlighted = VM.IsHighlightMode && VM.IsScopeShell(pv.ElemTag);
            var fill = !VM.IsHighlightMode ? Fem3DVM.PlanarRegionMeshColor
                : highlighted ? Fem3DVM.ShellHiColor : Fem3DVM.ShellBgColor;
            var mat   = new DiffuseMaterial(new SolidColorBrush(fill));
            var model = new GeometryModel3D(pv.Mesh, mat) { BackMaterial = mat };
            _planarVisuals.Add(new ModelVisual3D { Content = model });

            _planarVisuals.Add(highlighted
                ? new LinesVisual3D { Points = pv.EdgePoints, Color = Colors.OrangeRed, Thickness = 3.0 }
                : new LinesVisual3D { Points = pv.EdgePoints, Color = VM.IsHighlightMode ? Colors.LightGray : Colors.SteelBlue, Thickness = VM.IsHighlightMode ? 0.8 : 1.2 });
        }
        UpdateResultOverlay();

        _meshVisual = VM.MeshLinePoints is { Count: > 0 } meshPoints
            ? new LinesVisual3D { Points = meshPoints, Color = Colors.MediumTurquoise, Thickness = 2.0 }
            : null;
        if (VM.MeshNodePoints is { Count: > 0 } meshNodePoints)
        {
            _meshNodeGlyphVisual = new LinesVisual3D
            {
                Points = FemMeshNodeGlyphFactory.Create(meshNodePoints),
                Color = Colors.DeepSkyBlue,
                Thickness = 1.5
            };
        }
        _shellEdgesVisual = CreateShellEdgesVisual();
        _planarMeshEdgesVisual = VM.PlanarRegionMeshEdgePoints is { Count: > 0 } prMeshEdges
            ? new LinesVisual3D { Points = prMeshEdges, Color = Colors.DimGray, Thickness = 0.5 }
            : null;
        _planarMeshNodeGlyphVisual = VM.PlanarRegionMeshNodePoints is { Count: > 0 } prMeshNodes
            ? new LinesVisual3D { Points = FemMeshNodeGlyphFactory.Create(prMeshNodes), Color = Colors.DeepSkyBlue, Thickness = 1.5 }
            : null;

        // В режиме редактирования узлы рисуются как сферы в BuildEditProxies (заодно кликабельные);
        // плоский PointsVisual3D (квадратные спрайты) — только для режима просмотра.
        if (VM.EditMode)
        {
            _nodesVisual = null;
        }
        else
        {
            _nodesVisual = VM.NodePoints is { Count: > 0 } nodePts
                ? new PointsVisual3D { Points = nodePts, Color = Colors.DimGray, Size = 3 }
                : null;

            if (showNodesCheck.IsChecked == true && _nodesVisual != null)
                viewport.Children.Add(_nodesVisual);
        }

        if (zoom && (VM.BarGroups.Count > 0 || VM.ShellMesh != null))
        {
            FaceFlatSchemaOnce(VM);
            ZoomToModel();
        }

        // BuildEditProxies — раньше глифов нагрузок: их прозрачные (но пишущие в z-buffer)
        // сферы-прокси для клика иначе перекрывают ещё не нарисованные видимые сферы узлов/труб
        // стержней, отрисованные позже в том же кадре (WPF 3D не отключает запись глубины для
        // прозрачных материалов) — узлы с нагрузкой визуально пропадали.
        UpdateMeshPickToggle();
        BuildEditProxies();
        BuildDiagramGlyphs();
        BuildBoundaryGlyphs();
        BuildFragmentCutGlyphs();
        UpdateEdgeSelectionVisual();
        BuildMemberLoadGlyphs();
        BuildElementLoadGlyphs();
        BuildSectionGlyphs();
        BuildDirectionGlyphs();
        ApplyGridVisuals();
        UpdateGroundPlane();
        BuildMarker();
        // Тень скрытых — последней: полупрозрачная заливка не должна закрывать в z-буфере то, что за ней.
        AddGhostVisuals();
    }

    /// <summary>Метка <see cref="Fem3DVM.MarkerPoint"/>: сфера с размером от габарита узлов вида.</summary>
    void BuildMarker()
    {
        if (VM?.MarkerPoint is not Point3D point) return;
        double radius = 0.1;
        if (VM.NodePoints is { Count: > 1 } points)
        {
            var bounds = Rect3D.Empty;
            foreach (var p in points) bounds.Union(p);
            double diagonal = Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ);
            radius = Math.Max(0.05, diagonal * 0.008);
        }
        viewport.Children.Add(new SphereVisual3D { Center = point, Radius = radius, Fill = Brushes.OrangeRed });
    }

    /// <summary>Рисует условные знаки закреплений, сил и моментов отдельными 3D-линиями.</summary>
    void BuildDiagramGlyphs()
    {
        if (VM == null) return;
        foreach (var glyph in VM.DiagramGlyphs)
        {
            if (!VM.DiagramNodePositions.TryGetValue(glyph.NodeId, out var node)) continue;
            var axis = glyph.Axis;
            axis.Normalize();
            var side = Math.Abs(axis.Z) < 0.9
                ? Vector3D.CrossProduct(axis, new Vector3D(0, 0, 1))
                : Vector3D.CrossProduct(axis, new Vector3D(0, 1, 0));
            side.Normalize();
            var up = Vector3D.CrossProduct(axis, side);
            up.Normalize();

            switch (glyph.Kind)
            {
                case FemDiagramGlyphKind.TranslationSupport:
                    DrawTranslationSupport(node, axis, side, up);
                    break;
                case FemDiagramGlyphKind.RotationSupport:
                    DrawRotationSupport(node, axis, side, up);
                    break;
                case FemDiagramGlyphKind.Force:
                {
                    var mid = DrawForce(node, axis * glyph.Sign, side, up,
                        VM.ShowLoadValues ? FormatComponentValue(glyph.Component, glyph.Value, moment: false) : null,
                        Colors.Crimson);
                    AddNodeLoadPickTarget(mid, glyph.NodeId, Colors.Crimson);
                    break;
                }
                case FemDiagramGlyphKind.Moment:
                {
                    var mid = DrawMoment(node, axis * glyph.Sign, side, up,
                        VM.ShowLoadValues ? FormatComponentValue(glyph.Component, glyph.Value, moment: true) : null,
                        Colors.DarkOrange);
                    AddNodeLoadPickTarget(mid, glyph.NodeId, Colors.DarkOrange);
                    break;
                }
                case FemDiagramGlyphKind.KinematicDisplacement:
                {
                    var mid = DrawForce(node, axis * glyph.Sign, side, up,
                        VM.ShowLoadValues ? FormatKinematicValue(glyph.Component, glyph.Value, rotation: false) : null,
                        KinematicColor);
                    AddKinematicPickTarget(mid, glyph.NodeId, glyph.Component);
                    break;
                }
                case FemDiagramGlyphKind.KinematicRotation:
                {
                    var mid = DrawMoment(node, axis * glyph.Sign, side, up,
                        VM.ShowLoadValues ? FormatKinematicValue(glyph.Component, glyph.Value, rotation: true) : null,
                        KinematicColor);
                    AddKinematicPickTarget(mid, glyph.NodeId, glyph.Component);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// ГУ сеточного уровня: каждый слой — одной линией (тысячи опор и пружин музея по линии на знак тормозили бы
    /// вращение). Закрепления — цветом знаков опор узлов схемы, слой общий с ними.
    /// </summary>
    void BuildBoundaryGlyphs()
    {
        if (VM == null) return;
        var set = VM.BoundaryGlyphs;
        var lines = VM.LineSupportGlyphs;
        var nodeSprings = VM.NodeSpringGlyphs;
        if (set.IsEmpty && lines.IsEmpty && nodeSprings.IsEmpty) return;
        void Add(IReadOnlyList<CScore.Fem.FemGlyphSegment> segments, Color color, double thickness)
        {
            if (segments.Count == 0) return;
            var points = new Point3DCollection(segments.Count * 2);
            foreach (var s in segments)
            {
                points.Add(new Point3D(s.A.X, s.A.Y, s.A.Z));
                points.Add(new Point3D(s.B.X, s.B.Y, s.B.Z));
            }
            points.Freeze();
            // Смещение глубины — как у эпюр и трещин: связи АЖТ примыканий лежат в плоскости плиты, опоры и пружины —
            // в узлах пластин, и без него их закрывает заливка КЭ.
            viewport.Children.Add(new LinesVisual3D { Points = points, Color = color, Thickness = thickness, DepthOffset = LineDepthOffset });
        }
        if (VM.ShowSupportGlyphs) Add(set.Supports, Colors.RoyalBlue, 1.5);
        if (VM.ShowSpringGlyphs) Add(set.Springs, SpringColor, 1.3);
        if (VM.ShowSpringGlyphs) Add(nodeSprings.Springs, SpringColor, 1.3);
        if (VM.ShowHingeGlyphs) Add(set.Hinges, Colors.Black, 2.0);
        // Шарниры концов КонЭ — из сессии редактора: видны до построения сетки и сразу после правки.
        if (VM.ShowHingeGlyphs) Add(nodeSprings.Hinges, Colors.Black, 2.0);
        if (VM.ShowRigidBodyGlyphs) Add(set.RigidBodies, RigidBodyColor, 1.5);
        if (VM.ShowRigidBodyGlyphs && nodeSprings.RigidBodies.Count > 0)
        {
            // Тела на узлах схемы (АЖТ фрагмента «по точкам»): короткие связи внутри колонн и стен — толще и с точками
            // на концах, иначе их закрывают тела КонЭ и сферы узлов.
            Add(nodeSprings.RigidBodies, RigidBodyColor, 2.5);
            var ends = new Point3DCollection(nodeSprings.RigidBodies.SelectMany(s => new[] { s.A, s.B })
                .Select(p => new Point3D(p.X, p.Y, p.Z)));
            ends.Freeze();
            viewport.Children.Add(new PointsVisual3D { Points = ends, Color = RigidBodyColor, Size = 6 });
        }

        // Линейные связи: сама грань — толще, знаки — теми же слоями, что у узлов.
        if (VM.ShowSupportGlyphs || VM.ShowSpringGlyphs) Add(lines.Edges, Colors.RoyalBlue, 3.5);
        if (VM.ShowSupportGlyphs) Add(lines.Supports, Colors.RoyalBlue, 1.5);
        if (VM.ShowSpringGlyphs) Add(lines.Springs, SpringColor, 1.3);
    }

    /// <summary>Разрезы фрагмента: низ, верх и боковые грани — разными цветами; концы стержней — точками, кромки — толстыми линиями.</summary>
    void BuildFragmentCutGlyphs()
    {
        if (VM is not { ShowFragmentCutGlyphs: true, HasFragmentCuts: true } vm) return;
        foreach (var side in new[] { FragmentCutSide.Bottom, FragmentCutSide.Top, FragmentCutSide.Lateral })
        {
            var color = side switch
            {
                FragmentCutSide.Bottom => FragmentCutBottomColor,
                FragmentCutSide.Top => FragmentCutTopColor,
                _ => FragmentCutLateralColor,
            };
            var ends = new Point3DCollection(vm.FragmentCutGlyphs.Where(g => !g.IsEdge && g.Side == side).SelectMany(g => g.Points));
            var edges = new Point3DCollection(vm.FragmentCutGlyphs.Where(g => g.IsEdge && g.Side == side).SelectMany(g => g.Points));
            if (ends.Count > 0) viewport.Children.Add(new PointsVisual3D { Points = ends, Color = color, Size = 9 });
            if (edges.Count > 0) viewport.Children.Add(new LinesVisual3D { Points = edges, Color = color, Thickness = 4 });
        }
    }

    static readonly Color FragmentCutBottomColor = Color.FromRgb(0xE6, 0x7E, 0x22);
    static readonly Color FragmentCutTopColor = Color.FromRgb(0x8E, 0x24, 0xAA);
    static readonly Color FragmentCutLateralColor = Color.FromRgb(0x16, 0xA0, 0x85);

    /// <summary>Расстояние от курсора до разреза на экране, при котором показывается подсказка, px.</summary>
    const double FragmentCutHoverPx = 8;

    /// <summary>Расстояние на экране от точки до отрезка, px.</summary>
    static double ScreenDistanceToSegment(Point c, Point a, Point b)
    {
        var ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        double t = len2 > 0 ? Math.Clamp(((c - a).X * ab.X + (c - a).Y * ab.Y) / len2, 0, 1) : 0;
        return (c - (a + ab * t)).Length;
    }

    /// <summary>Подсказка у курсора в общей рамке (разрезы фрагмента, узлы продавливания).</summary>
    void ShowHoverTip(Point cursor, string text)
    {
        fragmentCutTipText.Text = text;
        fragmentCutTip.Visibility = Visibility.Visible;
        fragmentCutTip.UpdateLayout();
        double x = cursor.X + 14, y = cursor.Y + 18;
        if (x + fragmentCutTip.ActualWidth > viewport.ActualWidth) x = cursor.X - 6 - fragmentCutTip.ActualWidth;
        if (y + fragmentCutTip.ActualHeight > viewport.ActualHeight) y = cursor.Y - 6 - fragmentCutTip.ActualHeight;
        fragmentCutTip.Margin = new Thickness(Math.Max(0, x), Math.Max(0, y), 0, 0);
    }

    /// <summary>Узел продавливания под курсором: ближайшая линия глифа на экране не дальше <see cref="FragmentCutHoverPx"/>.</summary>
    bool UpdatePunchingJointHover(MouseEventArgs e)
    {
        if (VM?.PunchingJoints is not { Mode: not PunchingJointDisplayMode.Hidden } layer) return false;
        var cursor = e.GetPosition(viewport);
        Point Screen(PunchingGlyphPoint p) => Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, new Point3D(p.X, p.Y, p.Z));
        PunchingJointGlyph? best = null;
        double bestDistance = FragmentCutHoverPx;
        foreach (var g in layer.Glyphs.Glyphs)
            foreach (var line in g.Lines)
                for (int i = 0; i + 1 < line.Points.Count; i++)
                {
                    double d = ScreenDistanceToSegment(cursor, Screen(line.Points[i]), Screen(line.Points[i + 1]));
                    if (double.IsNaN(d) || d > bestDistance) continue;
                    bestDistance = d;
                    best = g;
                }
        if (best is null) return false;
        ShowHoverTip(cursor, layer.Tip(best));
        return true;
    }

    /// <summary>Подсказка разреза под курсором: ближайшая точка конца стержня или отрезок кромки на экране; false — разреза нет.</summary>
    bool UpdateFragmentCutHover(MouseEventArgs e)
    {
        if (VM is not { ShowFragmentCutGlyphs: true, HasFragmentCuts: true } vm) return false;
        var cursor = e.GetPosition(viewport);
        Point Screen(Point3D p) => Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, p);
        static double ToSegment(Point c, Point a, Point b) => ScreenDistanceToSegment(c, a, b);
        FragmentCutGlyph? best = null;
        double bestDistance = FragmentCutHoverPx;
        foreach (var g in vm.FragmentCutGlyphs)
        {
            double d = double.MaxValue;
            if (!g.IsEdge) d = (Screen(g.Points[0]) - cursor).Length;
            else
                for (int i = 0; i + 1 < g.Points.Count; i += 2)
                    d = Math.Min(d, ToSegment(cursor, Screen(g.Points[i]), Screen(g.Points[i + 1])));
            if (double.IsNaN(d) || d > bestDistance) continue;
            bestDistance = d;
            best = g;
        }
        if (best == null) return false;
        ShowHoverTip(cursor, best.Tip);
        return true;
    }

    static readonly Color SpringColor = Color.FromRgb(0x2E, 0x8B, 0x57);
    static readonly Color RigidBodyColor = Color.FromRgb(0xB0, 0x30, 0x60);

    /// <summary>Цвет глифов кинематических воздействий (заданных перемещений/поворотов) — тот же,
    /// что и у иконки KinematicLoadTool на тулбаре, чтобы визуально связать инструмент и результат.</summary>
    static readonly Color KinematicColor = Color.FromRgb(0x8E, 0x44, 0xAD);

    static string FormatKinematicValue(string component, double value, bool rotation)
    {
        string unit = Loc.S(rotation ? "FemUnitRad" : "FemUnitM");
        return $"{component} = {value:0.####} {unit}";
    }

    /// <summary>Видимый маркер-«ручка» для выбора узловой нагрузки правым кликом (только в режиме
    /// редактирования). Ставится в середине самой стрелки/петли глифа, а не в узле — не совпадает
    /// по положению ни с узлом, ни с соседними элементами, поэтому можно рисовать непрозрачным,
    /// не рискуя перекрыть что-то по глубине (WPF 3D пишет z-buffer и для прозрачного материала).
    /// Один и тот же узел может дать несколько маркеров (по числу компонент) — все ведут к одному
    /// и тому же узлу, что корректно для удаления/изменения нагрузки целиком.</summary>
    void AddNodeLoadPickTarget(Point3D glyphMidpoint, int nodeId, Color color)
    {
        if (VM is not { EditMode: true }) return;
        string? nodeTag = Editor?.Session.Nodes.FirstOrDefault(n => n.Id == nodeId)?.NodeTag;
        if (nodeTag == null) return;
        var handle = new SphereVisual3D { Center = glyphMidpoint, Radius = 0.05, Fill = new SolidColorBrush(color) };
        _loadPickTargets[handle] = (true, nodeTag);
        viewport.Children.Add(handle);
    }

    /// <summary>Видимый маркер-«ручка» для выбора кинематического воздействия (заданного перемещения
    /// или поворота) правым кликом. В отличие от узловой силовой нагрузки удаляется не целиком,
    /// а по конкретной степени свободы — так же, как задаётся: в диалоге каждый DOF независим.</summary>
    void AddKinematicPickTarget(Point3D glyphMidpoint, int nodeId, string component)
    {
        if (VM is not { EditMode: true }) return;
        string? nodeTag = Editor?.Session.Nodes.FirstOrDefault(n => n.Id == nodeId)?.NodeTag;
        int? dof = KinematicDof(component);
        if (nodeTag == null || dof == null) return;
        var handle = new SphereVisual3D { Center = glyphMidpoint, Radius = 0.05, Fill = new SolidColorBrush(KinematicColor) };
        _kinematicPickTargets[handle] = (nodeTag, dof.Value);
        viewport.Children.Add(handle);
    }

    static int? KinematicDof(string component) => component switch
    {
        "Ux" => 1, "Uy" => 2, "Uz" => 3, "Rx" => 4, "Ry" => 5, "Rz" => 6, _ => null
    };

    static string FormatComponentValue(string component, double valueNewtons, bool moment)
    {
        double kilo = moment
            ? FemUnitConverter.NewtonMetersToKiloNewtonMeters(valueNewtons)
            : FemUnitConverter.NewtonsToKiloNewtons(valueNewtons);
        string unit = Loc.S(moment ? "FemUnitKNm" : "FemUnitKN");
        return $"{component} = {kilo:0.##} {unit}";
    }

    void DrawTranslationSupport(Point3D node, Vector3D axis, Vector3D side, Vector3D up)
    {
        var basePoint = node + axis * 0.28;
        AddGlyphLines(Colors.RoyalBlue, 2,
            [node, basePoint, basePoint - side * 0.16, basePoint + side * 0.16,
             basePoint - up * 0.16, basePoint + up * 0.16,
             basePoint - side * 0.12 - up * 0.12, basePoint + side * 0.12 + up * 0.12]);
    }

    void DrawRotationSupport(Point3D node, Vector3D axis, Vector3D side, Vector3D up)
    {
        var points = new Point3DCollection();
        for (int i = 0; i <= 12; i++)
        {
            double angle = Math.PI * 1.6 * i / 12 + Math.PI * 0.2;
            points.Add(node + side * (Math.Cos(angle) * 0.24) + up * (Math.Sin(angle) * 0.24));
        }
        AddGlyphLine(Colors.MediumBlue, 2, points);
        var tip = points[^1];
        AddGlyphLines(Colors.MediumBlue, 2, [tip, tip - side * 0.1 - up * 0.06, tip, tip + side * 0.04 - up * 0.1]);
    }

    /// <summary>Рисует стрелку силы/кинематического перемещения; возвращает середину стрелки
    /// (не узел и не её кончик) — устойчивая точка для прокси выбора правым кликом.</summary>
    Point3D DrawForce(Point3D node, Vector3D direction, Vector3D side, Vector3D up, string? valueText, Color color)
    {
        var tip = node - direction * 0.16;
        var tail = node - direction * 0.72;
        AddGlyphLines(color, 2.5,
            [tail, tip,
             tip, tip - direction * 0.18 + side * 0.11,
             tip, tip - direction * 0.18 - side * 0.11,
             tip, tip - direction * 0.18 + up * 0.11,
             tip, tip - direction * 0.18 - up * 0.11]);
        if (valueText != null) AddValueLabel(tail, valueText, color);
        return tip + (tail - tip) * 0.5;
    }

    /// <summary>Рисует петлю момента/кинематического поворота; возвращает точку на самой петле
    /// (не узел) — устойчивая точка для прокси выбора правым кликом.</summary>
    Point3D DrawMoment(Point3D node, Vector3D axis, Vector3D side, Vector3D up, string? valueText, Color color)
    {
        var points = new Point3DCollection();
        for (int i = 0; i <= 16; i++)
        {
            double angle = Math.PI * 1.65 * i / 16;
            points.Add(node + side * (Math.Cos(angle) * 0.32) + up * (Math.Sin(angle) * 0.32));
        }
        AddGlyphLine(color, 2.5, points);
        var loopMidpoint = node + side * 0.32 + up * 0.32;
        if (valueText != null) AddValueLabel(loopMidpoint, valueText, color);
        var tip = points[^1];
        var tangent = Vector3D.CrossProduct(axis, tip - node);
        tangent.Normalize();
        AddGlyphLines(color, 2.5,
            [tip, tip - tangent * 0.15 + axis * 0.08, tip, tip - tangent * 0.15 - axis * 0.08]);
        return loopMidpoint;
    }

    void AddGlyphLines(Color color, double thickness, IEnumerable<Point3D> points)
        => AddGlyphLine(color, thickness, new Point3DCollection(points));

    void AddGlyphLine(Color color, double thickness, Point3DCollection points)
    {
        if (points.Count < 2) return;
        viewport.Children.Add(new LinesVisual3D { Points = points, Color = color, Thickness = thickness });
    }

    void AddValueLabel(Point3D position, string text, Color color)
    {
        viewport.Children.Add(new BillboardTextVisual3D
        {
            Position = position, Text = text,
            Foreground = new SolidColorBrush(color), Background = Brushes.White, FontSize = 10
        });
    }

    /// <summary>Рисует стрелки распределённых и сосредоточенных нагрузок на активном участке стержня.</summary>
    void BuildMemberLoadGlyphs()
    {
        if (VM is not { ShowLoadGlyphs: true }) return;

        foreach (var glyph in VM.MemberLoadGlyphs)
        {
            var member = glyph.End - glyph.Start;
            double length = member.Length;

            if (!double.IsFinite(length) || length < 1e-12)
            {
                // Сосредоточенная нагрузка: Start == End, стержень-касательная неизвестна —
                // одна стрелка фиксированной длины в точке приложения.
                var pointMid = DrawLoadArrow(glyph.Start, glyph.LoadAtStart, new Vector3D(0, 0, 1), 0.3);
                if (VM.ShowLoadValues) AddMemberLoadValueLabel(glyph.Start, glyph.LoadAtStart, isIntensity: false);
                if (pointMid is { } mid) AddMemberLoadPickTarget(mid, glyph.MemberTag);
                continue;
            }

            AddGlyphLine(Colors.DarkGreen, 2.5, [glyph.Start, glyph.End]);
            Point3D? ribbonPickMidpoint = null;
            for (int i = 0; i <= 4; i++)
            {
                double t = i / 4.0;
                var point = glyph.Start + member * t;
                var value = new Vector3D(
                    glyph.LoadAtStart.X + (glyph.LoadAtEnd.X - glyph.LoadAtStart.X) * t,
                    glyph.LoadAtStart.Y + (glyph.LoadAtEnd.Y - glyph.LoadAtStart.Y) * t,
                    glyph.LoadAtStart.Z + (glyph.LoadAtEnd.Z - glyph.LoadAtStart.Z) * t);
                double arrowLength = Math.Clamp(length * 0.22, 0.08, 0.35);
                var arrowMid = DrawLoadArrow(point, value, member, arrowLength);
                // Берём середину первой отрисованной стрелки как точку прокси — устойчиво
                // работает и для трапециевидной нагрузки, меняющей знак вдоль пролёта.
                ribbonPickMidpoint ??= arrowMid;
            }
            if (VM.ShowLoadValues)
            {
                AddMemberLoadValueLabel(glyph.Start, glyph.LoadAtStart, isIntensity: true);
                if (glyph.LoadAtEnd != glyph.LoadAtStart)
                    AddMemberLoadValueLabel(glyph.End, glyph.LoadAtEnd, isIntensity: true);
            }
            if (ribbonPickMidpoint is { } ribbonMid) AddMemberLoadPickTarget(ribbonMid, glyph.MemberTag);
        }
    }

    /// <summary>
    /// Стрелки нагрузок на КЭ и собственного веса (одним набором линий — их тысячи) и подписи значений, по одной на
    /// нагрузку. Длина стрелки — от размера КЭ, остриё — в точке приложения.
    /// </summary>
    void BuildElementLoadGlyphs()
    {
        if (VM is not { ShowLoadGlyphs: true, ElementLoadGlyphs: { } set }) return;
        var color = Colors.MediumVioletRed;
        var points = new Point3DCollection(set.Arrows.Count * 6);
        foreach (var a in set.Arrows)
        {
            var dir = new Vector3D(a.Direction.X, a.Direction.Y, a.Direction.Z);
            double len = Math.Clamp(0.6 * a.SizeM, 0.1, 1.5);
            var side = Math.Abs(dir.Z) < 0.9 ? Vector3D.CrossProduct(dir, new Vector3D(0, 0, 1)) : Vector3D.CrossProduct(dir, new Vector3D(0, 1, 0));
            side.Normalize();
            var tip = new Point3D(a.Point.X, a.Point.Y, a.Point.Z);
            var tail = tip - dir * len;
            points.Add(tail); points.Add(tip);
            points.Add(tip); points.Add(tip - dir * len * 0.3 + side * len * 0.15);
            points.Add(tip); points.Add(tip - dir * len * 0.3 - side * len * 0.15);
        }
        if (points.Count > 0) viewport.Children.Add(new LinesVisual3D { Points = points, Color = color, Thickness = 1.6 });
        if (!VM.ShowLoadValues) return;
        foreach (var label in set.Labels)
        {
            var (value, unit) = label.Unit switch
            {
                CScore.Fem.Loads.FemLoadGlyphUnit.Pressure => (label.Magnitude / 1e3, Loc.S("FemUnitKPa")),
                CScore.Fem.Loads.FemLoadGlyphUnit.LineLoad => (label.Magnitude / 1e3, Loc.S("FemUnitKNPerM")),
                _ => (label.Magnitude / 1e3, Loc.S("FemUnitKN")),
            };
            string prefix = label.Kind == CScore.Fem.FemElementLoadKinds.SelfWeight ? Loc.S("FemSelfWeightShort") + " " : "";
            AddValueLabel(new Point3D(label.Point.X, label.Point.Y, label.Point.Z), $"{prefix}{value:0.##} {unit}", color);
        }
    }

    /// <summary>Видимый маркер-«ручка» для выбора нагрузки стержня правым кликом (только в режиме
    /// редактирования). Ставится в середине стрелки, а не на оси стержня — не совпадает с трубкой
    /// стержня, поэтому рисуется непрозрачным без риска перекрыть её по глубине.</summary>
    void AddMemberLoadPickTarget(Point3D position, string memberTag)
    {
        if (VM is not { EditMode: true }) return;
        var handle = new SphereVisual3D { Center = position, Radius = 0.05, Fill = new SolidColorBrush(Colors.DarkGreen) };
        _loadPickTargets[handle] = (false, memberTag);
        viewport.Children.Add(handle);
    }

    /// <summary>Подпись модуля вектора нагрузки в кН (сосредоточенная) или кН/м (распределённая).</summary>
    void AddMemberLoadValueLabel(Point3D position, Vector3D value, bool isIntensity)
    {
        double magnitude = value.Length;
        if (!double.IsFinite(magnitude) || magnitude < 1e-12) return;
        double kilo = FemUnitConverter.NewtonsToKiloNewtons(magnitude);
        string unit = Loc.S(isIntensity ? "FemUnitKNPerM" : "FemUnitKN");
        AddValueLabel(position, $"{kilo:0.##} {unit}", Colors.DarkGreen);
    }

    /// <summary>Рисует одну стрелку нагрузки в точке `point` в направлении `value`. `memberTangent» —
    /// касательная стержня для устойчивого выбора поперечного направления оперения стрелки;
    /// при нулевой/параллельной касательной используется запасное глобальное направление.
    /// Возвращает середину стрелки (не null, если нагрузка нулевая — рисовать нечего).</summary>
    Point3D? DrawLoadArrow(Point3D point, Vector3D value, Vector3D memberTangent, double arrowLength)
    {
        double magnitude = value.Length;
        if (!double.IsFinite(magnitude) || magnitude < 1e-12) return null;

        var direction = value;
        direction.Normalize();
        var side = Vector3D.CrossProduct(memberTangent, direction);
        if (side.Length < 1e-10)
            side = Math.Abs(direction.Z) < 0.9
                ? Vector3D.CrossProduct(direction, new Vector3D(0, 0, 1))
                : Vector3D.CrossProduct(direction, new Vector3D(0, 1, 0));
        side.Normalize();
        var tip = point;
        var tail = point - direction * arrowLength;
        AddGlyphLines(Colors.DarkGreen, 2.2,
            [tail, tip,
             tip - direction * arrowLength * 0.32 + side * arrowLength * 0.18,
             tip,
             tip - direction * arrowLength * 0.32 - side * arrowLength * 0.18]);
        return tip + (tail - tip) * 0.5;
    }

    /// <summary>
    /// Рисует контуры сечений и положительные направления локальных Y/Z. Все знаки — тремя линиями по
    /// цвету: по линии на знак давало тысячи LinesVisual3D (каждая пересчитывается на каждом кадре) —
    /// на схемах с тысячами стержней вид открывался секундами и тормозил при вращении.
    /// </summary>
    void BuildSectionGlyphs()
    {
        if (VM is not { ShowSectionGlyphs: true }) return;

        // LinesVisual3D рисует отрезки парами точек: ломаную раскладываем на отрезки.
        var contours = new Point3DCollection();
        var axesY = new Point3DCollection();
        var axesZ = new Point3DCollection();
        void AddPolyline(IReadOnlyList<Point3D> points, bool close)
        {
            for (int i = 0; i + 1 < points.Count; i++) { contours.Add(points[i]); contours.Add(points[i + 1]); }
            if (close && points.Count > 2 && points[0] != points[^1]) { contours.Add(points[^1]); contours.Add(points[0]); }
        }

        foreach (var glyph in VM.SectionGlyphs)
        {
            double extent = glyph.Contours
                .SelectMany(contour => contour)
                .Select(point => Math.Sqrt(point.Y * point.Y + point.Z * point.Z))
                .DefaultIfEmpty(glyph.FallbackHalfSize)
                .Max();
            double halfSize = Math.Max(extent, glyph.FallbackHalfSize);

            if (glyph.Contours.Count == 0)
            {
                var y = glyph.LocalY * halfSize;
                var z = glyph.LocalZ * halfSize;
                AddPolyline([glyph.Center + y + z, glyph.Center - y + z, glyph.Center - y - z, glyph.Center + y - z], close: true);
            }
            else
            {
                foreach (var contour in glyph.Contours)
                    AddPolyline(contour.Select(point => glyph.Center + glyph.LocalY * point.Y + glyph.LocalZ * point.Z).ToList(),
                        close: true);
            }

            double axisLength = Math.Max(halfSize * 1.35, 0.08);
            axesY.Add(glyph.Center); axesY.Add(glyph.Center + glyph.LocalY * axisLength);
            axesZ.Add(glyph.Center); axesZ.Add(glyph.Center + glyph.LocalZ * axisLength);
        }

        AddGlyphLine(Colors.Gold, 1.5, contours);
        AddGlyphLine(Colors.LimeGreen, 1.2, axesY);
        AddGlyphLine(Colors.DeepSkyBlue, 1.2, axesZ);
    }

    /// <summary>
    /// Направления КонЭ: у стержня — наконечник стрелки посередине (к концу J), у пластины — стрелка нормали (к верху)
    /// из центра области. Две линии на все знаки, как у сечений.
    /// </summary>
    void BuildDirectionGlyphs()
    {
        if (VM is not { ShowDirectionGlyphs: true } vm || vm.DirectionGlyphs.Count == 0) return;
        var bars = new Point3DCollection();
        var normals = new Point3DCollection();
        foreach (var g in vm.DirectionGlyphs)
        {
            var d = g.Direction;
            var side = Vector3D.CrossProduct(d, Math.Abs(d.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0));
            side.Normalize();
            var target = g.IsNormal ? normals : bars;
            var tip = g.IsNormal ? g.At + d * g.Size : g.At + d * (g.Size * 0.5);
            if (g.IsNormal) { target.Add(g.At); target.Add(tip); }
            double head = g.IsNormal ? g.Size * 0.3 : g.Size * 0.6;
            target.Add(tip); target.Add(tip - d * head + side * head * 0.5);
            target.Add(tip); target.Add(tip - d * head - side * head * 0.5);
        }
        AddGlyphLine(Colors.DarkOrange, 3.0, bars);
        AddGlyphLine(Colors.MediumVioletRed, 3.0, normals);
    }

    /// <summary>Порог, после которого вместо сфер (по одной на узел) используется PointsVisual3D.
    /// Сферы дают per-node клик, но O(N) Visual3D — на импортированных моделях (>500 узлов) вешают UI.</summary>
    const int SphereNodeThreshold = 500;

    /// <summary>Заполняет меню элемента страницы (страница КонЭ — то же меню, что у КонЭ в дереве); null — меню нет.
    /// Открывается ПКМ по элементу страницы в виде без редактирования; мимо него ПКМ — жест вращения.</summary>
    public Action<ItemCollection>? ScopeMenuFiller { get; set; }

    bool ShowScopeMenu(Fem3DVM vm, MouseButtonEventArgs e)
    {
        if (ScopeMenuFiller is not { } fill) return false;
        var position = e.GetPosition(viewport);
        bool onScope = vm.ScopeBarSegments.Count > 0 && SegmentTagNear(vm.ScopeBarSegments, position) != null;
        if (!onScope)
        {
            HitTestResultBehavior Callback(HitTestResult result)
            {
                if (result is RayMeshGeometry3DHitTestResult hit
                    && (vm.ShellTagAt(hit.MeshHit, hit.VertexIndex1)
                        ?? vm.PlanarRegionVisuals.FirstOrDefault(pv => ReferenceEquals(pv.Mesh, hit.MeshHit))?.ElemTag) is { } tag
                    && vm.IsScopeShell(tag))
                {
                    onScope = true;
                    return HitTestResultBehavior.Stop;
                }
                return HitTestResultBehavior.Continue;
            }
            VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(position));
        }
        if (!onScope) return false;
        var menu = new ContextMenu { PlacementTarget = viewport };
        fill(menu.Items);
        if (menu.Items.Count == 0) return false;
        menu.IsOpen = true;
        e.Handled = true;
        return true;
    }

    /// <summary>Узел под попаданием луча (сферы-прокси).</summary>
    bool TryGetPickTarget(RayMeshGeometry3DHitTestResult hit, out (bool IsNode, string Tag) target) =>
        _pickTargets.TryGetValue(hit.VisualHit, out target);

    /// <summary>Стержень редактора у курсора: ближайшая проекция на экране в пределах нескольких пикселей.</summary>
    string? BarAt(Fem3DVM vm, Point position) => vm.BarProxies.Count > 0 ? SegmentTagNear(vm.BarProxies, position) : null;

    // ── Наведение на стержень в редакторе ───────────────────────────────────────────────────

    string? _hoverBarTag;
    LinesVisual3D? _hoverBarVisual;
    DateTime _lastBarHover;

    /// <summary>Подсветка стержня под курсором: только при обычном выборе (не в режимах создания, преобразования,
    /// выбора рёбер и КЭ сетки).</summary>
    void UpdateBarHover(Point position)
    {
        if (VM is not { EditMode: true } vm || MeshPick || IsTransformActive || _createBarMode || _createNodeMode
            || _createPlateMode || _createWallMode || _createSpatialPlateMode)
        {
            ClearBarHover();
            return;
        }
        var now = DateTime.UtcNow;
        if ((now - _lastBarHover).TotalMilliseconds < 30) return;
        _lastBarHover = now;
        string? tag = BarAt(vm, position);
        if (tag == _hoverBarTag) return;
        _hoverBarTag = tag;
        ShowBarHover(vm);
    }

    void ShowBarHover(Fem3DVM vm)
    {
        if (_hoverBarVisual != null) viewport.Children.Remove(_hoverBarVisual);
        _hoverBarVisual = null;
        if (_hoverBarTag == null) return;
        var points = new Point3DCollection();
        foreach (var (tag, p1, p2) in vm.BarProxies)
            if (tag == _hoverBarTag) { points.Add(p1); points.Add(p2); }
        if (points.Count == 0) { _hoverBarTag = null; return; }
        _hoverBarVisual = new LinesVisual3D { Points = points, Color = Colors.Orange, Thickness = 3 };
        viewport.Children.Add(_hoverBarVisual);
    }

    /// <summary>Сцена пересобрана — подсветка наведения возвращается поверх.</summary>
    void RestoreBarHover(Fem3DVM vm)
    {
        if (_hoverBarVisual != null) viewport.Children.Remove(_hoverBarVisual);
        _hoverBarVisual = null;
        ShowBarHover(vm);
    }

    void ClearBarHover()
    {
        if (_hoverBarVisual != null) viewport.Children.Remove(_hoverBarVisual);
        _hoverBarVisual = null;
        _hoverBarTag = null;
    }

    void BuildEditProxies()
    {
        foreach (var visual in _pickTargets.Keys) viewport.Children.Remove(visual);
        _pickTargets.Clear();
        foreach (var visual in _planarRegionPickTargets.Keys) viewport.Children.Remove(visual);
        _planarRegionPickTargets.Clear();
        foreach (var visual in _meshSelectionVisuals) viewport.Children.Remove(visual);
        _meshSelectionVisuals.Clear();
        if (_editNodesVisual != null) { viewport.Children.Remove(_editNodesVisual); _editNodesVisual = null; }
        if (VM is not { EditMode: true } vm) return;
        AddMeshSelectionVisuals(vm);
        if (vm.Selection?.SelectedNodeTags is { Count: > 0 } selectedNodes &&
            (showNodesCheck.IsChecked != true || vm.NodeProxies.Count > SphereNodeThreshold))
        {
            var tags = selectedNodes.ToHashSet(StringComparer.Ordinal);
            var highlight = new PointsVisual3D
            {
                Points = new Point3DCollection(vm.NodeProxies.Where(n => tags.Contains(n.Tag)).Select(n => n.Position)),
                Color = Colors.OrangeRed, Size = 7
            };
            _meshSelectionVisuals.Add(highlight);
            viewport.Children.Add(highlight);
        }

        if (showNodesCheck.IsChecked == true)
        {
            if (vm.NodeProxies.Count <= SphereNodeThreshold)
            {
                foreach (var (tag, pos) in vm.NodeProxies)
                {
                    bool isPendingBarFirst = _createBarMode && tag == _pendingBarFirstNode;
                    bool selected = vm.Selection?.SelectedNodeTags.Contains(tag) == true;
                    var color = isPendingBarFirst ? Colors.Gold : selected ? Colors.OrangeRed : Colors.DimGray;
                    var sphere = new SphereVisual3D { Center = pos, Radius = 0.05, Fill = new SolidColorBrush(color) };
                    _pickTargets[sphere] = (true, tag);
                    viewport.Children.Add(sphere);

                    var hitSphere = new SphereVisual3D
                    {
                        Center = pos, Radius = 0.15,
                        Fill = new SolidColorBrush(Colors.Transparent)
                    };
                    _pickTargets[hitSphere] = (true, tag);
                    viewport.Children.Add(hitSphere);
                }
            }
            else
            {
                _editNodesVisual = new PointsVisual3D
                {
                    Points = new Point3DCollection(vm.NodeProxies.Select(np => np.Position)),
                    Color = Colors.DimGray, Size = 3
                };
                viewport.Children.Add(_editNodesVisual);
            }
        }
        // Стержни выбираются по расстоянию до их проекции на экране (BarAt), а не лучом: толщина в пикселях не
        // зависит от масштаба схемы. Выбранные — линией в пикселях и точками концов (как выбранные КЭ сетки).
        var selectedElems = vm.Selection?.SelectedElemTags;
        if (selectedElems is { Count: > 0 })
        {
            var points = new Point3DCollection();
            foreach (var (tag, p1, p2) in vm.BarProxies)
                if (selectedElems.Contains(tag)) { points.Add(p1); points.Add(p2); }
            if (points.Count > 0)
            {
                _meshSelectionVisuals.Add(new LinesVisual3D { Points = points, Color = Colors.OrangeRed, Thickness = 4 });
                _meshSelectionVisuals.Add(new PointsVisual3D { Points = points, Color = Colors.OrangeRed, Size = 7 });
                viewport.Children.Add(_meshSelectionVisuals[^2]);
                viewport.Children.Add(_meshSelectionVisuals[^1]);
            }
        }
        RestoreBarHover(vm);

        foreach (var pv in vm.PlanarRegionVisuals)
        {
            bool selected = vm.Selection?.SelectedElemTags.Contains(pv.ElemTag) == true;
            var color = selected ? Colors.OrangeRed : Colors.Transparent;
            var mat   = new DiffuseMaterial(new SolidColorBrush(color));
            var model = new GeometryModel3D(pv.Mesh, mat) { BackMaterial = mat };
            var visual = new ModelVisual3D { Content = model };
            _planarRegionPickTargets[visual] = pv.ElemTag;
            viewport.Children.Add(visual);
        }
    }

    void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (VM is { } resultVm && PickableResult is { } result)
        {
            viewport.Focus();
            PickResult(resultVm, result, e.GetPosition(viewport));
            return;
        }
        if (VM is not { EditMode: true } vm) return;
        viewport.Focus();
        var position = e.GetPosition(viewport);
        if (HandleTransformClick(position)) return;
        if (HandleEdgePickClick(position)) return;

        if (_createNodeMode)
        {
            if (TryHitGroundPlane(position, out var worldPoint))
            {
                createNodeXBox.Text = worldPoint.X.ToString("F3");
                createNodeYBox.Text = worldPoint.Y.ToString("F3");
                createNodeZBox.Text = worldPoint.Z.ToString("F3");
                NodeCreateRequested?.Invoke(worldPoint);
            }
            return;
        }

        if (vm.Selection is not { } selection) return;
        if (MeshPick && !_createBarMode && !_createPlateMode && !_createWallMode && !_createSpatialPlateMode)
        {
            bool additiveMesh = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (MeshElementAt(vm, position) is { } meshTag) selection.ToggleMeshElement(meshTag, additiveMesh);
            else if (!additiveMesh && selection.SelectedMeshElemTags.Count > 0) selection.Clear();
            return;
        }
        var hits = new List<(bool IsNode, string Tag)>();
        HitTestResultBehavior Callback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult meshHit &&
                TryGetPickTarget(meshHit, out var target))
                hits.Add(target);
            return HitTestResultBehavior.Continue;
        }
        string? planarRegionHit = null;
        HitTestResultBehavior PlanarRegionCallback(HitTestResult prResult)
        {
            if (prResult is RayMeshGeometry3DHitTestResult prMeshHit &&
                _planarRegionPickTargets.TryGetValue(prMeshHit.VisualHit, out var prTag))
                planarRegionHit = prTag;
            return HitTestResultBehavior.Continue;
        }

        VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(position));
        // Узел — лучом по сферам; нет узла — стержень по экранному расстоянию.
        if (!hits.Any(h => h.IsNode) && BarAt(vm, position) is { } barTag) hits.Add((false, barTag));
        if (hits.Count == 0)
        {
            VisualTreeHelper.HitTest(viewport, null, PlanarRegionCallback, new PointHitTestParameters(position));
            if (planarRegionHit != null && !_createPlateMode && !_createWallMode && !_createSpatialPlateMode && !_createBarMode)
                selection.ToggleElement(planarRegionHit, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            return;
        }

        var pick = hits.FirstOrDefault(h => h.IsNode);
        if (pick.Tag == null) pick = hits[0];

        if (_createPlateMode || _createWallMode || _createSpatialPlateMode)
        {
            if (!pick.IsNode) return;
            if (!_pendingFrameNodes.Contains(pick.Tag)) _pendingFrameNodes.Add(pick.Tag);
            if (_pendingFrameNodes.Count < RequiredFrameNodeCount) return;

            if (_createPlateMode) PlateFrameRequested?.Invoke(_pendingFrameNodes[0]);
            else if (_createWallMode) WallFrameRequested?.Invoke(_pendingFrameNodes[0], _pendingFrameNodes[1]);
            else SpatialPlateFrameRequested?.Invoke(_pendingFrameNodes[0], _pendingFrameNodes[1], _pendingFrameNodes[2]);

            _pendingFrameNodes.Clear();
            return;
        }

        if (_createBarMode)
        {
            if (!pick.IsNode) return;
            if (_pendingBarFirstNode == null)
            {
                _pendingBarFirstNode = pick.Tag;
                UpdateGroundPlane();
                BuildEditProxies();
            }
            else if (_pendingBarFirstNode != pick.Tag)
            {
                BarCreateRequested?.Invoke(_pendingBarFirstNode, pick.Tag);
                _pendingBarFirstNode = pick.Tag;
                UpdateGroundPlane();
                ClearRubberBand();
            }
            return;
        }

        bool additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (pick.IsNode && vm.MeshIsSchema) SelectNodes([pick.Tag], true, additive);
        else if (pick.IsNode) selection.ToggleNode(pick.Tag, additive);
        else selection.ToggleElement(pick.Tag, additive);
    }

    DateTime _lastMosaicHover;

    /// <summary>Значение КЭ под курсором — в подсказку у курсора и в легенду мозаики (только пластины).</summary>
    void UpdateMosaicHover(MouseEventArgs e)
    {
        if (VM is not { } vm) return;
        if (vm.MosaicShellMeshes.Count == 0 && vm.MosaicBarSegments.Count == 0)
        {
            vm.Mosaic.SetHover(null);
            PlaceMosaicHoverTip(vm, e);
            return;
        }
        // Перебор треугольников сцены на каждое движение мыши заметен на больших схемах.
        var now = DateTime.UtcNow;
        if ((now - _lastMosaicHover).TotalMilliseconds < 40) { PlaceMosaicHoverTip(vm, e); return; }
        _lastMosaicHover = now;

        vm.Mosaic.SetHover(MosaicElementAt(vm, e.GetPosition(viewport)));
        PlaceMosaicHoverTip(vm, e);
    }

    /// <summary>КЭ мозаики под точкой экрана; null — нет.</summary>
    string? MosaicElementAt(Fem3DVM vm, Point position)
    {
        if (vm.MosaicBarSegments.Count > 0)
        {
            // Стержень под курсором; если его нет, а пластины тоже раскрашены (результат расчёта) — ищется пластина.
            string? bar = SegmentTagNear(vm.MosaicBarSegments, position);
            if (bar != null || vm.MosaicShellMeshes.Count == 0) return bar;
        }

        string? tag = null;
        HitTestResultBehavior Callback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult hit &&
                vm.ShellTagAt(hit.MeshHit, hit.VertexIndex1) is { } found)
            {
                tag = found;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(position));
        return tag;
    }

    /// <summary>
    /// Мозаика Кисп проверки вне режима редактирования (меню редактирования нет): меню КЭ под курсором — только
    /// «Создать задачу по проверке». False — мозаика не про проверку, под курсором нет КЭ или задач по нему нет.
    /// </summary>
    bool ShowCheckRowTaskMenu(Fem3DVM vm, MouseButtonEventArgs e)
    {
        if (vm.Mosaic.ShownCheck == null || MosaicElementAt(vm, e.GetPosition(viewport)) is not { } elemTag
            || CheckRowTaskMenu(vm, [elemTag]) is not { } item) return false;
        var menu = new ContextMenu { PlacementTarget = viewport };
        menu.Items.Add(new MenuItem { Header = $"{Loc.S("MosaicElement")} {elemTag}", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        menu.Items.Add(item);
        menu.IsOpen = true;
        e.Handled = true;
        return true;
    }

    const string CheckTaskItemMarker = "fem-check-task-item";

    /// <summary>
    /// Подменю «Создать задачу по проверке»: посчитанные проверки схемы, у которых есть строки выбранных КЭ, — задача
    /// по определяющей строке КЭ (выбранных КЭ), а у одного КЭ из КонЭ с несколькими КЭ — ещё и по КонЭ целиком
    /// (худшая строка всех его КЭ). Null — таких проверок нет.
    /// </summary>
    MenuItem? CheckRowTaskMenu(Fem3DVM vm, IReadOnlyList<string> elemTags)
    {
        if (Application.Current?.MainWindow?.DataContext is not AppViewModel app) return null;
        static List<int> Nums(IEnumerable<string> tags) =>
            tags.Select(t => int.TryParse(t, out int n) ? n : (int?)null).OfType<int>().Distinct().ToList();
        var nums = Nums(elemTags);
        if (nums.Count == 0) return null;
        var member = elemTags.Count == 1 ? vm.MemberOfMeshElement(elemTags[0]) : null;

        var root = new MenuItem { Header = Loc.S("FemCheckRowTaskMenu"), Tag = CheckTaskItemMarker };
        foreach (var check in app.db.FemChecks.Where(c => c.SchemaId == vm.SchemaId && c.ResultId != null))
        {
            int resultId = check.ResultId!.Value;
            if (!nums.Any(n => app.db.CountFemCheckRows(resultId, n) > 0)) continue;
            void Add(string what, IReadOnlyList<int> elems)
            {
                var item = new MenuItem { Header = $"{check.DisplayTag}: {what}" };
                item.Click += (_, _) =>
                {
                    var rows = elems.SelectMany(n => app.db.GetFemCheckRows(resultId, n));
                    if (FemCheckRunner.GoverningRow(rows) is { } row)
                        BatchRowTask.CreateAndRun(app, check, FemCheckRowKey.Of(row));
                    else
                        MessageBox.Show(Loc.S("FemCheckRowTaskNoRows"), check.DisplayTag,
                            MessageBoxButton.OK, MessageBoxImage.Information);
                };
                root.Items.Add(item);
            }
            Add(elemTags.Count == 1
                ? string.Format(Loc.S("FemCheckRowTaskGoverningElement"), elemTags[0])
                : string.Format(Loc.S("FemCheckRowTaskGoverningSelected"), nums.Count), nums);
            if (member is { ElemTags.Count: > 1 } m)
                Add(string.Format(Loc.S("FemCheckRowTaskGoverningMember"), m.MemberTag, m.ElemTags.Count), Nums(m.ElemTags));
        }
        return root.Items.Count > 0 ? root : null;
    }

    /// <summary>Подменю задачи по проверке в многоразовое меню: прошлое убирается, новое — перед «Фрагментом».</summary>
    const string FieldItemMarker = "fem-field-item";

    /// <summary>
    /// «Назначить из таблицы точек…» на цели: КонЭ, КЭ и узлы сетки. Пункт прошлого показа меню убирается; без целей
    /// или вне программы — не добавляется.
    /// </summary>
    void AppendFieldMenu(ContextMenu menu, IReadOnlyCollection<string> memberTags, IReadOnlyCollection<string> elemTags,
        IReadOnlyCollection<string> nodeTags)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, FieldItemMarker)).ToList())
            menu.Items.Remove(old);
        if (VM is not { } vm || Application.Current?.MainWindow?.DataContext is not AppViewModel app) return;
        if (app.db.FemSchemas.FirstOrDefault(s => s.Id == vm.SchemaId) is not { } schema) return;
        var targets = new CScore.Fem.Fields.FemFieldTargets
        {
            MemberTags = [.. memberTags], ElemTags = [.. elemTags], NodeTags = [.. nodeTags],
        };
        if (targets.IsEmpty) return;
        var item = CommandIcons.Item("FemFieldAssign");
        item.Tag = FieldItemMarker;
        item.Click += (_, _) => app.CreateFemField(schema, targets);
        menu.Items.Add(new Separator { Tag = FieldItemMarker });
        menu.Items.Add(item);
    }

    void AppendCheckRowTaskMenu(ContextMenu menu, IReadOnlyList<string> elemTags)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, CheckTaskItemMarker)).ToList())
            menu.Items.Remove(old);
        if (VM is not { } vm || CheckRowTaskMenu(vm, elemTags) is not { } item) return;
        menu.Items.Add(new Separator { Tag = CheckTaskItemMarker });
        menu.Items.Add(item);
    }

    /// <summary>Стержень, ближайший к курсору на экране (не дальше нескольких пикселей); null — рядом нет.
    /// У линий нет заливки, поэтому вместо луча по сцене — расстояние до проекции стержня.</summary>
    string? SegmentTagNear(IReadOnlyList<(string Tag, Point3D P1, Point3D P2)> segments, Point cursor)
    {
        const double tolerance = 6;
        var transform = Viewport3DHelper.GetTotalTransform(viewport.Viewport);
        bool Project(Point3D p, out Point screen)
        {
            var q = transform.Transform(new Point4D(p.X, p.Y, p.Z, 1));
            screen = q.W > 1e-9 ? new Point(q.X / q.W, q.Y / q.W) : default;
            return q.W > 1e-9; // точка за камерой
        }

        string? best = null;
        double bestDistance = tolerance;
        foreach (var (tag, p1, p2) in segments)
        {
            if (!Project(p1, out var a) || !Project(p2, out var b)) continue;
            var ab = b - a;
            double length2 = ab.LengthSquared;
            double t = length2 > 1e-9 ? Math.Clamp(Vector.Multiply(cursor - a, ab) / length2, 0, 1) : 0;
            double distance = (cursor - (a + ab * t)).Length;
            if (distance <= bestDistance) { bestDistance = distance; best = tag; }
        }
        return best;
    }

    /// <summary>Подсказка со значением КЭ следует за курсором; у правого и нижнего края — по другую сторону от него.</summary>
    void PlaceMosaicHoverTip(Fem3DVM vm, MouseEventArgs e)
    {
        if (vm.Mosaic.HoverText.Length == 0) { mosaicHoverTip.Visibility = Visibility.Collapsed; return; }
        mosaicHoverTip.Visibility = Visibility.Visible;
        mosaicHoverTip.UpdateLayout();
        var p = e.GetPosition(viewport);
        double x = p.X + 14, y = p.Y + 18;
        if (x + mosaicHoverTip.ActualWidth > viewport.ActualWidth) x = p.X - 6 - mosaicHoverTip.ActualWidth;
        if (y + mosaicHoverTip.ActualHeight > viewport.ActualHeight) y = p.Y - 6 - mosaicHoverTip.ActualHeight;
        mosaicHoverTip.Margin = new Thickness(Math.Max(0, x), Math.Max(0, y), 0, 0);
    }

    void Viewport_MouseLeave(object sender, MouseEventArgs e)
    {
        VM?.Mosaic.SetHover(null);
        mosaicHoverTip.Visibility = Visibility.Collapsed;
        fragmentCutTip.Visibility = Visibility.Collapsed;
        ClearBarHover();
    }

    void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        UpdateMosaicHover(e);
        if (!UpdateFragmentCutHover(e) && !UpdatePunchingJointHover(e) && !UpdateLimitHover(e)) fragmentCutTip.Visibility = Visibility.Collapsed;
        if (HandleTransformMove(e.GetPosition(viewport))) { ClearBarHover(); return; }
        if (HandleEdgePickMove(e.GetPosition(viewport))) { ClearBarHover(); return; }
        UpdateBarHover(e.GetPosition(viewport));

        if (VM is not { EditMode: true } vm || !_createBarMode || _pendingBarFirstNode == null)
        {
            ClearRubberBand();
            return;
        }

        var firstNode = vm.NodeProxies.FirstOrDefault(np => np.Tag == _pendingBarFirstNode);
        if (firstNode.Tag == null) return;

        if (!TryHitGroundPlane(e.GetPosition(viewport), out var endPoint))
        {
            ClearRubberBand();
            return;
        }

        if (_rubberBandVisual == null)
        {
            _rubberBandVisual = new LinesVisual3D { Color = Colors.Gold, Thickness = 2 };
            viewport.Children.Add(_rubberBandVisual);
        }
        else if (!viewport.Children.Contains(_rubberBandVisual))
        {
            viewport.Children.Add(_rubberBandVisual);
        }
        _rubberBandVisual.Points = new Point3DCollection([firstNode.Position, endPoint]);
    }

    // Сетка КЭ по умолчанию выключена: рёбра пластин большой импортированной схемы (сотни тысяч
    // отрезков) пересчитываются при каждом движении камеры и тормозят вращение. Выбор — на сеанс.
    static bool s_showGrid;

    LinesVisual3D? CreateShellEdgesVisual() => VM?.ShellEdgePoints is { Count: > 0 } edgePts
        ? new LinesVisual3D { Points = edgePts, Color = Colors.DimGray, Thickness = 0.5 }
        : null;

    void GridToggle(object sender, RoutedEventArgs e)
    {
        s_showGrid = showGridCheck.IsChecked == true;
        if (VM != null) VM.ShowShellEdges = s_showGrid;   // рёбра строятся при первом включении
        if (!IsLoaded) return;
        _shellEdgesVisual ??= CreateShellEdgesVisual();
        ApplyGridVisuals();
    }

    void ApplyGridVisuals()
    {
        FemGridVisuals.Apply(
            viewport.Children,
            showGridCheck.IsChecked == true && VM?.IsResultShown != true,
            _shellEdgesVisual,
            _meshVisual,
            _meshNodeGlyphVisual,
            _planarMeshEdgesVisual,
            _planarMeshNodeGlyphVisual);
    }

    void NodesToggle(object sender, RoutedEventArgs e)
    {
        if (VM?.EditMode == true)
        {
            // Прокси редактирования добавляются заново; полная пересборка возвращает mesh-слой поверх них.
            BuildVisuals();
            return;
        }

        if (_nodesVisual == null) return;
        if (showNodesCheck.IsChecked == true)
            viewport.Children.Add(_nodesVisual);
        else
            viewport.Children.Remove(_nodesVisual);
    }

    /// <summary>Включает общий показ сетки после построения расчётной сетки.</summary>
    public void ShowMeshOverlay() => showGridCheck.IsChecked = true;

    void ZoomExtents_Click(object sender, RoutedEventArgs e) => ZoomToModel();

    /// <summary>
    /// «Показать всё». Для ортогональной камеры Helix подгоняет только ширину кадра, а расстояние до центра
    /// оставляет прежним (у камеры по умолчанию ~26 м): на модели крупнее камера оказывалась внутри неё, и
    /// ближняя к зрителю часть срезалась плоскостью поперёк взгляда. Камера отводится за габарит модели —
    /// в ортогональной проекции расстояние на изображение не влияет.
    /// </summary>
    /// <summary>Модель вида, уже открытая фасадом (повторные вписывания направление взгляда не меняют).</summary>
    Fem3DVM? _facedVm;

    /// <summary>
    /// Плоская схема XZ (балка, рама, ферма) при первом вписывании открывается видом сбоку: взгляд вдоль +Y (с −Y),
    /// X вправо, Z вверх. Дальше пользователь вращает вид как обычно.
    /// </summary>
    void FaceFlatSchemaOnce(Fem3DVM vm)
    {
        if (ReferenceEquals(_facedVm, vm) || vm.TopologyNodes.Count == 0) return;
        _facedVm = vm;
        if (!CScore.Fem.FemViewPresets.IsPlaneXz(vm.TopologyNodes) || viewport.Camera is not ProjectionCamera camera) return;
        double d = Math.Max(camera.LookDirection.Length, 1);
        var target = camera.Position + camera.LookDirection;
        camera.LookDirection = new Vector3D(0, d, 0);
        camera.UpDirection = new Vector3D(0, 0, 1);
        camera.Position = target - camera.LookDirection;
    }

    void ZoomToModel()
    {
        // По фрагменту: тень скрытых в габарит не входит.
        var bounds = Rect3D.Empty;
        foreach (var child in viewport.Children)
            if (!_ghostVisuals.Contains(child) && !_gridVisuals.Contains(child) && !_punchingVisuals.Contains(child)) bounds.Union(Visual3DHelper.FindBounds(child, Transform3D.Identity));
        if (!bounds.IsEmpty && viewport.Camera is ProjectionCamera camera && camera.LookDirection.Length > 0)
        {
            double diagonal = new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ).Length;
            if (camera.LookDirection.Length < diagonal)
            {
                var target = camera.Position + camera.LookDirection;
                var look = camera.LookDirection;
                look.Normalize();
                camera.LookDirection = look * diagonal;
                camera.Position = target - camera.LookDirection;
            }
        }
        if (bounds.IsEmpty) viewport.ZoomExtents(500);
        else viewport.ZoomExtents(bounds, 500);
    }

    void CreateNodeFromPanel_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(createNodeXBox.Text, out var x)) return;
        if (!double.TryParse(createNodeYBox.Text, out var y)) return;
        if (!double.TryParse(createNodeZBox.Text, out var z)) return;
        NodeCreateRequested?.Invoke(new Point3D(x, y, z));
    }

    void CloseCreateNodePanel_Click(object sender, RoutedEventArgs e)
        => CreateNodeModeCloseRequested?.Invoke();

    public event Action? CreateNodeModeCloseRequested;

    void CloseCreateBarPanel_Click(object sender, RoutedEventArgs e)
        => CreateBarModeCloseRequested?.Invoke();

    public event Action? CreateBarModeCloseRequested;

    public void SetBarSectionItemsSource(System.Collections.IEnumerable? sections)
        => createBarSectionCombo.ItemsSource = sections;

    string? _pendingBarSectionTag;

    void CreateBarSectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (createBarSectionCombo.SelectedItem is CScore.CrossSection cs)
            _pendingBarSectionTag = cs.Tag;
        else
            _pendingBarSectionTag = null;
    }

    /// <summary>Тег сечения, выбранного в панели «Добавить элемент» (для применения при создании).</summary>
    public string? PendingBarSectionTag => _pendingBarSectionTag;

    void ShowContextMenuAt(MouseButtonEventArgs e)
    {
        // При показанном результате — меню результата; меню редактирования не открываются.
        if (VM is { } resultVm && PickableResult is { } result) { ShowResultContextMenu(resultVm, result, e); return; }
        // Мозаика Кисп проверки по КЭ: меню КЭ — задача по определяющей строке.
        if (VM is { EditMode: false } checkVm && ShowCheckRowTaskMenu(checkVm, e)) return;
        if (VM is { EditMode: false } scopeVm && ShowScopeMenu(scopeVm, e)) return;
        if (VM is not { EditMode: true } vm) return;
        if (_createBarMode) return;
        if (ShowEdgePickMenu(e)) return;

        var position = e.GetPosition(viewport);
        if (MeshPick)
        {
            ShowMeshContextMenu(vm, position, e);
            return;
        }

        (string NodeTag, int Dof)? kinematicHit = null;
        HitTestResultBehavior KinematicCallback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult meshHit &&
                _kinematicPickTargets.TryGetValue(meshHit.VisualHit, out var target))
            {
                kinematicHit = target;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, KinematicCallback, new PointHitTestParameters(position));
        if (kinematicHit is { } kinematicTarget)
        {
            _contextMenuKinematicTarget = kinematicTarget;
            _contextMenuLoadTarget = null;
            var kinematicMenu = (ContextMenu)Resources["LoadContextMenu"];
            kinematicMenu.PlacementTarget = viewport;
            kinematicMenu.IsOpen = true;
            e.Handled = true;
            return;
        }

        (bool IsNodeLoad, string Tag)? loadHit = null;
        HitTestResultBehavior LoadCallback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult meshHit &&
                _loadPickTargets.TryGetValue(meshHit.VisualHit, out var target))
            {
                loadHit = target;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, LoadCallback, new PointHitTestParameters(position));
        if (loadHit is { } loadTarget)
        {
            _contextMenuLoadTarget = loadTarget;
            _contextMenuKinematicTarget = null;
            var loadMenu = (ContextMenu)Resources["LoadContextMenu"];
            loadMenu.PlacementTarget = viewport;
            loadMenu.IsOpen = true;
            e.Handled = true;
            return;
        }

        (bool IsNode, string Tag)? hit = null;
        HitTestResultBehavior Callback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult meshHit &&
                TryGetPickTarget(meshHit, out var target))
            {
                hit = target;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(position));
        if (hit == null && BarAt(vm, position) is { } barTag) hit = (false, barTag);
        if (hit is { } target)
        {
            if (target.IsNode && vm.MeshIsSchema)
            {
                MeshNodeMenu(target.Tag, e);
                return;
            }
            _contextMenuTargetTag = target.Tag;
            var menu = (ContextMenu)Resources[target.IsNode ? "NodeContextMenu" : "MemberContextMenu"];
            if (!target.IsNode)
            {
                // «АЖТ примыкания…» — только у стержней; «Развернуть ось» — у стержней, «Сменить нормаль» — у пластин.
                var clicked = Editor?.Session.Members.FirstOrDefault(m => m.ElemTag == target.Tag);
                bool isBeam = clicked?.ElemType == "beam";
                foreach (var item in menu.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, "rigidJunction")))
                    item.Visibility = isBeam ? Visibility.Visible : Visibility.Collapsed;
                // «Шарниры концов…» — у стержней со своей сеткой (у импортной шарниры принадлежат КЭ).
                foreach (var item in menu.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, "releases")))
                    item.Visibility = isBeam && clicked is { IsMeshLocked: false } ? Visibility.Visible : Visibility.Collapsed;
                foreach (var item in menu.Items.OfType<MenuItem>())
                    if (Equals(item.Tag, "flipAxis") || Equals(item.Tag, "flipNormal"))
                        item.Visibility = (Equals(item.Tag, "flipAxis") ? clicked is { ElemType: "beam" or "truss" } : clicked is { ElemType: "shell" })
                            ? Visibility.Visible : Visibility.Collapsed;
                AppendMemberGroupItems(menu, target.Tag);
            }
            SetRemeshKeptVisibility(menu, target.IsNode ? [] : ClickedWithSelection(target.Tag));
            AppendCheckRowTaskMenu(menu, target.IsNode ? [] : vm.MeshElementsOf(target.Tag));
            AppendFieldMenu(menu, target.IsNode ? [] : ClickedWithSelection(target.Tag), [], []);
            AppendFragmentItems(menu, target.IsNode ? [] : ClickedWithSelection(target.Tag), meshElements: false);
            if (target.IsNode) AppendStoreyFragmentItem(menu, ClickedNodeWithSelection(target.Tag), [], [], []);
            else AppendStoreyFragmentItem(menu, [], ClickedWithSelection(target.Tag), [], []);
            if (!target.IsNode) AppendElementFragmentItem(menu, ClickedWithSelection(target.Tag));
            menu.PlacementTarget = viewport;
            menu.IsOpen = true;
            e.Handled = true;
            return;
        }

        string? planarRegionHit = null;
        HitTestResultBehavior PlanarRegionCallback(HitTestResult prResult)
        {
            if (prResult is RayMeshGeometry3DHitTestResult prMeshHit &&
                _planarRegionPickTargets.TryGetValue(prMeshHit.VisualHit, out var prTag))
            {
                planarRegionHit = prTag;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, PlanarRegionCallback, new PointHitTestParameters(position));
        if (planarRegionHit is not { } prHitTag) return;

        _contextMenuTargetTag = prHitTag;
        var prMenu = (ContextMenu)Resources["PlanarRegionContextMenu"];
        AppendMemberGroupItems(prMenu, prHitTag);
        SetRemeshKeptVisibility(prMenu, ClickedWithSelection(prHitTag));
        AppendCheckRowTaskMenu(prMenu, vm.MeshElementsOf(prHitTag));
        AppendFieldMenu(prMenu, ClickedWithSelection(prHitTag), [], []);
        AppendFragmentItems(prMenu, ClickedWithSelection(prHitTag), meshElements: false);
        AppendStoreyFragmentItem(prMenu, [], ClickedWithSelection(prHitTag), [], []);
        AppendElementFragmentItem(prMenu, ClickedWithSelection(prHitTag));
        prMenu.PlacementTarget = viewport;
        prMenu.IsOpen = true;
        e.Handled = true;
    }

    // ── Фрагмент: изоляция и скрытие выбранного и групп ─────────────────────────────────────

    /// <summary>Тень скрытых показывается (выбор на сеанс).</summary>
    static bool s_showHiddenGhost = true;

    readonly List<Visual3D> _ghostVisuals = [];
    static readonly Color GhostLineColor = Color.FromArgb(90, 150, 150, 150);
    static readonly Color GhostShellColor = Color.FromArgb(28, 150, 150, 160);

    /// <summary>Фрагмент изменился — сцена собирается заново; камера остаётся, кроме «Показать только».</summary>
    void OnFragmentApplied(bool zoom)
    {
        if (VM is not { IsLoading: false }) return;
        BuildVisuals(zoom);
        UpdateFragmentButtons();
    }

    /// <summary>Тень скрытых фрагментом: бледные линии стержней и почти прозрачная заливка пластин, без выбора.</summary>
    void AddGhostVisuals()
    {
        foreach (var v in _ghostVisuals) viewport.Children.Remove(v);
        _ghostVisuals.Clear();
        ghostCheck.IsChecked = s_showHiddenGhost;
        shellDisplayBox.SelectedIndex = VM is { } current ? (int)current.ShellDisplay : 0;
        if (VM is not { } vm) return;
        var material = new DiffuseMaterial(new SolidColorBrush(GhostShellColor));
        // Пластины «тенью» — всегда, независимо от флажка тени фрагмента.
        foreach (var mesh in vm.ShellDisplayGhost)
            _ghostVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(mesh, material) { BackMaterial = material } });
        if (s_showHiddenGhost)
        {
            foreach (var mesh in vm.HiddenGhostShells)
                _ghostVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(mesh, material) { BackMaterial = material } });
            if (vm.HiddenGhostLines is { Count: > 0 } lines)
                _ghostVisuals.Add(new LinesVisual3D { Points = lines, Color = GhostLineColor, Thickness = 0.8 });
        }
        foreach (var v in _ghostVisuals) viewport.Children.Add(v);
    }

    void GhostToggle_Click(object sender, RoutedEventArgs e)
    {
        s_showHiddenGhost = ghostCheck.IsChecked == true;
        AddGhostVisuals();
    }

    /// <summary>Пластины: видны / тенью / скрыты — вид перестраивается (как при смене фрагмента), камера на месте.</summary>
    void ShellDisplay_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VM is not { } vm || shellDisplayBox.SelectedIndex < 0) return;
        var mode = (FemShellDisplay)shellDisplayBox.SelectedIndex;
        if (vm.ShellDisplay == mode) return;
        ClearBarHover();
        vm.ShellDisplay = mode;
    }

    /// <summary>Кнопки по выбранному — только где есть выбор (страница схемы) и что-то выбрано.</summary>
    void UpdateFragmentButtons()
    {
        var visibility = VM?.Selection != null || VM?.IsResultShown == true ? Visibility.Visible : Visibility.Collapsed;
        fragmentShowOnlyButton.Visibility = fragmentHideButton.Visibility = visibility;
        bool hasSelection = VM?.HasSelection == true;
        fragmentShowOnlyButton.IsEnabled = fragmentHideButton.IsEnabled = hasSelection;
    }

    void FragmentShowOnly_Click(object sender, RoutedEventArgs e) => VM?.ShowOnlySelection();

    void FragmentHide_Click(object sender, RoutedEventArgs e) => VM?.HideSelection();

    void FragmentInvert_Click(object sender, RoutedEventArgs e) => VM?.InvertFragment();

    void FragmentShowAll_Click(object sender, RoutedEventArgs e) => VM?.ShowAllFragment();

    /// <summary>Стрелки у списка форм потери устойчивости: предыдущая (Tag = −1) или следующая (Tag = 1) форма.</summary>
    void ModeStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: FemResultLayer layer } button) return;
        int delta = button.Tag as string == "-1" ? -1 : 1;
        layer.SelectedStepIndex = Math.Clamp(layer.SelectedStepIndex + delta, 0, layer.MaxStepIndex);
    }

    /// <summary>«⋯» строки шага: действия показанного результата (таблицы и графики — на показанном шаге, наборы усилий
    /// шага CSfea).</summary>
    /// <summary>«Таблица реакций»: окно таблиц результата на вкладке «Реакции» для показанного шага (загружения, комбинации).</summary>
    void ReactionTable_Click(object sender, RoutedEventArgs e)
    {
        if (VM?.Mosaic.ActiveResult is not { } result) return;
        (Application.Current?.MainWindow?.DataContext as AppViewModel)?.OpenFemAnalysisResultTables(result.Analysis,
            result.SelectedStepIndex, result.ShownKey, showReactions: true);
    }

    void ResultActions_Click(object sender, RoutedEventArgs e)
    {
        if (VM?.Mosaic.ActiveResult is not { } result || sender is not Button button) return;
        var app = Application.Current?.MainWindow?.DataContext as AppViewModel;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        var window = CommandIcons.Item("FemAnalysisResultWindow");
        window.IsEnabled = app != null;
        window.Click += (_, _) => app?.OpenFemAnalysisResultTables(result.Analysis, result.SelectedStepIndex, result.ShownKey);
        menu.Items.Add(window);
        if (result.Csfea is { } csfea)
        {
            var sets = CommandIcons.Apply(new MenuItem
            {
                Header = Loc.S("FemCsfeaCreateForceSets"), ToolTip = Loc.S("FemCsfeaCreateForceSetsTip"),
                IsEnabled = app != null && csfea.CanCreateForceSets,
            }, "FemCsfeaCreateForceSets");
            sets.Click += (_, _) => app?.SaveCsfeaStepForceSets(csfea);
            menu.Items.Add(sets);
            if (result.Selection.Elements.Count > 0)
                menu.Items.Add(CsfeaSelectedForceSetsItem(csfea, result, app));
            if (csfea.IsBatch)
                menu.Items.Add(CsfeaBatchForceSetsItem(csfea, result, app, selected: false));
            if (csfea.CanLinearOnStiffness)
            {
                var linear = CommandIcons.Apply(new MenuItem
                {
                    Header = Loc.S("FemCsfeaLinearOnStiffness"), ToolTip = csfea.LinearOnStiffnessTip,
                    IsEnabled = app != null && csfea.ShownStiffnessCandidate != null,
                }, "FemCsfeaLinearOnStiffness");
                ToolTipService.SetShowOnDisabled(linear, true);
                linear.Click += (_, _) => app?.NewLinearOnStiffness(csfea);
                menu.Items.Add(linear);
            }
        }
        menu.IsOpen = true;
    }

    /// <summary>
    /// «Наборы по вариантам…» пакета CSfea: диалог групп и охвата; выбор результата передаётся (охват «Выбранное»
    /// предустановлен), <paramref name="selected"/> — подпись с числом выбранных КЭ (контекстное меню выбора).
    /// </summary>
    static MenuItem CsfeaBatchForceSetsItem(FemCsfeaResultVM csfea, FemResultLayer layer, AppViewModel? app, bool selected)
    {
        var selection = layer.Selection;
        var item = CommandIcons.Apply(new MenuItem
        {
            Header = selected
                ? string.Format(CultureInfo.CurrentCulture, Loc.S("FemCsfeaBatchForceSetsSelected"), selection.Elements.Count)
                : Loc.S("FemCsfeaBatchForceSets"),
            ToolTip = Loc.S("FemCsfeaBatchForceSetsTip"),
            IsEnabled = app != null && csfea.CanCreateBatchForceSets,
        }, "FemCsfeaBatchForceSets");
        item.Click += (_, _) => app?.CreateCsfeaBatchForceSets(csfea, CsfeaScope(csfea, selection, app));
        return item;
    }

    /// <summary>«Наборы усилий по выбранным (N КЭ)»: наборы показанного шага CSfea только по выбранным КЭ результата.</summary>
    static MenuItem CsfeaSelectedForceSetsItem(FemCsfeaResultVM csfea, FemResultLayer layer, AppViewModel? app)
    {
        var selection = layer.Selection;
        var item = CommandIcons.Apply(new MenuItem
        {
            Header = string.Format(CultureInfo.CurrentCulture, Loc.S("FemCsfeaCreateForceSetsSelected"), selection.Elements.Count),
            ToolTip = Loc.S("FemCsfeaCreateForceSetsSelectedTip"),
            IsEnabled = app != null && csfea.CanCreateForceSets,
        }, "FemCsfeaCreateForceSetsSelected");
        item.Click += (_, _) =>
        {
            if (CsfeaScope(csfea, selection, app) is { } scope)
                app?.SaveCsfeaStepForceSets(csfea, scope);
        };
        return item;
    }

    /// <summary>Охват наборов CSfea по выбору результата; все выбранные КЭ одного КонЭ — наборы привязываются к нему.</summary>
    static Services.FemCsfeaForceSetScope? CsfeaScope(FemCsfeaResultVM csfea, FemResultSelection selection, AppViewModel? app)
    {
        var member = selection.SoleMember is { } tag && app != null
            ? app.db.GetFemMembers(csfea.Schema.Id).FirstOrDefault(m => m.ElemTag.Trim() == tag)
            : null;
        return Services.FemCsfeaForceSetScope.FromSelection(selection.Elements, selection.Members, member);
    }

    /// <summary>Группы схемы: «Показать только», «Скрыть», «Показать» для каждой (список — при открытии).</summary>
    void FragmentGroupsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, fragmentGroupsMenu)) return;
        fragmentGroupsMenu.Items.Clear();
        if (VM is not { } vm) return;
        var groups = vm.FragmentGroups;
        if (groups.Count == 0)
        {
            fragmentGroupsMenu.Items.Add(new MenuItem { Header = Loc.S("Fem3DFragmentNoGroups"), IsEnabled = false });
            return;
        }
        foreach (var group in groups.OrderBy(g => g.IsMeshGroup).ThenBy(g => g.Tag, StringComparer.CurrentCultureIgnoreCase))
        {
            string itemKey = group.IsMeshGroup ? "Fem3DFragmentMeshGroupItem" : "Fem3DFragmentMembersGroupItem";
            var item = CommandIcons.Apply(new MenuItem { Header = string.Format(Loc.S(itemKey), group.Tag) }, itemKey);
            foreach (var (key, action) in FragmentActions)
            {
                var sub = CommandIcons.Item(key);
                sub.Click += (_, _) => vm.ApplyGroupFragment(group, action);
                item.Items.Add(sub);
            }
            fragmentGroupsMenu.Items.Add(item);
        }
    }

    static readonly (string Key, FemFragmentAction Action)[] FragmentActions =
    [
        ("Fem3DFragmentShowOnlyCtx", FemFragmentAction.ShowOnly),
        ("Fem3DFragmentHideCtx", FemFragmentAction.Hide),
        ("Fem3DFragmentShowCtx", FemFragmentAction.Show),
    ];

    const string FragmentItemMarker = "fem-fragment-item";

    /// <summary>«Показать только» и «Скрыть» в меню элемента: для выделения, если щёлкнутый в нём, иначе для него одного.
    /// Пункты прошлого показа меню убираются.</summary>
    void AppendFragmentItems(ContextMenu menu, IReadOnlyCollection<string> tags, bool meshElements, bool separator = true)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, FragmentItemMarker)).ToList())
            menu.Items.Remove(old);
        if (VM is not { } vm || tags.Count == 0) return;
        if (separator) menu.Items.Add(new Separator { Tag = FragmentItemMarker });
        foreach (var (key, action) in FragmentActions.Take(2))
        {
            var item = CommandIcons.Apply(
                new MenuItem { Header = string.Format(Loc.S(key + "N"), tags.Count), Tag = FragmentItemMarker }, key);
            item.Click += (_, _) => vm.FragmentElements(tags, meshElements, action);
            menu.Items.Add(item);
        }
    }

    const string StoreyFragmentItemMarker = "fem-storey-fragment-item";

    /// <summary>«Фрагмент этажа по перекрытию…» в меню редактора: отметка перекрытия — по переданному выделению.
    /// Пункт прошлого показа меню убирается.</summary>
    void AppendStoreyFragmentItem(ContextMenu menu, IReadOnlyCollection<string> nodeTags, IReadOnlyCollection<string> memberTags,
        IReadOnlyCollection<string> meshElemTags, IReadOnlyCollection<string> meshNodeTags)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, StoreyFragmentItemMarker)).ToList())
            menu.Items.Remove(old);
        if (Editor is not { } editor) return;
        menu.Items.Add(new Separator { Tag = StoreyFragmentItemMarker });
        var item = CommandIcons.Apply(
            new MenuItem { Header = Loc.S("Fem3DStoreyFragmentCtx"), Tag = StoreyFragmentItemMarker }, "Fem3DStoreyFragmentCtx");
        item.Click += (_, _) => editor.BuildStoreyFragmentFromSelection(nodeTags, memberTags, meshElemTags, meshNodeTags);
        menu.Items.Add(item);
    }

    /// <summary>
    /// «Фрагмент вокруг элементов…» после пункта этажного фрагмента: активен, если среди щёлкнутого и выделенных КонЭ есть
    /// вертикальная колонна или стена. Пункт прошлого показа меню убирается (метка — та же, что у этажного).
    /// </summary>
    void AppendElementFragmentItem(ContextMenu menu, IReadOnlyCollection<string> memberTags)
    {
        if (Editor is not { } editor) return;
        var item = CommandIcons.Apply(
            new MenuItem { Header = Loc.S("Fem3DElementFragmentCtx"), Tag = StoreyFragmentItemMarker }, "Fem3DElementFragmentCtx");
        item.IsEnabled = editor.HasVerticalMembers(memberTags);
        item.Click += (_, _) => editor.BuildElementFragmentFromSelection(memberTags);
        menu.Items.Add(item);
    }

    /// <summary>Щёлкнутый узел и выделенные вместе с ним.</summary>
    IReadOnlyCollection<string> ClickedNodeWithSelection(string clickedTag)
    {
        var selected = Editor?.Selection.SelectedNodeTags;
        return selected != null && selected.Contains(clickedTag) ? [.. selected] : [clickedTag];
    }

    /// <summary>Щёлкнутый КонЭ и выделенные вместе с ним.</summary>
    IReadOnlyCollection<string> ClickedWithSelection(string clickedTag)
    {
        var selected = Editor?.Selection.SelectedElemTags;
        return selected != null && selected.Contains(clickedTag) ? [.. selected] : [clickedTag];
    }

    // ── Выбор КЭ импортированной сетки и команды групп ──────────────────────────────────────

    readonly List<Visual3D> _meshSelectionVisuals = [];

    /// <summary>Сдвиг заливки выбранных пластин от плоскости подложки, м.</summary>
    const double MeshSelectionOffset = 0.01;

    /// <summary>Выбор КЭ сетки включён и в схеме есть что выбирать.</summary>
    bool MeshPick => meshPickCheck.IsChecked == true && VM is { EditMode: true, HasPickableMesh: true };

    /// <summary>Кнопка режима видна, только если в схеме есть импортированная сетка. По умолчанию режим выключен.</summary>
    void UpdateMeshPickToggle() =>
        meshPickCheck.Visibility = VM is { EditMode: true, HasPickableMesh: true } ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Смена режима — выделение другого вида снимается.</summary>
    void MeshPickToggle_Click(object sender, RoutedEventArgs e) => Editor?.Selection.Clear();

    /// <summary>Пункт контекстного меню КонЭ «Шаг сетки…»: локальный шаг щёлкнутого элемента (и выделенных
    /// вместе с ним КонЭ).</summary>
    public event Action<string>? MemberMeshStepRequested;

    void MemberMeshStepCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberMeshStepRequested?.Invoke(tag);
    }

    /// <summary>Пункт «Перестроить сетку КонЭ» — у КонЭ фрагмента с сохранённой сеткой родителя (щёлкнутого и выделенных
    /// вместе с ним).</summary>
    public event Action<string>? MemberRemeshKeptRequested;

    void MemberRemeshKeptCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberRemeshKeptRequested?.Invoke(tag);
    }

    void SetRemeshKeptVisibility(ContextMenu menu, IReadOnlyCollection<string> memberTags)
    {
        bool visible = memberTags.Count > 0 && Editor?.KeptMeshMembers(memberTags).Count > 0;
        foreach (var item in menu.Items.OfType<MenuItem>().Where(i => Equals(i.Tag, "remeshKept")))
            item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Пункт контекстного меню стержня «АЖТ примыкания…»: параметры щёлкнутого стержня (и выделенных вместе
    /// с ним стержней).</summary>
    public event Action<string>? MemberRigidJunctionRequested;

    void MemberRigidJunctionCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberRigidJunctionRequested?.Invoke(tag);
    }

    /// <summary>Пункт контекстного меню стержня «Шарниры концов…»: щёлкнутый стержень (и выделенные вместе с ним).</summary>
    public event Action<string>? MemberReleasesRequested;

    void MemberReleasesCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberReleasesRequested?.Invoke(tag);
    }

    /// <summary>КЭ сетки под курсором: стержень рядом с курсором, иначе пластина под лучом.</summary>
    string? MeshElementAt(Fem3DVM vm, Point position)
    {
        if (SegmentTagNear(vm.MeshPickBars, position) is { } bar) return bar;
        string? shell = null;
        HitTestResultBehavior Callback(HitTestResult result)
        {
            if (result is RayMeshGeometry3DHitTestResult hit && vm.MeshShellTagAt(hit.MeshHit, hit.VertexIndex1) is { } found)
            {
                shell = found;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }
        VisualTreeHelper.HitTest(viewport, null, Callback, new PointHitTestParameters(position));
        return shell;
    }

    void AddMeshSelectionVisuals(Fem3DVM vm)
    {
        if (vm.Selection?.SelectedMeshNodeTags is { Count: > 0 } meshNodes
            && vm.MeshNodeSelectionPoints(meshNodes) is { Count: > 0 } points)
        {
            var nodesVisual = new PointsVisual3D { Points = points, Color = Colors.OrangeRed, Size = 7 };
            _meshSelectionVisuals.Add(nodesVisual);
            viewport.Children.Add(nodesVisual);
        }
        if (vm.Selection?.SelectedMeshElemTags is not { Count: > 0 } tags) return;
        var (bars, shells, outlines) = vm.MeshSelectionGeometry(tags, MeshSelectionOffset);
        if (shells != null)
        {
            var material = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(200, 255, 69, 0)));
            _meshSelectionVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(shells, material) { BackMaterial = material } });
        }
        if (outlines.Count > 0)
            _meshSelectionVisuals.Add(new LinesVisual3D { Points = outlines, Color = Colors.OrangeRed, Thickness = 2 });
        if (bars.Count > 0)
        {
            _meshSelectionVisuals.Add(new LinesVisual3D { Points = bars, Color = Colors.OrangeRed, Thickness = 4 });
            // Концы выбранных стержней — точками: короткие стержни (шарниры из дерева) иначе теряются на схеме.
            _meshSelectionVisuals.Add(new PointsVisual3D { Points = bars, Color = Colors.OrangeRed, Size = 7 });
        }
        foreach (var visual in _meshSelectionVisuals) viewport.Children.Add(visual);
    }

    /// <summary>ПКМ в режиме КЭ сетки: по КЭ — меню групп КЭ (невыделенный КЭ сначала выделяется);
    /// по пустому месту — жест вращения.</summary>
    void ShowMeshContextMenu(Fem3DVM vm, Point position, MouseButtonEventArgs e)
    {
        if (vm.Selection is not { } selection || MeshElementAt(vm, position) is not { } tag) return;
        if (!selection.SelectedMeshElemTags.Contains(tag)) selection.ToggleMeshElement(tag, additive: false);
        var menu = new ContextMenu { PlacementTarget = viewport };
        AppendGroupItems(menu, FemMemberGroup.KindMesh, [.. selection.SelectedMeshElemTags]);
        menu.Items.Add(new Separator());
        if (Editor is { } editor)
        {
            List<string> tags = [.. selection.SelectedMeshElemTags];
            var members = CommandIcons.Apply(
                new MenuItem { Header = string.Format(Loc.S("Fem3DMeshMembersFromSelection"), tags.Count) },
                "Fem3DMeshMembersFromSelection");
            members.Click += (_, _) => editor.CreateMembersFromMeshElements(tags);
            menu.Items.Add(members);
            menu.Items.Add(new Separator());
        }
        if (CheckRowTaskMenu(vm, [.. selection.SelectedMeshElemTags]) is { } checkTask)
        {
            menu.Items.Add(checkTask);
            menu.Items.Add(new Separator());
        }
        AppendFieldMenu(menu, [], [.. selection.SelectedMeshElemTags], [.. selection.SelectedMeshNodeTags]);
        if (menu.Items.Count > 0 && menu.Items[^1] is MenuItem) menu.Items.Add(new Separator());
        AppendFragmentItems(menu, [.. selection.SelectedMeshElemTags], meshElements: true, separator: false);
        AppendStoreyFragmentItem(menu, [], [], [.. selection.SelectedMeshElemTags], [.. selection.SelectedMeshNodeTags]);
        menu.Items.Add(new Separator());
        var clear = CommandIcons.Item("Fem3DClearSelection");
        clear.Click += (_, _) => selection.Clear();
        menu.Items.Add(clear);
        menu.IsOpen = true;
        e.Handled = true;
    }

    const string GroupItemMarker = "fem-group-item";

    /// <summary>Команды групп КонЭ в меню элемента: для выделения, если щёлкнутый элемент в нём, иначе для него
    /// одного. Пункты прошлого показа меню убираются.</summary>
    void AppendMemberGroupItems(ContextMenu menu, string clickedTag)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, GroupItemMarker)).ToList())
            menu.Items.Remove(old);
        if (Editor is not { } editor) return;
        var selected = editor.Selection.SelectedElemTags;
        IEnumerable<string> tags = selected.Contains(clickedTag) ? selected : [clickedTag];
        // Только конструктивные элементы сеанса (у схемы без конструктивного слоя стержни — это КЭ сетки).
        var members = editor.Session.Members.Select(m => m.ElemTag).ToHashSet(StringComparer.Ordinal);
        var memberTags = tags.Where(members.Contains).ToList();
        if (memberTags.Count == 0) return;
        menu.Items.Add(new Separator { Tag = GroupItemMarker });
        AppendGroupItems(menu, FemMemberGroup.KindMembers, memberTags, GroupItemMarker);
    }

    /// <summary>«Группа … из выделенных…», «Добавить в группу ▸», «Убрать из группы ▸» — через сеанс редактора
    /// (с отменой; сохраняются вместе со схемой).</summary>
    void AppendGroupItems(ContextMenu menu, string kind, IReadOnlyList<string> tags, string? marker = null)
    {
        if (Editor is not { } editor || tags.Count == 0) return;
        bool isMesh = kind == FemMemberGroup.KindMesh;

        string createKey = isMesh ? "Fem3DMeshGroupFromSelection" : "Fem3DMembersGroupFromSelection";
        var create = CommandIcons.Apply(
            new MenuItem { Header = string.Format(Loc.S(createKey), tags.Count), Tag = marker }, createKey);
        create.Click += (_, _) => CreateGroup(editor, kind, tags);
        menu.Items.Add(create);

        var add = CommandIcons.Item("Fem3DGroupAddTo");
        add.Tag = marker;
        FemGroupMenus.FillAdd(add.Items, editor.GroupsOfKind(kind), kind, tags,
            group => editor.EditGroupTags(group, tags, remove: false));
        menu.Items.Add(add);

        var remove = CommandIcons.Item("Fem3DGroupRemoveFrom");
        remove.Tag = marker;
        FemGroupMenus.FillRemove(remove.Items, editor.GroupsOfKind(kind), tags,
            group => editor.EditGroupTags(group, tags, remove: true));
        menu.Items.Add(remove);
    }

    /// <summary>Диалог имени и типа новой группы; группа из одного КонЭ по умолчанию называется по нему.</summary>
    void CreateGroup(FemSchemaEditorVM editor, string kind, IReadOnlyList<string> tags)
    {
        bool isMesh = kind == FemMemberGroup.KindMesh;
        bool countedName = isMesh || tags.Count != 1;
        string defaultTag = countedName ? FemGroupComposition.DefaultTag(kind, tags.Count) : tags[0];
        var dialog = new FemMemberDialog("", defaultTag, null, showRange: false,
            title: Loc.S(isMesh ? "FemMeshGroupDlgTitle" : "FemMembersGroupDlgTitle"))
        {
            Owner = Window.GetWindow(this),
        };
        if (dialog.ShowDialog() != true) return;
        // Имя по умолчанию не трогали — пусть оно посчитается по фактическому составу.
        string? tag = countedName && dialog.MemberTag == defaultTag ? null : dialog.MemberTag;
        if (editor.CreateGroup(kind, tags, tag, dialog.MemberType) == null)
            MessageBox.Show(Window.GetWindow(this), Loc.S("FemGroupNoneAccepted"), Loc.S("FemGroupCreateTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void LoadEditCtx_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor) return;
        if (VM?.SelectedDiagramLoadSource?.LoadCase is { } loadCase)
            editor.SelectedLoadCase = loadCase;

        if (_contextMenuKinematicTarget is { } kinematicTarget)
        {
            OpenKinematicLoadDialog(null, kinematicTarget.NodeTag);
            return;
        }
        if (_contextMenuLoadTarget is not { } target) return;
        if (target.IsNodeLoad) OpenNodeLoadDialog(null, target.Tag);
        else OpenMemberLoadDialog(null, target.Tag);
    }

    void LoadDeleteCtx_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor || VM?.SelectedDiagramLoadSource?.LoadCase is not { } loadCase) return;

        if (_contextMenuKinematicTarget is { } kinematicTarget)
        {
            var kinematicNode = editor.Session.Nodes.FirstOrDefault(n => n.NodeTag == kinematicTarget.NodeTag);
            if (kinematicNode != null) editor.DeleteKinematicLoad(kinematicNode, loadCase, kinematicTarget.Dof);
            return;
        }
        if (_contextMenuLoadTarget is not { } target) return;

        if (target.IsNodeLoad)
        {
            var node = editor.Session.Nodes.FirstOrDefault(n => n.NodeTag == target.Tag);
            if (node != null) editor.DeleteNodeLoad(node, loadCase);
        }
        else
        {
            var member = editor.Session.Members.FirstOrDefault(m => m.ElemTag == target.Tag);
            if (member != null) editor.DeleteMemberLoad(member, loadCase);
        }
    }

    void MemberDeleteCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberDeleteRequested?.Invoke(tag);
    }

    /// <summary>«Развернуть ось» / «Сменить нормаль»: щёлкнутый КонЭ; если он выделен — все выделенные (стержни и пластины).</summary>
    void MemberFlipCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MembersFlipRequested?.Invoke(ClickedWithSelection(tag));
    }

    void PlanarRegionEditCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        PlanarRegionEditRequested?.Invoke(tag);
    }

    void PlanarRegionDeleteCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        PlanarRegionDeleteRequested?.Invoke(tag);
    }

    void MemberSplitCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberSplitRequested?.Invoke(tag);
    }

    void MemberSectionCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberSectionEditRequested?.Invoke(tag);
    }

    void MemberPropertiesCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberPropertiesRequested?.Invoke(tag);
    }

    void MemberRotationCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberRotationRequested?.Invoke(tag);
    }

    void MemberForcesCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        MemberForcesRequested?.Invoke(tag);
    }

    void NodeLoadTool_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor) return;
        if (editor.Selection.SelectedMeshNodeTags.Count > 0)
            new FemNodeLoadDialog([], editor, [.. editor.Selection.SelectedMeshNodeTags]) { Owner = Window.GetWindow(this) }.ShowDialog();
        else OpenNodeLoadDialog(editor.Selection.SelectedNodeTags, null);
    }

    void KinematicLoadTool_Click(object sender, RoutedEventArgs e)
        => OpenKinematicLoadDialog(Editor?.Selection?.SelectedNodeTags, null);

    void MemberLoadTool_Click(object sender, RoutedEventArgs e)
        => OpenMemberLoadDialog(Editor?.Selection?.SelectedElemTags, null);

    void NodeLoadCtx_Click(object sender, RoutedEventArgs e)
        => OpenNodeLoadDialog(_contextMenuTargetTag is { } tag && Editor?.Selection.SelectedNodeTags.Contains(tag) == true
            ? Editor.Selection.SelectedNodeTags : null, _contextMenuTargetTag);

    void KinematicLoadCtx_Click(object sender, RoutedEventArgs e)
        => OpenKinematicLoadDialog(null, _contextMenuTargetTag);

    void MemberLoadCtx_Click(object sender, RoutedEventArgs e)
        => OpenMemberLoadDialog(null, _contextMenuTargetTag);

    void OpenNodeLoadDialog(IEnumerable<string>? selectedTags, string? contextTag)
    {
        if (Editor is not { } editor) return;
        var tags = selectedTags?.ToHashSet(StringComparer.Ordinal) ?? [];
        if (tags.Count == 0 && contextTag is { } tag) tags.Add(tag);
        var nodes = editor.Session.Nodes.Where(node => tags.Contains(node.NodeTag)).ToList();
        if (nodes.Count == 0)
        {
            MessageBox.Show(Loc.S("FemNodeLoadSelectNodes"), Loc.S("FemNodeLoadToolTip"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new FemNodeLoadDialog(nodes, editor) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    /// <summary>Окно нагрузки из дерева: щёлкнутый узел или стержень; если он среди выделенных — всем выделенным.</summary>
    public void OpenLoadDialogFromTree(FemTreeLoadKind kind, string tag)
    {
        if (Editor is not { } editor) return;
        var selected = kind == FemTreeLoadKind.Member ? editor.Selection.SelectedElemTags : editor.Selection.SelectedNodeTags;
        IEnumerable<string> tags = selected.Contains(tag) ? selected.ToList() : [tag];
        switch (kind)
        {
            case FemTreeLoadKind.Node: OpenNodeLoadDialog(tags, tag); break;
            case FemTreeLoadKind.Kinematic: OpenKinematicLoadDialog(tags, tag); break;
            default: OpenMemberLoadDialog(tags, tag); break;
        }
    }

    void OpenKinematicLoadDialog(IEnumerable<string>? selectedTags, string? contextTag)
    {
        if (Editor is not { } editor) return;
        var tags = selectedTags?.ToHashSet(StringComparer.Ordinal) ?? [];
        if (tags.Count == 0 && contextTag is { } tag) tags.Add(tag);
        var nodes = editor.Session.Nodes.Where(node => tags.Contains(node.NodeTag)).ToList();
        if (nodes.Count == 0)
        {
            MessageBox.Show(Loc.S("FemNodeLoadSelectNodes"), Loc.S("FemKinematicLoadToolTip"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new FemKinematicLoadDialog(nodes, editor) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    void OpenMemberLoadDialog(IEnumerable<string>? selectedTags, string? contextTag)
    {
        if (Editor is not { } editor) return;
        var tags = selectedTags?.ToHashSet(StringComparer.Ordinal) ?? [];
        if (tags.Count == 0 && contextTag is { } tag) tags.Add(tag);
        var members = editor.Session.Members
            .Where(member => member.ElemType == "beam" && tags.Contains(member.ElemTag)).ToList();
        if (members.Count == 0)
        {
            MessageBox.Show(Loc.S("FemMemberLoadSelectMembers"), Loc.S("FemMemberLoadToolTip"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new FemMemberLoadDialog(members, editor) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    public event Action<string>? MemberDeleteRequested;
    /// <summary>«Развернуть ось» / «Сменить нормаль» для КонЭ.</summary>
    public event Action<IReadOnlyCollection<string>>? MembersFlipRequested;
    public event Action<string>? MemberSplitRequested;
    public event Action<string>? MemberSectionEditRequested;
    public event Action<string>? MemberPropertiesRequested;
    public event Action<string>? MemberRotationRequested;
    public event Action<string>? MemberForcesRequested;

    void NodeMoveCtx_Click(object sender, RoutedEventArgs e) => TransformFromMenu(clickedIsNode: true, FemTransformKind.Move);
    void NodeCopyCtx_Click(object sender, RoutedEventArgs e) => TransformFromMenu(clickedIsNode: true, FemTransformKind.Copy);
    void MemberMoveCtx_Click(object sender, RoutedEventArgs e) => TransformFromMenu(clickedIsNode: false, FemTransformKind.Move);
    void MemberCopyCtx_Click(object sender, RoutedEventArgs e) => TransformFromMenu(clickedIsNode: false, FemTransformKind.Copy);

    /// <summary>«Переместить» / «Копировать» из меню узла или КонЭ: весь выбор (узлы и КонЭ), если щёлкнутый
    /// объект в нём, иначе только он (он же становится выбором).</summary>
    void TransformFromMenu(bool clickedIsNode, FemTransformKind kind)
    {
        if (_contextMenuTargetTag is not { } tag || Editor?.Selection is not { } selection) return;
        bool inSelection = clickedIsNode ? selection.SelectedNodeTags.Contains(tag) : selection.SelectedElemTags.Contains(tag);
        if (!inSelection)
        {
            if (clickedIsNode) selection.ToggleNode(tag, additive: false);
            else selection.ToggleElement(tag, additive: false);
        }
        StartTransform(kind, [.. selection.SelectedNodeTags], [.. selection.SelectedElemTags]);
    }

    /// <summary>
    /// «Закрепления и пружины…»: одна узловая связь выделенным узлам КонЭ (если щёлкнутый узел среди выделенных) или
    /// щёлкнутому — одной отменой. Начальные значения — общие у всех узлов, иначе пустые.
    /// </summary>
    void NodeBoundaryCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is { } tag) EditNodeBoundary(tag);
    }

    /// <summary>
    /// «Закрепления и пружины…» узла <paramref name="tag"/> (из 3D или дерева): если узел среди выделенных — всем
    /// выделенным узлам, иначе ему одному; разные у узлов значения остаются своими, одной отменой.
    /// </summary>
    public void EditNodeBoundary(string tag)
    {
        if (Editor is not { } editor) return;
        var selected = editor.Selection.SelectedNodeTags.ToHashSet(StringComparer.Ordinal);
        var tags = selected.Contains(tag) ? selected : [tag];
        var nodes = editor.Session.Nodes.Where(n => tags.Contains(n.NodeTag)).ToList();
        if (nodes.Count == 0) return;

        // Разные у узлов значения — «разные» поля окна: нетронутые остаются у каждого узла своими.
        var current = nodes.ToDictionary(n => n, n => (Mask: n.DofMask & CScore.Fem.FemBoundaryDofs.All,
            K: OpenCS.Services.FemBoundaryAuthoring.NodeStiffnesses(editor.Session, n.NodeTag)));
        var (fix, k) = OpenCS.Services.FemBoundaryAuthoring.Common(
            current.Values.Select(v => (v.Mask, (IReadOnlyList<double>)v.K)).ToList());
        var node0 = nodes[0];
        string header = nodes.Count == 1
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.S("FemMeshNodeBoundaryHeader"),
                node0.NodeTag, node0.X, node0.Y, node0.Z)
            : string.Format(Loc.S("FemNodeBoundaryNodesHeader"), FemBoundaryObjectList.FormatTags(nodes.Select(n => n.NodeTag)));
        var dialog = new FemMeshNodeBoundaryDialog(header, null, imported: false, fix, k) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        var commands = nodes
            .Select(n => (Node: n, Result: dialog.Apply(current[n].Mask, current[n].K)))
            .GroupBy(x => (x.Result.Mask, Key: string.Join(";", x.Result.K)))
            .Select(g => (CScore.Fem.Editing.IFemEditCommand)new CScore.Fem.Editing.SetNodeBoundaryCommand(
                g.Select(x => x.Node).ToList(), g.Key.Mask, g.First().Result.K))
            .ToList();
        editor.Session.Execute(commands.Count == 1 ? commands[0] : new CScore.Fem.Editing.CompositeFemCommand(commands));
        editor.RefreshCollections();
    }

    void NodePropertiesCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        NodePropertiesRequested?.Invoke(tag);
    }

    void NodeDeleteCtx_Click(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetTag is not { } tag) return;
        NodeDeleteRequested?.Invoke([tag]);
    }

    public event Action<string>? NodePropertiesRequested;
    public event Action<IReadOnlyList<string>>? NodeDeleteRequested;
}
