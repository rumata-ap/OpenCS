using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CSground.Domain;
using CSground.Geometry;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Страница сооружения и вертикальной планировки (красные и чёрные отметки + сводка триангуляции).</summary>
public partial class GroundStructurePage : UserControl
{
    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly int _structureId;
    GroundStructure? _structure;
    readonly ObservableCollection<GroundPlanningVertex> _red = [];
    readonly ObservableCollection<GroundPlanningVertex> _black = [];

    public GroundStructurePage(AppViewModel vm, int siteId, int structureId, bool focusPlanning = false)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _structureId = structureId;
        RedGrid.ItemsSource = _red;
        BlackGrid.ItemsSource = _black;
        Load();
        if (focusPlanning) PlanTabs.SelectedIndex = 0;
        _vm.PropertyChanged += OnVmPropertyChanged;
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.LangID))
            UpdateSummary();
    }

    static double? ParseOpt(string? s) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    void Load()
    {
        _structure = _vm.GroundDb.GetGroundStructures(_siteId).FirstOrDefault(s => s.Id == _structureId);
        if (_structure is null) return;
        NameBox.Text = _structure.Name;
        FlexCombo.SelectedIndex = _structure.FlexType == 1 ? 1 : 0;
        LenBox.Text = _structure.Length?.ToString(CultureInfo.InvariantCulture) ?? "";
        HeightBox.Text = _structure.Height?.ToString(CultureInfo.InvariantCulture) ?? "";
        NullBox.Text = _structure.NullLevel?.ToString(CultureInfo.InvariantCulture) ?? "";

        _red.Clear();
        _black.Clear();
        foreach (var v in _vm.GroundDb.GetGroundPlanningVertices(_structureId))
        {
            if (v.Kind == GroundPlanningKind.Black) _black.Add(v);
            else _red.Add(v);
        }
        UpdateSummary();
    }

    void UpdateSummary()
    {
        var active = PlanTabs.SelectedIndex == 1 ? _black : _red;
        var mesh = FanTriangulator.Triangulate(
            active.Select(v => new Point2d(v.X, v.Y)).ToList(),
            active.Select(v => v.Z).ToList());
        SummaryText.Text = string.Format(
            Loc.S("GroundLblTriangSummary"),
            mesh.Triangles.Count,
            mesh.MinElevation?.ToString("F2") ?? "-",
            mesh.MaxElevation?.ToString("F2") ?? "-");
    }

    void AddRed_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(RedGrid);
        _red.Add(new GroundPlanningVertex { StructureId = _structureId, Kind = GroundPlanningKind.Red });
        UpdateSummary();
    }

    void DelRed_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(RedGrid);
        if (RedGrid.SelectedItem is GroundPlanningVertex v) { _red.Remove(v); UpdateSummary(); }
    }

    void AddBlack_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(BlackGrid);
        _black.Add(new GroundPlanningVertex { StructureId = _structureId, Kind = GroundPlanningKind.Black });
        UpdateSummary();
    }

    void DelBlack_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(BlackGrid);
        if (BlackGrid.SelectedItem is GroundPlanningVertex v) { _black.Remove(v); UpdateSummary(); }
    }

    void PlanGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
            return;
        GroundGridHelper.FlushEditingElement(e.EditingElement);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, UpdateSummary);
    }

    void PlanTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, PlanTabs))
            UpdateSummary();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_structure is null) return;
        GroundGridHelper.CommitEdits(RedGrid, BlackGrid);
        _structure.Name = NameBox.Text.Trim();
        _structure.FlexType = FlexCombo.SelectedIndex == 1 ? 1 : 0;
        _structure.Length = ParseOpt(LenBox.Text);
        _structure.Height = ParseOpt(HeightBox.Text);
        _structure.NullLevel = ParseOpt(NullBox.Text);
        _vm.GroundDb.UpdateGroundStructure(_structure);

        var all = _red.Concat(_black).ToList();
        _vm.GroundDb.ReplaceGroundPlanningVertices(_structureId, all);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        UpdateSummary();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }
}
