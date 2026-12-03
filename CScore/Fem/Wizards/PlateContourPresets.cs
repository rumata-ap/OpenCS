namespace CScore.Fem.Wizards;

/// <summary>Пресеты контура плиты → вершины против часовой стрелки, левый нижний угол габарита в (0, 0).</summary>
public static class PlateContourPresets
{
    /// <summary>Наименьшее число сторон круга.</summary>
    public const int MinCircleSides = 16;

    /// <summary>Контур по пресету; у круга без N число сторон — ⌈π·Ø / шаг сетки⌉ (хорда не больше шага), не меньше
    /// <see cref="MinCircleSides"/>. Вырожденный вырез Г/П или меньше трёх сторон — <see cref="ArgumentException"/>.</summary>
    public static PlateContourParams Build(PlateContourPreset p, double meshStepM)
    {
        List<double[]> hull = p.Kind switch
        {
            PlateContourPresetKind.Rect => [[0, 0], [p.A, 0], [p.A, p.B], [0, p.B]],
            PlateContourPresetKind.LShape => LShape(p),
            PlateContourPresetKind.UShape => UShape(p),
            PlateContourPresetKind.Circle => Regular(p.A, p.N > 0 ? p.N : Math.Max(MinCircleSides, (int)Math.Ceiling(Math.PI * p.A / meshStepM))),
            PlateContourPresetKind.Polygon => Regular(p.A, p.N),
            _ => throw new ArgumentOutOfRangeException(nameof(p)),
        };
        return new PlateContourParams { Hull = hull, Preset = p };
    }

    /// <summary>Условия четырёх сторон прямоугольника a × b из <see cref="Build"/>: низ, право, верх, лево.</summary>
    public static List<PlateSideParams> RectSides(double a, double b, PlateEdgeSupport bottom, PlateEdgeSupport right,
        PlateEdgeSupport top, PlateEdgeSupport left) =>
    [
        new() { X1 = 0, Y1 = 0, X2 = a, Y2 = 0, Support = bottom },
        new() { X1 = a, Y1 = 0, X2 = a, Y2 = b, Support = right },
        new() { X1 = a, Y1 = b, X2 = 0, Y2 = b, Support = top },
        new() { X1 = 0, Y1 = b, X2 = 0, Y2 = 0, Support = left },
    ];

    static List<double[]> LShape(PlateContourPreset p)
    {
        if (!(p.C > 0 && p.C < p.A && p.D > 0 && p.D < p.B)) throw new ArgumentException("Вырез Г должен быть меньше габарита.");
        return [[0, 0], [p.A, 0], [p.A, p.B - p.D], [p.A - p.C, p.B - p.D], [p.A - p.C, p.B], [0, p.B]];
    }

    static List<double[]> UShape(PlateContourPreset p)
    {
        if (!(p.C > 0 && p.C < p.A && p.D > 0 && p.D < p.B)) throw new ArgumentException("Проём П должен быть меньше габарита.");
        double x1 = (p.A - p.C) / 2, x2 = x1 + p.C;
        return [[0, 0], [p.A, 0], [p.A, p.B], [x2, p.B], [x2, p.B - p.D], [x1, p.B - p.D], [x1, p.B], [0, p.B]];
    }

    /// <summary>Правильный n-угольник, вписанный в окружность Ø d с центром (d/2, d/2); первая вершина — снизу.</summary>
    static List<double[]> Regular(double d, int n)
    {
        if (n < 3) throw new ArgumentException("Нужно не меньше трёх сторон.");
        double r = d / 2;
        var v = new List<double[]>(n);
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n - Math.PI / 2;
            v.Add([Math.Round(r + r * Math.Cos(a), 12), Math.Round(r + r * Math.Sin(a), 12)]);
        }
        return v;
    }
}
