using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Calculations.Sp22;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class GroundFoundationPage
{
    GroundReport? report;

    void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PasternakPanel == null) return;
        PasternakPanel.Visibility = CalcKindBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        MethodBox.IsEnabled = CalcKindBox.SelectedIndex == 2;
        TabStrength.IsEnabled = CalcKindBox.SelectedIndex == 0;
    }

    async void Calculate_Click(object sender, RoutedEventArgs e)
    {
        RunGroundCalc.IsEnabled = false;
        FromReactions.IsEnabled = false;
        CalcMessage.Text = Loc.S("GroundCalcBusy");
        try
        {
            var b = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            var kind = CalcKindBox.SelectedIndex switch
            {
                0 => GroundCalcKind.Sp22RP,
                1 => GroundCalcKind.Sp22Settlement,
                3 => GroundCalcKind.Pasternak,
                _ => GroundCalcKind.SubgradeField
            };
            var settings = new Sp22Options(MethodBox.SelectedIndex + 1, TabStrength.IsChecked == true,
                ParseOpt(EeBox.Text) ?? -1, ParseOpt(PitBox.Text) ?? -1);
            if (sender == FromReactions && CalcsGrid.SelectedItem is GroundCalcResult saved)
            {
                kind = GroundCalcKind.SubgradeField;
                settings = settings with { Method = 1, ReactionsFrom = saved.Id };
            }
            if (kind == GroundCalcKind.Pasternak)
            {
                double? Read(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null :
                    ParseOpt(box.Text) is double d && double.IsFinite(d) ? d : throw new GroundInputException("GroundCalcGeometry");
                settings = settings with
                {
                    Grid = ParseI(SoilGrid.Text, -1),
                    Pasternak = new(Read(Bed1), Read(Bed2), Read(PlateE), Read(PlateNu) ?? .2, Read(PlateH), Read(SoilPad) ?? 6)
                };
            }
            var (result, calculated) = await Task.Run(() => GroundCalculationService.Calculate(b, _foundationId, kind, settings));
            if (!IsLoaded) return;
            var current = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            if (result.InputSnapshotJson != GroundCalculationService.Snapshot(current, calculated.Options))
                throw new GroundInputException("GroundCalcStale");
            _vm.GroundDb.InsertGroundCalcResult(result);
            var list = _vm.GroundDb.GetGroundCalcResults(_siteId)
                .Where(r => r.TargetId == _foundationId && r.TargetType == GroundCalcTargetType.Foundation).ToList();
            CalcsGrid.ItemsSource = list;
            CalcsGrid.SelectedItem = list.First(r => r.Id == result.Id);
            CalcsGrid.ScrollIntoView(CalcsGrid.SelectedItem);
            _vm.RefreshGroundTree();
        }
        catch (GroundInputException ex) { CalcMessage.Text = Loc.S(ex.Issue.MessageKey); }
        catch (Exception ex) { CalcMessage.Text = ex.Message; }
        finally { RunGroundCalc.IsEnabled = true; FromReactions.IsEnabled = true; }
    }

    void CalcSelected(object sender, SelectionChangedEventArgs e)
    {
        report = null;
        FromReactions.Visibility = Visibility.Collapsed;
        ExportCalc.IsEnabled = false;
        CalcRows.ItemsSource = null;
        CalcSummary.Text = CalcMessage.Text = Legend.Text = "";
        Plot.Children.Clear();
        PlotKind.Visibility = Visibility.Collapsed;
        if (CalcsGrid.SelectedItem is not GroundCalcResult r) return;
        try
        {
            var data = JsonSerializer.Deserialize<GroundReport>(r.ResultJson);
            if (data?.Options == null || data.Layers == null || data.Points == null || data.Warnings == null)
                throw new JsonException();
            var b = GroundSiteBundle.Load(_vm.GroundDb, _siteId)!;
            if (GroundCalculationService.Snapshot(b, data.Options) != r.InputSnapshotJson)
                CalcMessage.Text = Loc.S("GroundCalcStale");
            report = data;
            CalcSummary.Text = GroundCalculationService.Summary(data);
            ExportCalc.IsEnabled = true;
            MethodBox.SelectedIndex = data.Options.Method - 1;
            TabStrength.IsChecked = data.Options.TabulatedStrength;
            PitBox.Text = data.Options.PitMargin.ToString(CultureInfo.CurrentCulture);
            EeBox.Text = data.Options.EeRatio.ToString(CultureInfo.CurrentCulture);
            CalcKindBox.SelectedIndex = data.Coupled != null ? 3 : r.CalcKind == GroundCalcKind.Sp22RP ? 0 : r.CalcKind == GroundCalcKind.Sp22Settlement ? 1 : 2;
            if (data.Coupled != null && data.Options.Pasternak is { } p)
            {
                FromReactions.Visibility = Visibility.Visible;
                Bed1.Text = p.C1?.ToString() ?? ""; Bed2.Text = p.C2?.ToString() ?? "";
                PlateE.Text = p.PlateEMPa?.ToString() ?? ""; PlateH.Text = p.Thickness?.ToString() ?? "";
                PlateNu.Text = p.PlateNu.ToString(); SoilGrid.Text = data.Options.Grid.ToString(); SoilPad.Text = p.Padding.ToString();
                PlotKind.ItemsSource = new[] { "Wmm", "ContactKpa", "BackgroundMm", "C1", "C2", "MeshView" }
                    .Select(k => Loc.S("GroundCalc" + k)).ToArray();
                PlotKind.Visibility = Visibility.Visible;
                PlotKind.SelectedIndex = 0;
                return;
            }
            if (data.Resistance != null) return;
            PlotKind.ItemsSource = (data.Points.Length > 0 ? new[] { "Layer", "Smm", "Hc", "C1", "C2", "Q" } : new[] { "Layer" })
                .Select(k => Loc.S("GroundCalc" + k)).ToArray();
            PlotKind.Visibility = Visibility.Visible;
            PlotKind.SelectedIndex = data.Points.Length > 0 ? 3 : 0;
        }
        catch (JsonException) { CalcMessage.Text = Loc.S("GroundCalcStale"); }
    }

    void CalcHeader(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        e.Column.Header = Loc.S("GroundCalc" + e.PropertyName);
        if (e.Column is DataGridTextColumn c) c.Binding = new Binding(e.PropertyName) { StringFormat = "G6" };
    }

    void ExportCalc_Click(object sender, RoutedEventArgs e)
    {
        if (report == null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = Loc.S(report.Resistance == null ? "GroundCalcFormat" : "GroundCalcCsv") };
        if (dialog.ShowDialog() != true) return;
        try { GroundCalculationService.Export(report, dialog.FileName, PlotKind.SelectedIndex == 0); }
        catch (Exception ex) { CalcMessage.Text = ex.Message; }
    }

    void PlotChanged(object sender, SelectionChangedEventArgs e)
    {
        if (report == null || PlotKind.SelectedIndex < 0) return;
        CalcRows.ItemsSource = report.Coupled is { } c ? c.Nodes : PlotKind.SelectedIndex == 0 ? report.Layers : report.Points;
        DrawCalculation();
    }

    void PlotResized(object sender, SizeChangedEventArgs e) => DrawCalculation();

    void DrawBed(PasternakReport mesh, double width, double height)
    {
        int mode = PlotKind.SelectedIndex;
        var nodes = mesh.Nodes;
        var cells = mesh.Cells.Where(t => mode != 1 || t.Plate).ToArray();
        var visible = nodes.Where(t => mode != 1 || t.Area > 0).ToArray();
        double x = visible.Min(p => p.X), y = visible.Max(p => p.Y);
        double scale = Math.Min((width - 4) / (visible.Max(p => p.X) - x), (height - 4) / (y - visible.Min(p => p.Y)));
        Point P(int i) => new((nodes[i].X - x) * scale, (y - nodes[i].Y) * scale);
        double Value(int i) => mode switch { 1 => nodes[i].ContactKpa ?? 0, 2 => nodes[i].BackgroundMm, _ => nodes[i].Wmm };
        double min = mode == 3 ? cells.Min(t => t.C1) : mode == 4 ? cells.Min(t => t.C2) : nodes.Select((_, i) => i).Where(i => mode != 1 || nodes[i].Area > 0).Min(Value);
        double max = mode == 3 ? cells.Max(t => t.C1) : mode == 4 ? cells.Max(t => t.C2) : nodes.Select((_, i) => i).Where(i => mode != 1 || nodes[i].Area > 0).Max(Value);
        var drawing = new DrawingGroup();
        var edges = new HashSet<(int, int)>();
        void Edge(int a, int b)
        {
            var pair = a < b ? (a, b) : (b, a);
            if (!edges.Add(pair)) edges.Remove(pair);
        }
        var palette = Enumerable.Range(0, 101).Select(i => new SolidColorBrush(Color.FromRgb(
            (byte)(30 + 2.1 * i), (byte)(80 + 100 - Math.Abs(2 * i - 100)), (byte)(220 - 1.8 * i)))).ToArray();
        using (var dc = drawing.Open())
        {
            foreach (var t in cells)
            {
                if (t.Plate) { Edge(t.A, t.B); Edge(t.B, t.C); Edge(t.C, t.A); }
                double v = mode switch { 3 => t.C1, 4 => t.C2, _ => (Value(t.A) + Value(t.B) + Value(t.C)) / 3 };
                var brush = mode == 5 ? (t.Plate ? Brushes.SkyBlue : Brushes.LightGray) :
                    palette[max > min ? Math.Clamp((int)(100 * (v - min) / (max - min)), 0, 100) : 50];
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    ctx.BeginFigure(P(t.A), true, true);
                    ctx.LineTo(P(t.B), true, false); ctx.LineTo(P(t.C), true, false);
                }
                dc.DrawGeometry(brush, new Pen(mode == 5 ? Brushes.SlateGray : brush, .55), path);
            }
            var border = new Pen(Brushes.Black, 1.3);
            foreach (var (a, b) in edges) dc.DrawLine(border, P(a), P(b));
        }
        drawing.Freeze();
        Plot.Children.Add(new Image { Source = new DrawingImage(drawing) });
        Legend.Text = mode == 5 ? Loc.S("GroundCalcMeshView") : string.Format(Loc.S("GroundCalcScale"), PlotKind.SelectedItem, min, max);
    }

    void DrawCalculation()
    {
        Plot.Children.Clear();
        double w = Plot.ActualWidth, h = Plot.ActualHeight;
        if (report == null || w < 10 || h < 10) return;
        if (report.Coupled is { } mesh) { DrawBed(mesh, w, h); return; }
        if (report.Layers.Length == 0) return;
        if (PlotKind.SelectedIndex <= 0)
        {
            double max = report.Layers.Max(r => Math.Max(r.SigmaG, r.SigmaP));
            foreach (bool self in new[] { true, false })
            {
                var curve = new Polyline { Stroke = self ? Brushes.SteelBlue : Brushes.DarkOrange, StrokeThickness = 2 };
                foreach (var row in report.Layers)
                    curve.Points.Add(new((self ? row.SigmaG : row.SigmaP) * w / max, row.Z * h / report.Hc));
                Plot.Children.Add(curve);
            }
            Legend.Text = string.Format(Loc.S("GroundCalcLegend"), max, report.Hc);
            return;
        }
        var pts = report.Points;
        if (pts.Length == 0) return;
        int index = PlotKind.SelectedIndex;
        double Value(FieldPoint p) => index switch { 1 => p.Smm, 2 => p.Hc, 3 => p.C1, 4 => p.C2, _ => p.Q };
        double x = pts.Min(p => p.X), y = pts.Min(p => p.Y), dx = pts.Max(p => p.X) - x, dy = pts.Max(p => p.Y) - y;
        double min = pts.Min(Value), maxV = pts.Max(Value);
        double size = Math.Clamp(Math.Min(w, h) / Math.Sqrt(pts.Length), 2, 32);
        double scale = Math.Min((w - size) / Math.Max(dx, .001), (h - size) / Math.Max(dy, .001));
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
            foreach (var p in pts)
            {
                double t = maxV > min ? (Value(p) - min) / (maxV - min) : .5;
                var brush = new SolidColorBrush(Color.FromRgb((byte)(30 + 210 * t), (byte)(80 + 100 * (1 - Math.Abs(2 * t - 1))), (byte)(220 - 180 * t)));
                dc.DrawRectangle(brush, null, new Rect((p.X - x) * scale, (dy - p.Y + y) * scale, size, size));
            }
        drawing.Freeze();
        var img = new Image { Source = new DrawingImage(drawing), Width = dx * scale + size, Height = dy * scale + size };
        Plot.Children.Add(img);
        Legend.Text = string.Format(Loc.S("GroundCalcScale"), PlotKind.SelectedItem, min, maxV);
    }
}
