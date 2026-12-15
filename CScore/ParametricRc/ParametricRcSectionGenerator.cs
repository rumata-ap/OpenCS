namespace CScore.ParametricRc;

/// <summary>Точная зона типовой формы, использованная и для preview, и для срезов.</summary>
public sealed record ParametricRcZone(
    ParametricStirrupZone Kind,
    IReadOnlyList<(double X, double Y)> Polygon,
    double MinX, double MaxX, double MinY, double MaxY)
{
    /// <summary>Проверяет, что зона имеет непустой прямоугольник для срезов.</summary>
    public bool IsUsable => MaxX > MinX && MaxY > MinY;
}

/// <summary>Результат материализации параметрического источника.</summary>
public sealed record ParametricRcGenerationResult(
    CrossSection Section, IReadOnlyList<string> Diagnostics)
{
    /// <summary>Точная карта зон, полученная из того же контура, что и бетон.</summary>
    public IReadOnlyDictionary<ParametricStirrupZone, ParametricRcZone> ZoneMap { get; init; } =
        new Dictionary<ParametricStirrupZone, ParametricRcZone>();

    /// <summary>Области, созданные генератором и предназначенные для junction.</summary>
    public IReadOnlyList<MaterialArea> GeneratedAreas { get; init; } = [];
}

/// <summary>Строит обычное волоконное сечение из параметров типовой формы.</summary>
public static class ParametricRcSectionGenerator
{
    const int CircleSegments = 32;

    /// <summary>Материализует параметры; ошибочный ввод не создаёт частичную геометрию.</summary>
    public static ParametricRcGenerationResult Generate(ParametricRcSectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var errors = Validate(definition);
        if (errors.Count != 0)
            return new(new CrossSection { Tag = definition.Tag }, errors);

        var concrete = new MaterialArea
        {
            Tag = "Бетон", Category = AreaCategory.Region,
            MaterialId = definition.ConcreteMaterialId
        };
        var zones = BuildZones(definition);
        concrete.Hull = ClosedContour(OuterPoints(definition), "контур бетона", ContourType.Hull);
        if (definition.Shape == ParametricRcShape.Annulus)
            concrete.Contours.Add(ClosedContour(TemplatePoints.CirclePoints(definition.InnerDiameterM, CircleSegments), "отверстие", ContourType.Hole));
        concrete.SetWKT();

        var section = new CrossSection { Tag = definition.Tag, Areas = [concrete] };
        if (definition.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus)
            AddPolarRebar(section, concrete, definition.PolarRebar!, definition.LongitudinalMaterialId);
        else
        {
            AddLayer(section, concrete, definition, definition.LowerRebar,
                "Нижняя арматура", definition.LongitudinalMaterialId);
            AddLayer(section, concrete, definition, definition.UpperRebar,
                "Верхняя арматура", definition.LongitudinalMaterialId);
            AddPerimeterBars(section, concrete, definition);
            AddExtraBars(section, concrete, definition);
            AddStirrupCuts(section, definition);
        }
        return new(section, [])
        {
            ZoneMap = zones,
            GeneratedAreas = section.Areas.ToArray()
        };
    }

