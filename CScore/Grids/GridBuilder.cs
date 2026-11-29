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
        foreach (var s in steps) p.Add(Snap(p[^1] + s));
        return p;
    }

    /// <summary>Округление координаты до микрона: без «27,599999999» от сложения шагов и перевода единиц.</summary>
    public static double Snap(double v)
    {
        double r = Math.Round(v, 6);
        return r == 0 ? 0 : r;   // без «-0»
    }

    /// <summary>
    /// Шаги вдоль X и Y по осям ортогональной сетки (оси x = const дают шаги X): «3*6; 7,2». Пустая строка —
    /// в направлении нет осей или оси не ортогональны.
    /// </summary>
    public static (string X, string Y) StepsOf(IReadOnlyList<GridAxis> axes)
    {
        const double tol = 1e-6;
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var a in axes)
        {
            if (Math.Abs(a.X1 - a.X2) < tol) xs.Add(a.X1);
            else if (Math.Abs(a.Y1 - a.Y2) < tol) ys.Add(a.Y1);
            else return ("", "");
        }
        return (Format(xs), Format(ys));

        static string Format(List<double> positions)
        {
            var p = positions.Order().ToList();
            var steps = new List<double>();
            for (int i = 1; i < p.Count; i++)
                if (p[i] - p[i - 1] > tol) steps.Add(Snap(p[i] - p[i - 1]));
            var parts = new List<string>();
            for (int i = 0; i < steps.Count;)
            {
                int n = 1;
                while (i + n < steps.Count && Math.Abs(steps[i + n] - steps[i]) < tol) n++;
                string v = steps[i].ToString("0.######", CultureInfo.InvariantCulture).Replace('.', ',');
                parts.Add(n > 1 ? $"{n}*{v}" : v);
                i += n;
            }
            return string.Join("; ", parts);
        }
    }
}
