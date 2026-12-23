using System.Globalization;
using CScore.Import.Cad;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using OpenCS.Services.Pdf;
using OpenCS.Utilites;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Rendering.Skia;

namespace OpenCS.Views.Ground;

public partial class SurveyWindow : Window
{
    sealed class Row(SurveyLabel label, bool included)
    {
        public SurveyLabel Label { get; set; } = label;
        public bool Included { get; set; } = included;
        public int Role { get; set; } = label.Path == null ? 0 : 4;
        public string Pair { get; set; } = "";
        public string Issue { get; set; } = "";
    }

    readonly bool _replace;
    SurveyDrawing? _drawing;
    Row[] _rows = [], _shown = [];
    string[] _layers = [];
    BitmapImage? _background;
    VectorPdfPage? _page;
    DxfCoordTransform? _registration;
    SurveyTerrainResult? _terrain;
    HashSet<SurveyFace> _coverage = [];
    bool _updating;
    public SurveyDrawing? Result { get; private set; }

    readonly SurveyDrawing? _natural;

    public SurveyWindow(SurveyDrawing? current, SurveyDrawing? natural = null)
    {
        InitializeComponent();
        _natural = natural;
        MatchButton.Visibility = NaturalMarks.Visibility = natural?.Registration == null
            ? Visibility.Collapsed : Visibility.Visible;
        MatchButton.IsEnabled = false;
        _replace = current != null;
        if (current != null) ShowDrawing(current, PdfSurveyImport.RestorePage(current), true);
    }

    static (SurveyDrawing, VectorPdfPage?) Read(string path, int number)
    {
        if (Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase))
            return (DwgSurveyReader.FromSnapshot(DxfSnapshotReader.Read(path, CadArcDiscretization.Fixed(16), 1e-3)), null);
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return (DwgSurveyReader.Read(path), null);