    static List<string> Validate(ParametricRcSectionDefinition d)
    {
        var errors = new List<string>();
        if (!(d.WidthM > 0) || !(d.HeightM > 0)) errors.Add("Габаритные размеры должны быть положительными.");
        if (d.Shape == ParametricRcShape.Annulus && !(d.InnerDiameterM > 0 && d.InnerDiameterM < d.WidthM))
            errors.Add("Внутренний диаметр кольца должен быть положительным и меньше наружного.");
        if (d.Shape is ParametricRcShape.Tee or ParametricRcShape.IBeam &&
            (!(d.WebThicknessM > 0) || d.WebThicknessM >= d.WidthM || !(d.FlangeThicknessM > 0) || 2 * d.FlangeThicknessM >= d.HeightM))
            errors.Add("Размеры стенки и полок несовместимы с габаритами.");
        foreach (var layer in new[] { d.UpperRebar, d.LowerRebar }.Where(x => x?.Enabled == true))
        {
            if (!(layer!.DiameterM > 0)) errors.Add("Диаметр продольной арматуры должен быть положительным.");
            if (layer.IsIdealized && (!(layer.AreaM2 > 0) || layer.Axis is null)) errors.Add("Расчётный слой требует площадь и ось изгиба.");
            if (!layer.IsIdealized && layer.Count < 1) errors.Add("Число физических стержней должно быть не менее одного.");
        }
        if (d.PerimeterRebar is { } pr)
            ValidatePerimeter(d, pr, errors);
        if (d.ExtraBars.Count > 0)
        {
            if (d.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus)
                errors.Add("Для круга и кольца отдельные стержни не поддерживаются.");
            else if (d.ExtraBars.Any(b => !(b.AreaM2 > 0) || !(b.DiameterM > 0)))
                errors.Add("Площадь и диаметр отдельных стержней должны быть положительными.");
            else if (d.WidthM > 0 && d.HeightM > 0 && !d.ExtraBars.All(b => InsideWithMargin(OuterPoints(d), b.X, b.Y, b.DiameterM / 2)))
                errors.Add("Отдельные стержни выходят за контур бетонного сечения.");
        }
        if (d.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus)
        {
            if (d.UpperRebar?.Enabled == true || d.LowerRebar?.Enabled == true)
                errors.Add("Для круга и кольца допускается только физическая равномерная полярная арматура.");
            var bars = d.PolarRebar;
            if (bars is null || bars.Count < 7 || !(bars.DiameterM > 0) || !(bars.RadiusM > 0))
                errors.Add("Круг и кольцо требуют минимум семь физических стержней с положительными диаметром и радиусом.");
            else if (bars.RadiusM + bars.DiameterM / 2 >= d.WidthM / 2 ||
                     (d.Shape == ParametricRcShape.Annulus && bars.RadiusM - bars.DiameterM / 2 <= d.InnerDiameterM / 2))
                errors.Add("Полярные стержни должны находиться в бетоне между наружной и внутренней гранями.");
        }
        else
        {
            foreach (var layer in new[] { d.UpperRebar, d.LowerRebar }.Where(x => x?.Enabled == true))
            {
                double half = layer!.DiameterM / 2;
                double limit = layer.Axis == IdealizedRebarAxis.My ? d.WidthM / 2 : d.HeightM / 2;
                double min = -limit, max = limit;
                if (d.Shape == ParametricRcShape.Tee && layer.Axis != IdealizedRebarAxis.My && errors.Count == 0)
                {
                    var contour = OuterPoints(d);
                    min = contour.Min(p => p.Y);
                    max = contour.Max(p => p.Y);
                }
                if (layer.CoordinateM - half < min || layer.CoordinateM + half > max)
                    errors.Add("Продольный слой выходит за габариты бетонного сечения.");
                else if (!layer.IsIdealized && layer.Count > 1)
                {
                    var xs = GetPhysicalBarPositionsX(d, layer);
                    if (xs[^1] - xs[0] < (layer.Count - 1) * layer.DiameterM)
                        errors.Add("Стержни продольного ряда не помещаются по ширине сечения на уровне ряда.");
                }
            }
        }
        foreach (var cut in d.StirrupCuts)
        {
            if (cut.Count < 0)
            {
                errors.Add($"Зона {cut.Zone}, направление {cut.Direction}: число срезов не может быть отрицательным.");
                continue;
            }
            if (cut.Count == 0) continue;
            if (d.Shape is ParametricRcShape.Circle or ParametricRcShape.Annulus)
            {
                errors.Add($"Зона {cut.Zone}, направление {cut.Direction}: поперечная арматура для круга и кольца недоступна.");
                continue;
            }
            if (!(cut.DiameterM > 0) || !(cut.SpacingM > 0) || cut.MaterialId <= 0 || !(cut.CoverM > 0))
                errors.Add($"Зона {cut.Zone}, направление {cut.Direction}: нужны положительные диаметр, шаг и защитный слой, а также материал.");
            if (BuildZones(d).TryGetValue(cut.Zone, out var zone))
            {
                double clearWidth = zone.MaxX - zone.MinX - 2 * cut.CoverM;
                double clearHeight = zone.MaxY - zone.MinY - 2 * cut.CoverM;
                if (clearWidth <= 0 || clearHeight <= 0)
                    errors.Add($"Зона {cut.Zone}, направление {cut.Direction}: защитный слой оставляет непригодный clear rectangle.");
            }
            else
                errors.Add($"Зона {cut.Zone}, направление {cut.Direction}: зона недоступна для формы {d.Shape}.");
        }
        return errors;
    }

