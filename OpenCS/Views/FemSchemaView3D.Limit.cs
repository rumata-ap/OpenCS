using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using HelixToolkit.Wpf;
using OpenCS.ViewModels.FemResult;

namespace OpenCS.Views;

/// <summary>Слой «Схема излома» результата МПР плит: линии, поверхность механизма с анимацией, подсказка у линии.</summary>
public partial class FemSchemaView3D
{
    readonly List<Visual3D> _limitVisuals = [];
    MeshGeometry3D? _limitMesh;
    DispatcherTimer? _limitTimer;
    DateTime _limitStart;
    LimitPlateResultLayer? _watchedLimit;

    /// <summary>Перерисовка слоя излома: линии по штрихам, механизм — полупрозрачная поверхность, анимация — таймером.</summary>
    void UpdateLimitVisuals()
    {
        foreach (var v in _limitVisuals) viewport.Children.Remove(v);
        _limitVisuals.Clear();
        _limitMesh = null;
        WatchLimit(VM?.LimitResult);
        if (VM?.FrameLimitResult is { Hinges.Count: > 0 } frame)
        {
            var points = new Point3DCollection(frame.Hinges.Select(h => h.Point).Distinct());
            var hinges = new PointsVisual3D { Points = points, Color = Colors.OrangeRed, Size = 9, DepthOffset = 2e-4 };
            _limitVisuals.Add(hinges);
            viewport.Children.Add(hinges);
        }
        if (VM?.LimitResult is not { } layer) { StopLimitTimer(); return; }

        foreach (var s in layer.Strokes)
            _limitVisuals.Add(new LinesVisual3D { Points = s.Points, Color = s.Color, Thickness = s.Thickness, DepthOffset = 2e-4 });
        if (layer.HasMechanism)
        {
            _limitMesh = new MeshGeometry3D { Positions = layer.MechanismPositions(1), TriangleIndices = layer.MechanismIndices() };
            var front = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(110, 255, 183, 77)));
            var back = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(110, 189, 189, 189)));
            _limitVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(_limitMesh, front) { BackMaterial = back } });
        }
        foreach (var v in _limitVisuals) viewport.Children.Add(v);
        if (layer.HasMechanism && layer.Animate) StartLimitTimer(); else StopLimitTimer();
    }

    void WatchLimit(LimitPlateResultLayer? layer)
    {
        if (ReferenceEquals(_watchedLimit, layer)) return;
        if (_watchedLimit != null) _watchedLimit.PropertyChanged -= OnLimitLayerChanged;
        _watchedLimit = layer;
        if (layer != null) layer.PropertyChanged += OnLimitLayerChanged;
    }

    void OnLimitLayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LimitPlateResultLayer.Animate) || sender is not LimitPlateResultLayer layer) return;
        if (layer.Animate) StartLimitTimer();
        else
        {
            StopLimitTimer();
            if (_limitMesh != null) _limitMesh.Positions = layer.MechanismPositions(1);
        }
    }

    void StartLimitTimer()
    {
        if (_limitTimer == null)
        {
            _limitTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
            _limitTimer.Tick += (_, _) =>
            {
                if (_limitMesh == null || VM?.LimitResult is not { } layer || !IsVisible) return;
                _limitMesh.Positions = layer.MechanismPositions(LimitPlateResultLayer.Stroke((DateTime.UtcNow - _limitStart).TotalSeconds));
            };
        }
        _limitStart = DateTime.UtcNow;
        _limitTimer.Start();
    }

    void StopLimitTimer() => _limitTimer?.Stop();

    /// <summary>Подсказка у линии излома под курсором; false — линии рядом нет.</summary>
    bool UpdateLimitHover(MouseEventArgs e)
    {
        var cursor = e.GetPosition(viewport);
        if (VM?.FrameLimitResult is { } frame)
        {
            var near = frame.Hinges
                .Where(h => (cursor - Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, h.Point)).Length <= FragmentCutHoverPx)
                .Select(h => h.Tip).ToArray();
            if (near.Length == 0) return false;
            ShowHoverTip(cursor, string.Join(Environment.NewLine, near));
            return true;
        }
        if (VM?.LimitResult is not { } layer) return false;
        string? tip = null;
        double best = FragmentCutHoverPx;
        foreach (var s in layer.Strokes)
            foreach (var (a, b) in s.Segments)
            {
                double d = ScreenDistanceToSegment(cursor, Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, a),
                    Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, b));
                if (double.IsNaN(d) || d > best) continue;
                best = d;
                tip = s.Tip;
            }
        if (tip == null) return false;
        ShowHoverTip(cursor, tip);
        return true;
    }

    void LimitResultClose_Click(object sender, RoutedEventArgs e) => VM?.HideLimitResult();
    void FrameLimitResultClose_Click(object sender, RoutedEventArgs e) => VM?.HideFrameLimitResult();
}
