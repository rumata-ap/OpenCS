using System.Windows;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Экранный отбор подписей значений 3D-вида: порядок, наложения, отсечение, сторона подписи стержня.</summary>
public class ScreenLabelPlacerTests
{
    static readonly Size View = new(1000, 800);
    static readonly Size Box = new(40, 15);

    static ProjectedLabel M(int i, double x, double y, double value, double depth = 0.5) =>
        new(i, new Point(x, y), depth, Box, LabelGroup.Mosaic, value);

    static void NoOverlaps(IReadOnlyList<PlacedLabel> placed)
    {
        for (int a = 0; a < placed.Count; a++)
            for (int b = a + 1; b < placed.Count; b++)
                Assert.False(placed[a].Box.IntersectsWith(placed[b].Box), $"{placed[a].Index} и {placed[b].Index} налезают");
    }

    [Fact]
    public void DenseGrid_NoOverlaps_AndCoversWholeView()
    {
        var items = new List<ProjectedLabel>();
        int i = 0;
        for (double x = 5; x < 1000; x += 10)
            for (double y = 5; y < 800; y += 10)
                items.Add(M(i++, x, y, value: x));
        var placed = ScreenLabelPlacer.Place(items, View, diverging: false);
        NoOverlaps(placed);
        Assert.InRange(placed.Count, 100, 400);
        // Равномерно: подписи есть во всех четвертях окна.
        Assert.Contains(placed, p => p.Box.X < 500 && p.Box.Y < 400);
        Assert.Contains(placed, p => p.Box.X > 500 && p.Box.Y > 400);
    }

    [Fact]
    public void Extremes_PlacedBeforeUniform()
    {
        // Максимум окружён соседями с меньшими значениями — он должен остаться.
        var items = new List<ProjectedLabel> { M(0, 100, 100, 1), M(1, 105, 100, 9), M(2, 110, 100, 2) };
        var placed = ScreenLabelPlacer.Place(items, View, diverging: false);
        Assert.Contains(placed, p => p.Index == 1);
        Assert.Single(placed);
    }

    [Fact]
    public void Diverging_KeepsMinToo()
    {
        var items = new List<ProjectedLabel> { M(0, 100, 100, -7), M(1, 104, 100, 0.1), M(2, 400, 100, 5), M(3, 404, 100, 0.2) };
        var placed = ScreenLabelPlacer.Place(items, View, diverging: true);
        Assert.Contains(placed, p => p.Index == 0);
        Assert.Contains(placed, p => p.Index == 2);
    }

    [Fact]
    public void GroupOrder_PunchingThenDiagramThenFailureThenMosaic()
    {
        var p = new Point(300, 300);
        var items = new List<ProjectedLabel>
        {
            new(0, p, 0.5, Box, LabelGroup.Mosaic, 100),
            new(1, p, 0.5, Box, LabelGroup.MosaicFailure),
            new(2, p, 0.5, Box, LabelGroup.Diagram),
            new(3, p, 0.5, Box, LabelGroup.Punching),
        };
        var placed = ScreenLabelPlacer.Place(items, View, diverging: false);
        Assert.Equal(3, placed[0].Index);
        Assert.Equal([3], placed.Where(x => x.Box.Contains(p)).Select(x => x.Index));
    }

    [Fact]
    public void Occluded_BackElementInSameCell_Dropped()
    {
        // Два КЭ в одной точке экрана: дальний (больший Depth) с бо́льшим значением не должен вытеснить ближний.
        var items = new List<ProjectedLabel> { M(0, 200, 200, 1, depth: 0.3), M(1, 201, 201, 50, depth: 0.9) };
        var placed = ScreenLabelPlacer.Place(items, View, diverging: false);
        Assert.Equal([0], placed.Select(x => x.Index));
    }

