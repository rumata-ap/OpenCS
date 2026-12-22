using System.Globalization;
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
        public SurveyLabel Label { get; } = label;
        public bool Included { get; set; } = included;
    }

    readonly bool _replace;
    SurveyDrawing? _drawing;
    Row[] _rows = [], _shown = [];
    string[] _layers = [];
    BitmapImage? _background;
    VectorPdfPage? _page;
    DxfCoordTransform? _registration;
    SurveyTerrainResult? _terrain;
    bool _updating;
    public SurveyDrawing? Result { get; private set; }

    public SurveyWindow(SurveyDrawing? current)
    {
        InitializeComponent();
        _replace = current != null;
        if (current != null) ShowDrawing(current, null, true);
    }

    static (SurveyDrawing, VectorPdfPage?) Read(string path, int number)
    {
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
        _drawing = drawing;
        _terrain = null;
        var accepted = drawing.Labels.ToHashSet();
        _rows = (drawing.SourceLabels ?? drawing.Labels).Select((label, index) =>
            new Row(label with { SourceId = label.SourceId ?? index + 1 }, saved && accepted.Contains(label))).ToArray();
        _layers = _rows.Select(r => r.Label.Layer).Concat(page?.Layers ?? []).Distinct().Order().ToArray();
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

    void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    void Refresh()
    {
        if (_updating || _drawing == null) return;
        _updating = true;
        var layers = Layers.SelectedItems.Cast<string>().ToHashSet();
        bool all = layers.Count == 0 || layers.Contains(Loc.S("SurveyAll"));
        _shown = _rows.Where(r => (all || layers.Contains(r.Label.Layer == "" ? Loc.S("SurveyNone") : r.Label.Layer))
            && (OnlyNumbers.IsChecked != true || r.Label.Elevation.HasValue)
            && (OnlyAccepted.IsChecked != true || r.Included)).ToArray();
        Rows.ItemsSource = _shown;
        string name = _drawing.PageNumber is int n ? string.Format(Loc.S("SurveySheet"), _drawing.FileName, n) : _drawing.FileName;
        Summary.Text = string.Format(Loc.S("SurveyInfo"), name, _shown.Length,
            _rows.Length, _drawing.MetersPerUnit?.ToString("G8") ?? Loc.S("SurveyUnknown"));
        _updating = false;
        UpdateStatus();
    }

    void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_shown.Length == 0) return;
        foreach (var row in _rows) row.Included = false;
        SetIncluded(_shown, true);
    }

    void Include_Click(object sender, RoutedEventArgs e) => SetIncluded(Rows.SelectedItems.Cast<Row>(), true);
    void Exclude_Click(object sender, RoutedEventArgs e) => SetIncluded(Rows.SelectedItems.Cast<Row>(), false);

    void SetIncluded(IEnumerable<Row> rows, bool include)
    {
        foreach (var row in rows) row.Included = include;
        _terrain = null;
        Refresh();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_drawing == null || !SaveButton.IsEnabled) return;
        if (_replace && MessageBox.Show(this, Loc.S("SurveyReplace"), Title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Result = _drawing with { Labels = Accepted(), SourceLabels = _rows.Select(r => r.Label).ToArray(),
            Registration = _registration };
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
        _terrain = null;
        UpdateStatus();
    }

    void RangeChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating && _drawing != null) UpdateStatus();
    }

    void Rebuild(object sender, RoutedEventArgs e)
    {
        if (!_updating && _drawing != null) UpdateStatus();
    }
    bool Outside(Row row) => row.Label.Elevation is double z && (z < Number(Low.Text) || z > Number(High.Text));

    void UpdateStatus()
    {
        var accepted = Accepted();
        var heights = accepted.Select(t => t.Elevation).Where(z => z.HasValue).ToArray();
        bool valid = _registration != null || (ScaleInput.Text.Trim() == "" && Number(ShiftX.Text) == 0 &&
            Number(ShiftY.Text) == 0 && Number(Angle.Text) == 0);
        SaveButton.IsEnabled = accepted.Length > 0 && valid;
        Status.Text = string.Format(Loc.S("SurveyCount"), accepted.Length, heights.Length, heights.Min(), heights.Max())
            + " · " + Loc.S("SurveyAlert") + " " + _rows.Count(r => r.Included && Outside(r));
        if (!valid) Status.Text += " · " + Loc.S("SurveyTransformError");
        else if (ShowTerrain || ShowBores.IsChecked == true || ShowFoundations.IsChecked == true)
        {
            if (_registration == null) Status.Text += " · " + Loc.S("SurveyCheckScale");
            else if (ShowTerrain)
            {
                _terrain ??= SurveyTerrainBuilder.Build(accepted, _registration, 1);
                Status.Text += " · " + string.Format(Loc.S("SurveyMeshInfo"), _terrain.Mesh?.Triangles.Count ?? 0,
                    _terrain.Issues.Count(i => i.Kind == SurveyIssueKind.Duplicate),
                    _terrain.Issues.Count(i => i.Kind == SurveyIssueKind.Conflict));
                if (Contours.IsChecked == true && _terrain.Mesh is { MinElevation: double min, MaxElevation: double max })
                    Status.Text += " · " + string.Format(Loc.S("SurveyInterval"), Interval(max - min));
            }
        }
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
        _terrain = null;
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
        if (_frame is Rect frame)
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
            var b = _page != null && t.SourceId is int id ? new Point(_page.Texts[id - 1].EndX, _page.Texts[id - 1].EndY) : a;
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
        if (hit != null && _shown.Contains(hit)) SelectRows([hit], false);
    }

    void Redraw(object sender, RoutedEventArgs e) => RenderPlot();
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
            if (Underlay.IsChecked == true && _background != null)
                dc.DrawImage(_background, new Rect(At(0, 0), At(_drawing.Width, _drawing.Height)));
            DrawOverlays(dc);
            var font = new Typeface("Segoe UI");
            var selected = Rows.SelectedItems.Cast<Row>().ToHashSet();
            var highlight = new Pen(Brushes.OrangeRed, 2);
            foreach (var row in _shown)
            {
                var t = row.Label;
                var point = At(t.X, t.Y);
                if (!bounds.Contains(point)) continue;
                if (Points.IsChecked == true)
                    dc.DrawEllipse(Outside(row) ? Brushes.Crimson : row.Included ? Brushes.Teal :
                        t.Elevation.HasValue ? Brushes.RoyalBlue : Brushes.SlateGray, null, point, 3, 3);
                if (Labels.IsChecked == true)
                    dc.DrawText(new FormattedText(t.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        font, 12, Brushes.DarkBlue, VisualTreeHelper.GetDpi(Plot).PixelsPerDip), point + new Vector(4, -15));
                if (selected.Contains(row)) dc.DrawEllipse(null, highlight, point, 6, 6);
            }
            if (_aligning && _first is Point p) dc.DrawEllipse(null, highlight, At(p.X, p.Y), 5, 5);
            if (_frame is Rect frame) dc.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 1), frame);
            dc.Pop();
        }
        group.Freeze();
        Plot.Source = new DrawingImage(group);
    }
}
