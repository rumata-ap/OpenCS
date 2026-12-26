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
        double maxBoreOffsetM = 15.0, DesignGeology? design = null, bool excavated = false)
    {
        settings ??= new InterpolationSettings();
        var safeStep = Math.Max(0.1, stepM);
        if (linePoints.Count < 2)
            return new SectionProfile { LinePoints = linePoints.ToList(), StepM = safeStep };

        var stations = new List<SectionStation>();
        var cumDist = 0.0;
        var prev = linePoints[0];
        var interpolate = settings.Prepare(boreholes);

        void AddStation(double dist, Point2d pt)
        {
            double? replacementBase = null;
            var vb = interpolate(pt.X, pt.Y);
            if (design != null)
            {
                var state = design.Evaluate(vb);
                if (state.Replacement != null) replacementBase = state.Excavated.ZTop;
                vb = excavated ? state.Excavated : state.Final;
                // Только графическое представление. Бетон не попадает в расчётный набор ИГЭ.
                if (!excavated && state.Preparation is { } pad && state.PreparationTop is double fl)
                {
                    vb.Layers.Insert(0, new VirtualLayer { IgeId = -pad.FoundationId!.Value,
                        Name = pad.Grade!, Color = "#A4ACB5", AbsTop = fl, AbsBot = vb.ZTop,
                        DepthFrom = 0, DepthTo = fl - vb.ZTop });
                    vb.ZTop = fl;
                    vb.Layers = vb.Layers.Select(l => new VirtualLayer { IgeId = l.IgeId, Name = l.Name,
                        Color = l.Color, AbsTop = l.AbsTop, AbsBot = l.AbsBot, Props = l.Props,
                        DepthFrom = fl-l.AbsTop, DepthTo = fl-l.AbsBot }).ToList();
                }
            }
            vb.Id = $"d={dist:F1}м";
            stations.Add(new SectionStation(design == null ? Math.Round(dist, 3) : dist, pt.X, pt.Y, vb) { ReplacementBase = replacementBase });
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
            var positions = new SortedSet<double>();
            for (var pos = safeStep; pos < segLen - 1e-6; pos += safeStep) positions.Add(pos);
            if (design != null)
                foreach (var crossing in design.Crossings(prev, nxt))
                    foreach (double offset in new[] { -1e-5, 1e-5 })
                        if (crossing + offset > 0 && crossing + offset < segLen) positions.Add(crossing + offset);
            foreach (var pos in positions)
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
