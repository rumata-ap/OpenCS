using System.Collections.ObjectModel;
using System.Windows.Media;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using CSlimit.Geometry;
using OpenCS.Services.Limit;
using OpenCS.Utilites;
using OpenCS.Views;

namespace OpenCS.ViewModels;

/// <summary>Вершина линии излома в таблице (u, v, м); правка перерисовывает план.</summary>
public sealed class YieldLineVertexVM(double u, double v, Action changed) : ViewModelBase
{
    double _u = u, _v = v;
    public double U { get => _u; set { if (_u == value) return; _u = value; OnPropertyChanged(); changed(); } }
    public double V { get => _v; set { if (_v == value) return; _v = value; OnPropertyChanged(); changed(); } }

    /// <summary>Сдвиг вершины мышью: без обратного вызова (план перерисовывает вызывающий).</summary>
    internal void Set(double u, double v) { _u = u; _v = v; OnPropertyChanged(nameof(U)); OnPropertyChanged(nameof(V)); }
}

/// <summary>Линия излома схемы пользователя в списке вкладки.</summary>
public sealed class YieldLineItemVM : ViewModelBase
{
    int _number;
    public ObservableCollection<YieldLineVertexVM> Vertices { get; } = [];
    public int Number { get => _number; set { if (_number == value) return; _number = value; OnPropertyChanged(); OnPropertyChanged(nameof(Caption)); } }
    /// <summary>«Линия 2 — 3 верш.»</summary>
    public string Caption => string.Format(Loc.S("LimitYieldLineCaption"), Number, Vertices.Count);
}

/// <summary>Вкладка «Линии излома»: схема пользователя для МПР — рисование мышью с притяжением, выбор, перетаскивание
/// вершин, удаление; хранится в <see cref="PlanarRegion.YieldLines"/> и сохраняется с пластиной.</summary>
public partial class PlanarRegionMemberVM
{
    static readonly Brush UserLineBrush = Freeze(new SolidColorBrush(Color.FromRgb(142, 36, 170)));
    static readonly Brush NeighborLineBrush = Freeze(new SolidColorBrush(Color.FromArgb(150, 142, 36, 170)));

    /// <summary>Допуск попадания по линии или вершине, пикселей экрана.</summary>
    const double YieldPickPixels = 6;

    public ObservableCollection<YieldLineItemVM> YieldLines { get; } = [];

    YieldLineItemVM? _selectedYieldLine;
    public YieldLineItemVM? SelectedYieldLine
    {
        get => _selectedYieldLine;
        set { if (_selectedYieldLine == value) return; _selectedYieldLine = value; OnPropertyChanged(); RefreshYieldLinesPlot(); }
    }

    /// <summary>Рисовать схему можно у сохранённой пластины вида «плита».</summary>
    public bool CanDrawYieldLines => _existingRegion != null && _existingMember != null && Kind == "plate";

    /// <summary>Схема менялась после открытия или последнего сохранения.</summary>
    public bool YieldLinesDirty { get; private set; }

    IReadOnlyList<PlotElement> _yieldPlotElements = [];
    public IReadOnlyList<PlotElement> YieldPlotElements { get => _yieldPlotElements; private set { _yieldPlotElements = value; OnPropertyChanged(); } }

    readonly List<(double U, double V)> _ylPoints = [];
    (double U, double V)? _ylHover;
    bool _isDrawingYieldLine;
    /// <summary>Идёт рисование линии излома мышью.</summary>
    public bool IsDrawingYieldLine { get => _isDrawingYieldLine; private set { _isDrawingYieldLine = value; OnPropertyChanged(); } }

    void LoadYieldLines(PlanarRegion? region)
    {
        foreach (var l in region?.YieldLines ?? [])
            AddYieldLineItem(l.Points.Select(p => (p.U, p.V)));
        RenumberYieldLines();
    }

    YieldLineItemVM AddYieldLineItem(IEnumerable<(double U, double V)> pts)
    {
        var item = new YieldLineItemVM();
        foreach (var (u, v) in pts) item.Vertices.Add(new YieldLineVertexVM(u, v, OnYieldVertexEdited));
        YieldLines.Add(item);
        return item;
    }

