using System.Globalization;
using OpenCS.Views.Ground.Controls;
using OpenCS.ViewModels.Ground;
using System.Windows;
using System.Windows.Controls;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Начальное представление плана площадки.</summary>
public enum SiteView { Site, Natural, Design, Structures }

/// <summary>Страница площадки: интерактивный план, настройки интерполяции S2/S3, DXF-привязка и клик-интерполяция.</summary>
public partial class GroundSitePage : UserControl
{
    public sealed record SiteLoadFieldRow(
        string StructureName,
        string FoundationName,
        string SourceDisplay,
        int PatchCount,
        string BaseZText,
        double ActiveArea,
        double TotalForceN,
        double AvgPressureQ,
        double MaxPressureQ);

    readonly AppViewModel _vm;
    readonly int _siteId;
    GroundSite? _site;
    GroundSiteBundle? _bundle;

    readonly SiteView _view;
    bool Design => _view == SiteView.Design;
    sealed record StructureRow(GroundStructure Item, string Name, double? Length, double? Height,
        double? NullLevel, int Count, string Flex);

    void LoadSurface()
    {
        var survey = _vm.GroundDb.GetSurvey(_siteId, Design);
        SurfaceTitle.SetResourceReference(TextBlock.TextProperty, Design ? "SiteDesign" : "SiteNatural");
        EditSurface.SetResourceReference(ContentControl.ContentProperty, survey == null ? "SiteImport" : "SiteEdit");
        SurveyFile.Text = survey?.FileName ?? "";
        SurveySummary.Text = "";
        SurveyWarning.Text = Loc.S(survey == null ? "SiteNoTerrain" : "SiteUnregistered");
        var spots = new List<GroundPlanView.Spot>();
        SurveyTerrainResult? terrain = null;
        if (survey?.Registration is { } transform)
        {
            foreach (var label in survey.Labels)
            {
                if (label.Elevation is not double z) continue;
                var point = transform.ToSite(label.X, label.Y);
                if (double.IsFinite(point.X) && double.IsFinite(point.Y))
                    spots.Add(new(point.X, point.Y, z, label.Layer, label.Path?.Select(p =>
                    {
                        var v = transform.ToSite(p.X, p.Y);
                        return new Point(v.X, v.Y);
                    }).ToArray()));
            }
            SurveySummary.Text = spots.Count == 0 ? Loc.S("SiteNoMarks") :
                string.Format(Loc.S("SiteStats"), spots.Count, spots.Min(p => p.Z), spots.Max(p => p.Z));
            terrain = SurveyTerrainBuilder.Build(survey);
            SurveyWarning.Text = terrain.Candidates.Count == 0 ? Loc.S("SiteNoMesh") : string.Format(Loc.S("SurveyMeshInfo"), terrain.Mesh?.Triangles.Count ?? 0,
                terrain.Issues.Count(i => i.Kind == SurveyIssueKind.Duplicate),
                terrain.Issues.Count(i => i.Kind == SurveyIssueKind.Conflict), terrain.Candidates.Count);
        }
        if (!Design && terrain?.Mesh == null && _bundle?.Terrain.Natural is { } fallback)
        {
            terrain = new SurveyTerrainResult(fallback.Triangles, []).WithCoverage(fallback.Triangles.Select(SurveyFace.From));
            SurveyWarning.Text = Loc.S("GroundTerrainBores");
        }
        SpotGrid.ItemsSource = spots;
        Backdrop.IsEnabled = survey?.PreviewPng != null;
        PlanView.SetTerrain(survey, spots, terrain);
    }

    TerrainViewSettings Layers() => new(Backdrop.IsChecked == true, Marks.IsChecked == true,
        Texts.IsChecked == true, Edges.IsChecked == true, FillFaces.IsChecked == true,
        Isolines.IsChecked == true, BoresLayer.IsChecked == true, SectionsLayer.IsChecked == true,
        ShowFoundationsToggle.IsChecked == true);

    void Layers_Click(object sender, RoutedEventArgs e) => PlanView.SetLayers(Layers());