    [Fact]
    public void BarLabel_DoesNotCrossBar_LeftThenRight()
    {
        // Горизонтальный стержень через (500, 400): подпись не пересекает линию y = 400.
        var bar = new ProjectedLabel(0, new Point(500, 400), 0.5, Box, LabelGroup.Mosaic, 1, BarDirection: new Vector(1, 0));
        var first = ScreenLabelPlacer.Place([bar], View, diverging: false).Single();
        Assert.True(first.Box.Bottom <= 400 || first.Box.Top >= 400);
        // Сторона первой подписи занята диаграммой — подпись стержня уходит на другую сторону.
        var blocker = new ProjectedLabel(1, new Point(first.Box.X + first.Box.Width / 2, first.Box.Y + first.Box.Height / 2),
            0.5, Box, LabelGroup.Diagram);
        var placed = ScreenLabelPlacer.Place([bar, blocker], View, diverging: false);
        var barBox = placed.Single(x => x.Index == 0).Box;
        Assert.True(barBox.Top >= 400 == first.Box.Bottom <= 400);
        NoOverlaps(placed);
    }

    [Fact]
    public void Bars_NotCrowdedOutByDensePlates_ExtremesSeparate()
    {
        // Плотная мозаика пластин (значения до 40) и стержни с усилием N порядка −400: стержни не вытесняются, а их
        // экстремум не мешает экстремумам пластин — у каждой величины свой.
        var items = new List<ProjectedLabel>();
        int i = 0;
        for (double x = 5; x < 1000; x += 8)
            for (double y = 5; y < 800; y += 8)
                items.Add(M(i++, x, y, value: (x + y) / 45));
        var bars = new List<int>();
        for (double y = 100; y < 800; y += 150)
        {
            bars.Add(i);
            items.Add(new ProjectedLabel(i++, new Point(503, y), 0.1, Box, LabelGroup.Mosaic, -400 + y / 10, BarDirection: new Vector(0, 1)));
        }
        var placed = ScreenLabelPlacer.Place(items, View, diverging: false);
        NoOverlaps(placed);
        Assert.True(placed.Count(p => bars.Contains(p.Index)) >= bars.Count - 1, "стержни вытеснены пластинами");
        // Экстремум пластин (наибольшее значение — правый нижний угол) поставлен.
        int plateMax = items.Where(l => l.BarDirection == null).MaxBy(l => l.Value)!.Index;
        Assert.Contains(placed, p => p.Index == plateMax);
    }

    [Fact]
    public void Punching_AvoidsContourRect_WithLeader()
    {
        var avoid = new Rect(450, 350, 100, 100);
        var joint = new ProjectedLabel(0, new Point(500, 400), 0.5, new Size(60, 32), LabelGroup.Punching, Avoid: avoid);
        var placed = ScreenLabelPlacer.Place([joint], View, diverging: false).Single();
        Assert.False(placed.Box.IntersectsWith(avoid));
        Assert.True(placed.Leader);
    }

    [Fact]
    public void OutsideView_AndNaN_Skipped()
    {
        var items = new List<ProjectedLabel> { M(0, -50, 100, 1), M(1, double.NaN, 100, 1), M(2, 100, 100, 1) };
        Assert.Equal([2], ScreenLabelPlacer.Place(items, View, diverging: false).Select(x => x.Index));
    }

    [Fact]
    public void Limit_MaxLabels()
    {
        var items = Enumerable.Range(0, 2000).Select(i => M(i, 5 + i % 40 * 25, 5 + i / 40 * 16, i)).ToList();
        Assert.Equal(50, ScreenLabelPlacer.Place(items, View, diverging: false, maxLabels: 50).Count);
    }

    [Fact]
    public void FiftyThousandCandidates_Fast()
    {
        var rnd = new Random(1);
        var items = Enumerable.Range(0, 50_000)
            .Select(i => M(i, rnd.NextDouble() * 1000, rnd.NextDouble() * 800, rnd.NextDouble(), rnd.NextDouble())).ToList();
        ScreenLabelPlacer.Place(items, View, diverging: false);   // прогрев
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var placed = ScreenLabelPlacer.Place(items, View, diverging: false);
        sw.Stop();
        NoOverlaps(placed);
        Assert.True(sw.ElapsedMilliseconds < 150, $"{sw.ElapsedMilliseconds} мс");
    }

    [Fact]
    public void TextSize_ByLongestLine()
    {
        var one = ScreenLabelPlacer.TextSize("1,25", 10);
        var two = ScreenLabelPlacer.TextSize("0,87\nУзел 12", 11);
        Assert.Equal(6.2 * 4 + 6, one.Width, 6);
        Assert.Equal(15, one.Height, 6);
        Assert.True(two.Height > one.Height && two.Width > one.Width);
    }
}
