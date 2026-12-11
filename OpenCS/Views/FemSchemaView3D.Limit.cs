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
    LinesVisual3D? _frameLines;
    PointsVisual3D? _frameHinges;
    DispatcherTimer? _limitTimer;
    DateTime _limitStart;
    LimitPlateResultLayer? _watchedLimit;
    FrameLimitResultLayer? _watchedFrame;
    double _frameStroke = 1;

    /// <summary>Перерисовка слоя излома: линии по штрихам, механизм — полупрозрачная поверхность, анимация — таймером.</summary>
    void UpdateLimitVisuals()
    {
        foreach (var v in _limitVisuals) viewport.Children.Remove(v);
        _limitVisuals.Clear();
        _limitMesh = null;
        _frameLines = null;
        _frameHinges = null;
        _frameStroke = 1;
        WatchLimit(VM?.LimitResult);
        WatchFrameLimit(VM?.FrameLimitResult);
        if (VM?.FrameLimitResult is { } frame)
        {
            if (frame.HasDeformation)
            {
                _frameLines = new LinesVisual3D { Points = frame.DeformedPoints(1), Color = Colors.OrangeRed, Thickness = 2.5, DepthOffset = 2e-4 };
                _limitVisuals.Add(_frameLines);
            }
            if (frame.Hinges.Count > 0)
            {
                _frameHinges = new PointsVisual3D { Points = frame.HingePoints(1), Color = Colors.OrangeRed, Size = 9, DepthOffset = 2e-4 };
                _limitVisuals.Add(_frameHinges);
            }
        }
        bool plateAnimate = false;
        if (VM?.LimitResult is { } layer)
        {
            foreach (var s in layer.Strokes)
                _limitVisuals.Add(new LinesVisual3D { Points = s.Points, Color = s.Color, Thickness = s.Thickness, DepthOffset = 2e-4 });
            if (layer.HasMechanism)
            {
                _limitMesh = new MeshGeometry3D { Positions = layer.MechanismPositions(1), TriangleIndices = layer.MechanismIndices() };
                var front = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(110, 255, 183, 77)));
                var back = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(110, 189, 189, 189)));
                _limitVisuals.Add(new ModelVisual3D { Content = new GeometryModel3D(_limitMesh, front) { BackMaterial = back } });
                plateAnimate = layer.Animate;
            }
        }
        foreach (var v in _limitVisuals) viewport.Children.Add(v);
        if (plateAnimate || VM?.FrameLimitResult is { HasDeformation: true, Animate: true }) StartLimitTimer(); else StopLimitTimer();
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
        if (sender is not LimitPlateResultLayer layer) return;
        if (e.PropertyName == nameof(LimitPlateResultLayer.Animate))
        {
            if (layer.Animate) StartLimitTimer();
            else
            {
                StopLimitTimer();
                if (_limitMesh != null) _limitMesh.Positions = layer.MechanismPositions(1);
            }
        }
        else if (e.PropertyName == nameof(LimitPlateResultLayer.DeformScalePercent) && !layer.Animate && _limitMesh != null)
            _limitMesh.Positions = layer.MechanismPositions(1);
    }

    void WatchFrameLimit(FrameLimitResultLayer? layer)
    {
        if (ReferenceEquals(_watchedFrame, layer)) return;
        if (_watchedFrame != null) _watchedFrame.PropertyChanged -= OnFrameLayerChanged;
        _watchedFrame = layer;
        if (layer != null) layer.PropertyChanged += OnFrameLayerChanged;
    }

    void OnFrameLayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not FrameLimitResultLayer layer) return;
        if (e.PropertyName == nameof(FrameLimitResultLayer.Animate))
        {
            if (layer.Animate) StartLimitTimer();
            else { StopLimitTimer(); UpdateFrameDeformation(1); }
        }
        else if (e.PropertyName == nameof(FrameLimitResultLayer.DeformScalePercent) && !layer.Animate)
            UpdateFrameDeformation(1);
    }

    /// <summary>Переставить деформированные ломаные и точки шарниров стержневого механизма на ход <paramref name="stroke"/>.</summary>
    void UpdateFrameDeformation(double stroke)
    {
        _frameStroke = stroke;
        if (VM?.FrameLimitResult is not { } frame) return;
        if (_frameLines != null) _frameLines.Points = frame.DeformedPoints(stroke);
        if (_frameHinges != null) _frameHinges.Points = frame.HingePoints(stroke);
    }

    void StartLimitTimer()
    {
        if (_limitTimer == null)
        {
            _limitTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
            _limitTimer.Tick += (_, _) =>
            {
                if (!IsVisible) return;
                double stroke = LimitPlateResultLayer.Stroke((DateTime.UtcNow - _limitStart).TotalSeconds);
                if (_limitMesh != null && VM?.LimitResult is { } layer)
                    _limitMesh.Positions = layer.MechanismPositions(stroke);
                if (VM?.FrameLimitResult is { HasDeformation: true, Animate: true })
                    UpdateFrameDeformation(stroke);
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
            var hingePoints = frame.HingePoints(_frameStroke);
            var near = frame.Hinges
                .Where((_, i) => (cursor - Viewport3DHelper.Point3DtoPoint2D(viewport.Viewport, hingePoints[i])).Length <= FragmentCutHoverPx)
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
