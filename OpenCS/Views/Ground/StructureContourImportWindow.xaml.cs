using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CScore.Import.Cad;
using CSground.Domain;
using CSground.Geometry;
using Microsoft.Win32;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Окно импорта замкнутых контуров сооружений из DWG/DXF/PDF/САПР или съёмок площадки.</summary>
public partial class StructureContourImportWindow : Window
{
    /// <summary>Выбранный пользователем контур с итоговым именем.</summary>
    public sealed record ImportedStructureItem(string Name, StructureContourCandidate Candidate);

    sealed record SiteSurveyChoice(string Label, SurveyDrawing? Survey, StructureTransformPresetKind? PreferredPreset)
    {
        public override string ToString() => Label;
    }

    sealed record PresetChoice(string Label, StructureTransformPreset Preset)
    {
        public override string ToString() => Label;
    }

    sealed record LayerItem(StructureCadLayerInfo Info, string Display)
    {
        public override string ToString() => Display;
    }

    sealed class ExistingStructureShape(string name, List<Point2d[]> rings, bool isCurrent)
    {
        public string Name { get; } = name;
        public List<Point2d[]> Rings { get; } = rings;
        public bool IsCurrent { get; } = isCurrent;
    }

    sealed class CandidateRow : INotifyPropertyChanged
    {
        readonly Action _onChanged;
        bool _selected;
        string _name;

        public CandidateRow(StructureContourCandidate candidate, bool selected, string coverageText, Action onChanged)
        {
            Candidate = candidate;
            _selected = selected;
            _name = candidate.SuggestedName;
            CoverageText = coverageText;
            _onChanged = onChanged;
        }

