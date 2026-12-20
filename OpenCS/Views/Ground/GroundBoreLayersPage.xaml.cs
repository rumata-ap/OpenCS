using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CSground.Domain;
using OpenCS.Utilites;
using OpenCS.Views.Ground.Controls;

namespace OpenCS.Views.Ground;

/// <summary>Страница слоёв скважины: 3 режима ввода (глубина / мощность / отметка) и живая геологическая колонка.</summary>
public partial class GroundBoreLayersPage : UserControl
{
    public sealed record IgeChoice(int Id, string Display);

    public sealed class LayerEditRow : INotifyPropertyChanged
    {
        int _igeId;
        double _depthFrom;
        double _depthTo;
        double _thickness;
        double _elevBottom;
        string _description = "";

        public event PropertyChangedEventHandler? PropertyChanged;

        void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public int IgeId
        {
            get => _igeId;
            set { if (_igeId != value) { _igeId = value; OnPropertyChanged(); } }
        }

        public double DepthFrom
        {
            get => _depthFrom;
            set { if (Math.Abs(_depthFrom - value) > 1e-9) { _depthFrom = value; OnPropertyChanged(); } }
        }

        public double DepthTo
        {
            get => _depthTo;
            set { if (Math.Abs(_depthTo - value) > 1e-9) { _depthTo = value; OnPropertyChanged(); } }
        }

        public double Thickness
        {
            get => _thickness;
            set { if (Math.Abs(_thickness - value) > 1e-9) { _thickness = value; OnPropertyChanged(); } }
        }

        public double ElevBottom
        {
            get => _elevBottom;
            set { if (Math.Abs(_elevBottom - value) > 1e-9) { _elevBottom = value; OnPropertyChanged(); } }
        }

        public string Description
        {
            get => _description;
            set { if (!string.Equals(_description, value, StringComparison.Ordinal)) { _description = value; OnPropertyChanged(); } }
        }
    }

    readonly AppViewModel _vm;
    readonly int _siteId;
    readonly int _boreId;
    GroundBore? _bore;
    List<GroundIge> _iges = [];
    readonly ObservableCollection<LayerEditRow> _rows = [];
    bool _previewScheduled;

    public GroundBoreLayersPage(AppViewModel vm, int siteId, int boreId)
    {
        InitializeComponent();
        _vm = vm;
        _siteId = siteId;
        _boreId = boreId;
        LayersGrid.ItemsSource = _rows;
        Load();
    }

    static double ParseD(string? s, double def) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

    static double? ParseOpt(string? s) =>
        double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    void AddRow(LayerEditRow row)
    {
        row.PropertyChanged += (_, e) =>
        {
            if (ModeDepthRadio.IsChecked == true && e.PropertyName is nameof(LayerEditRow.DepthFrom) or nameof(LayerEditRow.DepthTo))
            {
                int i = _rows.IndexOf(row);
                if (e.PropertyName == nameof(LayerEditRow.DepthFrom) && i > 0)
                    _rows[i - 1].DepthTo = row.DepthFrom;
                if (e.PropertyName == nameof(LayerEditRow.DepthTo) && i >= 0 && i + 1 < _rows.Count)
                    _rows[i + 1].DepthFrom = row.DepthTo;
                ScheduleRefreshPreview();
            }
            if (e.PropertyName == nameof(LayerEditRow.IgeId))
                ScheduleRefreshPreview();
        };
        _rows.Add(row);
    }

    void Load()
    {
        _iges = _vm.GroundDb.GetGroundIges(_siteId);
        IgeCol.ItemsSource = _iges.Select((i, idx) => new IgeChoice(i.Id, IgeNaming.TreeTitle(i, idx + 1))).ToList();
        _bore = _vm.GroundDb.GetGroundBores(_siteId, true).FirstOrDefault(b => b.Id == _boreId);
        if (_bore is null) return;

        NameBox.Text = _bore.Name;
        XBox.Text = _bore.X.ToString(CultureInfo.InvariantCulture);
        YBox.Text = _bore.Y.ToString(CultureInfo.InvariantCulture);
        ZTopBox.Text = _bore.ZTop.ToString(CultureInfo.InvariantCulture);
        WlBox.Text = _bore.Wl?.ToString(CultureInfo.InvariantCulture) ?? "";

        _rows.Clear();
        var mapped = BoreLayerDepthBuilder.ToRows(_bore.Layers, _bore.ZTop);
        var src = _bore.Layers.OrderBy(l => l.SortOrder).ToList();
        for (var i = 0; i < mapped.Count; i++)
        {
            AddRow(new LayerEditRow
            {
                IgeId = mapped[i].IgeId,
                DepthFrom = mapped[i].DepthFrom,
                DepthTo = mapped[i].DepthTo,
                Thickness = mapped[i].Thickness,
                ElevBottom = mapped[i].ElevBottom,
                Description = src[i].Description
            });
        }
        ApplyColumnVisibility();
        RefreshPreview();
    }

