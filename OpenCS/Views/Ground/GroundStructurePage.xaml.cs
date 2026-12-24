using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CSground.Domain;
using OpenCS.Services.Ground;
using CSground.Geometry;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Страница сооружения и вертикальной планировки (замкнутые контуры с двумя отметками в вершинах).</summary>
public partial class GroundStructurePage : UserControl
{
    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly int _structureId;
    GroundStructure? _structure;
    readonly ObservableCollection<StructureVertex> _vertices = [];

    public GroundStructurePage(AppViewModel vm, int siteId, int structureId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _structureId = structureId;
        PlanGrid.ItemsSource = _vertices;
        Load();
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

        foreach (var v in StructureVertex.Combine(_vm.GroundDb.GetGroundPlanningVertices(_structureId)))
            _vertices.Add(v);
        UpdateSummary();
    }

    bool Complete => _vertices.All(v => v.Red is double r && double.IsFinite(r)
        && v.Black is double b && double.IsFinite(b));

    void UpdateSummary()
    {
        static string Range(IEnumerable<double?> values) =>
            $"{values.Min():F2} … {values.Max():F2}";
        var boundary = StructureVertex.Boundary(_vertices);
        SummaryText.Text = _vertices.Count == 0 ? "" : string.Format(Loc.S("GroundBoundarySummary"),
            Range(_vertices.Select(v => v.Red)), Range(_vertices.Select(v => v.Black)),
            boundary?.Area.ToString("F2") ?? "—");
        if (_vertices.Count > 0 && (!Complete || boundary == null))
            SummaryText.Text += "  " + Loc.S("GroundInvalidRing");
    }

    void FillFromTerrain_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(PlanGrid);
        SurfaceMesh? Surface(bool design)
        {
            var survey = _vm.GroundDb.GetSurvey(_siteId, design);
            return survey == null ? null : SurveyTerrainBuilder.Build(survey).Mesh;
        }
        var natural = Surface(false) ?? SurveyTerrainBuilder.FromBores(_vm.GroundDb.GetGroundBores(_siteId, false));
        var design = Surface(true);
        var count = SurveyTerrainBuilder.FillMissing(_vertices, natural, design);
        GroundGridHelper.SafeRefresh(PlanGrid);
        UpdateSummary();
        FillStatus.Text = string.Format(Loc.S("SiteFilled"), count,
            _vertices.Count(v => v.Black == null) + _vertices.Count(v => v.Red == null));
    }

    void ImportContour_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            GroundGridHelper.CommitEdits(PlanGrid);
            var db = _vm.GroundDb;
            var bundle = GroundSiteBundle.Load(db, _siteId);
            if (bundle == null) return;
            var window = new StructureContourImportWindow(
                bundle, db.GetSurvey(_siteId, false), db.GetSurvey(_siteId, true),
                singleStructureMode: true, currentStructureId: _structureId)
            {
                Owner = Window.GetWindow(this)
            };
            if (window.ShowDialog() != true || window.SelectedItems.Count == 0) return;

            if (_vertices.Count > 0 && MessageBox.Show(
                Window.GetWindow(this),
                string.Format(Loc.S("StructImpReplaceConfirm"), _vertices.Count),
                Loc.S("StructImpTitleSingle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            var item = window.SelectedItems[0];
            var vr = GroundStructureCadImport.ToVertices(
                item.Candidate, window.NaturalMesh, window.DesignMesh,
                window.FillTerrainLevels, window.FillTerrainLevels);
            _vertices.Clear();
            foreach (var v in vr.Vertices) _vertices.Add(v);
            GroundGridHelper.SafeRefresh(PlanGrid);
            UpdateSummary();
            FillStatus.Text = string.Format(Loc.S("StructImpSingleDone"),
                vr.Vertices.Count, item.Candidate.Holes.Count, vr.FilledCount, vr.MissingBlack + vr.MissingRed);
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    void AddVertex(int ring)
    {
        var row = new StructureVertex { RingIndex = ring };
        int i = _vertices.ToList().FindLastIndex(v => v.RingIndex == ring);
        _vertices.Insert(i < 0 ? _vertices.Count : i + 1, row);
        PlanGrid.SelectedItem = row;
        PlanGrid.ScrollIntoView(row);
        UpdateSummary();
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(PlanGrid);
        AddVertex((PlanGrid.SelectedItem as StructureVertex)?.RingIndex ?? 0);
    }

    void AddHole_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(PlanGrid);
        AddVertex(_vertices.Select(v => v.RingIndex).DefaultIfEmpty().Max() + 1);
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(PlanGrid);
        if (PlanGrid.SelectedItem is StructureVertex v) _vertices.Remove(v);
        UpdateSummary();
    }

    void PlanGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
            return;
        GroundGridHelper.FlushEditingElement(e.EditingElement);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, UpdateSummary);
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_structure is null) return;
        GroundGridHelper.CommitEdits(PlanGrid);
        if (_vertices.Count > 0 && (!Complete || StructureVertex.Boundary(_vertices) == null))
        {
            MessageBox.Show(Loc.S("GroundInvalidRing"));
            return;
        }
        _structure.Name = NameBox.Text.Trim();
        _structure.FlexType = FlexCombo.SelectedIndex == 1 ? 1 : 0;
        _structure.Length = ParseOpt(LenBox.Text);
        _structure.Height = ParseOpt(HeightBox.Text);
        _structure.NullLevel = ParseOpt(NullBox.Text);
        _vm.GroundDb.UpdateGroundStructure(_structure);

        var all = _vertices.SelectMany(v => v.Split()).ToList();
        _vm.GroundDb.ReplaceGroundPlanningVertices(_structureId, all);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        UpdateSummary();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }
}
