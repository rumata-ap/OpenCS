using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CSground.Domain;
using CSground.Interpolation;
using OpenCS.Utilites;

namespace OpenCS.Views.Ground.Controls;

/// <summary>Графическая геологическая колонка (для реальной скважины или виртуальной колонки под фундаментом).</summary>
public partial class GroundBoreColumnView : UserControl
{
    public sealed record ColumnLayerItem(string Label, string ColorHex, double AbsTop, double AbsBot);

    List<ColumnLayerItem> _layers = [];
    double _zTop;
    double? _wl;
    double? _footingElev;
    double? _pileTipElev;
    string _title = "";

    public GroundBoreColumnView()
    {
        InitializeComponent();
    }

    public void SetVirtualBorehole(VirtualBorehole? vb, double? footingElev = null, double? pileTipElev = null)
    {
        if (vb is null)
        {
            _layers = [];
            _title = "";
            Redraw();
            return;
        }
        _title = vb.Id;
        _zTop = vb.ZTop;
        _wl = vb.Wl;
        _footingElev = footingElev;
        _pileTipElev = pileTipElev;
        _layers = vb.Layers.Select(l => new ColumnLayerItem(l.Name, l.Color, l.AbsTop, l.AbsBot)).ToList();
        Redraw();
    }

    public void SetBore(GroundBore? bore, IReadOnlyList<GroundIge> iges)
    {
        if (bore is null)
        {
            _layers = [];
            _title = "";
            Redraw();
            return;
        }
        var igeMap = iges.ToDictionary(i => i.Id);
        _title = $"{bore.Name} (Z={bore.ZTop:F2})";
        _zTop = bore.ZTop;
        _wl = bore.Wl;
        _footingElev = null;
        _pileTipElev = null;
        _layers = bore.Layers
            .OrderBy(l => l.SortOrder).ThenBy(l => l.DepthFrom)
            .Select((l, idx) =>
            {
                var has = igeMap.TryGetValue(l.IgeId, out var ige);
                var label = has ? IgeNaming.TreeTitle(ige!, idx + 1) : $"ИГЭ-{l.IgeId}";
                var color = has ? IgePalette.Resolve(ige!.Color, idx + 1) : IgePalette.ForNum(idx + 1);
                return new ColumnLayerItem(label, color, bore.ZTop - l.DepthFrom, bore.ZTop - l.DepthTo);
            }).ToList();
        Redraw();
    }

    void ColCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    void Redraw()
    {
        ColCanvas.Children.Clear();
        double w = ColCanvas.ActualWidth;
        double h = ColCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        if (!string.IsNullOrWhiteSpace(_title))
            AddText(_title, 10, 6, Brushes.Black, 11, true);

        if (_layers.Count == 0)
        {
            AddText(Loc.S("GroundLblNoDataToPlot"), 10, 28, Brushes.Gray, 11, false);
            return;
        }

        double maxZ = Math.Max(_zTop, _layers.Max(l => l.AbsTop));
        double minZ = _layers.Min(l => l.AbsBot);
        if (_footingElev is double fe) { maxZ = Math.Max(maxZ, fe); minZ = Math.Min(minZ, fe); }
        if (_pileTipElev is double pe) { minZ = Math.Min(minZ, pe); }
        if (_wl is double wl) { maxZ = Math.Max(maxZ, wl); minZ = Math.Min(minZ, wl); }
        double span = Math.Max(0.5, maxZ - minZ);

        double topPad = 32;
        double botPad = 18;
        double colLeft = 58;
        double colWidth = Math.Max(48, w - 126);
        double usableH = Math.Max(40, h - topPad - botPad);

        double Y(double z) => topPad + (maxZ - z) / span * usableH;

        foreach (var l in _layers)
        {
            double y1 = Y(l.AbsTop);
            double y2 = Y(l.AbsBot);
            double rectH = Math.Max(1.5, y2 - y1);

            Brush fill;
            try { fill = (Brush)new BrushConverter().ConvertFromString(IgePalette.NormalizeHex(l.ColorHex))!; }
            catch { fill = Brushes.Tan; }

            var rect = new Rectangle
            {
                Width = colWidth,
                Height = rectH,
                Fill = fill,
                Stroke = Brushes.DimGray,
                StrokeThickness = 0.8
            };
            Canvas.SetLeft(rect, colLeft);
            Canvas.SetTop(rect, y1);
            ColCanvas.Children.Add(rect);

            AddText($"{(_zTop - l.AbsBot):F2}", 6, y2 - 8, Brushes.Gray, 9.5, false);
            AddText($"{l.AbsBot:F2}", colLeft + colWidth + 6, y2 - 8, Brushes.Black, 9.5, false);
            if (rectH >= 15)
                AddText($"{l.Label} ({(l.AbsTop - l.AbsBot):F2} м)", colLeft + 5, y1 + rectH * 0.5 - 7, Brushes.Black, 9.5, false);
        }

        // Отметка устья
        AddText("0.00", 6, Y(_zTop) - 8, Brushes.Gray, 9.5, false);
        AddText($"{_zTop:F2}", colLeft + colWidth + 6, Y(_zTop) - 8, Brushes.Black, 9.5, true);

        // УГВ
        if (_wl is double wlv)
            DrawRefLine(Y(wlv), colLeft - 10, colLeft + colWidth + 10, Brushes.DodgerBlue, $"{Loc.S("GroundLblWl")} {wlv:F2}", [4, 2]);

        // Подошва фундамента
        if (_footingElev is double fz)
            DrawRefLine(Y(fz), colLeft - 10, colLeft + colWidth + 10, Brushes.Crimson, $"{Loc.S("GroundLblFooting")} {fz:F2}", [6, 3]);

        // Остриё свай
        if (_pileTipElev is double pz)
            DrawRefLine(Y(pz), colLeft - 10, colLeft + colWidth + 10, Brushes.DarkOrange, $"{Loc.S("GroundLblPileTip")} {pz:F2}", [6, 3]);
    }

    void DrawRefLine(double y, double x1, double x2, Brush brush, string label, DoubleCollection dash)
    {
        ColCanvas.Children.Add(new Line
        {
            X1 = x1, Y1 = y, X2 = x2, Y2 = y,
            Stroke = brush,
            StrokeThickness = 1.8,
            StrokeDashArray = dash
        });
        AddText(label, x1 + 4, y - 14, brush, 9.5, true);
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
        ColCanvas.Children.Add(tb);
    }
}