    void ApplyColumnVisibility()
    {
        if (ColDepthFrom is null) return;
        var isDepth = ModeDepthRadio.IsChecked == true;
        var isThick = ModeThickRadio.IsChecked == true;
        var isElev = ModeElevRadio.IsChecked == true;
        ColDepthFrom.IsReadOnly = !isDepth;
        ColDepthTo.IsReadOnly = !isDepth;
        ColThickness.IsReadOnly = !isThick;
        ColElevBot.IsReadOnly = !isElev;
    }

    List<GroundBoreLayer> BuildLayers()
    {
        var zTop = ParseD(ZTopBox.Text, _bore?.ZTop ?? 0);
        var layers = _rows.Select((r, idx) => new GroundBoreLayer
        {
            BoreId = _boreId,
            SortOrder = idx,
            IgeId = r.IgeId,
            DepthFrom = r.DepthFrom,
            DepthTo = r.DepthTo,
            Description = r.Description ?? ""
        }).ToList();

        if (ModeThickRadio.IsChecked == true)
            BoreLayerDepthBuilder.ApplyFromThickness(layers, _rows.Select(r => r.Thickness).ToList());
        else if (ModeElevRadio.IsChecked == true)
            BoreLayerDepthBuilder.ApplyFromElevations(layers, zTop, _rows.Select(r => r.ElevBottom).ToList());

        // Синхронизируем вычисленные колонки обратно в строки
        var rows = BoreLayerDepthBuilder.ToRows(layers, zTop);
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].DepthFrom = Math.Round(rows[i].DepthFrom, 3);
            _rows[i].DepthTo = Math.Round(rows[i].DepthTo, 3);
            _rows[i].Thickness = Math.Round(rows[i].Thickness, 3);
            _rows[i].ElevBottom = Math.Round(rows[i].ElevBottom, 3);
        }
        return layers;
    }

    void RefreshPreview()
    {
        if (_bore is null) return;
        var preview = new GroundBore
        {
            Id = _bore.Id,
            Name = NameBox.Text.Trim(),
            ZTop = ParseD(ZTopBox.Text, _bore.ZTop),
            Wl = ParseOpt(WlBox.Text),
            Layers = BuildLayers()
        };
        ColView.SetBore(preview, _iges);
    }

    void ScheduleRefreshPreview()
    {
        if (_previewScheduled) return;
        _previewScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _previewScheduled = false;
            RefreshPreview();
        });
    }

    void BoreHeader_TextChanged(object sender, TextChangedEventArgs e) => ScheduleRefreshPreview();

    void Mode_Changed(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(LayersGrid);
        ApplyColumnVisibility();
        if (_rows.Count > 0)
            RefreshPreview();
    }

    void LayersGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
            return;
        GroundGridHelper.FlushEditingElement(e.EditingElement);
        ScheduleRefreshPreview();
    }

    void AddLayer_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(LayersGrid);
        var defaultIge = _iges.FirstOrDefault()?.Id ?? 0;
        var lastDepth = _rows.Count == 0 ? 0.0 : _rows[^1].DepthTo;
        var zTop = ParseD(ZTopBox.Text, 0);
        AddRow(new LayerEditRow
        {
            IgeId = defaultIge,
            DepthFrom = lastDepth,
            DepthTo = lastDepth + 2.0,
            Thickness = 2.0,
            ElevBottom = zTop - (lastDepth + 2.0)
        });
        RefreshPreview();
    }

    void DeleteLayer_Click(object sender, RoutedEventArgs e)
    {
        if (LayersGrid.SelectedItem is LayerEditRow row)
        {
            _rows.Remove(row);
            RefreshPreview();
        }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_bore is null) return;
        GroundGridHelper.CommitEdits(LayersGrid);
        _bore.Name = NameBox.Text.Trim();
        _bore.X = ParseD(XBox.Text, _bore.X);
        _bore.Y = ParseD(YBox.Text, _bore.Y);
        _bore.ZTop = ParseD(ZTopBox.Text, _bore.ZTop);
        _bore.Wl = ParseOpt(WlBox.Text);
        _vm.GroundDb.UpdateGroundBore(_bore);

        var layers = BuildLayers();
        _vm.GroundDb.ReplaceGroundBoreLayers(_boreId, layers);
        _vm.MarkDirty();
        _vm.RefreshGroundTree();
        RefreshPreview();
        _vm.LogService.Info(Loc.S("GroundLblSaved"));
    }
}
