namespace CSground.Interpolation;

/// <summary>Интерполяция обратными взвешенными расстояниями (IDW).</summary>
public static class Idw
{
    /// <summary>
    /// Вычисляет значение в точке (tx, ty) по известным точкам и значениям.
    /// При совпадении координат (расстояние &lt; 1e-9) возвращает точное значение.
    /// </summary>
    public static double Interpolate(
        IReadOnlyList<(double X, double Y)> points,
        IReadOnlyList<double> values,
        double tx,
        double ty,
        double power = 2.0)
    {
        if (points.Count == 0 || points.Count != values.Count)
            throw new ArgumentException("Списки точек и значений должны быть непустыми и одинаковой длины.");

        var dists = new double[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var dx = points[i].X - tx;
            var dy = points[i].Y - ty;
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 1e-9)
                return values[i];
            dists[i] = d;
        }

        double wSum = 0.0;
        double vSum = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var w = 1.0 / Math.Pow(dists[i], power);
            wSum += w;
            vSum += w * values[i];
        }
        return vSum / wSum;
    }

    /// <summary>Интерполирует необязательную отметку (например, УГВ) только по скважинам с заданным значением.</summary>
    public static double? InterpolateOptional(
        IReadOnlyList<InterpolationBorehole> boreholes,
        Func<InterpolationBorehole, double?> selector,
        double tx,
        double ty,
        double power = 2.0)
    {
        var pts = new List<(double X, double Y)>();
        var vals = new List<double>();
        foreach (var b in boreholes)
        {
            var v = selector(b);
            if (v is double dv)
            {
                pts.Add((b.X, b.Y));
                vals.Add(dv);
            }
        }

        return pts.Count == 0 ? null : Interpolate(pts, vals, tx, ty, power);
    }
}
