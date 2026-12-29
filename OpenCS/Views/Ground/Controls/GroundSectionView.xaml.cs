using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Domain;
using CSground.Geometry;
using CSground.Interpolation;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground.Controls;

/// <summary>Графический геологический разрез с полигонами ИГЭ, УГВ, стволами скважин и легендой.</summary>
public partial class GroundSectionView : UserControl
{
    SectionProfile? _profile;
    (double Distance, double Contact, ResidualLayer[] Layers)? _survey;
    TerrainSegment[] _natural = [], _design = [];
    public sealed record PitOverlay(string Label, TerrainSegment[] Lines, (double D, double Z)[] Crests);
    IReadOnlyList<PitOverlay> _pits = [];
    bool _showCollars;

    public GroundSectionView()
    {
        InitializeComponent();
    }

    public void SetProfile(SectionProfile? profile, TerrainSegment[]? natural = null, TerrainSegment[]? design = null,
        bool hasBores = true, IReadOnlyList<PitOverlay>? pits = null,
        (double Distance, double Contact, ResidualLayer[] Layers)? survey = null)
    {
        _profile = profile;
        _survey = survey;
        _natural = natural ?? [];
        _design = design ?? [];
        _pits = pits ?? [];
        _showCollars = hasBores || _natural.Length + _design.Length == 0;
        Redraw();
    }