    static void ValidatePerimeter(ParametricRcSectionDefinition d, ParametricPerimeterRebar pr, List<string> errors)
    {
        if (d.Shape != ParametricRcShape.Rectangle)
        {
            errors.Add("Контурная раскладка арматуры («углы + промежуточные») доступна только для прямоугольного сечения.");
            return;
        }
        if (d.UpperRebar?.Enabled == true || d.LowerRebar?.Enabled == true)
        {
            errors.Add("Контурная раскладка несовместима с нижним и верхним рядами арматуры.");
            return;
        }
        if (!(pr.CornerDiameterM > 0) || !(pr.IntermediateDiameterM > 0) || !(pr.CoverM > 0) ||
            pr.CountAlongWidth < 0 || pr.CountAlongHeight < 0 ||
            pr.EffectiveTopCount < 0 || pr.EffectiveBottomCount < 0 ||
            pr.EffectiveLeftCount < 0 || pr.EffectiveRightCount < 0 ||
            !(pr.EffectiveTopDiameterM > 0) || !(pr.EffectiveBottomDiameterM > 0) ||
            !(pr.EffectiveLeftDiameterM > 0) || !(pr.EffectiveRightDiameterM > 0))
        {
            errors.Add("Контурная арматура: диаметры и расстояние до грани должны быть положительными, числа стержней — неотрицательными.");
            return;
        }
        if (!(d.WidthM > 0) || !(d.HeightM > 0)) return;
        double maxDiameter = Math.Max(Math.Max(pr.CornerDiameterM, pr.IntermediateDiameterM),
            Math.Max(Math.Max(pr.EffectiveTopDiameterM, pr.EffectiveBottomDiameterM),
                Math.Max(pr.EffectiveLeftDiameterM, pr.EffectiveRightDiameterM)));
        double rMax = maxDiameter / 2;
        if (pr.CoverM < rMax || 2 * pr.CoverM >= Math.Min(d.WidthM, d.HeightM))
        {
            errors.Add("Контурная арматура: стержни выходят за контур сечения или расстояние до грани слишком велико.");
            return;
        }
        double spanX = d.WidthM - 2 * pr.CoverM, spanY = d.HeightM - 2 * pr.CoverM;
        if (!EdgeFits(spanX, pr.EffectiveTopCount, pr.CornerDiameterM, pr.EffectiveTopDiameterM) ||
            !EdgeFits(spanX, pr.EffectiveBottomCount, pr.CornerDiameterM, pr.EffectiveBottomDiameterM) ||
            !EdgeFits(spanY, pr.EffectiveLeftCount, pr.CornerDiameterM, pr.EffectiveLeftDiameterM) ||
            !EdgeFits(spanY, pr.EffectiveRightCount, pr.CornerDiameterM, pr.EffectiveRightDiameterM))
            errors.Add("Контурная арматура: стержни не помещаются по длине грани (шаг меньше диаметра).");
    }

    /// <summary>
    /// Помещаются ли стержни на грани длиной <paramref name="span"/> между угловыми:
    /// без промежуточных — зазор между углами, с промежуточными — шаг центров не меньше
    /// полусуммы диаметров «угол-промежуточный» и диаметра промежуточного.
    /// </summary>
    static bool EdgeFits(double span, int count, double cornerDiameterM, double edgeDiameterM)
        => count == 0
            ? span >= cornerDiameterM
            : span / (count + 1) >= Math.Max((cornerDiameterM + edgeDiameterM) / 2, edgeDiameterM);

    /// <summary>
    /// Центры и диаметры стержней контурной раскладки (углы + промежуточные на гранях) в системе координат сечения,
    /// м. Общая точка для генератора и предпросмотра диалога. Для нерасчётных входных данных — пустой список.
    /// </summary>
    public static IReadOnlyList<(double X, double Y, double DiameterM)> GetPerimeterBars(
        ParametricRcSectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var pr = definition.PerimeterRebar;
        if (pr is null || definition.Shape != ParametricRcShape.Rectangle ||
            !(definition.WidthM > 0) || !(definition.HeightM > 0) || !(pr.CoverM > 0)) return [];
        double hx = definition.WidthM / 2 - pr.CoverM, hy = definition.HeightM / 2 - pr.CoverM;
        if (hx < 0 || hy < 0) return [];
        var bars = new List<(double X, double Y, double DiameterM)>
        {
            (-hx, -hy, pr.CornerDiameterM), (hx, -hy, pr.CornerDiameterM),
            (hx, hy, pr.CornerDiameterM), (-hx, hy, pr.CornerDiameterM)
        };

        int topCount = pr.EffectiveTopCount;
        int bottomCount = pr.EffectiveBottomCount;
        int leftCount = pr.EffectiveLeftCount;
        int rightCount = pr.EffectiveRightCount;

        for (int i = 1; i <= topCount; i++)
        {
            double x = -hx + i * 2 * hx / (topCount + 1);
            bars.Add((x, hy, pr.EffectiveTopDiameterM));
        }
        for (int i = 1; i <= bottomCount; i++)
        {
            double x = -hx + i * 2 * hx / (bottomCount + 1);
            bars.Add((x, -hy, pr.EffectiveBottomDiameterM));
        }
        for (int i = 1; i <= leftCount; i++)
        {
            double y = -hy + i * 2 * hy / (leftCount + 1);
            bars.Add((-hx, y, pr.EffectiveLeftDiameterM));
        }
        for (int i = 1; i <= rightCount; i++)
        {
            double y = -hy + i * 2 * hy / (rightCount + 1);
            bars.Add((hx, y, pr.EffectiveRightDiameterM));
        }
        return bars;
    }

