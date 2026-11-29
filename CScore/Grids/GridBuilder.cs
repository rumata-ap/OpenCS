using System.Globalization;

namespace CScore.Grids;

/// <summary>Прямоугольная сетка по шагам.</summary>
public static class GridBuilder
{
    /// <summary>Разбор «6; 3*7,2; 4,5».</summary>
    public static bool TryParseSteps(string? text, out List<double> steps, out string? badToken)
    {
        steps = [];
        badToken = null;
        foreach (var token in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = token.Replace(',', '.').Split('*', StringSplitOptions.TrimEntries);
            int n = 1;
            if (parts.Length > 2 || parts.Length == 2 && !(int.TryParse(parts[0], out n) && n is > 0 and <= 500)
                || !double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                || !(v > 0) || !double.IsFinite(v))
            {
                badToken = token;
                return false;
            }
            for (int i = 0; i < n; i++) steps.Add(v);
        }
        return true;
    }

    /// <param name="digitsAlongX">Цифрами обозначаются оси x = const; null — по стороне с большим числом осей.</param>
    /// <param name="overhang">Вылет оси за крайние пересечения, м.</param>
    public static List<GridAxis> Orthogonal(IReadOnlyList<double> stepsX, IReadOnlyList<double> stepsY,
        bool? digitsAlongX = null, double overhang = 1.0)
    {
        var xs = Positions(stepsX);
        var ys = Positions(stepsY);
        bool dx = digitsAlongX ?? xs.Count >= ys.Count;
        var axes = new List<GridAxis>();
        for (int i = 0; i < xs.Count; i++)
            axes.Add(new(Guid.NewGuid(), dx ? (i + 1).ToString() : GridNaming.Letter(i), xs[i], -overhang, xs[i], ys[^1] + overhang));
        for (int i = 0; i < ys.Count; i++)
            axes.Add(new(Guid.NewGuid(), dx ? GridNaming.Letter(i) : (i + 1).ToString(), -overhang, ys[i], xs[^1] + overhang, ys[i]));
        return axes;
    }

    static List<double> Positions(IReadOnlyList<double> steps)
    {
        var p = new List<double> { 0 };
        foreach (var s in steps) p.Add(p[^1] + s);
        return p;
    }
}