    void Remember_Click(object sender, RoutedEventArgs e)
    {
        _vm.GroundDb.SetTerrainView(_siteId, Layers());
        _vm.MarkDirty();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void Spot_Changed(object sender, SelectionChangedEventArgs e) =>
        PlanView.SelectSpot(SpotGrid.SelectedItem as GroundPlanView.Spot);

    void AddStructure_Click(object sender, RoutedEventArgs e)
    {
        var db = _vm.GroundDb;
        var num = db.GetGroundStructures(_siteId).Select(s => s.Num).DefaultIfEmpty().Max() + 1;
        var item = new GroundStructure { SiteId = _siteId, Num = num, Name = string.Format(Loc.S("GroundDefaultStructureName"), num) };
        item.Id = db.InsertGroundStructure(item);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        OpenStructure(item);
    }

    void ImportContours_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var db = _vm.GroundDb;
            var bundle = GroundSiteBundle.Load(db, _siteId);
            if (bundle == null) return;
            var window = new StructureContourImportWindow(
                bundle, db.GetSurvey(_siteId, false), db.GetSurvey(_siteId, true), singleStructureMode: false)
            {
                Owner = Window.GetWindow(this)
            };
            if (window.ShowDialog() != true || window.SelectedItems.Count == 0) return;

            int nextNum = db.GetGroundStructures(_siteId).Select(s => s.Num).DefaultIfEmpty().Max() + 1;
            int totalFilled = 0, missingBlack = 0, missingRed = 0;
            foreach (var item in window.SelectedItems)
            {
                var st = new GroundStructure { SiteId = _siteId, Num = nextNum++, Name = item.Name };
                st.Id = db.InsertGroundStructure(st);
                var vr = GroundStructureCadImport.ToVertices(
                    item.Candidate, window.NaturalMesh, window.DesignMesh,
                    window.FillTerrainLevels, window.FillTerrainLevels);
                var split = vr.Vertices.SelectMany(v => v.Split()).ToList();
                if (split.Count > 0)
                    db.ReplaceGroundPlanningVertices(st.Id, split);
                totalFilled += vr.FilledCount;
                missingBlack += vr.MissingBlack;
                missingRed += vr.MissingRed;
            }
            _vm.MarkDirty();
            _vm.RefreshGroundTree();
            Reload();
            RightTabs.SelectedItem = StructuresTab;

            string msg = missingBlack > 0 || missingRed > 0
                ? string.Format(Loc.S("StructImpBatchDoneMissing"), window.SelectedItems.Count, totalFilled, missingBlack, missingRed)
                : string.Format(Loc.S("StructImpBatchDone"), window.SelectedItems.Count, totalFilled);
            StructuresImportStatus.Text = msg;
            StructuresImportStatus.Visibility = Visibility.Visible;
            _vm.LogService.Info(msg);
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    void Structure_Click(object sender, RoutedEventArgs e)
    {
        if (StructuresGrid.SelectedItem is StructureRow row) OpenStructure(row.Item);
    }

    void Structure_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(StructuresGrid, e.OriginalSource as DependencyObject)
            is DataGridRow { Item: StructureRow row }) OpenStructure(row.Item);
    }

    void OpenStructure(GroundStructure item)
    {
        if (Window.GetWindow(this) is MainWindow window &&
            window.groundTree.Items[0] is TreeViewItem parent)
        {
            foreach (var key in new[] { $"site:{_siteId}", $"structures:{_siteId}", $"structure:{item.Id}" })
            {
                parent.IsExpanded = true;
                parent.UpdateLayout();
                var node = parent.Items.OfType<GroundTreeNode>().FirstOrDefault(n => n.Key == key);
                if (node == null || parent.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem child)
                    break;
                parent = child;
                if (node is GroundStructureTreeNode)
                {
                    child.IsSelected = true;
                    child.BringIntoView();
                    return;
                }
            }
        }
        _vm.OpenGroundNodePage(new GroundStructureTreeNode
        {
            Key = $"structure:{item.Id}", SiteId = _siteId, Structure = item
        });
    }

    void Geology_Click(object sender, RoutedEventArgs e)
    {
        var editor = new GeologyWindow(_vm.GroundDb, _siteId) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() == true) _vm.MarkDirty();
    }

    void Earth_Click(object sender, RoutedEventArgs e)
    {
        var window = new EarthWindow(_vm.GroundDb, _siteId) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        if (window.PitsChanged) _vm.MarkDirty();
    }

    void Survey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var db = _vm.GroundDb;
            var window = new SurveyWindow(db.GetSurvey(_siteId, Design), Design ? db.GetSurvey(_siteId, false) : null)
            {
                Owner = Window.GetWindow(this),
                Bores = db.GetGroundBores(_siteId, false),
                Foundations = db.GetGroundFoundationsBySite(_siteId)
            };
            if (window.ShowDialog() != true || window.Result == null) return;
            db.SetSurvey(_siteId, window.Result, Design);
            _vm.MarkDirty();
            _bundle = GroundSiteBundle.Load(db, _siteId);
            PlanView.SiteBundle = _bundle;
            LoadSurface();
            RefreshMouths();
            RightTabs.SelectedItem = TerrainTab;
            Marks.IsChecked = true;
            PlanView.SetLayers(Layers());
            _vm.LogService.Info(Loc.S("GroundLblSaved"));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    public GroundSitePage(AppViewModel vm, int siteId, SiteView view = SiteView.Site)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _view = view;
        var terrain = view is SiteView.Natural or SiteView.Design;
        var layers = vm.GroundDb.GetTerrainView(siteId) ??
            new TerrainViewSettings(false, terrain, false, false, terrain, true, true, true, true);
        Backdrop.IsChecked = layers.Background;
        Marks.IsChecked = layers.Points;
        Texts.IsChecked = layers.Labels;
        Edges.IsChecked = layers.Mesh;
        FillFaces.IsChecked = layers.Fill;
        Isolines.IsChecked = layers.Contours;
        BoresLayer.IsChecked = layers.Bores;
        SectionsLayer.IsChecked = layers.Sections;
        ShowFoundationsToggle.IsChecked = layers.Foundations;
        PlanView.SetLayers(layers);
        if (terrain) RightTabs.SelectedItem = TerrainTab;
        RightTabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == RightTabs &&
                (e.AddedItems.Contains(StructuresTab) || e.RemovedItems.Contains(StructuresTab)))
                PlanColumn.Width = new GridLength(StructuresTab.IsSelected ? 1 : 1.6, GridUnitType.Star);
        };
        if (view == SiteView.Structures) RightTabs.SelectedItem = StructuresTab;
        PlanView.SpotPicked += spot =>
        {
            RightTabs.SelectedItem = TerrainTab;
            SpotGrid.SelectedItem = spot;
            SpotGrid.ScrollIntoView(spot);
        };
        PlanView.PointClicked += OnPlanPointClicked;
        _vm.PropertyChanged += OnVmPropertyChanged;
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
        Reload();
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.LangID))
        {
            RefreshSiteLoadField();
            RefreshMouths();
        }
    }

    static double ParseD(string? s, double def) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

    public void Reload()
    {
        var bundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        if (bundle is null) return;
        _bundle = bundle;
        _site = bundle.Site;
        PlanView.SiteBundle = bundle;
        LoadSurface();
        StructuresGrid.ItemsSource = bundle.Structures.Select(s => new StructureRow(s,
            string.IsNullOrWhiteSpace(s.Name) ? string.Format(Loc.S("GroundDefaultStructureName"), s.Num) : s.Name,
            s.Length, s.Height, s.NullLevel, bundle.FoundationsByStructure.GetValueOrDefault(s.Id)?.Count ?? 0,
            Loc.S(s.FlexType == 1 ? "GroundFlexRigid" : "GroundFlexFlexible"))).ToList();
        if (StructuresGrid.Items.Count > 0) StructuresGrid.SelectedIndex = 0;

        NameBox.Text = _site.Name;
        DescBox.Text = _site.Description;
        UseTerrain.IsChecked = _site.UseTerrain;
        RefreshMouths();
        StrategyCombo.SelectedValuePath = "Tag";
        StrategyCombo.SelectedValue = ((int)_site.InterpStrategy).ToString();
        IdwPowerBox.Text = _site.IdwPower.ToString(CultureInfo.InvariantCulture);
        S3DzBox.Text = _site.S3Dz.ToString(CultureInfo.InvariantCulture);
        DxfOffXBox.Text = _site.DxfOffsetX.ToString(CultureInfo.InvariantCulture);
        DxfOffYBox.Text = _site.DxfOffsetY.ToString(CultureInfo.InvariantCulture);
        DxfScaleBox.Text = _site.DxfScale.ToString(CultureInfo.InvariantCulture);
        DxfRotBox.Text = _site.DxfRotation.ToString(CultureInfo.InvariantCulture);
        RefreshSiteLoadField();
    }

    void RefreshSiteLoadField()
    {
        if (_bundle is null || SiteLoadFieldSummaryText is null) return;
        var field = GroundLoadFieldService.BuildSiteField(_bundle);
        int activeFounds = field.Foundations.Count(f => !f.ExcludedFromInteraction && f.Summary.PatchCount > 0);
        int activeStructs = field.Foundations.Where(f => !f.ExcludedFromInteraction && f.Summary.PatchCount > 0)
            .Select(f => f.StructureId).Distinct().Count();
        SiteLoadFieldSummaryText.Text = string.Format(
            Loc.S("GroundSiteLoadFieldSummary"),
            activeFounds,
            field.Foundations.Count,
            activeStructs,
            field.Summary.PatchCount,
            field.Summary.ActiveArea,
            field.Summary.TotalForceN,
            field.Summary.AvgPressureQ,
            field.Summary.MaxPressureQ);

        SiteLoadFieldGrid.ItemsSource = field.Foundations.Select(f => new SiteLoadFieldRow(
            f.StructureName,
            f.FoundationName,
            f.ExcludedFromInteraction ? Loc.S("GroundLoadSourceNone") : GroundLoadFieldService.SourceDisplayName(f.SourceKind),
            f.Summary.PatchCount,
            f.Summary.BaseElevationZ.HasValue ? f.Summary.BaseElevationZ.Value.ToString("F2") : "—",
            f.Summary.ActiveArea,
            f.Summary.TotalForceN,
            f.Summary.AvgPressureQ,
            f.Summary.MaxPressureQ)).ToList();

        var diags = GroundLoadFieldService.FormatDiagnostics(field.Diagnostics);
        if (diags.Count > 0)
        {
            SiteLoadFieldWarningsText.Text = string.Join(" ", diags);
            SiteLoadFieldWarningsText.Visibility = Visibility.Visible;
        }
        else
        {
            SiteLoadFieldWarningsText.Visibility = Visibility.Collapsed;
        }
    }

    void OnPlanPointClicked(double x, double y)
    {
        InterpXBox.Text = x.ToString("F2", CultureInfo.InvariantCulture);
        InterpYBox.Text = y.ToString("F2", CultureInfo.InvariantCulture);
        RightTabs.SelectedIndex = 1;
        RunInterpolation(x, y);
    }

    void RunInterpolation(double x, double y)
    {
        try
        {
            var vb = new GroundInterpolationService(_vm.GroundDb).InterpolatePoint(_siteId, x, y);
            VirtualColumnView.SetVirtualBorehole(vb);
            VirtualLayersGrid.ItemsSource = vb.Layers;
            PlanView.SetMarker(x, y);
        }
        catch (Exception ex)
        {
            _vm.LogService.Error(ex.Message);
        }
    }

    void FitView_Click(object sender, RoutedEventArgs e) => PlanView.FitToView();
    void AddBore_Click(object sender, RoutedEventArgs e)
    {
        var next = _vm.GroundDb.GetGroundBores(_siteId, false).Select(b => b.Num).DefaultIfEmpty(0).Max() + 1;
        var b = new GroundBore { SiteId = _siteId, Num = next, Name = $"Скв.{next}", X = 0, Y = 0, ZTop = 0 };
        _vm.GroundDb.InsertGroundBore(b);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        Reload();
    }

    void AddSection_Click(object sender, RoutedEventArgs e)
    {
        var next = _vm.GroundDb.GetGroundSections(_siteId).Select(s => s.Num).DefaultIfEmpty(0).Max() + 1;
        var sec = new GroundSection { SiteId = _siteId, Num = next, Name = $"{next}-{next}", StepM = 2.0, PointsJson = "[]" };
        _vm.GroundDb.InsertGroundSection(sec);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.CurrentPage = new GroundSectionPage(_vm, _siteId, sec.Id);
    }

    void TerrainChanged(object sender, RoutedEventArgs e) => RefreshMouths();

    void RefreshMouths()
    {
        if (_bundle == null) return;
        bool enabled = UseTerrain.IsChecked == true;
        var mesh = _bundle.NaturalSurvey;
        var rows = _bundle.Bores.Select(b =>
        {
            double original = b.ZTop + b.Dz;
            var survey = mesh?.TrySampleElevation(b.X, b.Y);
            return new { b.Name, Original = original, Survey = survey, Delta = survey - original,
                Effective = enabled ? survey ?? original : original };
        }).ToArray();
        MouthGrid.ItemsSource = rows;
        TerrainStatus.SetResourceReference(TextBlock.TextProperty, !enabled ? "GroundTerrainOff" :
            mesh != null ? "GroundTerrainSurvey" : _bundle.Terrain.Natural != null ? "GroundTerrainBores" : "GroundTerrainNone");
        TerrainAlert.Text = mesh == null ? "" : string.Format(Loc.S("GroundMouthAlert"),
            rows.Count(r => r.Survey == null), rows.Select(r => Math.Abs(r.Delta ?? 0)).DefaultIfEmpty().Max());
    }

    void SaveSite_Click(object sender, RoutedEventArgs e)
    {
        if (_site is null) return;
        _site.UseTerrain = UseTerrain.IsChecked == true;
        _site.Name = NameBox.Text.Trim();
        _site.Description = DescBox.Text.Trim();
        if (Enum.TryParse<GroundInterpStrategy>(StrategyCombo.SelectedValue as string, out var strategy))
            _site.InterpStrategy = strategy;
        _site.IdwPower = Math.Max(0.1, ParseD(IdwPowerBox.Text, 2.0));
        _site.S3Dz = Math.Max(0.01, ParseD(S3DzBox.Text, 0.1));
        _site.DxfOffsetX = ParseD(DxfOffXBox.Text, 0.0);
        _site.DxfOffsetY = ParseD(DxfOffYBox.Text, 0.0);
        _site.DxfScale = ParseD(DxfScaleBox.Text, 1.0);
        _site.DxfRotation = ParseD(DxfRotBox.Text, 0.0);

        _vm.GroundDb.UpdateGroundSite(_site);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void Interpolate_Click(object sender, RoutedEventArgs e) =>
        RunInterpolation(ParseD(InterpXBox.Text, 0), ParseD(InterpYBox.Text, 0));

    void ExportVirtualCsv_Click(object sender, RoutedEventArgs e)
    {
        var path = _vm.FileDialogService.SaveFile(Loc.S("GroundFilterCsv"), ".csv", Loc.S("GroundExportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            new GroundCsvCodec(_vm.GroundDb).Export(_siteId, "virtual", path,
                x: ParseD(InterpXBox.Text, 0), y: ParseD(InterpYBox.Text, 0));
            _vm.LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
        }
        catch (Exception ex)
        {
            _vm.LogService.Error(ex.Message);
        }
    }

    async void RunSitePasternak_Click(object sender, RoutedEventArgs e)
    {
        RunSitePasternakBtn.IsEnabled = false;
        SitePasternakStatusText.Foreground = System.Windows.Media.Brushes.SlateGray;
        SitePasternakStatusText.Text = Loc.S("GroundCalcBusy");
        SitePasternakStatusText.Visibility = Visibility.Visible;
        try
        {
            var b = GroundSiteBundle.Load(_vm.GroundDb, _siteId)
                ?? throw new GroundInputException("GroundCalcLoad");
            int grid = int.TryParse((SitePasternakGridBox.Text ?? "").Trim(), out var g) ? g : -1;
            int bedMode = SitePasternakBedModeBox.SelectedIndex switch { 1 => 3, 2 => 4, _ => 2 };
            var sModel = SiteSettlementModelBox.SelectedIndex == 1 ? SettlementModel.FedorovskyBezvolev : SettlementModel.Sp22;
            var bFormula = SiteBedFormulaBox.SelectedIndex == 1 ? SubgradeFormula.Shashkin : SubgradeFormula.Pasternak;
            bool allowLiftOff = SitePasternakLiftOffCheck.IsChecked == true;
            double eeRatio = sModel == SettlementModel.FedorovskyBezvolev ? 8.33 : 5.0;
            var options = new Sp22Options(bedMode == 4 ? 1 : 2, EeRatio: eeRatio, Grid: grid, Pasternak: new(
                AllowLiftOff: allowLiftOff,
                IterateReactions: true,
                CoupledNeighbors: true,
                BedMode: bedMode,
                MaxIterations: bedMode is 3 or 4 ? 25 : 15),
                SettlementModel: sModel,
                BedFormula: bFormula);

            var calculated = await Task.Run(() => GroundCalculationService.CalculateSitePasternak(b, options));
            if (!IsLoaded) return;
            var current = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            if (calculated.Count > 0 && calculated[0].Result.InputSnapshotJson != GroundCalculationService.Snapshot(current, calculated[0].Report.Options))
                throw new GroundInputException("GroundCalcStale");

            foreach (var (res, _) in calculated)
                _vm.GroundDb.InsertGroundCalcResult(res);

            _vm.MarkDirty();
            _vm.RefreshGroundTree();
            var sample = calculated[0].Report.Coupled!;
            SitePasternakStatusText.Foreground = sample.Converged
                ? System.Windows.Media.Brushes.Teal
                : System.Windows.Media.Brushes.DarkOrange;
            SitePasternakStatusText.Text = string.Format(
                Loc.S("GroundCalcSiteDone"),
                calculated.Count,
                sample.OuterIterations,
                sample.OuterResidual,
                Loc.S(sample.Converged ? "GroundCalcPass" : "GroundCalcFail"));
        }
        catch (GroundInputException ex)
        {
            SitePasternakStatusText.Foreground = System.Windows.Media.Brushes.DarkOrange;
            SitePasternakStatusText.Text = GroundCalculationService.FormatError(ex);
        }
        catch (Exception ex)
        {
            SitePasternakStatusText.Foreground = System.Windows.Media.Brushes.DarkOrange;
            SitePasternakStatusText.Text = ex.Message;
        }
        finally
        {
            RunSitePasternakBtn.IsEnabled = true;
        }
    }
}
