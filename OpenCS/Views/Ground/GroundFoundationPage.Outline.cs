using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground;

public partial class GroundFoundationPage
{
    readonly ObservableCollection<StructureVertex> _outline = [];
    SldMesh? _mesh;
    bool _loadingOutline;
    bool _outlineEdited;

    void LoadOutline()
    {
        if (_f == null) return;
        _loadingOutline = true;
        _mesh = SldMesh.Read(_f);
        if (_mesh != null)
        {
            MeshTab.Visibility = Visibility.Visible;
            MeshGrid.ItemsSource = _mesh.Elements;
            UpdateMeshSummary();
            OutlineGrid.IsReadOnly = true;
            OutlineActions.Visibility = OutlineModes.Visibility = Visibility.Collapsed;
            ImportedOutline.Visibility = Visibility.Visible;
        }
        foreach (var p in FoundationCentroid.ParseContour(_f.ContourJson))
            _outline.Add(new StructureVertex { X = p.X, Y = p.Y });
        OutlineGrid.ItemsSource = _outline;
        PolygonMode.IsChecked = _outline.Count > 0;
        RectangleMode.IsChecked = _outline.Count == 0;
        foreach (var box in new[] { XBox, YBox, BBox, LBox, AlfaBox })
            box.TextChanged += (_, _) => DrawOutline();
        _loadingOutline = false;
        UpdateOutlineMode();
    }

    void UpdateMeshSummary()
    {
        if (_mesh == null || _f == null) return;
        var calcCount = _mesh.Elements.Length;
        var auxCount = _mesh.AuxiliaryRecords?.Length ?? 0;
        var nSum = _mesh.Elements.Sum(e => e.N);
        var outerPts = FoundationCentroid.ParseContour(_f.ContourJson);
        var footprintArea = FoundationCentroid.PolygonArea(outerPts)
            - _mesh.Holes.Sum(hole => FoundationCentroid.PolygonArea(hole));
        var area = footprintArea > 1e-9 ? footprintArea : _mesh.Elements.Sum(e => e.Area);
        var qAvg = area > 1e-9 ? nSum / area : 0.0;

        MeshSummaryText.Text = auxCount > 0
            ? string.Format(Loc.S("GroundMeshSummaryWithAux"), calcCount, area, nSum, qAvg, auxCount)
            : string.Format(Loc.S("GroundMeshSummary"), calcCount, area, nSum, qAvg);

        if (_mesh.Warnings is { Length: > 0 })
        {
            var lines = _mesh.Warnings.Select(code =>
            {
                var key = $"GroundSldCode_{code}";
                var text = Loc.S(key);
                return text == key ? code : text;
            });
            MeshWarningsText.Text = string.Join("; ", lines);
            MeshWarningsText.Visibility = Visibility.Visible;
        }
        else
        {
            MeshWarningsText.Text = "";
            MeshWarningsText.Visibility = Visibility.Collapsed;
        }
    }

    List<Point2d> Footprint()
    {
        if (PolygonMode.IsChecked == true)
            return _outline.Select(v => new Point2d(v.X, v.Y)).ToList();
        return SldSiteMapper.BuildRectangleContour(ParseD(XBox.Text), ParseD(YBox.Text),
            ParseD(BBox.Text), ParseD(LBox.Text), ParseD(AlfaBox.Text))
            .Select(p => new Point2d(p.X, p.Y)).ToList();
    }

