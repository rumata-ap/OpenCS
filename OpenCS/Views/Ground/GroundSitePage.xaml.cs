using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Страница площадки: интерактивный план, настройки интерполяции S2/S3, DXF-привязка и клик-интерполяция.</summary>
public partial class GroundSitePage : UserControl
{
    readonly AppViewModel _vm;
    readonly int _siteId;
    GroundSite? _site;

    public GroundSitePage(AppViewModel vm, int siteId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        PlanView.PointClicked += OnPlanPointClicked;
        Reload();
    }

    static double ParseD(string? s, double def) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

    public void Reload()
    {
        var bundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        if (bundle is null) return;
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
    void ClickInterp_Changed(object sender, RoutedEventArgs e) => PlanView.IsClickInterpolateEnabled = ClickInterpToggle.IsChecked == true;
    void ShowFoundations_Changed(object sender, RoutedEventArgs e) => PlanView.ShowFoundations = ShowFoundationsToggle.IsChecked == true;
    void ImportSld_Click(object sender, RoutedEventArgs e) => _vm.ImportGroundSld();
    void ExportSld_Click(object sender, RoutedEventArgs e) => _vm.ExportGroundSld(_siteId);
    void ImportDxf_Click(object sender, RoutedEventArgs e) { _vm.ImportGroundDxf(_siteId); Reload(); }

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
}
