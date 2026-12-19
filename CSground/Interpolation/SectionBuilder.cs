using CSground.Domain;
using CSground.Geometry;

namespace CSground.Interpolation;

/// <summary>Построение профиля геологического разреза вдоль произвольной ломаной линии.</summary>
public static class SectionBuilder
{
    /// <summary>Расставляет станции вдоль ломаной с шагом stepM, строит виртуальные колонки и проецирует ближайшие скважины.</summary>
    public static SectionProfile BuildPolyline(
        IReadOnlyList<InterpolationBorehole> boreholes,
        IReadOnlyList<Point2d> linePoints,
        double stepM,
        InterpolationSettings? settings = null,
        double maxBoreOffsetM = 15.0)
    {
        settings ??= new InterpolationSettings();
        var safeStep = Math.Max(0.1, stepM);
        if (linePoints.Count < 2)
            return new SectionProfile { LinePoints = linePoints.ToList(), StepM = safeStep };

        var stations = new List<SectionStation>();
        var cumDist = 0.0;
        var prev = linePoints[0];

        void AddStation(double dist, Point2d pt)
        {
            var vb = settings.Strategy == GroundInterpStrategy.S3
                ? InterpolateS3.Evaluate(boreholes, pt.X, pt.Y, settings.IdwPower, settings.S3Dz)
                : InterpolateS2.Evaluate(boreholes, pt.X, pt.Y, settings.IdwPower);
            vb.Id = $"d={dist:F1}м";
            stations.Add(new SectionStation(Math.Round(dist, 3), pt.X, pt.Y, vb));
        }

        AddStation(0.0, prev);

        for (var i = 1; i < linePoints.Count; i++)
        {
            var nxt = linePoints[i];
            var dx = nxt.X - prev.X;
            var dy = nxt.Y - prev.Y;
            var segLen = Math.Sqrt(dx * dx + dy * dy);
            if (segLen < 1e-9)
                continue;

            var ux = dx / segLen;
            var uy = dy / segLen;
            for (var pos = safeStep; pos < segLen - 1e-6; pos += safeStep)
            {
                AddStation(cumDist + pos, new Point2d(prev.X + ux * pos, prev.Y + uy * pos));
            }

            cumDist += segLen;
            AddStation(cumDist, nxt);
            prev = nxt;
        }

        var projected = ProjectBoreholes(boreholes, linePoints, maxBoreOffsetM);
        return new SectionProfile
        {
            LinePoints = linePoints.ToList(),
            StepM = safeStep,
            Stations = stations,
            ProjectedBores = projected
        };
    }

    static List<SectionProjectedBore> ProjectBoreholes(
        IReadOnlyList<InterpolationBorehole> boreholes,
        IReadOnlyList<Point2d> linePoints,
        double maxOffsetM)
    {
        var result = new List<SectionProjectedBore>();
        foreach (var b in boreholes)
        {
            double bestOffset = double.MaxValue;
            double bestDist = 0.0;
            double cum = 0.0;

            for (var i = 1; i < linePoints.Count; i++)
            {
                var a = linePoints[i - 1];
                var c = linePoints[i];
                var vx = c.X - a.X;
                var vy = c.Y - a.Y;
                var len2 = vx * vx + vy * vy;
                if (len2 < 1e-12)
                    continue;

                var len = Math.Sqrt(len2);
                var t = Math.Clamp(((b.X - a.X) * vx + (b.Y - a.Y) * vy) / len2, 0.0, 1.0);
                var px = a.X + t * vx;
                var py = a.Y + t * vy;
                var off = Math.Sqrt((b.X - px) * (b.X - px) + (b.Y - py) * (b.Y - py));
                if (off < bestOffset)
                {
                    bestOffset = off;
                    bestDist = cum + t * len;
                }
                cum += len;
            }

            if (bestOffset <= maxOffsetM)
                result.Add(new SectionProjectedBore(b.BoreId, b.Name, Math.Round(bestDist, 3), Math.Round(bestOffset, 3), b.ZTop, b.Wl));
        }

        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return result;
    }
}