    void OutlineMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingOutline || _f == null) return;
        GroundGridHelper.CommitEdits(OutlineGrid);
        if (PolygonMode.IsChecked == true && _outline.Count == 0 && ParseD(BBox.Text) > 0 && ParseD(LBox.Text) > 0)
        {
            foreach (var p in SldSiteMapper.BuildRectangleContour(ParseD(XBox.Text), ParseD(YBox.Text),
                         ParseD(BBox.Text), ParseD(LBox.Text), ParseD(AlfaBox.Text)))
                _outline.Add(new StructureVertex { X = Math.Round(p.X, 6), Y = Math.Round(p.Y, 6) });
        }
        _outlineEdited = true;
        UpdateOutlineMode();
    }

    void UpdateOutlineMode()
    {
        bool polygon = PolygonMode.IsChecked == true;
        OutlineTable.Visibility = polygon ? Visibility.Visible : Visibility.Collapsed;
        foreach (var box in new[] { XBox, YBox, BBox, LBox, AlfaBox })
            box.IsReadOnly = polygon;
        DrawOutline();
    }

    void NumberOutlineRow(object sender, DataGridRowEventArgs e) => e.Row.Header = e.Row.GetIndex() + 1;

    void AddVertex_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(OutlineGrid);
        int i = OutlineGrid.SelectedIndex >= 0 ? OutlineGrid.SelectedIndex : _outline.Count - 1;
        var v = new StructureVertex();
        if (i >= 0)
        {
            var a = _outline[i];
            var b = _outline[(i + 1) % _outline.Count];
            v.X = (a.X + b.X) / 2;
            v.Y = (a.Y + b.Y) / 2;
        }
        if (!OutlineGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        _outline.Insert(i + 1, v);
        _outlineEdited = true;
        GroundGridHelper.SafeRefresh(OutlineGrid);
        OutlineGrid.SelectedItem = v;
        OutlineGrid.ScrollIntoView(v);
        DrawOutline();
    }

    void RemoveVertex_Click(object sender, RoutedEventArgs e)
    {
        GroundGridHelper.CommitEdits(OutlineGrid);
        if (!OutlineGrid.CommitEdit(DataGridEditingUnit.Row, true) || OutlineGrid.SelectedItem is not StructureVertex v) return;
        _outline.Remove(v);
        GroundGridHelper.SafeRefresh(OutlineGrid);
        _outlineEdited = true;
        DrawOutline();
    }

    void OutlineGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        GroundGridHelper.FlushEditingElement(e.EditingElement);
        _outlineEdited = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, DrawOutline);
    }

    void OutlineSelectionChanged(object sender, SelectionChangedEventArgs e) => DrawOutline();
    void OutlineSizeChanged(object sender, SizeChangedEventArgs e) => DrawOutline();

    bool CommitOutline()
    {
        if (!OutlineGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !OutlineGrid.CommitEdit(DataGridEditingUnit.Row, true) || _f == null) return false;
        if (_mesh != null || !_outlineEdited) return true;
        if (PolygonMode.IsChecked != true)
        {
            _f.ContourJson = "[]";
            return true;
        }
        if (StructureVertex.Boundary(_outline) is not { } polygon)
        {
            MessageBox.Show(Loc.S("GroundOutlineInvalid"));
            return false;
        }
        _f.ContourJson = JsonSerializer.Serialize(_outline.Select(v => new[] { v.X, v.Y }));
        XBox.Text = polygon.Centroid.X.ToString(CultureInfo.InvariantCulture);
        YBox.Text = polygon.Centroid.Y.ToString(CultureInfo.InvariantCulture);
        BBox.Text = polygon.EnvelopeInternal.Width.ToString(CultureInfo.InvariantCulture);
        LBox.Text = polygon.EnvelopeInternal.Height.ToString(CultureInfo.InvariantCulture);
        AlfaBox.Text = "0";
        return true;
    }

    void DrawOutline()
    {
        if (_loadingOutline || _f == null || OutlineCanvas == null) return;
        var canvas = OutlineCanvas;
        canvas.Children.Clear();
        var pts = Footprint();
        var w = canvas.ActualWidth;
        var h = canvas.ActualHeight;
        if (w < 50 || h < 50 || pts.Count == 0 || !pts.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)))
        {
            OutlineArea.Text = "";
            return;
        }

        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
        double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        double scale = Math.Min((w - 48) / Math.Max(0.001, maxX - minX), (h - 48) / Math.Max(0.001, maxY - minY));
        Point Project(Point2d p) => new(w / 2 + (p.X - (minX + maxX) / 2) * scale,
            h / 2 - (p.Y - (minY + maxY) / 2) * scale);

        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = geometry.Open())
        {
            void Ring(IReadOnlyList<Point2d> points)
            {
                ctx.BeginFigure(Project(points[0]), true, true);
                for (int i = 1; i < points.Count; i++)
                    ctx.LineTo(Project(points[i]), true, false);
            }
            Ring(pts);
            if (_mesh != null)
                foreach (var hole in _mesh.Holes) Ring(hole);
        }
        var invalid = PolygonMode.IsChecked == true && _mesh == null && StructureVertex.Boundary(_outline) == null;
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = geometry, StrokeThickness = 1.6,
            Stroke = invalid ? Brushes.Firebrick : (Brush)FindResource("FemIconBlue"),
            Fill = invalid ? Brushes.MistyRose : (Brush)FindResource("FemIconBlueLight")
        });
        double area = FoundationCentroid.PolygonArea(pts) - (_mesh?.Holes.Sum(hole => FoundationCentroid.PolygonArea(hole)) ?? 0);
        OutlineArea.Text = invalid ? Loc.S("GroundOutlineInvalid") : string.Format(Loc.S("GroundOutlineArea"), area);
        for (int i = 0; i < pts.Count; i++)
        {
            bool selected = i == OutlineGrid.SelectedIndex && PolygonMode.IsChecked == true;
            if (pts.Count > 24 && !selected) continue;
            var p = Project(pts[i]);
            var dot = new Ellipse { Width = 8, Height = 8, Fill = selected ? Brushes.DarkOrange : Brushes.White,
                Stroke = Brushes.SteelBlue, StrokeThickness = 1.5 };
            Canvas.SetLeft(dot, p.X - 4);
            Canvas.SetTop(dot, p.Y - 4);
            canvas.Children.Add(dot);
            if (PolygonMode.IsChecked != true) continue;
            var label = new TextBlock { Text = (i + 1).ToString(), Foreground = Brushes.DarkSlateBlue, FontSize = 11 };
            Canvas.SetLeft(label, p.X - 3);
            Canvas.SetTop(label, p.Y < h / 2 ? p.Y - 20 : p.Y + 5);
            canvas.Children.Add(label);
        }
    }
}
