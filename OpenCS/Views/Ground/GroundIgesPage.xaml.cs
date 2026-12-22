using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CSground.Domain;
using CSground.Calculations.Sp24;
using CSground.Normatives;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Страница каталога ИГЭ площадки: таблица в СИ, пресеты, цвета, CSV и свойства СП 24.</summary>
public partial class GroundIgesPage : UserControl
{
    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly ObservableCollection<GroundIge> _iges = [];
    GroundIge? _sp24Current;

    public GroundIgesPage(AppViewModel vm, int siteId, int? selectIgeId = null)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        GroundTypeCol.ItemsSource = Sp22GroundTypes.All;
        for (int i = 0; i < IgePresets.All.Count; i++)
        {
            var item = new ComboBoxItem { Tag = IgePresets.All[i] };
            item.SetResourceReference(ContentControl.ContentProperty, $"GroundPreset{i}");
            PresetCombo.Items.Add(item);
        }
        PresetCombo.SelectedIndex = 0;
        IgesGrid.ItemsSource = _iges;
        Load(selectIgeId);
    }

    static double? ParseOpt(string? s) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    void Load(int? selectIgeId = null)
    {
        _iges.Clear();
        foreach (var ige in _vm.GroundDb.GetGroundIges(_siteId))
            _iges.Add(ige);

        if (selectIgeId is int id)
            IgesGrid.SelectedItem = _iges.FirstOrDefault(i => i.Id == id);
        else if (_iges.Count > 0)
            IgesGrid.SelectedIndex = 0;
    }

    void FlushSp24Editor()
    {
        if (_sp24Current is null) return;
        var props = new GroundIgeSp24Props
        {
            SoilKind = Sp24Kind.SelectedIndex > 0 ? (PileSoilKind)(Sp24Kind.SelectedIndex - 1) : null,
            SandDensity = Sp24Density.SelectedIndex > 0 ? (PileSandDensity)(Sp24Density.SelectedIndex - 1) : null,
            PlasticityPercent = ParseOpt(Sp24Ip.Text),
            ProportionalityK = ParseOpt(Sp24KBox.Text),
            VoidRatioE0 = ParseOpt(Sp24E0Box.Text),
            OverrideR = ParseOpt(Sp24RBox.Text),
            OverrideFi = ParseOpt(Sp24FiBox.Text),
            DeltaPcKpa = ParseOpt(Sp24DeltaPcBox.Text),
            StructuralR = ParseOpt(Sp24StructRBox.Text),
            IsCollapsible = Sp24CollapsibleBox.IsChecked == true,
            IsOrganic = Sp24OrganicBox.IsChecked == true
        };
        _sp24Current.Sp24PropsJson = JsonSerializer.Serialize(props);
    }

    void IgesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FlushSp24Editor();
        _sp24Current = IgesGrid.SelectedItem as GroundIge;
        if (_sp24Current is null) return;

        GroundIgeSp24Props props;
        try { props = JsonSerializer.Deserialize<GroundIgeSp24Props>(_sp24Current.Sp24PropsJson) ?? new(); }
        catch { props = new(); }

        Sp24Kind.SelectedIndex = (int?)props.SoilKind + 1 ?? 0;
        Sp24Density.SelectedIndex = (int?)props.SandDensity + 1 ?? 0;
        Sp24Ip.Text = props.PlasticityPercent?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24KBox.Text = props.ProportionalityK?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24E0Box.Text = props.VoidRatioE0?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24RBox.Text = props.OverrideR?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24FiBox.Text = props.OverrideFi?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24DeltaPcBox.Text = props.DeltaPcKpa?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24StructRBox.Text = props.StructuralR?.ToString(CultureInfo.InvariantCulture) ?? "";
        Sp24CollapsibleBox.IsChecked = props.IsCollapsible;
        Sp24OrganicBox.IsChecked = props.IsOrganic;
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var next = _iges.Count == 0 ? 1 : _iges.Max(i => i.Num) + 1;
        var ige = new GroundIge
        {
            SiteId = _siteId,
            Num = next,
            Code = $"ИГЭ-{next}",
            Color = IgePalette.ForNum(next),
            RoII = 19.0,
            E = 12.0,
            Nu = 0.35
        };
        _vm.GroundDb.InsertGroundIge(ige);
        _iges.Add(ige);
        IgesGrid.SelectedItem = ige;
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (IgesGrid.SelectedItem is not GroundIge ige) return;
        if (!new GroundProjectService(_vm.GroundDb).TryDeleteIge(ige.Id, out var errKey) && errKey != null)
        {
            _vm.LogService.Warning(Loc.S(errKey));
            return;
        }
        _sp24Current = null;
        _iges.Remove(ige);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
    }

    void ApplyPreset_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(IgesGrid);
        if (IgesGrid.SelectedItem is not GroundIge ige || PresetCombo.SelectedItem is not ComboBoxItem { Tag: IgePreset preset })
            return;
        new GroundProjectService(_vm.GroundDb).ApplyIgePreset(ige, preset);
        GroundGridHelper.SafeRefresh(IgesGrid);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(IgesGrid);
        FlushSp24Editor();
        foreach (var ige in _iges)
        {
            ige.Color = IgePalette.NormalizeHex(ige.Color);
            ige.GroundTypeIdx = Sp22GroundTypes.IndexOf(ige.GroundType);
            _vm.GroundDb.UpdateGroundIge(ige);
        }
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        var path = _vm.FileDialogService.OpenFile(Loc.S("GroundFilterCsv"), Loc.S("GroundImportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var count = new GroundCsvCodec(_vm.GroundDb).Import(_siteId, "iges", path);
            Load();
            _vm.MarkDirty();
            _vm.RefreshGroundTree();
            _vm.LogService.Info(string.Format(Loc.S("GroundLblImportedCsv"), count));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(IgesGrid);
        var path = _vm.FileDialogService.SaveFile(Loc.S("GroundFilterCsv"), ".csv", Loc.S("GroundExportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            new GroundCsvCodec(_vm.GroundDb).Export(_siteId, "iges", path);
            _vm.LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }
}
