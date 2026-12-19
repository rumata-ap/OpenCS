using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Страница скважин площадки: таблица и синхронная подсветка на плане.</summary>
public partial class GroundBoresPage : UserControl
{
    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly ObservableCollection<GroundBore> _bores = [];

    public GroundBoresPage(AppViewModel vm, int siteId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        BoresGrid.ItemsSource = _bores;
        Reload();
    }

    void Reload()
    {
        _bores.Clear();
        foreach (var b in _vm.GroundDb.GetGroundBores(_siteId, false))
            _bores.Add(b);
        PlanView.SiteBundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
    }

    void BoresGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PlanView.HighlightedBoreId = (BoresGrid.SelectedItem as GroundBore)?.Id;
    }

    void ShowFoundations_Changed(object sender, RoutedEventArgs e) => PlanView.ShowFoundations = ShowFoundationsToggle.IsChecked == true;

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var next = _bores.Count == 0 ? 1 : _bores.Max(b => b.Num) + 1;
        var b = new GroundBore { SiteId = _siteId, Num = next, Name = $"Скв.{next}", X = 0, Y = 0, ZTop = 0 };
        _vm.GroundDb.InsertGroundBore(b);
        _bores.Add(b);
        PlanView.SiteBundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (BoresGrid.SelectedItem is not GroundBore b) return;
        _vm.GroundDb.DeleteGroundBore(b.Id);
        _bores.Remove(b);
        PlanView.SiteBundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(BoresGrid);
        foreach (var b in _bores)
            _vm.GroundDb.UpdateGroundBore(b);
        PlanView.SiteBundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void ImportDxf_Click(object sender, RoutedEventArgs e)
    {
        _vm.ImportGroundDxf(_siteId);
        Reload();
    }

    void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        var path = _vm.FileDialogService.OpenFile(Loc.S("GroundFilterCsv"), Loc.S("GroundImportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var count = new GroundCsvCodec(_vm.GroundDb).Import(_siteId, "bores", path);
            Reload();
            _vm.MarkDirty();
            _vm.RefreshGroundTree();
            _vm.LogService.Info(string.Format(Loc.S("GroundLblImportedCsv"), count));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(BoresGrid);
        var path = _vm.FileDialogService.SaveFile(Loc.S("GroundFilterCsv"), ".csv", Loc.S("GroundExportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            new GroundCsvCodec(_vm.GroundDb).Export(_siteId, "bores", path);
            _vm.LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }
}