        using var stream = File.OpenRead(path);
        using var renderer = PdfDocument.Open(stream, SkiaRenderingParsingOptions.Instance);
        if (number < 1 || number > renderer.NumberOfPages)
            throw new InvalidDataException(string.Format(Loc.S("SurveyPageError"), renderer.NumberOfPages));
        using var source = File.OpenRead(path);
        var page = VectorPdfReader.Read(source, number);
        if (page.Texts.Length == 0) throw new InvalidDataException(Loc.S("SurveyNoText"));
        renderer.AddSkiaPageFactory();
        double scale = 4096 / Math.Max(page.Width, page.Height);
        using var image = renderer.GetPageAsPng(number, (float)scale, 100);
        return (PdfSurveyImport.FromPage(path, page) with { PreviewPng = image.ToArray() }, page);
    }

    async void Cad_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        try
        {
            var instances = await Task.Run(CadComConnector.Find);
            if (instances.Count == 0) MessageBox.Show(this, Loc.S("SurveyNoCad"), Title);
            foreach (var cad in instances)
            {
                if (MessageBox.Show(this, string.Format(Loc.S("SurveyReadCad"), cad), Title,
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) continue;
                var snapshot = await Task.Run(() => CadComConnector.Read(cad, CadArcDiscretization.Fixed(16), 1e-3));
                ShowDrawing(DwgSurveyReader.FromSnapshot(snapshot), null, false);
                break;
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
        finally { IsEnabled = true; }
    }

    void Match_Click(object sender, RoutedEventArgs e)
    {
        if (_natural == null) return;
        if (SurveyPlanning.Match(_rows.Select(r => r.Label), _natural) is not { } match)
        {
            MessageBox.Show(this, Loc.S("SurveyNoMatch"), Title);
            return;
        }
        if (MessageBox.Show(this, string.Format(Loc.S("SurveyMatchInfo"), match.Matches, match.Total,
            match.Rms, match.Transform.Scale, match.Transform.RotationDeg), Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _registration = match.Transform;
        _updating = true;
        DisplayTransform();
        _updating = _checking = _aligning = false;
        ResetCoverage();
        NaturalMarks.IsChecked = true;
        UpdateStatus();
    }

    async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Loc.S("SurveyFilter") };
        if (dialog.ShowDialog(this) != true) return;
        IsEnabled = false;
        string path = dialog.FileName;
        try
        {
            int.TryParse(PageInput.Text, out int page);
            var (drawing, sheet) = await Task.Run(() => Read(path, page));
            ShowDrawing(drawing, sheet, false);
        }
        catch (Exception ex)
        {
            string message = ex is InvalidDataException || !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? ex.Message : Loc.S("SurveyInvalidPdf");
            MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    void ShowDrawing(SurveyDrawing drawing, VectorPdfPage? page, bool saved)
    {
        BitmapImage? bitmap = null;
        if (drawing.PreviewPng != null)
        {
            using var stream = new MemoryStream(drawing.PreviewPng);
            bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
        }
        _updating = true;
        _background = bitmap;
        _page = page;
        _paths.Clear();
        VectorView.IsEnabled = page != null;
        VectorView.IsChecked = Isolate.IsChecked = false;
        _drawing = drawing;
        SelectMarks.IsChecked = true;
        _coverage = drawing.CoverageV1?.ToHashSet() ?? [];
        _terrain = null;
        var accepted = drawing.Labels.ToHashSet();
        var paths = drawing.Labels.Where(l => l.Path != null).Select(l => l.SourceId).ToHashSet();
        _lines = page?.Lines ?? drawing.CadLines ?? [];
        LinePanel.IsExpanded = false;
        LinePanel.Visibility = _lines.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Whole.Text = Radius.Text = LineZ.Text = "";
        _rows = (drawing.SourceLabels ?? drawing.Labels).Select((label, index) =>
            new Row(label with { SourceId = label.SourceId ?? index + 1 }, saved && (label.Path == null ? accepted.Contains(label) : paths.Contains(label.SourceId)))).ToArray();
        ConfigureLayers(LineLayer, _lines.Select(l => l.Layer), false);
        ConfigureLayers(TextLayer, _rows.Where(r => r.Label.Path == null).Select(r => r.Label.Layer), true);
        PairFilter.SelectedIndex = 0;
        var pairs = SurveyPlanning.Pairs(_rows.Select(r => r.Label).ToArray());
        foreach (var (top, bottom) in pairs)
        {
            _rows[top].Role = 1;
            _rows[bottom].Role = 2;
            _rows[top].Pair = "↑  / " + _rows[bottom].Label.Text;
            _rows[bottom].Pair = "↓  / " + _rows[top].Label.Text;
        }
        PairInfo.Text = string.Format(Loc.S("SurveyPairs"), pairs.Count);
        MatchButton.IsEnabled = true;
        NaturalMarks.IsChecked = false;
        _layers = _rows.Select(r => r.Label.Layer).Concat(page?.Layers ?? [])
            .Concat(_lines.Select(l => l.Layer)).Distinct().Order().ToArray();
        Layers.ItemsSource = _layers.Select(l => l == "" ? Loc.S("SurveyNone") : l).Prepend(Loc.S("SurveyAll")).ToArray();
        Layers.SelectedIndex = 0;
        PageInput.Text = (drawing.PageNumber ?? 1).ToString();
        OnlyAccepted.IsChecked = saved;
        OnlyNumbers.IsChecked = Mesh.IsChecked = Contours.IsChecked = Shading.IsChecked = false;
        TargetA.Text = TargetB.Text = Low.Text = High.Text = "";
        _registration = drawing.Registration;
        DisplayTransform();
        _aligning = _checking = false;
        _updating = false;
        Fit_Click(this, new RoutedEventArgs());
        Refresh();
    }

    PdfSegment[] _lines = [];

    static void ConfigureLayers(System.Windows.Controls.ComboBox box, IEnumerable<string> names, bool text)
    {
        var items = names.Distinct().Order().ToArray();
        box.ItemsSource = items;
        box.SelectedItem = items.FirstOrDefault(l => l.Contains("CONTOUR", StringComparison.OrdinalIgnoreCase)
            && l.Contains("LABEL", StringComparison.OrdinalIgnoreCase) == text) ?? items.FirstOrDefault();
    }

    void FindLines_Click(object sender, RoutedEventArgs e)
    {
        if (LineLayer.SelectedItem is not string layer || TextLayer.SelectedItem is not string text) return;
        var whole = Number(Whole.Text);
        var radius = Number(Radius.Text);
        if ((Whole.Text.Trim() != "" && (whole == null || whole % 1 != 0)) ||
            ((Radius.Text.Trim() != "" || _page == null) && !(radius > 0)))
        {
            Status.Text = Loc.S("SurveyBadLineInput");
            return;
        }
        if (_rows.Any(r => r.Role == 4) && MessageBox.Show(this, Loc.S("SurveyReplaceLines"), Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var marks = _rows.Where(r => r.Role != 4).ToArray();
        var paths = SurveyContours.Recognize(_lines.Where(l => l.Layer == layer).ToArray(),
            marks.Where(r => r.Label.Layer == text).Select(r => r.Label), _page?.Texts, whole, radius ?? 0);
        _updating = true;
        _rows = [.. marks, .. paths.Select(p => new Row(p, false))];
        Layers.UnselectAll();
        Layers.SelectedIndex = 0;
        PairFilter.SelectedIndex = 4;
        OnlyNumbers.IsChecked = OnlyAccepted.IsChecked = false;
        _updating = false;
        ResetCoverage();
        Refresh();
    }

    void SetLevel_Click(object sender, RoutedEventArgs e)
    {
        var rows = Rows.SelectedItems.Cast<Row>().Where(r => r.Role == 4).ToArray();
        if (Number(LineZ.Text) is not double level || rows.Length == 0)
        {
            Status.Text = Loc.S("SurveyLineSelect");
            return;
        }
        foreach (var row in rows) row.Label = row.Label with { Level = level };
        ResetCoverage();
        Refresh();
    }

    static bool CanInclude(Row row) => row.Role != 4 || row.Label.Elevation.HasValue;

    void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        if (sender == Layers && e is System.Windows.Controls.SelectionChangedEventArgs change &&
            Layers.SelectedItems.Count > 1 && Layers.SelectedItems.Contains(Layers.Items[0]))
        {
            _updating = true;
            if (change.AddedItems.Contains(Layers.Items[0])) Layers.SelectedIndex = 0;
            else Layers.SelectedItems.Remove(Layers.Items[0]);
            _updating = false;
        }
        Refresh();
    }

    HashSet<string> _visibleLayers = [];
    bool VisibleLayer(string layer) => Isolate.IsChecked != true || _visibleLayers.Count == 0 || _visibleLayers.Contains(layer);

    void Refresh()
    {
        if (_updating || _drawing == null) return;
        _updating = true;
        var selected = Rows.SelectedItems.Cast<Row>().ToHashSet();
        _visibleLayers = _layers.Where((_, i) => Layers.SelectedItems.Contains(Layers.Items[i + 1])).ToHashSet();
        _shown = _rows.Where(r => (_visibleLayers.Count == 0 || _visibleLayers.Contains(r.Label.Layer))
            && (PairFilter.SelectedIndex == 0 || r.Role == PairFilter.SelectedIndex ||
                (PairFilter.SelectedIndex == 3 && r.Role == 0 && r.Label.Elevation.HasValue))
            && (OnlyNumbers.IsChecked != true || r.Label.Elevation.HasValue)
            && (OnlyAccepted.IsChecked != true || r.Included)).ToArray();
        Rows.ItemsSource = _shown;
        foreach (var row in _shown.Where(selected.Contains)) Rows.SelectedItems.Add(row);
        string name = _drawing.PageNumber is int n ? string.Format(Loc.S("SurveySheet"), _drawing.FileName, n) : _drawing.FileName;
        Summary.Text = string.Format(Loc.S("SurveyInfo"), name, _shown.Length,
            _rows.Length, _drawing.MetersPerUnit?.ToString("G8") ?? Loc.S("SurveyUnknown"));
        if (PairFilter.SelectedIndex == 4)
            Summary.Text += " · " + string.Format(Loc.S("SurveyLineCount"), _shown.Count(CanInclude), _shown.Length);
        _updating = false;
        UpdateStatus();
    }

    void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_shown.Length == 0) return;
        var shown = _shown.Where(CanInclude).ToHashSet();
        if (shown.Count == 0) return;
        if (_rows.All(r => r.Included == shown.Contains(r))) return;
        foreach (var row in _rows) row.Included = shown.Contains(row);
        ResetCoverage();
        Refresh();
    }

    void Include_Click(object sender, RoutedEventArgs e) => SetIncluded(Rows.SelectedItems.Cast<Row>(), true);
    void Exclude_Click(object sender, RoutedEventArgs e) => SetIncluded(Rows.SelectedItems.Cast<Row>(), false);

    void SetIncluded(IEnumerable<Row> rows, bool include)
    {
        var changed = rows.Where(r => r.Included != include && (!include || CanInclude(r))).ToArray();
        if (changed.Length == 0) return;
        foreach (var row in changed) row.Included = include;
        ResetCoverage();
        Refresh();
    }

    void ResetCoverage()
    {
        _coverage.Clear();
        _terrain = null;
        SelectMarks.IsChecked = true;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_drawing == null || !SaveButton.IsEnabled) return;
        if (_replace && MessageBox.Show(this, Loc.S("SurveyReplace"), Title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Result = _drawing with { Labels = Accepted(), SourceLabels = _rows.Select(r => r.Label).ToArray(),
            Registration = _registration, CoverageV1 = _coverage.ToArray() };
        DialogResult = true;
    }

    SurveyLabel[] Accepted() => _rows.Where(r => r.Included).Select(r => r.Label).ToArray();

    static double? Number(string s) => double.TryParse(s.Replace(',', '.'), NumberStyles.Float,
        CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : null;

    void ScaleChanged(object sender, RoutedEventArgs e)
    {
        if (_updating || _drawing == null) return;
        var scale = Number(ScaleInput.Text);
        _registration = scale > 0 && Number(ShiftX.Text) is double x && Number(ShiftY.Text) is double y &&
            Number(Angle.Text) is double angle ? new(x, y, scale.Value, angle) : null;
        _checking = _aligning = false;
        ResetCoverage();
        UpdateStatus();
    }

    void RangeChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating && _drawing != null) UpdateStatus();
    }

    void Rebuild(object sender, RoutedEventArgs e)
    {
        if (!_updating && sender == Mesh && Mesh.IsChecked != true) SelectMarks.IsChecked = true;
        if (!_updating && _drawing != null) UpdateStatus();
    }
    bool Outside(Row row) => row.Label.Elevation is double z && (z < Number(Low.Text) || z > Number(High.Text));

    void UpdateStatus()
    {
        var acceptedRows = _rows.Where(r => r.Included).ToArray();
        var issues = new Dictionary<Row, string>();
        foreach (var group in acceptedRows.Where(r => r.Role != 4 && r.Label.Elevation.HasValue)
                     .GroupBy(r => (r.Label.X, r.Label.Y)).Where(g => g.Count() > 1))
        {
            string message = Loc.S(group.Select(r => r.Label.Elevation).Distinct().Count() > 1
                ? "SurveyConflict" : "SurveyDuplicate");
            foreach (var row in group) issues[row] = message;
        }
        bool changed = false;
        foreach (var row in _rows)
        {
            var message = !CanInclude(row) ? Loc.S("SurveyNoLevel") : issues.GetValueOrDefault(row) ?? (Outside(row) ? Loc.S("SurveyAlert") : "");
            if (row.Issue == message) continue;
            row.Issue = message;
            changed = true;
        }
        if (changed) Rows.Items.Refresh();
        var accepted = Accepted();
        var heights = accepted.Select(t => t.Elevation).Where(z => z.HasValue).ToArray();
        bool valid = _registration != null || (ScaleInput.Text.Trim() == "" && Number(ShiftX.Text) == 0 &&
            Number(ShiftY.Text) == 0 && Number(Angle.Text) == 0);
        SaveButton.IsEnabled = accepted.Length > 0 && valid;
        Status.Text = string.Format(Loc.S("SurveyCount"), accepted.Length, heights.Length, heights.Min(), heights.Max())
            + " · " + Loc.S("SurveyAlert") + " " + _rows.Count(r => r.Included && Outside(r));
        if (!valid) Status.Text += " · " + Loc.S("SurveyTransformError");
        else if (accepted.Length > 0 || ShowTerrain || ShowBores.IsChecked == true || ShowFoundations.IsChecked == true)
        {
            if (_registration == null) Status.Text += " · " + Loc.S("SurveyCheckScale");
            else
            {
                _terrain ??= SurveyTerrainBuilder.Build(accepted, _registration, 1).WithCoverage(_coverage);
                Status.Text += " · " + string.Format(Loc.S("SurveyMeshInfo"), _terrain.Mesh?.Triangles.Count ?? 0,
                    _terrain.Issues.Count(i => i.Kind == SurveyIssueKind.Duplicate),
                    _terrain.Issues.Count(i => i.Kind == SurveyIssueKind.Conflict), _terrain.Candidates.Count);
                if (_terrain.Candidates.Count == 0 && accepted.Any(l => l.Path != null))
                    Status.Text += " · " + Loc.S("SurveyInvalidLines");
                if (Contours.IsChecked == true && _terrain.Mesh is { MinElevation: double min, MaxElevation: double max })
                    Status.Text += " · " + string.Format(Loc.S("SurveyInterval"), TerrainRenderer.Interval(max - min));
            }
        }
        ConfirmFaces.IsEnabled = RemoveFaces.IsEnabled = _terrain?.Candidates.Count > 0;
        RenderPlot();
    }

    bool _aligning, _checking;
    Point? _first;
    Point _targetA, _targetB;

    void DisplayTransform()
    {
        ScaleInput.Text = _registration?.Scale.ToString("R") ?? "";
        ShiftX.Text = (_registration?.OffsetX ?? 0).ToString("R");
        ShiftY.Text = (_registration?.OffsetY ?? 0).ToString("R");
        Angle.Text = (_registration?.RotationDeg ?? 0).ToString("R");
    }

    void Verify_Click(object sender, RoutedEventArgs e)
    {
        SelectMarks.IsChecked = true;
        _checking = _aligning = false;
        if (_registration == null) Status.Text = Loc.S("SurveyCheckScale");
        else if (ParsePoint(TargetA.Text) is Point target)
        {
            _targetA = target;
            _checking = true;
            Status.Text = Loc.S("SurveyPickCheck");
        }
        else Status.Text = Loc.S("SurveyPickCheck");
    }

    static Point? ParsePoint(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && Number(parts[0]) is double x && Number(parts[1]) is double y ? new(x, y) : null;
    }

    void Align_Click(object sender, RoutedEventArgs e)
    {
        SelectMarks.IsChecked = true;
        _checking = _aligning = false;
        if (_drawing == null) return;
        if (ParsePoint(TargetA.Text) is not Point a || ParsePoint(TargetB.Text) is not Point b || a == b)
        {
            Status.Text = Loc.S("SurveyBadPoints");
            return;
        }
        (_targetA, _targetB) = (a, b);
        _first = null;
        _aligning = true;
        Status.Text = Loc.S("SurveyPick");
    }

    void Pick(Point point)
    {
        if (_first is not Point first)
        {
            _first = point;
            RenderPlot();
            return;
        }
        var transform = DxfCoordTransform.Align(new(first.X, first.Y), new(point.X, point.Y),
            new(_targetA.X, _targetA.Y), new(_targetB.X, _targetB.Y));
        if (transform == null) { Status.Text = Loc.S("SurveyBadPoints"); return; }
        _registration = transform;
        _updating = true;
        DisplayTransform();
        _updating = _aligning = false;
        ResetCoverage();
        UpdateStatus();
    }

    Point _center;
    double _zoom = 1, _extentX = 1, _extentY = 1;
    double Factor => _zoom * Math.Min(Math.Max(1, Plot.ActualWidth - 24) / _extentX,
        Math.Max(1, Plot.ActualHeight - 24) / _extentY);
    Point At(double x, double y) => new(Plot.ActualWidth / 2 + (x - _center.X) * Factor,
        Plot.ActualHeight / 2 - (y - _center.Y) * Factor);
    Point Source(Point p) => new(_center.X + (p.X - Plot.ActualWidth / 2) / Factor,
        _center.Y - (p.Y - Plot.ActualHeight / 2) / Factor);

    void Fit_Click(object sender, RoutedEventArgs e)
    {
        if (_drawing == null || _rows.Length == 0) return;
        _zoom = 1;
        if (_drawing.PageNumber.HasValue)
        {
            _extentX = _drawing.Width;
            _extentY = _drawing.Height;
            _center = new(_extentX / 2, _extentY / 2);
        }
        else
        {
            double x = _rows.Min(r => r.Label.X), y = _rows.Min(r => r.Label.Y);
            double dx = _rows.Max(r => r.Label.X) - x, dy = _rows.Max(r => r.Label.Y) - y;
            _extentX = Math.Max(dx, 1e-6);
            _extentY = Math.Max(dy, 1e-6);
            _center = new(x + dx / 2, y + dy / 2);
        }
        RenderPlot();
    }

    void Zoom(object sender, MouseWheelEventArgs e)
    {
        var mouse = e.GetPosition(Plot);
        var before = Source(mouse);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta / 120d), 0.2, 256);
        _center += before - Source(mouse);
        RenderPlot();
    }

    Point? _start;
    Rect? _frame;
    bool _pan;
    void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(Plot);
        _pan = e.ChangedButton != MouseButton.Left;
        Plot.CaptureMouse();
    }

    void Drag(object sender, MouseEventArgs e)
    {
        if (_start is not Point start || !Plot.IsMouseCaptured) return;
        var point = e.GetPosition(Plot);
        if (_pan)
        {
            _center += Source(start) - Source(point);
            _start = point;
        }
        else if ((point - start).Length > 4) _frame = new Rect(start, point);
        RenderPlot();
    }

    void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (_start == null) return;
        Plot.ReleaseMouseCapture();
        _start = null;
        if (_pan) return;
        bool add = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (SelectMarks.IsChecked != true && _terrain != null)
        {
            EditCoverage(e.GetPosition(Plot));
        }
        else if (_frame is Rect frame)
        {
            _frame = null;
            SelectRows(_shown.Where(r => frame.Contains(At(r.Label.X, r.Label.Y))), add);
        }
        else if (_checking && _registration != null)
        {
            var p = Source(e.GetPosition(Plot));
            var site = _registration.ToSite(p.X, p.Y);
            var delta = new Point(site.X, site.Y) - _targetA;
            Status.Text = string.Format(Loc.S("SurveyResidual"), delta.Length, delta.X, delta.Y);
            _checking = false;
        }
        else if (_aligning) Pick(Source(e.GetPosition(Plot)));
        else Hit(e.GetPosition(Plot), add);
    }

    void CoverageMode(object sender, RoutedEventArgs e)
    {
        _aligning = _checking = false;
        Mesh.IsChecked = true;
        UpdateStatus();
    }

    void EditCoverage(Point point)
    {
        var frame = _frame;
        _frame = null;
        if (_terrain == null || _registration == null) return;
        bool confirm = ConfirmFaces.IsChecked == true;
        var source = Source(point);
        var site = _registration.ToSite(source.X, source.Y);
        var box = frame.HasValue ? new RectangleGeometry(frame.Value) : null;
        foreach (var t in _terrain.Candidates)
        {
            if (frame is Rect rect)
            {
                var a = Vertex(t.A);
                var b = Vertex(t.B);
                var c = Vertex(t.C);
                // Принимаем только целые грани, исключаем даже частично задетые.
                if (confirm ? !(rect.Contains(a) && rect.Contains(b) && rect.Contains(c))
                    : TerrainRenderer.Polygon(a, b, c).FillContainsWithDetail(box!) == IntersectionDetail.Empty)
                    continue;
            }
            else if (!t.TrySampleElevation(site.X, site.Y, out _)) continue;
            if (confirm) _coverage.Add(SurveyFace.From(t));
            else _coverage.Remove(SurveyFace.From(t));
            if (!frame.HasValue) break;
        }
        _terrain = _terrain.WithCoverage(_coverage);
        UpdateStatus();
    }

    void SelectRows(IEnumerable<Row> rows, bool add)
    {
        _updating = true;
        if (!add) Rows.UnselectAll();
        foreach (var row in rows)
            if (!Rows.SelectedItems.Contains(row)) Rows.SelectedItems.Add(row);
        if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
        _updating = false;
        RenderPlot();
    }

    static double Distance(Point point, Point a, Point b)
    {
        Vector d = b - a;
        return d.LengthSquared == 0 ? (point - a).Length :
            (point - (a + d * Math.Clamp(Vector.Multiply(point - a, d) / d.LengthSquared, 0, 1))).Length;
    }

    void Hit(Point mouse, bool add)
    {
        var p = Source(mouse);
        double best = 8 / Factor;
        Row? hit = null;
        string? layer = null;
        foreach (var row in Underlay.IsChecked == true && _background != null ? _rows : _shown)
        {
            var t = row.Label;
            var a = new Point(t.X, t.Y);
            if (!VisibleLayer(t.Layer)) continue;
            if (t.Path is { } path)
            {
                if (!_shown.Contains(row)) continue;
                for (int i = 1; i < path.Length; i++)
                {
                    double gap = Distance(p, new(path[i - 1].X, path[i - 1].Y), new(path[i].X, path[i].Y));
                    if (gap <= best) (hit, best, layer) = (row, gap, t.Layer);
                }
                continue;
            }
            if (PairFilter.SelectedIndex == 4) continue;
            var b = Underlay.IsChecked == true && _page != null && t.SourceId is int id && id > 0 && id <= _page.Texts.Length
                ? new Point(_page.Texts[id - 1].EndX, _page.Texts[id - 1].EndY) : a;
            if (VectorMode && b != a)
            {
                var axis = b - a;
                var up = new Vector(-axis.Y, axis.X) * (0.65 / Math.Max(1, t.Text.Length));
                a += up;
                b += up;
                double gap = Math.Max(0, Distance(p, a, b) - up.Length);
                if (gap > best) continue;
                best = gap;
                hit = row;
                layer = t.Layer;
                continue;
            }
            double distance = Distance(p, a, b);
            if (distance > best) continue;
            best = distance;
            hit = row;
            layer = t.Layer;
        }
        if (hit == null && _page != null && Underlay.IsChecked == true)
        {
            foreach (var line in _page.Lines)
            {
                if (!VisibleLayer(line.Layer)) continue;
                double d = Distance(p, new(line.X1, line.Y1), new(line.X2, line.Y2));
                if (d >= best) continue;
                best = d;
                layer = line.Layer;
            }
        }
        if (layer == null) return;
        _updating = true;
        if (!add) Layers.UnselectAll();
        Layers.SelectedItems.Remove(Layers.Items[0]);
        var item = Layers.Items[Array.IndexOf(_layers, layer) + 1];
        if (!Layers.SelectedItems.Contains(item)) Layers.SelectedItems.Add(item);
        Layers.ScrollIntoView(item);
        _updating = false;
        Refresh();
        if (hit != null && _shown.Contains(hit)) SelectRows([hit], add);
    }

    void Redraw(object sender, RoutedEventArgs e)
    {
        if (!_updating) RenderPlot();
    }
    void Rows_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        if (Rows.SelectedItem is Row row && !new Rect(0, 0, Plot.ActualWidth, Plot.ActualHeight)
            .Contains(At(row.Label.X, row.Label.Y))) _center = new(row.Label.X, row.Label.Y);
        RenderPlot();
    }

    void RenderPlot()
    {
        if (Plot == null || _drawing == null || Plot.ActualWidth < 40 || Plot.ActualHeight < 40) return;
        var bounds = new Rect(0, 0, Plot.ActualWidth, Plot.ActualHeight);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke, null, bounds);
            dc.PushClip(new RectangleGeometry(bounds));
            if (VectorMode) DrawVectors(dc, bounds);
            else if (Underlay.IsChecked == true && _background != null)
                dc.DrawImage(_background, new Rect(At(0, 0), At(_drawing.Width, _drawing.Height)));
            DrawOverlays(dc);
            if (NaturalMarks.IsChecked == true && _natural?.Registration is { } tr && _registration != null)
            {
                var outline = new Pen(Brushes.DarkGreen, 1.5);
                foreach (var mark in _natural.Labels.Where(l => l.Elevation.HasValue))
                    dc.DrawEllipse(null, outline, Vertex(tr.ToSite(mark.X, mark.Y)), 5, 5);
            }
            var font = new Typeface("Segoe UI");
            var selected = Rows.SelectedItems.Cast<Row>().ToHashSet();
            var highlight = new Pen(Brushes.OrangeRed, 2);
            foreach (var row in _shown)
            {
                var t = row.Label;
                var point = At(t.X, t.Y);
                if (t.Path is { } path)
                {
                    var pen = selected.Contains(row) ? highlight : new Pen(!CanInclude(row) ? Brushes.Gray :
                        row.Included ? Brushes.Teal : Brushes.Crimson, 1.8);
                    for (int i = 1; i < path.Length; i++)
                        dc.DrawLine(pen, At(path[i - 1].X, path[i - 1].Y), At(path[i].X, path[i].Y));
                }
                if (!bounds.Contains(point)) continue;
                if (Points.IsChecked == true && t.Path == null)
                    dc.DrawEllipse(row.Issue.Length != 0 ? Brushes.Crimson : row.Included ? Brushes.Teal :
                        t.Elevation.HasValue ? Brushes.RoyalBlue : Brushes.SlateGray, null, point, 3, 3);
                if (Labels.IsChecked == true)
                    dc.DrawText(new FormattedText(t.Level?.ToString("F2") ?? t.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        font, 12, Brushes.DarkBlue, VisualTreeHelper.GetDpi(Plot).PixelsPerDip), point + new Vector(4, -15));
                if (selected.Contains(row)) dc.DrawEllipse(null, highlight, point, 6, 6);
            }
            if (_aligning && _first is Point p) dc.DrawEllipse(null, highlight, At(p.X, p.Y), 5, 5);
            if (_frame is Rect frame) dc.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 1), frame);
            dc.Pop();
        }
        group.Freeze();
        PlotImage.Source = new DrawingImage(group);
    }
}
