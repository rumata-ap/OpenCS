using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS.Views.Ground;

/// <summary>Страница списка фундаментов сооружения (все 4 типа) с подсветкой на плане.</summary>
public partial class GroundFoundationsPage : UserControl
{
    public sealed class FoundationRow
    {
        public required GroundFoundation Model { get; init; }
        public int Num => Model.Num;
        public string Name => Model.Name;
        public string KindLabel => GroundFoundationTreeNode.KindLabel(Model.Kind);
        public double? X => Model.X;
        public double? Y => Model.Y;
        public double? B => Model.B;
        public double? L => Model.L;
        public double? D1 => Model.D1;
        public double? Fl => Model.Fl;
    }

    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly int _structureId;
    List<FoundationRow> _rows = [];

    public GroundFoundationsPage(AppViewModel vm, int siteId, int structureId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _structureId = structureId;
        PlanView.FoundationsPicked += Pick;
        Reload();
        _vm.PropertyChanged += OnVmPropertyChanged;
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.LangID))
            GroundGridHelper.SafeRefresh(FoundGrid);
    }

    void Reload()
    {
        var items = _vm.GroundDb.GetGroundFoundations(_structureId);
        _rows = new List<FoundationRow>(items.Count);
        foreach (var f in items)
            _rows.Add(new FoundationRow { Model = f });
        FoundGrid.ItemsSource = _rows;
        PlanView.SiteBundle = GroundSiteBundle.Load(_vm.GroundDb, _siteId);
        UpdateSelection();
    }

    void AddByKind(GroundFoundationKind kind, string prefix)
    {
        var next = _rows.Count == 0 ? 1 : _rows.Max(r => r.Num) + 1;
        var f = new GroundFoundation
        {
            StructureId = _structureId,
            Num = next,
            Name = $"{prefix}-{next}",
            Kind = kind,
            B = kind == GroundFoundationKind.Raft ? 10.0 : 2.0,
            L = kind == GroundFoundationKind.Raft ? 15.0 : 2.0,
            D1 = 2.0,
            H = 0.5,
            Ycf = 22.0
        };
        _vm.GroundDb.InsertGroundFoundation(f);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        Reload();
    }

    void AddColumn_Click(object sender, RoutedEventArgs e) => AddByKind(GroundFoundationKind.Column, "Ф");
    void AddStrip_Click(object sender, RoutedEventArgs e) => AddByKind(GroundFoundationKind.Strip, "ЛФ");
    void AddRaft_Click(object sender, RoutedEventArgs e) => AddByKind(GroundFoundationKind.Raft, "ПФ");
    void AddPile_Click(object sender, RoutedEventArgs e) => AddByKind(GroundFoundationKind.Pile, "СФ");

    void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (FoundGrid.SelectedItem is not FoundationRow row) return;
        new GroundProjectService(_vm.GroundDb).DuplicateFoundation(row.Model.Id);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        Reload();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (FoundGrid.SelectedItem is not FoundationRow row) return;
        if (_vm.GroundDb.UsedByGeology(foundation: row.Model.Id))
        {
            MessageBox.Show(Loc.S("GeoInUse"));
            return;
        }
        _vm.GroundDb.DeleteGroundFoundation(row.Model.Id);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        Reload();
    }

    void SelectAll_Click(object sender, RoutedEventArgs e) => FoundGrid.SelectAll();

    bool picking;
    void Pick(int[] ids, bool toggle)
    {
        var set = ids.ToHashSet();
        picking = true;
        try
        {
            if (!toggle) FoundGrid.UnselectAll();
            foreach (var row in _rows.Where(r => set.Contains(r.Model.Id)))
                if (FoundGrid.SelectedItems.Contains(row)) FoundGrid.SelectedItems.Remove(row);
                else FoundGrid.SelectedItems.Add(row);
        }
        finally { picking = false; UpdateSelection(); }
    }

    void FoundGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!picking && PlanView != null) UpdateSelection();
    }

    void UpdateSelection()
    {
        var selected = FoundGrid.SelectedItems.Cast<FoundationRow>().ToArray();
        PlanView.Highlight(selected.Select(r => r.Model.Id));
        DuplicateOne.IsEnabled = DeleteOne.IsEnabled = selected.Length == 1;
        SelectedCount.Text = $"{selected.Length} / {_rows.Count}";
        SelectSizes.IsEnabled = Assign.IsEnabled = selected.Length > 0;
    }

    void Bearing_Click(object sender, RoutedEventArgs e)
    {
        if (GroundSiteBundle.Load(_vm.GroundDb, _siteId) is not { } site || site.Structures.Count == 0) return;
        var ids = FoundGrid.SelectedItems.Cast<FoundationRow>().Select(r => r.Model.Id).ToHashSet();
        new BearingWindow(site, ids, _vm.GroundDb) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    void Deformation_Click(object sender, RoutedEventArgs e)
    {
        if (GroundSiteBundle.Load(_vm.GroundDb, _siteId) is not { } site) return;
        var ids = FoundGrid.SelectedItems.Cast<FoundationRow>().Select(r => r.Model.Id).ToHashSet();
        new SelectionWindow(site, ids, _vm.GroundDb) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    void Size_Click(object sender, RoutedEventArgs e)
    {
        if (GroundSiteBundle.Load(_vm.GroundDb,_siteId) is not { } site) return;
        var ids = FoundGrid.SelectedItems.Cast<FoundationRow>().Select(r=>r.Model.Id).ToHashSet();
        new SelectionWindow(site,ids) { Owner=Window.GetWindow(this) }.ShowDialog();
    }

    void Assign_Click(object sender, RoutedEventArgs e)
    {
        var selected = FoundGrid.SelectedItems.Cast<FoundationRow>().Select(r => r.Model).ToArray();
        var invalid = selected.Where(f => f.Kind == GroundFoundationKind.Pile || !double.IsFinite(f.Fl ?? double.NaN)).ToArray();
        if (invalid.Length > 0)
        {
            MessageBox.Show(string.Format(Loc.S("GeoUnsupported"), string.Join(", ", invalid.Select(f => f.Name))));
            return;
        }
        var editor = new GeologyWindow(_vm.GroundDb, _siteId, selected.Select(f => f.Id).Order().ToArray())
            { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() == true) _vm.MarkDirty();
    }

    void FoundGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FoundGrid.SelectedItems.Count == 1 && FoundGrid.SelectedItem is FoundationRow row)
            _vm.CurrentPage = new GroundFoundationPage(_vm, _siteId, row.Model.Id);
    }

    void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        var path = _vm.FileDialogService.OpenFile(Loc.S("GroundFilterCsv"), Loc.S("GroundImportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var count = new GroundCsvCodec(_vm.GroundDb).Import(_siteId, "foundations", path);
            Reload();
            _vm.MarkDirty();
            _vm.RefreshGroundTree();
            _vm.LogService.Info(string.Format(Loc.S("GroundLblImportedCsv"), count));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var path = _vm.FileDialogService.SaveFile(Loc.S("GroundFilterCsv"), ".csv", Loc.S("GroundExportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            new GroundCsvCodec(_vm.GroundDb).Export(_siteId, "foundations", path);
            _vm.LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }
}
