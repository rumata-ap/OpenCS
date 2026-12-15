using System;
using System.Collections.Generic;
using System.Linq;
using CScore.ParametricRc;

namespace CScore.Design;

/// <summary>
/// Строит раскладку подбора из параметрического определения сечения:
/// прямоугольник — одноосная (верх/низ) или двухосная контурная,
/// тавры и двутавры — ряды по высоте, круг и кольцо — полярный ряд.
/// </summary>
public static class RebarDesignLayoutFactory
{
    const string UnsupportedMessage =
        "Сечение не поддерживается первой версией подбора (прямоугольник, тавр).";

    /// <summary>
    /// Пытается построить модель подбора для сечения и его параметрического источника.
    /// </summary>
    /// <param name="section">Материализованное сечение с материалами и диаграммами.</param>
    /// <param name="definition">Параметрический источник геометрии и защитного слоя.</param>
    /// <param name="options">Параметры подбора (используется запасной защитный слой).</param>
    /// <param name="biaxial">true — контурная двухосная раскладка, false — верх/низ.</param>
    /// <param name="model">Построенная модель или null при ошибке.</param>
    /// <param name="error">Причина отказа.</param>
    public static bool TryCreate(CrossSection section, ParametricRcSectionDefinition definition,
        RebarDesignOptions options, bool biaxial,
        out RebarDesignModel? model, out string? error)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(options);
        model = null;
        error = null;

        if (!(definition.WidthM > 0) || !(definition.HeightM > 0))
        {
            error = "Габариты сечения должны быть положительными.";
            return false;
        }

        if (definition.LongitudinalMaterialId > 0 &&
            (definition.Shape is ParametricRcShape.IBeam or ParametricRcShape.Tee && (biaxial || definition.Shape == ParametricRcShape.IBeam || options.SurfaceCoverMm.HasValue)
             || definition.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus
             || definition.Shape == ParametricRcShape.Rectangle && (options.SurfaceCoverMm.HasValue || definition.ExtraBars.Count > 0)))
        {
            double b = definition.WidthM, h = definition.HeightM;
            var hull = ParametricRcSectionGenerator.OuterPoints(definition);
            double c = (options.SurfaceCoverMm + options.StirrupMm) / 1000 ?? options.CoverFallbackM ?? .04;
            if (biaxial && definition.Shape == ParametricRcShape.Rectangle)
                return CreateRectangleBiaxial(section, definition with
                {
                    PerimeterRebar = definition.PerimeterRebar ?? new ParametricPerimeterRebar(.012, .012, c, 1, 1)
                }, out model, out error);
            var edges = new List<RebarDesignEdge>();
            foreach (bool top in new[] { false, true })
            {
                double y = top ? hull.Max(p => p.Y) - c : hull.Min(p => p.Y) + c;
                edges.Add(new(top ? RebarDesignZoneKind.EdgeTop : RebarDesignZoneKind.EdgeBottom,
                    definition.LongitudinalMaterialId, c, -b/2+c, y, b/2-c, y, true, b-2*c));
            }
            return Finish(section, definition, biaxial, b, h, [], edges, out model, out error);
        }

        if (definition.Shape == ParametricRcShape.Rectangle)
            return biaxial
                ? CreateRectangleBiaxial(section, definition, out model, out error)
                : CreateRectangleUniaxial(section, definition, options, out model, out error);

        if (definition.Shape == ParametricRcShape.Tee && !biaxial)
            return CreateTeeUniaxial(section, definition, options, out model, out error);