    static void AddPerimeterBars(CrossSection section, MaterialArea concrete, ParametricRcSectionDefinition definition)
    {
        var bars = GetPerimeterBars(definition);
        if (bars.Count == 0) return;
        var area = new MaterialArea
        {
            Tag = "Контурная арматура", Category = AreaCategory.RebarGroup,
            MaterialId = definition.LongitudinalMaterialId, HostArea = concrete, HostAreaId = concrete.Id,
            RebarRepresentation = RebarRepresentation.PhysicalBars,
        };
        foreach (var (x, y, d) in bars)
            area.Fibers.Add(Bar(x, y, Math.PI * d * d / 4.0, d));
        section.Areas.Add(area);
    }

    public static List<(double X, double Y)> OuterPoints(ParametricRcSectionDefinition d) => d.Shape switch
    {
        ParametricRcShape.Rectangle => TemplatePoints.RectPoints(d.WidthM, d.HeightM),
        ParametricRcShape.Tee when d.FlangeBelow => TemplatePoints.TeePoints(d.WidthM, d.HeightM,
            d.WebThicknessM, d.FlangeThicknessM).Select(p => (-p.X,-p.Y)).ToList(),
        ParametricRcShape.Tee => TemplatePoints.TeePoints(d.WidthM, d.HeightM, d.WebThicknessM, d.FlangeThicknessM),
        ParametricRcShape.IBeam => TemplatePoints.IBeamPoints(d.HeightM, d.WidthM, d.WebThicknessM, d.FlangeThicknessM),
        ParametricRcShape.Circle or ParametricRcShape.Annulus => TemplatePoints.CirclePoints(d.WidthM, CircleSegments),
        _ => throw new ArgumentOutOfRangeException()
    };

    static Contour ClosedContour(IEnumerable<(double X, double Y)> source, string tag, ContourType type)
    {
        var points = source.ToList();
        points.Add(points[0]);
        return new Contour(points.Select(p => p.X), points.Select(p => p.Y), tag) { Type = type };
    }

    static void AddLayer(CrossSection section, MaterialArea concrete, ParametricRcSectionDefinition definition,
        ParametricLongitudinalLayer? layer, string tag, int materialId)
    {
        if (layer?.Enabled != true) return;
        var area = new MaterialArea
        {
            Tag = tag, Category = AreaCategory.RebarGroup, MaterialId = materialId,
            HostArea = concrete,
            HostAreaId = concrete.Id,
            RebarRepresentation = layer.IsIdealized ? RebarRepresentation.IdealizedLayer : RebarRepresentation.PhysicalBars,
            IdealizedAxis = layer.Axis
        };
        if (layer.IsIdealized)
            area.Fibers.Add(layer.Axis == IdealizedRebarAxis.My
                ? Bar(layer.CoordinateM, 0, layer.AreaM2, layer.DiameterM)
                : Bar(0, layer.CoordinateM, layer.AreaM2, layer.DiameterM));
        else
        {
            double a = Math.PI * layer.DiameterM * layer.DiameterM / 4.0;
            foreach (double x in GetPhysicalBarPositionsX(definition, layer))
                area.Fibers.Add(Bar(x, layer.CoordinateM, a, layer.DiameterM));
        }
        section.Areas.Add(area);
    }

