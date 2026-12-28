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
    readonly List<StreamGeometry> regions = [];
    readonly string[] headers = Loc.S("GeoFillHeaders").Split('|');
    readonly System.Windows.Shapes.Path highlighted = new()
    {
        Stroke = Brushes.DarkOrange, StrokeThickness = 3, IsHitTestVisible = false
    };

    public BackfillWindow(BackfillSchedule plan, bool saved)
    {
        InitializeComponent();
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
        Panel.SetZIndex(highlighted, 1);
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
        var index = new CSgeometry.SpatialIndex2d<int>();
        var firstRows = new List<int>();
        var drawing = new DrawingGroup();
        var border = new Pen(Brushes.White, .45);
        border.Freeze();
        var brushes = new Dictionary<Color, SolidColorBrush>();
        string inside = Loc.S("GeoInPit"), outside = Loc.S("GeoOutPit");
        foreach (var c in plan.Cells)
        {
            int id = regions.Count + 1;
            var first = lines.Count;
            foreach (var l in c.Layers.Cast<BackfillLayer?>().DefaultIfEmpty())
                lines.Add([id, c.Pressure, c.Area, c.Center.X, c.Center.Y, l?.Stage, l?.IgeId, l?.Material,
                    l?.Bottom, l?.Top, plan.Contact, l?.Height, c.Water, l?.Wet, l?.Gamma, l?.Pressure,
                    c.Area * l?.Height, c.Area * l?.Pressure, c.Inside ? inside : outside]);
            var color = c.Pressure == 0 ? Colors.LightGray : !c.Inside ? Colors.Salmon :
                Color.FromRgb((byte)(207-190*c.Pressure/max), (byte)(240-125*c.Pressure/max), (byte)(245-117*c.Pressure/max));
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(Project(c.Ring[0]), true, true);
                for (int j = 1; j < c.Ring.Length; j++) ctx.LineTo(Project(c.Ring[j]), true, false);
            }
            geometry.Freeze();
            var bounds = geometry.Bounds;
            index.Insert(new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom), id - 1);
            regions.Add(geometry);
            firstRows.Add(first);
            if (!brushes.TryGetValue(color, out var brush))
            {
                brushes[color] = brush = new SolidColorBrush(color);
                brush.Freeze();
            }
            var cell = new GeometryDrawing(brush, border, geometry);
            cell.Freeze();
            drawing.Children.Add(cell);
        }
        // Один рисунок вместо десятков тысяч элементов WPF. Выбор — по индексу в координатах плана.
        index.Build();
        drawing.Freeze();
        Map.Background = new DrawingBrush(drawing)
        {
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0,0,1000,420)
        };
        Map.Children.Add(highlighted);
        int Hit(Point p) => index.Query(new(p.X,p.Y,p.X,p.Y))
            .FirstOrDefault(i => regions[i].FillContains(p), -1);
        Map.MouseLeftButtonDown += (_, e) =>
        {
            int i = Hit(e.GetPosition(Map));
            if (i < 0) return;
            Rows.Focus();
            Rows.SelectedItem = lines[firstRows[i]];
            Rows.ScrollIntoView(Rows.SelectedItem);
        };
        int hovered = -1;
        Map.MouseMove += (_, e) =>
        {
            int i = Hit(e.GetPosition(Map));
            if (i == hovered) return;
            hovered = i;
            Map.Cursor = i < 0 ? null : System.Windows.Input.Cursors.Hand;
            Map.ToolTip = i < 0 ? null : string.Format(Loc.S("GeoCellHint"), i+1,
                plan.Cells[i].Height, plan.Cells[i].Pressure, plan.Cells[i].Area);
        };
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
        highlighted.Data = Rows.SelectedItem is object[] row ? regions[(int)row[0]-1] : null;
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
                    ? "\"" + s.Replace("\"", "\"\"") + "\"" : v is double number ? number.ToString("G15") : v?.ToString())));
        }
        catch (Exception ex) { Warning.Text = ex.Message; }
    }
}