        public StructureContourCandidate Candidate { get; }
        public double AreaM2 => Candidate.AreaM2;
        public int Vertices => Candidate.TotalVertices;
        public int Holes => Candidate.Holes.Count;
        public string CoverageText { get; }

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                _onChanged();
            }
        }

        public string Name
        {
            get => _name;
            set
            {
                if (_name == value) return;
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
                _onChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly GroundSiteBundle _bundle;
    readonly SurveyDrawing? _naturalSurvey;
    readonly SurveyDrawing? _designSurvey;
    readonly bool _singleMode;
    readonly SurfaceMesh? _naturalMesh;
    readonly SurfaceMesh? _designMesh;
    readonly List<ExistingStructureShape> _existingShapes = [];
    readonly HashSet<string> _selectedLayers = new(StringComparer.OrdinalIgnoreCase);
    readonly ObservableCollection<CandidateRow> _candidateRows = [];

    StructureCadSource? _source;
    StructureContourExtractionResult? _lastResult;
    List<LayerItem> _allLayerItems = [];
    bool _updating = true;

    // Параметры вида плана (в координатах площадки, м).
    Point _center = new(0, 0);
    double _scale = 1.0; // пикселей на метр
    Point? _panStart;

    public IReadOnlyList<ImportedStructureItem> SelectedItems { get; private set; } = [];
    public bool FillTerrainLevels => FillLevelsCheck.IsChecked == true;
    public SurfaceMesh? NaturalMesh => _naturalMesh;
    public SurfaceMesh? DesignMesh => _designMesh;

    public StructureContourImportWindow(
        GroundSiteBundle bundle,
        SurveyDrawing? naturalSurvey,
        SurveyDrawing? designSurvey,
        bool singleStructureMode,
        int? currentStructureId = null)
    {
        InitializeComponent();
        _bundle = bundle;
        _naturalSurvey = naturalSurvey;
        _designSurvey = designSurvey;
        _singleMode = singleStructureMode;

        _naturalMesh = naturalSurvey == null ? null : SurveyTerrainBuilder.Build(naturalSurvey).Mesh;
        _designMesh = designSurvey == null ? null : SurveyTerrainBuilder.Build(designSurvey).Mesh;

        Title = Loc.S(singleStructureMode ? "StructImpTitleSingle" : "StructImpTitleBatch");
        ApplyButton.Content = Loc.S(singleStructureMode ? "StructImpApplySingle" : "StructImpApplyBatch");
        if (singleStructureMode)
        {
            UseColumn.Visibility = Visibility.Collapsed;
            NameColumn.IsReadOnly = true;
        }

        bool hasTerrain = _naturalMesh != null || _designMesh != null;
        FillLevelsCheck.IsChecked = hasTerrain;
        FillLevelsCheck.IsEnabled = hasTerrain;

        CandidatesGrid.ItemsSource = _candidateRows;
        BuildExistingShapes(currentStructureId);
        PopulateSiteSurveyChoices();
        RebuildPresets(sourceMetersPerUnit: null, preferred: null);
        _updating = false;

        Loaded += (_, _) =>
        {
            FitToView();
            RenderPlot();
        };
    }

    void BuildExistingShapes(int? currentStructureId)
    {
        foreach (var st in _bundle.Structures)
        {
            if (!_bundle.PlanningByStructure.TryGetValue(st.Id, out var raw) || raw.Count == 0) continue;
            var combined = StructureVertex.Combine(raw);
            var rings = combined.GroupBy(v => v.RingIndex)
                .OrderBy(g => g.Key)
                .Select(g => g.Select(v => new Point2d(v.X, v.Y)).ToArray())
                .Where(r => r.Length >= 3)
                .ToList();
            if (rings.Count == 0) continue;
            string name = string.IsNullOrWhiteSpace(st.Name)
                ? string.Format(Loc.S("GroundDefaultStructureName"), st.Num)
                : st.Name;
            _existingShapes.Add(new(name, rings, st.Id == currentStructureId));
        }
    }

    void PopulateSiteSurveyChoices()
    {
        _updating = true;
        var items = new List<SiteSurveyChoice> { new(Loc.S("StructImpSurveyNone"), null, null) };
        if (_designSurvey != null && GroundStructureCadImport.FromSurvey(_designSurvey) != null)
            items.Add(new(string.Format(Loc.S("StructImpSurveyDesign"), _designSurvey.FileName),
                _designSurvey, StructureTransformPresetKind.DesignSurvey));
        if (_naturalSurvey != null && GroundStructureCadImport.FromSurvey(_naturalSurvey) != null)
            items.Add(new(string.Format(Loc.S("StructImpSurveyNatural"), _naturalSurvey.FileName),
                _naturalSurvey, StructureTransformPresetKind.NaturalSurvey));
        SiteSurveyCombo.ItemsSource = items;
        SiteSurveyCombo.SelectedIndex = 0;
        SiteSurveyCombo.IsEnabled = items.Count > 1;
        _updating = false;
    }

    void RebuildPresets(double? sourceMetersPerUnit, StructureTransformPresetKind? preferred)
    {
        var presets = GroundStructureCadImport.BuildTransformPresets(
            _bundle.Site, _naturalSurvey, _designSurvey, sourceMetersPerUnit);
        var choices = presets.Select(p => new PresetChoice(p.Kind switch
        {
            StructureTransformPresetKind.DesignSurvey => Loc.S("StructImpPresetDesign"),
            StructureTransformPresetKind.NaturalSurvey => Loc.S("StructImpPresetNatural"),
            StructureTransformPresetKind.SiteDxf => Loc.S("StructImpPresetSiteDxf"),
            _ => Loc.S("StructImpPresetIdentity")
        }, p)).ToList();

        _updating = true;
        PresetCombo.ItemsSource = choices;
        int idx = preferred.HasValue ? choices.FindIndex(c => c.Preset.Kind == preferred.Value) : 0;
        if (idx < 0) idx = 0;
        PresetCombo.SelectedIndex = idx;
        ApplyTransformToInputs(choices[idx].Preset.Transform);
        _updating = false;
    }

    void ApplyTransformToInputs(DxfCoordTransform tr)
    {
        ScaleInput.Text = tr.Scale.ToString("G8", CultureInfo.InvariantCulture);
        ShiftXInput.Text = tr.OffsetX.ToString("G8", CultureInfo.InvariantCulture);
        ShiftYInput.Text = tr.OffsetY.ToString("G8", CultureInfo.InvariantCulture);
        AngleInput.Text = tr.RotationDeg.ToString("G8", CultureInfo.InvariantCulture);
    }

    static double? ParseDouble(string? text) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v : null;

    DxfCoordTransform? CurrentTransform()
    {
        if (ParseDouble(ScaleInput.Text) is not double scale || scale <= 0) return null;
        if (ParseDouble(ShiftXInput.Text) is not double sx) return null;
        if (ParseDouble(ShiftYInput.Text) is not double sy) return null;
        if (ParseDouble(AngleInput.Text) is not double ang) return null;
        return new DxfCoordTransform(sx, sy, scale, ang);
    }

    async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Loc.S("SurveyFilter") };
        if (dialog.ShowDialog(this) != true) return;

        string path = dialog.FileName;
        int.TryParse(PageInput.Text, out int page);
        if (page < 1) page = 1;

        IsEnabled = false;
        try
        {
            var source = await Task.Run(() => LoadSourceFromFile(path, page));
            _updating = true;
            SiteSurveyCombo.SelectedIndex = 0;
            _updating = false;
            SetSource(source, preferredPreset: null);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    static StructureCadSource LoadSourceFromFile(string path, int page)
    {
        string ext = Path.GetExtension(path);
        if (ext.Equals(".dxf", StringComparison.OrdinalIgnoreCase))
            return GroundStructureCadImport.FromDxf(path);
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return GroundStructureCadImport.FromPdf(path, page);
        return GroundStructureCadImport.FromDwg(path);
    }

    async void Cad_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        try
        {
            var instances = await Task.Run(CadComConnector.Find);
            if (instances.Count == 0)
            {
                MessageBox.Show(this, Loc.S("SurveyNoCad"), Title);
                return;
            }
            foreach (var cad in instances)
            {
                if (MessageBox.Show(this, string.Format(Loc.S("SurveyReadCad"), cad), Title,
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) continue;
                var snap = await Task.Run(() => CadComConnector.Read(cad, CadArcDiscretization.Fixed(36), 1e-4));
                _updating = true;
                SiteSurveyCombo.SelectedIndex = 0;
                _updating = false;
                SetSource(GroundStructureCadImport.FromCadSnapshot(snap), preferredPreset: null);
                break;
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
        finally { IsEnabled = true; }
    }

    void SiteSurveyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        if (SiteSurveyCombo.SelectedItem is not SiteSurveyChoice choice || choice.Survey == null) return;
        var source = GroundStructureCadImport.FromSurvey(choice.Survey, choice.Label);
        if (source == null)
        {
            MessageBox.Show(this, Loc.S("StructImpNoSurveyGeom"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SetSource(source, choice.PreferredPreset);
    }

    void SetSource(StructureCadSource source, StructureTransformPresetKind? preferredPreset)
    {
        _source = source;
        _selectedLayers.Clear();
        _allLayerItems = source.Layers.Select(l =>
        {
            string name = string.IsNullOrEmpty(l.Name) ? Loc.S("SurveyNone") : l.Name;
            return new LayerItem(l, $"{name} ({l.GeometryCount})");
        }).ToList();

        RebuildPresets(source.MetersPerUnit, preferredPreset);
        MatchButton.IsEnabled = _naturalSurvey?.Registration != null && source.Texts.Count >= 4;
        SourceSummaryText.Text = source.PageNumber is int p
            ? string.Format(Loc.S("SurveySheet"), source.Name, p)
            : source.Name;

        // Для компактных чертежей (1–4 слоя) сразу выделяем все слои; для больших DWG пользователь выбирает вручную.
        if (source.Layers.Count is > 0 and <= 4)
        {
            foreach (var l in source.Layers) _selectedLayers.Add(l.Name);
        }

        _updating = true;
        LayerFilterBox.Text = "";
        _updating = false;
        RefreshLayerList();
        Recompute(fitView: true);
    }

    void RefreshLayerList()
    {
        string filter = (LayerFilterBox.Text ?? "").Trim();
        var visible = string.IsNullOrEmpty(filter)
            ? _allLayerItems
            : _allLayerItems.Where(i => i.Info.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        _updating = true;
        LayersList.ItemsSource = visible;
        LayersList.UnselectAll();
        foreach (var item in visible)
            if (_selectedLayers.Contains(item.Info.Name))
                LayersList.SelectedItems.Add(item);
        _updating = false;
    }

    void LayerFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_updating) RefreshLayerList();
    }

    void LayersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        foreach (LayerItem item in e.AddedItems) _selectedLayers.Add(item.Info.Name);
        foreach (LayerItem item in e.RemovedItems) _selectedLayers.Remove(item.Info.Name);
        Recompute(fitView: _candidateRows.Count == 0);
    }

    void SelectAllLayers_Click(object sender, RoutedEventArgs e)
    {
        if (LayersList.ItemsSource is not IEnumerable<LayerItem> visible) return;
        _updating = true;
        foreach (var item in visible)
        {
            _selectedLayers.Add(item.Info.Name);
            if (!LayersList.SelectedItems.Contains(item)) LayersList.SelectedItems.Add(item);
        }
        _updating = false;
        Recompute(fitView: true);
    }

    void ClearLayers_Click(object sender, RoutedEventArgs e)
    {
        _selectedLayers.Clear();
        _updating = true;
        LayersList.UnselectAll();
        _updating = false;
        Recompute(fitView: false);
    }

    void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || PresetCombo.SelectedItem is not PresetChoice choice) return;
        _updating = true;
        ApplyTransformToInputs(choice.Preset.Transform);
        _updating = false;
        Recompute(fitView: true);
    }

    void Match_Click(object sender, RoutedEventArgs e)
    {
        if (_source == null || _naturalSurvey == null) return;
        if (SurveyPlanning.Match(_source.Texts, _naturalSurvey) is not { } match)
        {
            MessageBox.Show(this, Loc.S("SurveyNoMatch"), Title);
            return;
        }
        if (MessageBox.Show(this, string.Format(Loc.S("StructImpMatchApply"),
            match.Matches, match.Total, match.Rms, match.Transform.Scale, match.Transform.RotationDeg),
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _updating = true;
        ApplyTransformToInputs(match.Transform);
        _updating = false;
        Recompute(fitView: true);
    }

    void TransformInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_updating) Recompute(fitView: false);
    }

    void OptionsInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_updating) Recompute(fitView: false);
    }

    void OptionsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_updating) Recompute(fitView: false);
    }

    void Recompute(bool fitView)
    {
        if (!IsInitialized) return;
        _candidateRows.Clear();
        _lastResult = null;
        if (_source == null)
        {
            StatusText.Text = Loc.S("StructImpEmpty");
            ApplyButton.IsEnabled = false;
            RenderPlot();
            return;
        }
        if (_selectedLayers.Count == 0)
        {
            StatusText.Text = Loc.S("StructImpSelectLayersHint");
            ApplyButton.IsEnabled = false;
            RenderPlot();
            return;
        }
        if (CurrentTransform() is not { } tr)
        {
            StatusText.Text = Loc.S("SurveyTransformError");
            ApplyButton.IsEnabled = false;
            RenderPlot();
            return;
        }

        double minArea = ParseDouble(MinAreaInput.Text) is double ma && ma >= 0 ? ma : 1.0;
        double stitchTol = ParseDouble(StitchTolInput.Text) is double st && st > 0 ? st : 1e-3;
        int nextNum = _bundle.Structures.Select(s => s.Num).DefaultIfEmpty(0).Max() + 1;
        var existingNames = _bundle.Structures.Select(s => s.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();

        var options = new StructureContourOptions(
            MinAreaM2: minArea,
            StitchTolerance: stitchTol,
            NestHoles: NestHolesCheck.IsChecked == true,
            FirstStructureNumber: nextNum,
            DefaultNameFormat: Loc.S("GroundDefaultStructureName"),
            ExistingNames: existingNames);

        _lastResult = GroundStructureCadImport.Extract(
            _source, _selectedLayers, tr, options, _naturalMesh, _designMesh);

        foreach (var cand in _lastResult.Candidates)
            _candidateRows.Add(new CandidateRow(cand, selected: true, FormatCoverage(cand.Coverage), OnCandidateRowChanged));

        if (_candidateRows.Count > 0)
            CandidatesGrid.SelectedIndex = 0;

        UpdateStatusAndButtons();
        if (fitView) FitToView();
        RenderPlot();
    }

    static string FormatCoverage(StructureCoverageState state) => state switch
    {
        StructureCoverageState.Full => Loc.S("StructImpCovFull"),
        StructureCoverageState.Partial => Loc.S("StructImpCovPartial"),
        StructureCoverageState.Outside => Loc.S("StructImpCovOutside"),
        _ => Loc.S("StructImpCovNoTerrain")
    };

    void OnCandidateRowChanged()
    {
        UpdateStatusAndButtons();
        RenderPlot();
    }

    void UpdateStatusAndButtons()
    {
        if (_lastResult == null)
        {
            ApplyButton.IsEnabled = false;
            return;
        }
        int selectedCount = _singleMode
            ? (CandidatesGrid.SelectedItem is CandidateRow ? 1 : 0)
            : _candidateRows.Count(r => r.Selected);

        string text = string.Format(Loc.S("StructImpStatusSummary"),
            _lastResult.Candidates.Count, selectedCount, _lastResult.SkippedSmall, _lastResult.SkippedInvalid);
        if (_lastResult.SkippedInvalidHoles > 0)
            text += string.Format(Loc.S("StructImpStatusHolesWarn"), _lastResult.SkippedInvalidHoles);
        StatusText.Text = text;
        ApplyButton.IsEnabled = selectedCount > 0;
    }

    void CandidatesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateStatusAndButtons();
        RenderPlot();
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(CandidatesGrid);
        if (_singleMode)
        {
            if (CandidatesGrid.SelectedItem is not CandidateRow row) return;
            SelectedItems = [new ImportedStructureItem(row.Name.Trim(), row.Candidate)];
        }
        else
        {
            SelectedItems = _candidateRows
                .Where(r => r.Selected)
                .Select(r => new ImportedStructureItem(
                    string.IsNullOrWhiteSpace(r.Name) ? r.Candidate.SuggestedName : r.Name.Trim(),
                    r.Candidate))
                .ToArray();
            if (SelectedItems.Count == 0) return;
        }
        DialogResult = true;
    }

    // ---- План предпросмотра (координаты площадки, м) ----

    Point ToScreen(Point2d p) => new(
        Plot.ActualWidth / 2 + (p.X - _center.X) * _scale,
        Plot.ActualHeight / 2 - (p.Y - _center.Y) * _scale);

    Point2d ToSite(Point screen) => new(
        _center.X + (screen.X - Plot.ActualWidth / 2) / _scale,
        _center.Y - (screen.Y - Plot.ActualHeight / 2) / _scale);

    void Fit_Click(object sender, RoutedEventArgs e)
    {
        FitToView();
        RenderPlot();
    }

    void FitToView()
    {
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        void Add(Point2d p)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return;
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }
        void AddMesh(SurfaceMesh? mesh)
        {
            if (mesh == null) return;
            foreach (var t in mesh.Triangles) { Add(t.A); Add(t.B); Add(t.C); }
        }

        foreach (var row in _candidateRows)
            foreach (var p in row.Candidate.Outer) Add(p);
        AddMesh(_naturalMesh);
        AddMesh(_designMesh);
        foreach (var ex in _existingShapes)
            foreach (var r in ex.Rings)
                foreach (var p in r) Add(p);

        if (!double.IsFinite(minX))
        {
            _center = new(0, 0);
            _scale = 5.0;
            return;
        }

        double w = Math.Max(1.0, maxX - minX);
        double h = Math.Max(1.0, maxY - minY);
        _center = new((minX + maxX) / 2, (minY + maxY) / 2);
        double pw = Math.Max(100, Plot.ActualWidth - 40);
        double ph = Math.Max(100, Plot.ActualHeight - 40);
        _scale = Math.Clamp(Math.Min(pw / w, ph / h), 1e-4, 1e4);
    }

    void Plot_SizeChanged(object sender, SizeChangedEventArgs e) => RenderPlot();

    void Plot_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var mouse = e.GetPosition(Plot);
        var before = ToSite(mouse);
        _scale = Math.Clamp(_scale * Math.Pow(1.25, e.Delta / 120.0), 1e-4, 1e5);
        var after = ToSite(mouse);
        _center = new(_center.X + before.X - after.X, _center.Y + before.Y - after.Y);
        RenderPlot();
    }

    void Plot_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Middle)
        {
            _panStart = e.GetPosition(Plot);
            Plot.CaptureMouse();
            return;
        }
        if (e.ChangedButton == MouseButton.Left && _candidateRows.Count > 0)
        {
            var pt = ToSite(e.GetPosition(Plot));
            CandidateRow? hit = null;
            double bestArea = double.MaxValue;
            foreach (var row in _candidateRows)
            {
                var outer = row.Candidate.Outer.Select(p => new CadPoint(p.X, p.Y)).ToArray();
                if (!CadGeometry.Inside(outer, pt.X, pt.Y)) continue;
                bool inHole = row.Candidate.Holes.Any(h =>
                    CadGeometry.Inside(h.Select(p => new CadPoint(p.X, p.Y)).ToArray(), pt.X, pt.Y));
                if (inHole) continue;
                if (row.AreaM2 < bestArea) (hit, bestArea) = (row, row.AreaM2);
            }
            if (hit != null)
            {
                CandidatesGrid.SelectedItem = hit;
                CandidatesGrid.ScrollIntoView(hit);
            }
        }
    }

    void Plot_MouseMove(object sender, MouseEventArgs e)
    {
        if (_panStart is not Point prev || !Plot.IsMouseCaptured) return;
        var curr = e.GetPosition(Plot);
        var a = ToSite(prev);
        var b = ToSite(curr);
        _center = new(_center.X + a.X - b.X, _center.Y + a.Y - b.Y);
        _panStart = curr;
        RenderPlot();
    }

    void Plot_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_panStart == null) return;
        _panStart = null;
        Plot.ReleaseMouseCapture();
    }

    static void DrawMeshBoundary(DrawingContext dc, SurfaceMesh? mesh, Func<Point2d, Point> toScreen, Pen pen, Brush? fill)
    {
        if (mesh == null || mesh.Triangles.Count == 0) return;
        var boundary = new HashSet<(Point2d, Point2d)>();
        void Toggle(Point2d a, Point2d b)
        {
            if (!boundary.Remove((b, a)) && !boundary.Remove((a, b))) boundary.Add((a, b));
        }
        foreach (var t in mesh.Triangles)
        {
            Toggle(t.A, t.B);
            Toggle(t.B, t.C);
            Toggle(t.C, t.A);
            if (fill != null)
                dc.DrawGeometry(fill, null, TerrainRenderer.Polygon(toScreen(t.A), toScreen(t.B), toScreen(t.C)));
        }
        foreach (var (a, b) in boundary)
            dc.DrawLine(pen, toScreen(a), toScreen(b));
    }

    StreamGeometry BuildRingGeometry(IReadOnlyList<Point2d> outer, IReadOnlyList<IReadOnlyList<Point2d>> holes)
    {
        var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = geo.Open())
        {
            void AddRing(IReadOnlyList<Point2d> pts)
            {
                if (pts.Count < 3) return;
                ctx.BeginFigure(ToScreen(pts[0]), true, true);
                for (int i = 1; i < pts.Count; i++)
                    ctx.LineTo(ToScreen(pts[i]), true, false);
            }
            AddRing(outer);
            foreach (var h in holes) AddRing(h);
        }
        geo.Freeze();
        return geo;
    }

    void RenderPlot()
    {
        if (Plot == null || Plot.ActualWidth < 40 || Plot.ActualHeight < 40) return;
        var bounds = new Rect(0, 0, Plot.ActualWidth, Plot.ActualHeight);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke, null, bounds);
            dc.PushClip(new RectangleGeometry(bounds));

            // 1. Подтверждённые границы природного и проектного рельефа.
            var natFill = new SolidColorBrush(Color.FromArgb(24, 15, 118, 110));
            var natPen = new Pen(Brushes.DarkCyan, 1.6);
            DrawMeshBoundary(dc, _naturalMesh, ToScreen, natPen, natFill);

            var desFill = new SolidColorBrush(Color.FromArgb(22, 217, 119, 6));
            var desPen = new Pen(Brushes.DarkOrange, 1.6) { DashStyle = DashStyles.Dash };
            DrawMeshBoundary(dc, _designMesh, ToScreen, desPen, desFill);

            // 2. Существующие сооружения площадки.
            var existPen = new Pen(Brushes.SlateGray, 1.3) { DashStyle = DashStyles.Dot };
            var existFill = new SolidColorBrush(Color.FromArgb(28, 100, 116, 139));
            var font = new Typeface("Segoe UI");
            double dpi = VisualTreeHelper.GetDpi(Plot).PixelsPerDip;

            foreach (var ex in _existingShapes)
            {
                var geo = BuildRingGeometry(ex.Rings[0], ex.Rings.Skip(1).ToArray());
                dc.DrawGeometry(existFill, existPen, geo);
                var c = ToScreen(new Point2d(ex.Rings[0].Average(p => p.X), ex.Rings[0].Average(p => p.Y)));
                if (bounds.Contains(c))
                {
                    var ft = new FormattedText(ex.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        font, 11, Brushes.SlateGray, dpi);
                    dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
                }
            }

            // 3. Найденные контуры-кандидаты.
            var activeRow = CandidatesGrid.SelectedItem as CandidateRow;
            var activeFill = new SolidColorBrush(Color.FromArgb(90, 234, 88, 12));
            var activePen = new Pen(Brushes.OrangeRed, 2.5);
            var activeHolePen = new Pen(Brushes.DarkRed, 1.8) { DashStyle = DashStyles.Dash };
            var checkedFill = new SolidColorBrush(Color.FromArgb(60, 37, 99, 235));
            var checkedPen = new Pen(Brushes.RoyalBlue, 1.8);
            var holePen = new Pen(Brushes.Crimson, 1.4) { DashStyle = DashStyles.Dash };
            var uncheckedPen = new Pen(Brushes.Gray, 1.1);

            foreach (var row in _candidateRows)
            {
                bool isActive = ReferenceEquals(row, activeRow);
                bool isIncluded = _singleMode || row.Selected;
                var geo = BuildRingGeometry(row.Candidate.Outer, row.Candidate.Holes);
                Brush? fill = isActive ? activeFill : isIncluded ? checkedFill : null;
                Pen pen = isActive ? activePen : isIncluded ? checkedPen : uncheckedPen;
                dc.DrawGeometry(fill, pen, geo);

                // Выделяем отверстия пунктиром поверх.
                if (row.Candidate.Holes.Count > 0)
                {
                    var hp = isActive ? activeHolePen : holePen;
                    foreach (var hole in row.Candidate.Holes)
                    {
                        for (int i = 0; i < hole.Count; i++)
                            dc.DrawLine(hp, ToScreen(hole[i]), ToScreen(hole[(i + 1) % hole.Count]));
                    }
                }

                var labelPt = ToScreen(row.Candidate.Centroid);
                if (bounds.Contains(labelPt))
                {
                    var ft = new FormattedText(row.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        font, isActive ? 12.5 : 11.5, isActive ? Brushes.DarkRed : Brushes.MidnightBlue, dpi);
                    dc.DrawText(ft, new Point(labelPt.X - ft.Width / 2, labelPt.Y - ft.Height / 2));
                }
            }

            dc.Pop();
        }
        group.Freeze();
        PlotImage.Source = new DrawingImage(group);
    }
}