    void OnYieldVertexEdited() { YieldLinesDirty = true; RefreshYieldLinesPlot(); }

    void RenumberYieldLines() { for (int i = 0; i < YieldLines.Count; i++) YieldLines[i].Number = i + 1; }

    List<YieldLinePolyline> YieldLinesModel() => [.. YieldLines.Where(l => l.Vertices.Count >= 2)
        .Select(l => new YieldLinePolyline { Points = [.. l.Vertices.Select(q => new RebarZonePoint { U = q.U, V = q.V })] })];

    /// <summary>Привязка для линий излома: общая (контур, отверстия, узлы КЭ, подложка) + вершины нарисованных линий.</summary>
    (double U, double V) SnapYield(double u, double v, double px, (double U, double V)? anchor, YieldLineVertexVM? except = null)
    {
        if (SnapEnabled)
        {
            double tol = SnapPixels * px;
            (double U, double V)? near = null;
            double best = double.MaxValue;
            foreach (var q in YieldLines.SelectMany(l => l.Vertices))
            {
                if (q == except || Math.Abs(q.U - u) > tol || Math.Abs(q.V - v) > tol) continue;
                double d = (q.U - u) * (q.U - u) + (q.V - v) * (q.V - v);
                if (d < best) { best = d; near = (q.U, q.V); }
            }
            if (near is { } n) return n;
        }
        return SnapPoint(u, v, px, anchor, includeZones: false);
    }

    /// <summary>Начать рисование: щелчки ставят вершины, двойной щелчок или Enter завершает.</summary>
    public void BeginYieldLineDrawing()
    {
        if (IsDrawingYieldLine) return;
        _ylPoints.Clear(); _ylHover = null;
        IsDrawingYieldLine = true;
        RefreshYieldLinesPlot();
    }

    /// <summary>Щелчок по плану: при рисовании — вершина (с привязкой), иначе — выбор линии под курсором.</summary>
    public void OnYieldCanvasClick(double u, double v, double px)
    {
        if (IsDrawingYieldLine)
        {
            var p = SnapYield(u, v, px, _ylPoints.Count > 0 ? _ylPoints[^1] : null);
            if (_ylPoints.Count > 0 && Math.Abs(_ylPoints[^1].U - p.U) < 1e-9 && Math.Abs(_ylPoints[^1].V - p.V) < 1e-9) return;
            _ylPoints.Add(p);
            RefreshYieldLinesPlot();
            return;
        }
        SelectedYieldLine = YieldLineAt(u, v, YieldPickPixels * px);
    }

    /// <summary>Резиновая нить до курсора.</summary>
    public void HoverYieldLine(double u, double v, double px)
    {
        if (!IsDrawingYieldLine || _ylPoints.Count == 0) return;
        _ylHover = SnapYield(u, v, px, _ylPoints[^1]);
        RefreshYieldLinesPlot();
    }

    /// <summary>Убрать последнюю вершину рисуемой линии.</summary>
    public void UndoYieldLinePoint()
    {
        if (!IsDrawingYieldLine || _ylPoints.Count == 0) return;
        _ylPoints.RemoveAt(_ylPoints.Count - 1);
        RefreshYieldLinesPlot();
    }

    /// <summary>Завершить рисование; меньше двух вершин — линия не создаётся (false).</summary>
    public bool FinishYieldLineDrawing()
    {
        if (!IsDrawingYieldLine) return false;
        bool ok = _ylPoints.Count >= 2;
        if (ok)
        {
            var item = AddYieldLineItem(_ylPoints);
            RenumberYieldLines();
            YieldLinesDirty = true;
            _selectedYieldLine = item; OnPropertyChanged(nameof(SelectedYieldLine));
        }
        _ylPoints.Clear(); _ylHover = null;
        IsDrawingYieldLine = false;
        RefreshYieldLinesPlot();
        return ok;
    }

    /// <summary>Отменить рисование без создания линии.</summary>
    public void CancelYieldLineDrawing()
    {
        if (!IsDrawingYieldLine) return;
        _ylPoints.Clear(); _ylHover = null;
        IsDrawingYieldLine = false;
        RefreshYieldLinesPlot();
    }

