using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CSground.Domain;
using CSground.Geometry;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.Views.Ground.Controls;

namespace OpenCS.Views.Ground;

/// <summary>Страница геологического разреза: редактор вершин линии, график и экспорт CSV/DXF.</summary>
public partial class GroundSectionPage : UserControl
{
    public sealed class SectionPointRow
    {
        public double X { get; set; }
        public double Y { get; set; }
    }

    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly int _sectionId;
    GroundSection? _section;
    readonly ObservableCollection<SectionPointRow> _points = [];

    public GroundSectionPage(AppViewModel vm, int siteId, int sectionId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _sectionId = sectionId;
        PointsGrid.ItemsSource = _points;
        GeologyWindow.Populate(Variants, vm.GroundDb.GetGeologyVariants(siteId));
        Load();
        _vm.PropertyChanged += OnVmPropertyChanged;
        Unloaded += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.LangID))
            RebuildPreview();
    }

    void Load()
    {
        _section = _vm.GroundDb.GetGroundSections(_siteId).FirstOrDefault(s => s.Id == _sectionId);
        if (_section is null) return;
        NameBox.Text = _section.Name;
        StepBox.Text = _section.StepM.ToString(CultureInfo.InvariantCulture);

        _points.Clear();
        foreach (var p in GroundInterpolationService.ParsePoints(_section.PointsJson))
            _points.Add(new SectionPointRow { X = p.X, Y = p.Y });

        RebuildPreview();
    }

    void StateChanged(object sender, RoutedEventArgs e)
    {
        if (_section != null) RebuildPreview();
    }

    void RebuildPreview()
    {
        try
        {
            var id = (Variants.SelectedItem as ComboBoxItem)?.Tag as Guid?;
            CutOnly.IsEnabled = id.HasValue;
            ExportCsv.IsEnabled = ExportDxf.IsEnabled = !id.HasValue;
            SectionError.Foreground = System.Windows.Media.Brushes.SlateGray;
            SectionError.Text = id.HasValue ? Loc.S("GeoExport") : "";
            var step = Math.Max(0.1, double.TryParse(StepBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 2.0);
            var pts = _points.Select(p => new Point2d(p.X, p.Y)).ToList();
            if (pts.Count < 2)
            {
                SecView.SetProfile(null);
                return;
            }
            var profile = new GroundInterpolationService(_vm.GroundDb).BuildSection(_siteId, pts, step, id, CutOnly.IsChecked == true);
            SurfaceMesh? Mesh(bool design) =>
                _vm.GroundDb.GetSurvey(_siteId, design) is { } survey
                    ? SurveyTerrainBuilder.Build(survey).Mesh : null;
            var natural = Mesh(false) ?? SurveyTerrainBuilder.FromBores(_vm.GroundDb.GetGroundBores(_siteId, false));
            var design = Mesh(true);
            var pits = new List<GroundSectionView.PitOverlay>();
            var db = _vm.GroundDb;
            var saved = db.GetGroundPits(_siteId);
            if (id == null && saved.Count > 0)
            {
                var names = db.GetGroundStructures(_siteId).ToDictionary(s => s.Id, s => s.Name);
                var vertices = db.GetGroundPlanningVerticesBySite(_siteId).ToLookup(v => v.StructureId);
                foreach (var pit in saved)
                {
                    var source = pit.Design ? design : natural;
                    var label = string.Format(Loc.S("EarthSectionPit"), pit.Name,
                        names.GetValueOrDefault(pit.StructureId), pit.Bottom);
                    try
                    {
                        var boundary = StructureVertex.Boundary(StructureVertex.Combine(vertices[pit.StructureId]));
                        if (source != null && boundary != null)
                        {
                            var cut = Earthworks.PitProfile(source, boundary, pit.Bottom, pit.Margin, pit.Slope, pts);
                            if (cut.Lines.Length > 0) pits.Add(new(label, cut.Lines, cut.Crests));
                            continue;
                        }
                    }
                    catch (ArgumentException) { /* Контур мог измениться после сохранения котлована. */ }
                    _vm.LogService.Error(string.Format(Loc.S("EarthSectionPitUnavailable"), label));
                }
            }
            SecView.SetProfile(profile, TerrainProfile.Trace(natural, pts), TerrainProfile.Trace(design, pts),
                db.GetGroundBores(_siteId, includeLayers: false).Count > 0, pits);
        }
        catch (Exception ex)
        {
            SecView.SetProfile(null);
            SectionError.Foreground = System.Windows.Media.Brushes.Firebrick;
            SectionError.Text = ex is CSground.Calculations.Sp22.GroundInputException input
                ? GroundCalculationService.FormatError(input) : ex.Message;
            _vm.LogService.Error(SectionError.Text);
        }
    }

    void SaveCore()
    {
        if (_section is null) return;
        GroundGridHelper.CommitEdits(PointsGrid);
        _section.Name = NameBox.Text.Trim();
        _section.StepM = Math.Max(0.1, double.TryParse(StepBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 2.0);
        _section.PointsJson = JsonSerializer.Serialize(_points.Select(p => new[] { p.X, p.Y }));
        _vm.GroundDb.UpdateGroundSection(_section);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
    }

    void ByAllBores_Click(object sender, RoutedEventArgs e)
    {
        _points.Clear();
        foreach (var b in _vm.GroundDb.GetGroundBores(_siteId, false))
            _points.Add(new SectionPointRow { X = b.X, Y = b.Y });
        RebuildPreview();
    }

    void AddPoint_Click(object sender, RoutedEventArgs e) => _points.Add(new SectionPointRow());

    void DeletePoint_Click(object sender, RoutedEventArgs e)
    {
        if (PointsGrid.SelectedItem is SectionPointRow row)
            _points.Remove(row);
    }

    void Rebuild_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(PointsGrid);
        RebuildPreview();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveCore();
        RebuildPreview();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }

    void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        SaveCore();
        var path = _vm.FileDialogService.SaveFile(Loc.S("GroundFilterCsv"), ".csv", Loc.S("GroundExportCsv"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            new GroundCsvCodec(_vm.GroundDb).Export(_siteId, "section", path, targetId: _sectionId);
            _vm.LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }

    void ExportDxf_Click(object sender, RoutedEventArgs e)
    {
        SaveCore();
        var path = _vm.FileDialogService.SaveFile(Loc.S("GroundFilterDxf"), ".dxf", Loc.S("GroundExportDxf"));
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            new GroundCadService(_vm.GroundDb).ExportSectionDxf(_siteId, _sectionId, path);
            _vm.LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
        }
        catch (Exception ex) { _vm.LogService.Error(ex.Message); }
    }
}