    void SecCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    void Redraw()
    {
        SecCanvas.Children.Clear();
        LegendPanel.Children.Clear();

        double w = SecCanvas.ActualWidth;
        double h = SecCanvas.ActualHeight;
        if (w < 80 || h < 80) return;

        if (_profile is null || _profile.Stations.Count < 2)
        {
            AddText(Loc.S("GroundLblNoDataToPlot"), 16, 16, Brushes.Gray, 12, false);
            return;
        }

        var stations = _profile.Stations;
        double maxD = Math.Max(1.0, stations[^1].Distance);
        double maxZ = _showCollars ? stations.Max(s => s.Borehole.ZTop) : double.NegativeInfinity;
        double minZ = _showCollars ? maxZ - 5.0 : double.PositiveInfinity;
        foreach (var s in stations)
        {
            if (s.Borehole.Wl is double wl) maxZ = Math.Max(maxZ, wl);
            foreach (var l in s.Borehole.Layers)
            {
                maxZ = Math.Max(maxZ, l.AbsTop);
                minZ = Math.Min(minZ, l.AbsBot);
            }
        }
        foreach (var segment in _natural.Concat(_design).Concat(_pits.SelectMany(p => p.Lines)))
        {
            maxZ = Math.Max(maxZ, Math.Max(segment.Z0, segment.Z1));
            minZ = Math.Min(minZ, Math.Min(segment.Z0, segment.Z1));
        }
        if (_survey is { } marker)
        {
            maxZ = Math.Max(maxZ,marker.Contact);
            minZ = Math.Min(minZ,marker.Contact);
        }
        double spanZ = Math.Max(1.0, maxZ - minZ);

        double padL = 56, padR = 48, padT = 34, padB = 30;
        double plotW = Math.Max(40, w - padL - padR);
        double plotH = Math.Max(40, h - padT - padB);
        double X(double d) => padL + d / maxD * plotW;
        double Y(double z) => padT + (maxZ - z) / spanZ * plotH;

        // Легенда и полигоны слоёв между соседними станциями
        var legend = new Dictionary<int, (string Name, string Color)>();
        for (var i = 0; i < stations.Count - 1; i++)
        {
            var s0 = stations[i];
            var s1 = stations[i + 1];
            var left = s0.Borehole.Layers;
            var right = s1.Borehole.Layers;
            // Один ИГЭ может встречаться на нескольких глубинах. При смене
            // последовательности прослоев не соединяем разные линзы наугад.
            bool repeated = left.DistinctBy(l => l.IgeId).Count() < left.Count ||
                            right.DistinctBy(l => l.IgeId).Count() < right.Count;
            if (repeated && !left.Select(l => l.IgeId).SequenceEqual(right.Select(l => l.IgeId)))
            {
                var middle = (s0.Distance + s1.Distance) / 2;
                foreach (var layer in left) DrawLayer(layer, layer, s0.Distance, middle);
                foreach (var layer in right) DrawLayer(layer, layer, middle, s1.Distance);
                continue;
            }
            for (int j = 0; j < left.Count; j++)
            {
                var layer = left[j];
                var next = repeated ? right[j] : right.FirstOrDefault(l => l.IgeId == layer.IgeId);
                DrawLayer(layer, next, s0.Distance, s1.Distance);
            }

            void DrawLayer(VirtualLayer l0, VirtualLayer? l1, double d0, double d1)
            {
                legend.TryAdd(l0.IgeId, (l0.Name, l0.Color));
                Brush fill;
                try { fill = (Brush)new BrushConverter().ConvertFromString(IgePalette.NormalizeHex(l0.Color))!; }
                catch { fill = Brushes.Tan; }

                if (l1 != null)
                {
                    var poly = new Polygon
                    {
                        Fill = fill,
                        Stroke = Brushes.DimGray,
                        StrokeThickness = 0.4,
                        Points =
                        [
                            new Point(X(d0), Y(l0.AbsTop)),
                            new Point(X(d1), Y(l1.AbsTop)),
                            new Point(X(d1), Y(l1.AbsBot)),
                            new Point(X(d0), Y(l0.AbsBot))
                        ]
                    };
                    SecCanvas.Children.Add(poly);
                }
                else
                {
                    // Выклинивание к средней отметке
                    var midZ = (l0.AbsTop + l0.AbsBot) * 0.5;
                    var poly = new Polygon
                    {
                        Fill = fill,
                        Stroke = Brushes.DimGray,
                        StrokeThickness = 0.4,
                        Points =
                        [
                            new Point(X(d0), Y(l0.AbsTop)),
                            new Point(X(d1), Y(midZ)),
                            new Point(X(d0), Y(l0.AbsBot))
                        ]
                    };
                    SecCanvas.Children.Add(poly);
                }
            }
        }

        // Поверхность земли
        var surf = new Polyline { Stroke = Brushes.SaddleBrown, StrokeThickness = 2.0 };
        foreach (var s in stations)
            surf.Points.Add(new Point(X(s.Distance), Y(s.Borehole.ZTop)));
        if (_showCollars) SecCanvas.Children.Add(surf);
        if (_showCollars && _natural.Length + _design.Length > 0)
        {
            surf.StrokeDashArray = [3, 3];
            surf.StrokeThickness = 1;
            LegendPanel.Children.Add(new TextBlock { Text = Loc.S("EarthBores"), Foreground = surf.Stroke, Margin = new Thickness(0,0,14,2) });
        }
        void DrawTerrain(TerrainSegment[] segments, Brush brush, string key)
        {
            if (segments.Length == 0) return;
            foreach (var line in segments)
                SecCanvas.Children.Add(new Line { X1 = X(line.D0), Y1 = Y(line.Z0), X2 = X(line.D1),
                    Y2 = Y(line.Z1), Stroke = brush, StrokeThickness = 2 });
            LegendPanel.Children.Add(new TextBlock { Text = Loc.S(key), Foreground = brush,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,14,2) });
        }
        for (int i = 1; i < stations.Count; i++)
        {
            var a = stations[i-1];
            var b = stations[i];
            if (a.ReplacementBase is not double za || b.ReplacementBase is not double zb) continue;
            SecCanvas.Children.Add(new Line
            {
                X1 = X(a.Distance), X2 = X(b.Distance), Y1 = Y(za), Y2 = Y(zb),
                Stroke = Brushes.DarkCyan, StrokeThickness = 2.5,
                ToolTip = $"{Loc.S("GeoBaseLine")}   {za:F3} … {zb:F3}"
            });
        }
        if (stations.Any(s => s.ReplacementBase.HasValue))
            LegendPanel.Children.Add(new TextBlock { Text = Loc.S("GeoBaseLine"), Foreground = Brushes.DarkCyan,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,14,2) });
        DrawTerrain(_natural, Brushes.Black, "SiteNatural");
        DrawTerrain(_design, Brushes.Crimson, "SiteDesign");

        // УГВ
        var wlLine = new Polyline { Stroke = Brushes.DodgerBlue, StrokeThickness = 1.6, StrokeDashArray = [5, 3] };
        foreach (var s in stations.Where(s => s.Borehole.Wl.HasValue))
            wlLine.Points.Add(new Point(X(s.Distance), Y(s.Borehole.Wl!.Value)));
        if (wlLine.Points.Count >= 2)
            SecCanvas.Children.Add(wlLine);

        // Стволы спроецированных скважин
        var boreLabels = new List<Rect>();
        foreach (var pb in _profile.ProjectedBores.OrderBy(p => p.Distance))
        {
            double bx = X(pb.Distance);
            SecCanvas.Children.Add(new Line { X1 = bx, Y1 = Y(pb.ZTop), X2 = bx, Y2 = padT + plotH, Stroke = Brushes.Black, StrokeThickness = 1.3 });
            AddClampedText($"{pb.Name} ({pb.ZTop:F2})", bx, Math.Max(4, Y(pb.ZTop) - 16), 3, Brushes.Black, 9.5, true, w, h, centerX: false, occupied: boreLabels);
        }

        if (_survey is { } target)
        {
            double x = X(target.Distance);
            SecCanvas.Children.Add(new Line { X1=x, X2=x, Y1=padT, Y2=padT+plotH,
                Stroke=Brushes.DarkRed, StrokeThickness=1.5, StrokeDashArray=new() { 4,3 } });
            SecCanvas.Children.Add(new Line { X1=x-12, X2=x+12, Y1=Y(target.Contact), Y2=Y(target.Contact),
                Stroke=Brushes.DarkRed, StrokeThickness=2 });
            foreach (var layer in target.Layers)
                SecCanvas.Children.Add(new Line { X1=x, X2=x, Y1=Y(layer.Top), Y2=Y(layer.Bottom),
                    Stroke=Brushes.Crimson, StrokeThickness=6, StrokeStartLineCap=PenLineCap.Round,
                    StrokeEndLineCap=PenLineCap.Round, ToolTip=$"{layer.Top:F4} → {layer.Bottom:F4}" });
        }

        Brush[] colors = [Brushes.MediumBlue, Brushes.DarkGreen, Brushes.DarkViolet, Brushes.DarkOrange];
        for (int i = 0; i < _pits.Count; i++)
        {
            var pit = _pits[i];
            var color = colors[i % colors.Length];
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
                foreach (var line in pit.Lines)
                {
                    context.BeginFigure(new Point(X(line.D0),Y(line.Z0)), false, false);
                    context.LineTo(new Point(X(line.D1),Y(line.Z1)), true, false);
                }
            geometry.Freeze();
            foreach (var width in new[] { 4.5, 2.5 })
                SecCanvas.Children.Add(new Path { Data = geometry, Stroke = width > 3 ? Brushes.White : color,
                    StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, ToolTip = pit.Label });
            foreach (var (d,z) in pit.Crests)
            {
                var mark = new Ellipse { Width = 8, Height = 8, Fill = Brushes.White, Stroke = color,
                    StrokeThickness = 2, ToolTip = string.Format(Loc.S("EarthSectionCrest"), pit.Label, d, z) };
                Canvas.SetLeft(mark, X(d)-4);
                Canvas.SetTop(mark, Y(z)-4);
                SecCanvas.Children.Add(mark);
            }
            LegendPanel.Children.Add(new TextBlock { Text = pit.Label, Foreground = color,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,14,2) });
        }

        // Сетка осей
        for (int i = 0; i <= 4; i++)
        {
            var z = minZ + spanZ * i / 4.0;
            var y = Y(z);
            SecCanvas.Children.Add(new Line { X1 = padL - 4, Y1 = y, X2 = padL, Y2 = y, Stroke = Brushes.Black, StrokeThickness = 1 });
            AddText($"{z:F1}", 6, y - 7, Brushes.Black, 9.5, false);
        }
        var unitM = Loc.S("GroundUnitM");
        for (int i = 0; i <= 5; i++)
        {
            var d = maxD * i / 5.0;
            var x = X(d);
            SecCanvas.Children.Add(new Line { X1 = x, Y1 = padT + plotH, X2 = x, Y2 = padT + plotH + 4, Stroke = Brushes.Black, StrokeThickness = 1 });
            AddClampedText($"{d:F1} {unitM}", x, padT + plotH + 6, 0, Brushes.Black, 9.5, false, w, h, centerX: true);
        }

        // Легенда
        foreach (var (_, (name, color)) in legend.OrderBy(kv => kv.Key))
        {
            Brush swatch;
            try { swatch = (Brush)new BrushConverter().ConvertFromString(IgePalette.NormalizeHex(color))!; }
            catch { swatch = Brushes.Tan; }
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 2) };
            sp.Children.Add(new Border { Width = 14, Height = 12, Background = swatch, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.8), Margin = new Thickness(0, 0, 4, 0) });
            sp.Children.Add(new TextBlock { Text = name, FontSize = 10.5 });
            LegendPanel.Children.Add(sp);
        }
    }

    void AddClampedText(string text, double anchorX, double top, double offsetX, Brush brush, double size, bool bold, double w, double h, bool centerX, List<Rect>? occupied = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double tw = tb.DesiredSize.Width;
        double th = tb.DesiredSize.Height;

        double left;
        if (centerX)
            left = anchorX - tw * 0.5;
        else
            left = anchorX + offsetX + tw > w - 6 ? anchorX - offsetX - tw : anchorX + offsetX;

        left = Math.Clamp(left, 4, Math.Max(4, w - tw - 4));
        top = Math.Clamp(top, 2, Math.Max(2, h - th - 2));
        if (occupied != null)
        {
            double initial = top;
            while (occupied.Any(r => r.IntersectsWith(new Rect(left, top, tw, th))))
            {
                top = top <= initial ? top - th - 2 : top + th + 2;
                if (top < 2) top = initial + th + 2;
                if (top + th > h - 2) { top = initial; break; }
            }
            occupied.Add(new Rect(left, top, tw, th));
        }

        Canvas.SetLeft(tb, left);
        Canvas.SetTop(tb, top);
        SecCanvas.Children.Add(tb);
    }

    void AddText(string text, double left, double top, Brush brush, double size, bool bold)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
        Canvas.SetLeft(tb, left);
        Canvas.SetTop(tb, top);
        SecCanvas.Children.Add(tb);
    }
}