    /// <summary>
    /// Абсциссы физических стержней горизонтального ряда на уровне <c>layer.CoordinateM</c>.
    /// Стержни раскладываются равномерно по фактической ширине контура на этом уровне
    /// (у тавра и двутавра — по стенке или полке), крайние отстоят от боковых граней на то же
    /// расстояние, что и ряд от ближайшей горизонтальной грани (центр углового стержня — в (a, a)).
    /// Общая точка для генератора и предпросмотра диалога, чтобы схема совпадала с сечением.
    /// </summary>
    public static IReadOnlyList<double> GetPhysicalBarPositionsX(
        ParametricRcSectionDefinition definition, ParametricLongitudinalLayer layer)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.Count < 1) return [];

        var (min, max, _) = GetPhysicalRowBounds(definition, layer.CoordinateM);
        if (layer.Count == 1 || min >= max)
            return [.. Enumerable.Repeat((min + max) / 2, layer.Count)];

        double step = (max - min) / (layer.Count - 1);
        return [.. Enumerable.Range(0, layer.Count).Select(i => min + i * step)];
    }

    /// <summary>Границы ряда по осям крайних стержней для генерации и подбора.</summary>
    internal static (double Min, double Max, double Inset) GetPhysicalRowBounds(
        ParametricRcSectionDefinition definition, double y)
    {
        var outer = OuterPoints(definition);
        var hits = new List<double>();
        for (int i = 0; i < outer.Count; i++)
        {
            var p = outer[i];
            var q = outer[(i + 1) % outer.Count];
            if (!((p.Y <= y && q.Y > y) || (q.Y <= y && p.Y > y))) continue;
            hits.Add(p.X + (y - p.Y) / (q.Y - p.Y) * (q.X - p.X));
        }
        double left = hits.Count >= 2 ? hits.Min() : outer.Min(p => p.X);
        double right = hits.Count >= 2 ? hits.Max() : outer.Max(p => p.X);

        double inset = Math.Max(0, Math.Min(y - outer.Min(p => p.Y), outer.Max(p => p.Y) - y));
        return (left + inset, right - inset, inset);
    }

    static void AddExtraBars(CrossSection section, MaterialArea concrete, ParametricRcSectionDefinition definition)
    {
        if (definition.ExtraBars.Count == 0) return;
        var area = new MaterialArea
        {
            Tag = "Арматура по данным схемы", Category = AreaCategory.RebarGroup,
            MaterialId = definition.LongitudinalMaterialId, HostArea = concrete, HostAreaId = concrete.Id,
            RebarRepresentation = RebarRepresentation.PhysicalBars,
        };
        foreach (var b in definition.ExtraBars)
            area.Fibers.Add(Bar(b.X, b.Y, b.AreaM2, b.DiameterM));
        section.Areas.Add(area);
    }

    /// <summary>Точка внутри многоугольника и отстоит от его сторон не меньше чем на <paramref name="margin"/>.</summary>
    internal static bool InsideWithMargin(IReadOnlyList<(double X, double Y)> polygon, double x, double y, double margin)
    {
        const double tol = 1e-9;
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (xi, yi) = polygon[i];
            var (xj, yj) = polygon[j];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
            double dx = xj - xi, dy = yj - yi, len2 = dx * dx + dy * dy;
            double t = len2 > 0 ? Math.Clamp(((x - xi) * dx + (y - yi) * dy) / len2, 0, 1) : 0;
            double ex = xi + t * dx - x, ey = yi + t * dy - y;
            if (Math.Sqrt(ex * ex + ey * ey) < margin - tol) return false;
        }
        return inside;
    }

    static void AddPolarRebar(CrossSection section, MaterialArea concrete,
        ParametricPolarRebar bars, int materialId)
    {
        var area = new MaterialArea
        {
            Tag = "Продольная арматура", Category = AreaCategory.RebarGroup,
            MaterialId = materialId, HostArea = concrete, HostAreaId = concrete.Id
        };
        double a = Math.PI * bars.DiameterM * bars.DiameterM / 4.0;
        for (int i = 0; i < bars.Count; i++)
        {
            double angle = 2 * Math.PI * i / bars.Count;
            area.Fibers.Add(Bar(bars.RadiusM * Math.Cos(angle), bars.RadiusM * Math.Sin(angle), a, bars.DiameterM));
        }
        section.Areas.Add(area);
    }

    /// <summary>
    /// Возвращает геометрические зоны поперечной арматуры без проверки материалов
    /// и пригодности сечения для сохранения или расчёта.
    /// </summary>
    public static IReadOnlyDictionary<ParametricStirrupZone, ParametricRcZone> GetStirrupZones(
        ParametricRcSectionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return BuildZones(definition);
    }

    static Dictionary<ParametricStirrupZone, ParametricRcZone> BuildZones(
        ParametricRcSectionDefinition definition)
    {
        var outer = OuterPoints(definition);
        double minX = outer.Min(p => p.X), maxX = outer.Max(p => p.X);
        double minY = outer.Min(p => p.Y), maxY = outer.Max(p => p.Y);
        double webHalf = definition.WebThicknessM / 2.0;
        var zones = new Dictionary<ParametricStirrupZone, ParametricRcZone>();

        void Add(ParametricStirrupZone kind, double x0, double x1,
            double y0, double y1)
        {
            var polygon = new List<(double X, double Y)>
            {
                (x0, y0), (x1, y0), (x1, y1), (x0, y1), (x0, y0)
            };
            zones[kind] = new(kind, polygon, x0, x1, y0, y1);
        }

        switch (definition.Shape)
        {
            case ParametricRcShape.Rectangle:
                Add(ParametricStirrupZone.Body, minX, maxX, minY, maxY);
                break;
            case ParametricRcShape.Tee when definition.FlangeBelow:
                Add(ParametricStirrupZone.Flange, minX, maxX, minY, minY + definition.FlangeThicknessM);
                Add(ParametricStirrupZone.Web, -webHalf, webHalf, minY + definition.FlangeThicknessM, maxY);
                break;
            case ParametricRcShape.Tee:
                Add(ParametricStirrupZone.Flange, minX, maxX,
                    maxY - definition.FlangeThicknessM, maxY);
                Add(ParametricStirrupZone.Web, -webHalf, webHalf,
                    minY, maxY - definition.FlangeThicknessM);
                break;
            case ParametricRcShape.IBeam:
                Add(ParametricStirrupZone.BottomFlange, minX, maxX,
                    minY, minY + definition.FlangeThicknessM);
                Add(ParametricStirrupZone.Web, -webHalf, webHalf,
                    minY + definition.FlangeThicknessM,
                    maxY - definition.FlangeThicknessM);
                Add(ParametricStirrupZone.TopFlange, minX, maxX,
                    maxY - definition.FlangeThicknessM, maxY);
                break;
        }
        return zones;
    }

    static void AddStirrupCuts(CrossSection section, ParametricRcSectionDefinition definition)
    {
        var zones = BuildZones(definition);
        foreach (var set in definition.StirrupCuts.Where(x => x.Count > 0))
        {
            if (!zones.TryGetValue(set.Zone, out var zone) || !zone.IsUsable) continue;
            double minX = zone.MinX + set.CoverM, maxX = zone.MaxX - set.CoverM;
            double minY = zone.MinY + set.CoverM, maxY = zone.MaxY - set.CoverM;
            if (maxX <= minX || maxY <= minY) continue;
            var area = section.Areas.FirstOrDefault(a => a.Category == AreaCategory.Stirrups && a.MaterialId == set.MaterialId);
            if (area is null)
            {
                area = new MaterialArea { Tag = "Поперечная арматура", Category = AreaCategory.Stirrups, MaterialId = set.MaterialId };
                section.Areas.Add(area);
            }
            var group = new StirrupGroup { MaterialId = set.MaterialId, SpacingM = set.SpacingM };
            for (int i = 0; i < set.Count; i++)
            {
                double ratio = (i + 1.0) / (set.Count + 1.0);
                double x0, y0, x1, y1;
                if (set.Direction == ParametricStirrupDirection.Vertical)
                {
                    x0 = x1 = minX + ratio * (maxX - minX); y0 = minY; y1 = maxY;
                }
                else { x0 = minX; x1 = maxX; y0 = y1 = minY + ratio * (maxY - minY); }
                group.Elements.Add(new StirrupElement
                {
                    CenterlineContour = Contour.Polyline([x0, x1], [y0, y1], "срез"),
                    BarDiameterM = set.DiameterM,
                    BarAreaM2 = Math.PI * set.DiameterM * set.DiameterM / 4.0,
                    Source = new StirrupElementSource
                    {
                        Kind = StirrupElementKind.Cut,
                        Direction = set.Direction == ParametricStirrupDirection.Vertical ? StirrupCutDirection.Vertical : StirrupCutDirection.Horizontal,
                        Position = set.Direction == ParametricStirrupDirection.Vertical ? x0 : y0,
                        OffsetM = set.CoverM
                    }
                });
            }
            area.Stirrups.Add(group);
        }
    }

    static Fiber Bar(double x, double y, double area, double diameter) => new(x, y)
    {
        TypeFiber = FiberType.point, Area = area, Diameter = diameter
    };
}