        error = UnsupportedMessage;
        return false;
    }

    /// <summary>Одноосная раскладка прямоугольника: нижний и верхний полные ряды.</summary>
    static bool CreateRectangleUniaxial(CrossSection section, ParametricRcSectionDefinition d,
        RebarDesignOptions options, out RebarDesignModel? model, out string? error)
    {
        model = null;
        error = null;
        double b = d.WidthM, h = d.HeightM;

        double? cover = d.PerimeterRebar?.CoverM
            ?? CoverFromLayer(d.UpperRebar, h)
            ?? CoverFromLayer(d.LowerRebar, h)
            ?? options.CoverFallbackM;
        if (cover is not { } c || !(c > 0) || 2 * c >= Math.Min(b, h))
        {
            error = "Не удалось определить защитный слой контурной арматуры.";
            return false;
        }

        double topY = d.UpperRebar is { Enabled: true } ? d.UpperRebar.CoordinateM : h / 2 - c;
        double bottomY = d.LowerRebar is { Enabled: true } ? d.LowerRebar.CoordinateM : -h / 2 + c;

        var edges = new List<RebarDesignEdge>
        {
            PhysicalRow(d, RebarDesignZoneKind.EdgeBottom, bottomY),
            PhysicalRow(d, RebarDesignZoneKind.EdgeTop, topY),
        };
        return Finish(section, d, biaxial: false, b, h, [], edges, out model, out error);
    }

    /// <summary>Двухосная контурная раскладка прямоугольника: углы и промежуточные по четырём граням.</summary>
    static bool CreateRectangleBiaxial(CrossSection section, ParametricRcSectionDefinition d,
        out RebarDesignModel? model, out string? error)
    {
        model = null;
        error = null;
        if (d.PerimeterRebar is not { } pr)
        {
            error = "Для двухосного подбора нужна контурная раскладка параметрического сечения.";
            return false;
        }

        double b = d.WidthM, h = d.HeightM, cover = pr.CoverM;
        if (!(cover > 0) || 2 * cover >= Math.Min(b, h))
        {
            error = "Защитный слой контурной арматуры не помещается в сечении.";
            return false;
        }

        double hx = b / 2 - cover, hy = h / 2 - cover;
        var corners = new List<(double X, double Y)>
        {
            (-hx, -hy), (hx, -hy), (hx, hy), (-hx, hy),
        };
        var edges = new List<RebarDesignEdge>
        {
            new(RebarDesignZoneKind.EdgeBottom, d.LongitudinalMaterialId, cover,
                -hx, -hy, hx, -hy, CountIncludesEnds: false, LengthM: 2 * hx),
            new(RebarDesignZoneKind.EdgeTop, d.LongitudinalMaterialId, cover,
                -hx, hy, hx, hy, CountIncludesEnds: false, LengthM: 2 * hx),
            new(RebarDesignZoneKind.EdgeLeft, d.LongitudinalMaterialId, cover,
                -hx, -hy, -hx, hy, CountIncludesEnds: false, LengthM: 2 * hy),
            new(RebarDesignZoneKind.EdgeRight, d.LongitudinalMaterialId, cover,
                hx, -hy, hx, hy, CountIncludesEnds: false, LengthM: 2 * hy),
        };
        return Finish(section, d, biaxial: true, b, h, corners, edges, out model, out error);
    }

    /// <summary>Одноосная раскладка тавра: полка сверху, стенка снизу.</summary>
    static bool CreateTeeUniaxial(CrossSection section, ParametricRcSectionDefinition d,
        RebarDesignOptions options, out RebarDesignModel? model, out string? error)
    {
        model = null;
        error = null;
        double b = d.WidthM, h = d.HeightM, tw = d.WebThicknessM;
        if (!(tw > 0) || tw >= b)
        {
            error = "Ширина стенки тавра должна быть положительной и меньше ширины полки.";
            return false;
        }

        double? cover = d.PerimeterRebar?.CoverM ?? options.CoverFallbackM;
        if (cover is not { } c || !(c > 0) || 2 * c >= b || 2 * c >= tw)
        {
            error = "Не удалось определить защитный слой арматуры тавра.";
            return false;
        }

        // Начало координат тавра находится в центре тяжести, смещённом к полке.
        var contour = ParametricRcSectionGenerator.OuterPoints(d);
        double topY = d.UpperRebar is { Enabled: true } ? d.UpperRebar.CoordinateM : contour.Max(p => p.Y) - c;
        double bottomY = d.LowerRebar is { Enabled: true } ? d.LowerRebar.CoordinateM : contour.Min(p => p.Y) + c;

        var edges = new List<RebarDesignEdge>
        {
            PhysicalRow(d, RebarDesignZoneKind.EdgeTop, topY),
            PhysicalRow(d, RebarDesignZoneKind.EdgeBottom, bottomY),
        };
        return Finish(section, d, biaxial: false, b, h, [], edges, out model, out error);
    }

    /// <summary>Достраивает модель: шаблон без арматурных областей и площадь бетона.</summary>
    static bool Finish(CrossSection section, ParametricRcSectionDefinition d, bool biaxial,
        double b, double h, IReadOnlyList<(double X, double Y)> corners,
        IReadOnlyList<RebarDesignEdge> edges,
        out RebarDesignModel? model, out string? error)
    {
        var rebarMaterials = section.Areas
            .Where(a => a.Category == AreaCategory.RebarGroup && a.Material is not null)
            .GroupBy(a => a.MaterialId)
            .ToDictionary(g => g.Key, g => g.First().Material!);
        var template = section.CloneForCalc();
        template.Areas.RemoveAll(a => a.Category == AreaCategory.RebarGroup);
        var layout = new RebarDesignLayout(d.Tag, biaxial, ConcreteArea(section), b, h, corners, edges);
        model = new RebarDesignModel(layout, template) { Definition = d, RebarMaterials = rebarMaterials };
        error = null;
        return true;
    }

    /// <summary>Фактическая ширина ряда на заданной отметке с учётом отступов от граней.</summary>
    static RebarDesignEdge PhysicalRow(ParametricRcSectionDefinition d, RebarDesignZoneKind kind, double y)
    {
        var (left, right, inset) = ParametricRcSectionGenerator.GetPhysicalRowBounds(d, y);
        return new(kind, d.LongitudinalMaterialId, inset, left, y, right, y,
            CountIncludesEnds: true, LengthM: right - left);
    }

    /// <summary>Защитный слой по координате центра стержня слоя, м; null — слой не задан.</summary>
    static double? CoverFromLayer(ParametricLongitudinalLayer? layer, double heightM)
        => layer is { Enabled: true } ? heightM / 2 - Math.Abs(layer.CoordinateM) : null;

    /// <summary>Площадь бетона, м²: по фибрам, а если их нет — по контуру.</summary>
    static double ConcreteArea(CrossSection section) => section.Areas
        .Where(a => a.Material?.Type == MatType.Concrete)
        .Sum(a => a.Fibers.Count > 0
            ? a.Fibers.Sum(f => f.Area)
            : (a.Hull is { } hull ? Math.Abs(WktHelper.PolygonArea(hull.X, hull.Y))
                - a.Contours.Where(c => c.Type == ContourType.Hole)
                    .Sum(c => Math.Abs(WktHelper.PolygonArea(c.X,c.Y))) : 0));
}
