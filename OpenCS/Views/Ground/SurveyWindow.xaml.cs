using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using OpenCS.Services.Cad;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

/// <summary>Просмотр подписей пространства модели. В проект попадает только показанная выборка.</summary>
public partial class SurveyWindow : Window
{
    readonly bool _replace;
    SurveyDrawing? _drawing;
    SurveyLabel[] _shown = [];
    public SurveyDrawing? Result { get; private set; }

    public SurveyWindow(SurveyDrawing? current)
    {
        InitializeComponent();
        _replace = current != null;
        if (current != null) ShowDrawing(current);
    }

    async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Loc.S("SurveyFilter") };
        if (dialog.ShowDialog(this) != true) return;
        IsEnabled = false;
        try
        {
            string path = dialog.FileName;
            ShowDrawing(await Task.Run(() => DwgSurveyReader.Read(path)));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { IsEnabled = true; }
    }

    void ShowDrawing(SurveyDrawing drawing)
    {
        _drawing = drawing;
        Layers.ItemsSource = drawing.Labels.Select(t => t.Layer).Distinct().Order().Prepend(Loc.S("SurveyAll")).ToArray();
        Layers.SelectedIndex = 0;
    }

    void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_drawing == null || Layers.SelectedIndex < 0) return;
        string? layer = Layers.SelectedIndex == 0 ? null : Layers.SelectedItem as string;
        _shown = _drawing.Labels.Where(t => (layer == null || t.Layer == layer)
            && (OnlyNumbers.IsChecked != true || t.Elevation.HasValue)).ToArray();
        Rows.ItemsSource = _shown;
        SaveButton.IsEnabled = _shown.Length > 0;
        Summary.Text = string.Format(Loc.S("SurveyInfo"), _drawing.FileName, _shown.Length,
            _drawing.Labels.Length, _drawing.MetersPerUnit?.ToString("G8") ?? Loc.S("SurveyUnknown"));
        RenderPlot();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_drawing == null || _shown.Length == 0) return;
        if (_replace && MessageBox.Show(this, Loc.S("SurveyReplace"), Title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Result = _drawing with { Labels = _shown };
        DialogResult = true;
    }

    void Rows_SelectionChanged(object sender, RoutedEventArgs e) => RenderPlot();
    void Plot_SizeChanged(object sender, SizeChangedEventArgs e) => RenderPlot();

    void RenderPlot()
    {
        double w = Plot.ActualWidth, h = Plot.ActualHeight;
        if (w < 40 || h < 40 || _shown.Length == 0) { Plot.Source = null; return; }
        double x = _shown.Min(t => t.X), y = _shown.Min(t => t.Y);
        double dx = _shown.Max(t => t.X) - x, dy = _shown.Max(t => t.Y) - y;
        double scale = Math.Min((w - 32) / Math.Max(dx, 1e-9), (h - 32) / Math.Max(dy, 1e-9));
        Point At(SurveyLabel t) => new(w / 2 + (t.X - x - dx / 2) * scale, h / 2 - (t.Y - y - dy / 2) * scale);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, w, h));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
            var font = new Typeface("Segoe UI");
            var occupied = new HashSet<(int, int)>();
            foreach (var t in _shown)
            {
                var point = At(t);
                if (!occupied.Add(((int)point.X, (int)point.Y))) continue;
                dc.DrawEllipse(t.Elevation.HasValue ? Brushes.Teal : Brushes.SlateGray, null, point, 2, 2);
                if (_shown.Length <= 200)
                {
                    var text = new FormattedText(t.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        font, 11, Brushes.Black, VisualTreeHelper.GetDpi(Plot).PixelsPerDip);
                    dc.DrawText(text, new Point(Math.Max(0, Math.Min(w - text.Width, point.X + 3)), point.Y - 14));
                }
            }
            if (Rows.SelectedItem is SurveyLabel selected)
                dc.DrawEllipse(null, new Pen(Brushes.OrangeRed, 2), At(selected), 6, 6);
            dc.Pop();
        }
        group.Freeze();
        Plot.Source = new DrawingImage(group);
    }
}
