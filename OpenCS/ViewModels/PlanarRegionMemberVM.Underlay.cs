using System.Windows.Media;
using OpenCS.Services.Limit;
using OpenCS.Utilites;
using OpenCS.Views;

namespace OpenCS.ViewModels;

/// <summary>Подложка опор на планах редактора пластины-плиты: соседние части плиты, пятна колонн, следы стен,
/// точечные опоры (та же сборка, что у расчёта МПР). Строится по сохранённой схеме после открытия окна.</summary>
public partial class PlanarRegionMemberVM
{
    static bool s_showSupports = true;
    static readonly Brush NeighborFill = Freeze(new SolidColorBrush(Color.FromArgb(40, 120, 120, 120)));
    static readonly Brush SupportFill = Freeze(new SolidColorBrush(Color.FromArgb(110, 60, 60, 60)));
    static readonly Brush SupportStroke = Freeze(new SolidColorBrush(Color.FromRgb(60, 60, 60)));

    static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    FemPlateLimitUnderlay? _underlay;
    internal FemPlateLimitUnderlay? Underlay
    {
        get => _underlay;
        set { _underlay = value; OnPropertyChanged(nameof(UnderlayNotice)); RefreshAllPlans(); }
    }

    /// <summary>Показывать опоры на планах (запоминается до закрытия программы).</summary>
    public bool ShowSupports
    {
        get => s_showSupports;
        set { if (s_showSupports == value) return; s_showSupports = value; OnPropertyChanged(); RefreshAllPlans(); }
    }

    bool _geometryEditedSinceOpen;
    /// <summary>Контур или отверстия менялись после открытия окна — подложка построена по сохранённой геометрии.</summary>
    bool GeometryEditedSinceOpen
    {
        get => _geometryEditedSinceOpen;
        set { if (_geometryEditedSinceOpen == value) return; _geometryEditedSinceOpen = value; OnPropertyChanged(nameof(UnderlayNotice)); }
    }

    /// <summary>Плашка над планами: причина отсутствия подложки или напоминание, что она — по сохранённой геометрии.</summary>
    public string? UnderlayNotice =>
        _underlay?.Error is { } e ? string.Format(Loc.S("PlanarUnderlayError"), e)
        : _underlay != null && GeometryEditedSinceOpen ? Loc.S("PlanarUnderlayStale") : null;

    /// <summary>Собрать подложку (существующая пластина-плита). Вызывается окном после загрузки.</summary>
    public void LoadSupportUnderlay()
    {
        if (_existingMember == null || _existingRegion == null || Kind != "plate") return;
        Underlay = FemPlateLimitPreview.ForMember(_app.db, _schema.Id, _existingMember.ElemTag);
    }

    internal void RefreshAllPlans()
    {
        RefreshGeometryPlotElements();
        RefreshRebarPlotElements();
        if (_stripInitialized) RefreshStripPlot();
        RefreshYieldLinesPlot();
    }

    /// <summary>Подложка: <paramref name="neighbors"/> — бледные соседние части (самый нижний слой),
    /// иначе — колонны, стены, точечные опоры (поверх основной заливки, полупрозрачно).</summary>
    void AddSupportUnderlay(List<PlotElement> elements, bool neighbors)
    {
        if (!ShowSupports || _underlay is not { Error: null } u) return;
        if (neighbors)
        {
            foreach (var p in u.OtherParts)
                elements.Add(new PolygonElement { Xs = [.. p.Select(q => q.U)], Ys = [.. p.Select(q => q.V)], Fill = NeighborFill, Stroke = Brushes.Gray, StrokeThickness = 0.8 });
            return;
        }
        foreach (var c in u.Columns)
            elements.Add(new PolygonElement { Xs = [.. c.Select(q => q.U)], Ys = [.. c.Select(q => q.V)], Fill = SupportFill, Stroke = SupportStroke, StrokeThickness = 1 });
        foreach (var (a, b) in u.Walls)
            elements.Add(new ScatterElement { Xs = [a.U, b.U], Ys = [a.V, b.V], Stroke = SupportStroke, StrokeThickness = 4 });
        if (u.PointSupports.Count > 0)
            elements.Add(new MarkerElement { Xs = [.. u.PointSupports.Select(q => q.U)], Ys = [.. u.PointSupports.Select(q => q.V)], Fill = SupportStroke, MarkerSize = 8 });
    }

    /// <summary>Точки притяжения подложки: углы колонн, концы стен, точечные опоры, вершины соседних частей.</summary>
    internal IEnumerable<(double U, double V)> UnderlaySnapVertices()
    {
        if (_underlay is not { Error: null } u) yield break;
        foreach (var c in u.Columns) foreach (var q in c) yield return q;
        foreach (var (a, b) in u.Walls) { yield return a; yield return b; }
        foreach (var q in u.PointSupports) yield return q;
        foreach (var p in u.OtherParts) foreach (var q in p) yield return q;
    }

    internal IEnumerable<IReadOnlyList<(double U, double V)>> UnderlaySnapLoops() =>
        _underlay is { Error: null } u ? u.Columns.Concat(u.OtherParts) : [];
}
