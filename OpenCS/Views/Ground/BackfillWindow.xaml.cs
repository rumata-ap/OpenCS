using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Geometry;
using CSground.Interpolation;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class BackfillWindow : Window
{
    readonly List<object?[]> lines = [];
    readonly List<Polygon> polygons = [];
    readonly string[] headers = Loc.S("GeoFillHeaders").Split('|');
    Polygon? highlighted;

    public BackfillWindow(BackfillSchedule plan, bool saved)
    {
        InitializeComponent();
        Title = Loc.S(saved ? "GeoSavedFill" : "GeoPlanFill");
        Summary.Text = GroundCalculationService.BackfillSummary(plan);
        Warning.Text = plan.OutsideArea > 0 ? Loc.S("GeoOutsideAuto") :
            plan.Area == 0 ? Loc.S("GeoNoFill") : "";
        for (int i = 0; i < headers.Length; i++)
            Rows.Columns.Add(new DataGridTextColumn
            {
                Header = headers[i],
                Binding = new Binding($"[{i}]") { StringFormat = "{0:0.######}" }
            });
        var points = plan.Cells.SelectMany(c => c.Ring).Concat(plan.Unloading.SelectMany(r => r)).ToArray();
        double x = points.Min(p => p.X), y = points.Min(p => p.Y);
        double w = points.Max(p => p.X) - x, h = points.Max(p => p.Y) - y;
        double scale = Math.Min(980 / w, 400 / h);
        Point Project(Point2d p) => new(500 + (p.X-x-w/2)*scale, 210 - (p.Y-y-h/2)*scale);
        double max = plan.Cells.Select(c => c.Pressure).DefaultIfEmpty().Max();
        foreach (var c in plan.Cells)
        {
            int id = polygons.Count + 1;
            var first = lines.Count;
            foreach (var l in c.Layers.Cast<BackfillLayer?>().DefaultIfEmpty())
                lines.Add([id, c.Pressure, c.Area, c.Center.X, c.Center.Y, l?.Stage, l?.IgeId, l?.Material,
                    l?.Bottom, l?.Top, plan.Contact, l?.Height, c.Water, l?.Wet, l?.Gamma, l?.Pressure,
                    c.Area * l?.Height, c.Area * l?.Pressure, Loc.S(c.Inside ? "GeoInPit" : "GeoOutPit")]);
            var color = c.Pressure == 0 ? Colors.LightGray : !c.Inside ? Colors.Salmon :
                Color.FromRgb((byte)(207-190*c.Pressure/max), (byte)(240-125*c.Pressure/max), (byte)(245-117*c.Pressure/max));
            var polygon = new Polygon
            {
                Points = new(c.Ring.Select(Project)), Fill = new SolidColorBrush(color),
                Stroke = Brushes.White, StrokeThickness = .45, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = string.Format(Loc.S("GeoCellHint"), id, c.Height, c.Pressure, c.Area)
            };
            polygon.MouseLeftButtonDown += (_, _) =>
            {
                Rows.SelectedItem = lines[first];
                Rows.ScrollIntoView(lines[first]);
            };
            polygons.Add(polygon);
            Map.Children.Add(polygon);
        }
        // Обводим внешнюю границу объединения без диагоналей триангуляции.
        var edges = new HashSet<(Point2d,Point2d)>();
        foreach (var ring in plan.Unloading)
        {
            var a = ring[^1];
            foreach (var b in ring)
            {
                if (!edges.Remove((b,a))) edges.Add((a,b));
                a = b;
            }
        }
        foreach (var (a,b) in edges)
            Map.Children.Add(new Polyline { Points = [Project(a),Project(b)], Stroke = Brushes.RoyalBlue,
                StrokeThickness = 2, StrokeDashArray = [4,2], IsHitTestVisible = false });
        Map.ClipToBounds = true;
        foreach (var ring in plan.Foundations)
            Map.Children.Add(new Polygon { Points = new(ring.Select(Project)), Stroke = Brushes.MidnightBlue,
                StrokeThickness = 2, IsHitTestVisible = false });
        Rows.ItemsSource = lines;
        if (lines.Count > 0)
        {
            Rows.SelectedItem = lines.FirstOrDefault(l => !plan.Cells[(int)l[0]!-1].Inside && (double)l[1]! > 0) ?? lines[0];
            Rows.ScrollIntoView(Rows.SelectedItem);
        }
    }

    void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (highlighted != null)
        {
            highlighted.Stroke = Brushes.White;
            highlighted.StrokeThickness = .45;
            Panel.SetZIndex(highlighted, 0);
        }
        if (Rows.SelectedItem is not object[] row) return;
        highlighted = polygons[(int)row[0]-1];
        highlighted.Stroke = Brushes.DarkOrange;
        highlighted.StrokeThickness = 3;
        Panel.SetZIndex(highlighted, 1);
    }

    void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "CSV|*.csv", DefaultExt = ".csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true));
            writer.WriteLine(string.Join(';', headers));
            foreach (var row in lines)
                writer.WriteLine(string.Join(';', row.Select(v => v is string s
                    ? "\"" + s.Replace("\"", "\"\"") + "\"" : v?.ToString())));
        }
        catch (Exception ex) { Warning.Text = ex.Message; }
    }
}
