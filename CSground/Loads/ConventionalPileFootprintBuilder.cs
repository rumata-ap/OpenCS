using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Buffer;

namespace CSground.Loads;

/// <summary>
/// Построение границ и отметки подошвы условного фундамента для свайных фундаментов
/// по п. 7.4.9 СП 24.13330.2021 (отступ от крайних осей свай min(0.5·a, 1.5·d), плоскость АБ — по нижним концам свай).
/// </summary>
public static class ConventionalPileFootprintBuilder
{
    /// <summary>Строит условный фундамент по сваям фундамента и возвращает метаданные + предупреждения.</summary>
    public static ConventionalPileMeta? Build(
        GroundFoundation foundation,
        IReadOnlyList<GroundPile> piles,
        IList<ValidationIssue>? diagnostics = null)
    {
        if (piles.Count == 0)
        {
            diagnostics?.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_PILE_NO_PILES",
                "GroundLoadWarnPileNoPiles",
                foundation.Name,
                foundation.Name));
            return null;
        }

        double charSize = piles.Average(p => Math.Max(0.05, Math.Max(p.SizeA, p.SizeB)));
        var tips = new double[piles.Count];
        for (int i = 0; i < piles.Count; i++)
        {
            var p = piles[i];
            double zHead = p.ZHead ?? foundation.Fl ?? 0.0;
            tips[i] = p.ZTip ?? (zHead - Math.Max(0.0, p.LengthM));
        }

        double tipZ = tips.Average();
        double tipSpread = tips.Max() - tips.Min();
        if (tipSpread > 0.05)
        {
            diagnostics?.Add(new ValidationIssue(
                ValidationSeverity.Warning,
                "LOAD_PILE_MIXED_TIPS",
                "GroundLoadWarnPileMixedTips",
                foundation.Name,
                foundation.Name,
                tips.Min(),
                tips.Max(),
                tipZ));
        }

        // Одиночная свая: квадрат с отступом 1.5d от оси сваи, повёрнутый на угол фундамента.
        if (piles.Count == 1)
        {
            double marginSingle = 1.5 * charSize;
            var rect = SldSiteMapper.BuildRectangleContour(
                piles[0].X,
                piles[0].Y,
                2.0 * marginSingle,
                2.0 * marginSingle,
                foundation.AlfaDeg ?? 0.0)
                .Select(p => new Point2d(p.X, p.Y))
                .ToArray();
            double areaSingle = PolygonMoments.Compute(rect).Area;
            return new ConventionalPileMeta(1, 0.0, charSize, marginSingle, Math.Round(tipZ, 4), Math.Round(areaSingle, 6), rect);
        }

        // Характерный шаг свай — медиана расстояний до ближайшего соседа.
        var nearestDists = new double[piles.Count];
        for (int i = 0; i < piles.Count; i++)
        {
            double best = double.PositiveInfinity;
            for (int j = 0; j < piles.Count; j++)
            {
                if (i == j) continue;
                double dx = piles[i].X - piles[j].X;
                double dy = piles[i].Y - piles[j].Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1e-6 && dist < best) best = dist;
            }
            nearestDists[i] = double.IsFinite(best) ? best : 3.0 * charSize;
        }
        Array.Sort(nearestDists);
        double charSpacing = nearestDists[nearestDists.Length / 2];

        // П. 7.4.9 СП 24.13330: 0.5 шага свай, но не более 1.5d (и не менее 0.5d, чтобы не сузиться внутрь ствола).
        double margin = Math.Max(0.5 * charSize, Math.Min(0.5 * charSpacing, 1.5 * charSize));

        // Если задана регулярная сетка свай и все сваи лежат на ней, строим точный ориентированный прямоугольник с учётом Sx и Sy.
        var gridParams = foundation.GetPileGridParams();
        Point2d[] outline;
        if (gridParams is not null && TryBuildAlignedGridOutline(piles, gridParams, charSize, out var gridOutline, out double gridMargin))
        {
            outline = gridOutline;
            margin = gridMargin;
        }
        else
        {
            outline = BuildHullBufferOutline(piles, margin);
        }

        double area = PolygonMoments.Compute(outline).Area;
        return new ConventionalPileMeta(
            PileCount: piles.Count,
            CharacteristicSpacingM: Math.Round(charSpacing, 4),
            CharacteristicSizeM: Math.Round(charSize, 4),
            MarginM: Math.Round(margin, 4),
            TipElevationZ: Math.Round(tipZ, 4),
            FootprintAreaM2: Math.Round(area, 6),
            Outline: outline);
    }

    static bool TryBuildAlignedGridOutline(
        IReadOnlyList<GroundPile> piles,
        GroundPileGridParams gp,
        double charSize,
        out Point2d[] outline,
        out double effectiveMargin)
    {
        outline = [];
        effectiveMargin = 0.0;
        if (gp.Nx * gp.Ny != piles.Count)
            return false;

        double rad = gp.AngleDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double ox = gp.OriginX;
        double oy = gp.OriginY;

        double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
        double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
        foreach (var p in piles)
        {
            double dx = p.X - ox;
            double dy = p.Y - oy;
            double u = dx * cos + dy * sin;
            double v = -dx * sin + dy * cos;
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        double expectedSpanU = Math.Max(0.0, (gp.Nx - 1) * gp.StepX);
        double expectedSpanV = Math.Max(0.0, (gp.Ny - 1) * gp.StepY);
        if (Math.Abs((maxU - minU) - expectedSpanU) > 0.05 || Math.Abs((maxV - minV) - expectedSpanV) > 0.05)
            return false;

        double marginU = gp.Nx > 1
            ? Math.Max(0.5 * charSize, Math.Min(0.5 * gp.StepX, 1.5 * charSize))
            : Math.Max(0.5 * charSize, Math.Min(0.5 * gp.StepY, 1.5 * charSize));
        double marginV = gp.Ny > 1
            ? Math.Max(0.5 * charSize, Math.Min(0.5 * gp.StepY, 1.5 * charSize))
            : Math.Max(0.5 * charSize, Math.Min(0.5 * gp.StepX, 1.5 * charSize));

        double cxLocal = 0.5 * (minU + maxU);
        double cyLocal = 0.5 * (minV + maxV);
        double cx = ox + cxLocal * cos - cyLocal * sin;
        double cy = oy + cxLocal * sin + cyLocal * cos;
        double widthB = (maxU - minU) + 2.0 * marginU;
        double lengthL = (maxV - minV) + 2.0 * marginV;

        outline = SldSiteMapper.BuildRectangleContour(cx, cy, widthB, lengthL, gp.AngleDeg)
            .Select(p => new Point2d(p.X, p.Y))
            .ToArray();
        effectiveMargin = 0.5 * (marginU + marginV);
        return true;
    }

    static Point2d[] BuildHullBufferOutline(IReadOnlyList<GroundPile> piles, double margin)
    {
        var coords = piles.Select(p => new Coordinate(p.X, p.Y)).ToArray();
        var geom = GeometryFactory.Default.CreateMultiPointFromCoords(coords);
        var hull = geom.ConvexHull();

        var bp = new BufferParameters(quadrantSegments: 2, EndCapStyle.Square, JoinStyle.Mitre, mitreLimit: 5.0);
        var buffered = BufferOp.Buffer(hull, margin, bp);
        if (buffered is Polygon poly && !poly.IsEmpty)
            return poly.ExteriorRing.Coordinates.SkipLast(1).Select(c => new Point2d(c.X, c.Y)).ToArray();

        // Резерв по габаритному прямоугольнику с отступом.
        double minX = piles.Min(p => p.X) - margin;
        double maxX = piles.Max(p => p.X) + margin;
        double minY = piles.Min(p => p.Y) - margin;
        double maxY = piles.Max(p => p.Y) + margin;
        return
        [
            new Point2d(minX, minY),
            new Point2d(maxX, minY),
            new Point2d(maxX, maxY),
            new Point2d(minX, maxY)
        ];
    }
}