    YieldLineVertexVM? _dragVertex;

    /// <summary>Начать перетаскивание вершины выбранной линии под курсором; false — под курсором вершины нет.</summary>
    public bool BeginVertexDrag(double u, double v, double px)
    {
        _dragVertex = null;
        if (IsDrawingYieldLine || SelectedYieldLine is not { } l) return false;
        double tol = YieldPickPixels * px, best = double.MaxValue;
        foreach (var q in l.Vertices)
        {
            if (Math.Abs(q.U - u) > tol || Math.Abs(q.V - v) > tol) continue;
            double d = (q.U - u) * (q.U - u) + (q.V - v) * (q.V - v);
            if (d < best) { best = d; _dragVertex = q; }
        }
        return _dragVertex != null;
    }

    /// <summary>Перенести перетаскиваемую вершину в точку курсора (с привязкой).</summary>
    public void DragVertex(double u, double v, double px)
    {
        if (_dragVertex == null) return;
        var p = SnapYield(u, v, px, null, except: _dragVertex);
        _dragVertex.Set(p.U, p.V);
        YieldLinesDirty = true;
        RefreshYieldLinesPlot();
    }

    public void EndVertexDrag() => _dragVertex = null;

    /// <summary>Удалить выбранную линию (выбор переходит на соседнюю).</summary>
    public void DeleteSelectedYieldLine()
    {
        if (SelectedYieldLine is not { } s) return;
        int i = YieldLines.IndexOf(s);
        YieldLines.Remove(s);
        RenumberYieldLines();
        YieldLinesDirty = true;
        SelectedYieldLine = YieldLines.Count == 0 ? null : YieldLines[Math.Min(i, YieldLines.Count - 1)];
        RefreshYieldLinesPlot();
    }

    /// <summary>Удалить всю схему пластины (подтверждение — в окне).</summary>
    public void ClearYieldLines()
    {
        if (YieldLines.Count > 0) YieldLinesDirty = true;
        YieldLines.Clear();
        SelectedYieldLine = null;
        RefreshYieldLinesPlot();
    }

    /// <summary>Сохранённые результаты МПР схемы, в плитах которых посчитана эта пластина (новые первыми).</summary>
    public IReadOnlyList<(FemAnalysis Analysis, FemPlateLimitSummary Summary)> LimitResultsForMember()
    {
        if (_existingMember == null) return [];
        var list = new List<(FemAnalysis Analysis, FemPlateLimitSummary Summary)>();
        foreach (var a in _app.db.GetFemAnalyses(_schema.Id).Where(a => a.Kind == FemPlateLimitRunner.AnalysisKind && a.ResultId != null))
            if (_app.db.GetCalcResultById(a.ResultId!.Value) is { } r && FemPlateLimitSummary.Parse(r.DataJson) is { } s
                && PlateOf(s) != null)
                list.Add((a, s));
        return [.. list.OrderByDescending(x => x.Analysis.ResultId)];
    }

    FemLimitPlateSummary? PlateOf(FemPlateLimitSummary summary) =>
        _existingMember == null ? null : summary.Plates.FirstOrDefault(p => p.Ok && p.MemberTags.Contains(_existingMember.ElemTag));

    /// <summary>Механизм плиты, в которую входит пластина: линии с долей работы ≥ 0,1 % — в (u, v), обрезка по контуру
    /// пластины (у составной плиты — по шву); заменяет схему. Возвращает число взятых линий (0 — схема не тронута).</summary>
    public int TakeYieldLinesFromResult(FemPlateLimitSummary summary)
    {
        if (Hull == null || Hull.X.Count < 3 || PlateOf(summary) is not { } plate) return 0;
        var hull = Hull.X.Zip(Hull.Y, (x, y) => new Pt(x, y)).ToList();
        if (hull.Count > 1 && hull[0] == hull[^1]) hull.RemoveAt(hull.Count - 1);
        var lines = new List<List<Pt>>();
        foreach (var l in plate.Lines.Where(l => l.WorkShare >= 0.001 && l.Points.Count >= 2))
        {
            var uv = l.Points.Select(q =>
            {
                var d = new PlanarVector3(q[0], q[1], q.Length > 2 ? q[2] : 0) - _frame.Origin;
                return new Pt(d.Dot(_frame.LocalX), d.Dot(_frame.LocalY));
            }).ToList();
            lines.AddRange(PolylineClip.Inside(uv, hull, 1e-6));
        }
        if (lines.Count == 0) return 0;
        YieldLines.Clear();
        foreach (var l in lines) AddYieldLineItem(l.Select(p => (p.X, p.Y)));
        RenumberYieldLines();
        YieldLinesDirty = true;
        SelectedYieldLine = YieldLines.FirstOrDefault();
        RefreshYieldLinesPlot();
        return lines.Count;
    }

