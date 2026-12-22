using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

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

    void Survey_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var db = _vm.GroundDb;
            var window = new SurveyWindow(db.GetSurvey(_siteId))
            {
                Owner = Window.GetWindow(this),
                Bores = db.GetGroundBores(_siteId, false),
                Foundations = db.GetGroundFoundationsBySite(_siteId)
            };
            if (window.ShowDialog() != true || window.Result == null) return;
            db.SetSurvey(_siteId, window.Result);
            _vm.MarkDirty();
            _vm.LogService.Info(Loc.S("GroundLblSaved"));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    public GroundSitePage(AppViewModel vm, int siteId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        PlanView.PointClicked += OnPlanPointClicked;
        _vm.PropertyChanged += OnVmPropertyChanged;
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
        Reload();
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.LangID))
            RefreshSiteLoadField();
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

        NameBox.Text = _site.Name;
        DescBox.Text = _site.Description;
        StrategyCombo.SelectedIndex = _site.InterpStrategy == GroundInterpStrategy.S3 ? 1 : 0;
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

    void SaveSite_Click(object sender, RoutedEventArgs e)
    {
        if (_site is null) return;
        _site.Name = NameBox.Text.Trim();
        _site.Description = DescBox.Text.Trim();
        _site.InterpStrategy = StrategyCombo.SelectedIndex == 1 ? GroundInterpStrategy.S3 : GroundInterpStrategy.S2;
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
            SitePasternakStatusText.Text = Loc.S(ex.Issue.MessageKey);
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