    YieldLineItemVM? YieldLineAt(double u, double v, double tol)
    {
        double best = tol; YieldLineItemVM? hit = null;
        foreach (var l in YieldLines)
            for (int i = 0; i + 1 < l.Vertices.Count; i++)
            {
                double d = SegmentDistance(u, v, l.Vertices[i].U, l.Vertices[i].V, l.Vertices[i + 1].U, l.Vertices[i + 1].V);
                if (d <= best) { best = d; hit = l; }
            }
        return hit;
    }

    static double SegmentDistance(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
        double t = len2 > 0 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1) : 0;
        double x = ax + t * dx - px, y = ay + t * dy - py;
        return Math.Sqrt(x * x + y * y);
    }

    /// <summary>План вкладки: соседние части, пластина с отверстиями, опоры, линии соседних частей (бледно),
    /// линии пользователя (выбранная — толще, с вершинами), рисуемая линия.</summary>
    internal void RefreshYieldLinesPlot()
    {
        var elements = new List<PlotElement>();
        AddSupportUnderlay(elements, neighbors: true);
        if (Hull != null && Hull.X.Count >= 3)
            elements.Add(new PolygonElement { Xs = [.. Hull.X], Ys = [.. Hull.Y], Fill = Brushes.WhiteSmoke, Stroke = Brushes.SteelBlue });
        foreach (var hole in Holes)
            if (hole.X.Count >= 3)
                elements.Add(new PolygonElement { Xs = [.. hole.X], Ys = [.. hole.Y], Fill = Brushes.White, Stroke = Brushes.Gray });
        AddSupportUnderlay(elements, neighbors: false);
        if (ShowSupports && _underlay is { Error: null } u)
            foreach (var l in u.NeighborLines)
                if (l.Count >= 2)
                    elements.Add(new ScatterElement { Xs = [.. l.Select(q => q.U)], Ys = [.. l.Select(q => q.V)], Stroke = NeighborLineBrush, StrokeThickness = 1.5 });
        foreach (var l in YieldLines.Where(l => l.Vertices.Count >= 2))
        {
            bool sel = l == SelectedYieldLine;
            elements.Add(new ScatterElement { Xs = [.. l.Vertices.Select(q => q.U)], Ys = [.. l.Vertices.Select(q => q.V)], Stroke = UserLineBrush, StrokeThickness = sel ? 3.5 : 2 });
            if (sel)
                elements.Add(new MarkerElement { Xs = [.. l.Vertices.Select(q => q.U)], Ys = [.. l.Vertices.Select(q => q.V)], Fill = UserLineBrush, MarkerSize = 8 });
        }
        if (IsDrawingYieldLine && _ylPoints.Count > 0)
        {
            var xs = _ylPoints.Select(p => p.U).ToList(); var ys = _ylPoints.Select(p => p.V).ToList();
            if (_ylHover is { } h) { xs.Add(h.U); ys.Add(h.V); }
            if (xs.Count >= 2) elements.Add(new ScatterElement { Xs = [.. xs], Ys = [.. ys], Stroke = Brushes.Crimson, StrokeThickness = 2 });
            elements.Add(new MarkerElement { Xs = [.. _ylPoints.Select(p => p.U)], Ys = [.. _ylPoints.Select(p => p.V)], Fill = Brushes.Crimson, MarkerSize = 7 });
        }
        YieldPlotElements = elements;
    }
}
