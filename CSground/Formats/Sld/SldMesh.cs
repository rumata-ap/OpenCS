using System.Text.Json;
using System.Text.Json.Serialization;
using CSground.Domain;
using CSground.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;

using NtsGeometry = NetTopologySuite.Geometries.Geometry;

namespace CSground.Formats.Sld;

/// <summary>Роль исходной записи нагрузки SLD после классификации при импорте.</summary>
public enum SldRecordRole
{
    /// <summary>Расчётный элемент контактного давления.</summary>
    Calculation = 0,

    /// <summary>Дублирующая укрупнённая зона (U3=1 или перекрывающая область Flt3Bits=0), сохраняемая только для экспорта.</summary>
    Aggregate = 1,

    /// <summary>Вырез укрупнённой зоны (U3=2), сохраняемый только для экспорта.</summary>
    AggregateCutout = 2
}

/// <summary>Исходный элемент нагрузки SLD. Номер записи уникален в файле, Id ЛИРА может повторяться.</summary>
public sealed record SldElement(
    int Number,
    int SourceId,
    Point2d[] Nodes,
    double X,
    double Y,
    double Area,
    double Q,
    double N,
    float Pressure,
    bool HasCenter,
    bool Closed,
    float BaseX,
    float BaseY,
    ContourPoint? LocalCenter,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] SldRecordRole Role = SldRecordRole.Calculation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint U3 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint U4 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint Flt3Bits = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] short ShortVal = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint U1 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint U2 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] uint U5 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Flt0 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Flt1 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Flt2 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] uint[]? FDwords = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int[]? SubItems = null);

/// <summary>
/// Сетка плиты в параметрах фундамента. <see cref="Elements"/> содержит только расчётные элементы,
/// <see cref="AuxiliaryRecords"/> — отфильтрованные дублирующие укрупнённые записи и вырезы для обратного экспорта.
/// </summary>
public sealed record SldMesh(
    SldElement[] Elements,
    Point2d[][] Holes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SldElement[]? AuxiliaryRecords = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Warnings = null)
{
    static readonly PrecisionModel GridPrecision = new(10000);
    const double FullCoverageRatio = 0.99;
    const double NoCoverageRatio = 0.01;
    const double ForceMismatchRatio = 0.02;

    public static bool IsImported(GroundFoundation foundation) =>
        foundation.ParamsJson?.Contains("\"sldMesh\"", StringComparison.Ordinal) == true;

    public static SldMesh? Read(GroundFoundation foundation)
    {
        if (!IsImported(foundation)) return null;
        using var doc = JsonDocument.Parse(foundation.ParamsJson);
        return doc.RootElement.TryGetProperty("sldMesh", out var value) ? value.Deserialize<SldMesh>() : null;
    }

    internal static void Import(IReadOnlyList<SoilLoad> source, SldMappedSite site)
    {
        // Совпадающие проекции на разных отметках подошвы принадлежат разным плитам.
        foreach (var level in source.Select((load, index) => (load, index)).GroupBy(x => x.load.ZBase))
        {
            var z = level.Key;
            var parsed = level.Select(x => Parse(x.load, x.index + 1)).ToArray();
            var primary = parsed.Where(x => x.Element.U3 == 0).ToList();
            var aggregates = parsed.Where(x => x.Element.U3 == 1).ToList();
            var cutouts = parsed.Where(x => x.Element.U3 > 1).ToList();

            var calcCells = new List<(Polygon Shape, SldElement Element)>(primary);
            var auxiliary = new List<(Polygon Shape, SldElement Element)>();
            var levelWarnings = new List<ValidationIssue>();

            if (primary.Count == 0)
            {
                calcCells.AddRange(aggregates);
                if (cutouts.Count > 0)
                {
                    foreach (var cut in cutouts)
                        auxiliary.Add((cut.Shape, cut.Element with { Role = SldRecordRole.AggregateCutout }));
                    levelWarnings.Add(new ValidationIssue(
                        ValidationSeverity.Warning,
                        "SLD_ONLY_AGGREGATES",
                        "GroundSldWarnOnlyAggregates",
                        null,
                        z,
                        aggregates.Count,
                        cutouts.Count));
                }
            }
            else
            {
                if (aggregates.Count > 0 || cutouts.Count > 0)
                {
                    var primaryUnion = SafeUnion(primary.Select(x => x.Shape));
                    var preparedPrimary = PreparedGeometryFactory.Prepare(primaryUnion);

                    foreach (var agg in aggregates)
                    {
                        var ratio = CoverageRatio(agg.Shape, primaryUnion, preparedPrimary);
                        if (ratio >= FullCoverageRatio)
                        {
                            auxiliary.Add((agg.Shape, agg.Element with { Role = SldRecordRole.Aggregate }));
                        }
                        else if (ratio <= NoCoverageRatio)
                        {
                            calcCells.Add(agg);
                            levelWarnings.Add(new ValidationIssue(
                                ValidationSeverity.Warning,
                                "SLD_UNCOVERED_AGGREGATE",
                                "GroundSldWarnUncoveredAggregate",
                                null,
                                agg.Element.Number,
                                z));
                        }
                        else
                        {
                            auxiliary.Add((agg.Shape, agg.Element with { Role = SldRecordRole.Aggregate }));
                            var uncoveredArea = Math.Max(0.0, agg.Element.Area * (1.0 - ratio));
                            levelWarnings.Add(new ValidationIssue(
                                ValidationSeverity.Warning,
                                "SLD_PARTIAL_OVERLAP",
                                "GroundSldWarnPartialOverlap",
                                null,
                                agg.Element.Number,
                                z,
                                ratio * 100.0,
                                uncoveredArea));
                        }
                    }

                    foreach (var cut in cutouts)
                        auxiliary.Add((cut.Shape, cut.Element with { Role = SldRecordRole.AggregateCutout }));

                    // Проверка согласованности равнодействующей по группам U4 (только где нет вырезов U3 > 1).
                    var cutoutGroups = cutouts.Select(c => c.Element.U4).ToHashSet();
                    var primaryByGroup = primary.GroupBy(p => p.Element.U4).ToDictionary(g => g.Key, g => g.Sum(x => x.Element.N));
                    var auxAggByGroup = auxiliary
                        .Where(a => a.Element.Role == SldRecordRole.Aggregate && a.Element.U3 == 1)
                        .GroupBy(a => a.Element.U4);
                    foreach (var group in auxAggByGroup)
                    {
                        if (cutoutGroups.Contains(group.Key)) continue;
                        var items = group.ToList();
                        if (items.Count != 1) continue;
                        if (!primaryByGroup.TryGetValue(group.Key, out var nFe)) continue;
                        var nAgg = items[0].Element.N;
                        var denom = Math.Max(Math.Abs(nAgg), Math.Abs(nFe));
                        if (denom > 1e-3 && Math.Abs(nAgg - nFe) / denom > ForceMismatchRatio)
                        {
                            levelWarnings.Add(new ValidationIssue(
                                ValidationSeverity.Warning,
                                "SLD_FORCE_MISMATCH",
                                "GroundSldWarnAggregateForceMismatch",
                                null,
                                group.Key,
                                z,
                                nAgg,
                                nFe));
                        }
                    }
                }
            }

            if (calcCells.Count == 0)
                continue;

            var calcUnion = SafeUnion(calcCells.Select(x => x.Shape));
            var sumCalcArea = calcCells.Sum(x => x.Element.Area);
            var unionArea = calcUnion.Area;
            var overlapArea = sumCalcArea - unionArea;

            if (overlapArea > Math.Max(1e-3, 1e-3 * unionArea))
            {
                // Подслучай A: старый SLD без U3, где смешаны обобщённые области (Flt3Bits=0) и КЭ (Flt3Bits=1).
                var feCells = calcCells.Where(x => x.Element.U3 == 0 && x.Element.Flt3Bits != 0).ToList();
                var coarseCells = calcCells.Where(x => x.Element.U3 == 0 && x.Element.Flt3Bits == 0).ToList();
                if (feCells.Count > 0 && coarseCells.Count > 0)
                {
                    var feUnion = SafeUnion(feCells.Select(x => x.Shape));
                    var preparedFe = PreparedGeometryFactory.Prepare(feUnion);
                    var dedupCount = 0;
                    var remaining = new List<(Polygon Shape, SldElement Element)>(calcCells.Count);
                    foreach (var cell in calcCells)
                    {
                        if (cell.Element.U3 == 0 && cell.Element.Flt3Bits == 0
                            && CoverageRatio(cell.Shape, feUnion, preparedFe) >= FullCoverageRatio)
                        {
                            auxiliary.Add((cell.Shape, cell.Element with { Role = SldRecordRole.Aggregate }));
                            dedupCount++;
                        }
                        else
                        {
                            remaining.Add(cell);
                        }
                    }

                    if (dedupCount > 0)
                    {
                        calcCells = remaining;
                        calcUnion = SafeUnion(calcCells.Select(x => x.Shape));
                        sumCalcArea = calcCells.Sum(x => x.Element.Area);
                        unionArea = calcUnion.Area;
                        overlapArea = sumCalcArea - unionArea;
                        levelWarnings.Add(new ValidationIssue(
                            ValidationSeverity.Warning,
                            "SLD_OVERLAP_DEDUP",
                            "GroundSldWarnOverlapDedup",
                            null,
                            z,
                            dedupCount));
                    }
                }

                // Подслучай B: перекрытие независимых нагрузок сохраняется — ничего не удаляем и не делим на два.
                if (overlapArea > Math.Max(1e-3, 1e-3 * unionArea))
                {
                    levelWarnings.Add(new ValidationIssue(
                        ValidationSeverity.Warning,
                        "SLD_OVERLAPPING_LOADS",
                        "GroundSldWarnOverlappingLoads",
                        null,
                        z,
                        overlapArea));
                }
            }

            site.ImportWarnings.AddRange(levelWarnings);

            var index = new STRtree<(Polygon Raw, IPreparedGeometry Shape, List<SldElement> Cells, List<SldElement> Aux)>();
            var groups = new List<(Polygon Shape, List<SldElement> Cells, List<SldElement> Aux)>();
            for (int i = 0; i < calcUnion.NumGeometries; i++)
            {
                if (calcUnion.GetGeometryN(i) is not Polygon polygon || polygon.IsEmpty) continue;
                var members = new List<SldElement>();
                var auxMembers = new List<SldElement>();
                groups.Add((polygon, members, auxMembers));
                index.Insert(polygon.EnvelopeInternal, (polygon, PreparedGeometryFactory.Prepare(polygon), members, auxMembers));
            }

            foreach (var cell in calcCells)
            {
                // У вогнутого КЭ центр тяжести может лежать за пределами контура.
                var point = cell.Shape.InteriorPoint;
                var hits = index.Query(point.EnvelopeInternal).Where(g => g.Shape.Covers(point)).ToList();
                if (hits.Count == 1)
                {
                    hits[0].Cells.Add(cell.Element);
                    continue;
                }

                var best = FindBestGroupByArea(index.Query(cell.Shape.EnvelopeInternal), cell.Shape);
                if (best.Cells is not null)
                    best.Cells.Add(cell.Element);
                else if (groups.Count > 0)
                    groups[0].Cells.Add(cell.Element);
            }

            foreach (var aux in auxiliary)
            {
                var candidates = index.Query(aux.Shape.EnvelopeInternal);
                var best = FindBestGroupByArea(candidates, aux.Shape);
                if (best.Aux is not null)
                {
                    best.Aux.Add(aux.Element);
                    continue;
                }

                // Вырез может лежать строго внутри отверстия плиты — выбираем ближайшую плиту.
                var nearest = groups
                    .OrderBy(g => g.Shape.Distance(aux.Shape))
                    .FirstOrDefault();
                nearest.Aux?.Add(aux.Element);
            }

            var nonEmptyGroups = groups.Where(g => g.Cells.Count > 0).OrderBy(g => g.Cells[0].Number).ToList();
            var warningCodes = levelWarnings.Count > 0 ? levelWarnings.Select(w => w.Code).Distinct().ToArray() : null;
            foreach (var (polygon, members, auxMembers) in nonEmptyGroups)
                AddRaft(site, z, polygon, members, auxMembers, warningCodes);
        }
    }

    static NtsGeometry SafeUnion(IEnumerable<NtsGeometry> geometries)
    {
        var list = geometries.ToList();
        if (list.Count == 0) return GeometryFactory.Default.CreateEmpty(Dimension.Surface);
        if (list.Count == 1) return list[0];
        return UnaryUnionNG.Union(list, GridPrecision);
    }

    static double IntersectionArea(NtsGeometry a, NtsGeometry b)
    {
        try
        {
            return OverlayNGRobust.Overlay(a, b, SpatialFunction.Intersection).Area;
        }
        catch (TopologyException)
        {
            return OverlayNG.Overlay(a, b, SpatialFunction.Intersection, GridPrecision).Area;
        }
    }

    static double CoverageRatio(Polygon target, NtsGeometry container, IPreparedGeometry preparedContainer)
    {
        if (target.Area <= 1e-12) return 1.0;
        if (preparedContainer.Covers(target)) return 1.0;
        if (!preparedContainer.Intersects(target)) return 0.0;
        return Math.Clamp(IntersectionArea(target, container) / target.Area, 0.0, 1.0);
    }

    static (Polygon? Shape, List<SldElement>? Cells, List<SldElement>? Aux) FindBestGroupByArea(
        IList<(Polygon Raw, IPreparedGeometry Shape, List<SldElement> Cells, List<SldElement> Aux)> candidates,
        Polygon shape)
    {
        double bestArea = 0.0;
        (Polygon? Shape, List<SldElement>? Cells, List<SldElement>? Aux) best = default;
        foreach (var g in candidates)
        {
            if (!g.Shape.Intersects(shape)) continue;
            var area = IntersectionArea(g.Raw, shape);
            if (area > bestArea)
            {
                bestArea = area;
                best = (g.Raw, g.Cells, g.Aux);
            }
        }
        return best;
    }

    static (Polygon Shape, SldElement Element) Parse(SoilLoad load, int number)
    {
        var points = load.Points.Select(p => new Point2d((double)load.BaseX + p.X, (double)load.BaseY + p.Y)).ToList();
        if (points.Count < 3 && load.Width > 0 && load.Length > 0)
            points = SldSiteMapper.BuildRectangleContour(load.BaseX, load.BaseY, load.Width, load.Length, 0).Select(p => new Point2d(p.X, p.Y)).ToList();

        // ЛИРА может предварять вершины центром тяжести. Старые файлы OpenCS содержат только вершины.
        Polygon Shape(int start)
        {
            var ring = points.Skip(start).Select(p => new Coordinate(p.X, p.Y)).ToList();
            if (ring.Count < 3) throw new InvalidDataException($"SLD #{number}");
            if (!ring[0].Equals2D(ring[^1])) ring.Add(ring[0]);
            return new Polygon(new LinearRing(ring.ToArray()));
        }

        Polygon? FixIfNeeded(Polygon raw)
        {
            if (raw.IsValid) return raw;
            if (GeometryFixer.Fix(raw) is Polygon fixedShape && !fixedShape.IsEmpty && Math.Abs(fixedShape.Area - raw.Area) <= 1e-6)
                return fixedShape;
            return null;
        }

        var flt3Bits = load.Flt3Bits;
        bool center = false;
        if (points.Count >= 4 && points[1] == points[^1] && points[0] != points[^1])
        {
            var candidate = FixIfNeeded(Shape(1));
            center = candidate is { Area: > 0 };
        }
        else if (points.Count >= 4 && points[1] != points[^1])
        {
            var candidate = FixIfNeeded(Shape(1));
            if (candidate is { Area: > 0 })
            {
                var p0 = new Point(points[0].X, points[0].Y);
                var dist = candidate.Centroid.Coordinate.Distance(p0.Coordinate);
                var diam = Math.Sqrt(
                    candidate.EnvelopeInternal.Width * candidate.EnvelopeInternal.Width
                    + candidate.EnvelopeInternal.Height * candidate.EnvelopeInternal.Height);
                center = dist < 1e-4
                    || ((load.U1 != 0 || flt3Bits != 0) && candidate.Covers(p0))
                    || (diam > 0 && dist < 0.02 * diam && candidate.Covers(p0));
            }
        }

        var shape = Shape(center ? 1 : 0);
        var nodes = Ring(shape.ExteriorRing);
        if (!shape.IsValid)
        {
            // Самокасание кольца может кодировать отверстие. Не теряем исходный обход для экспорта.
            if (GeometryFixer.Fix(shape) is not Polygon fixedShape
                || fixedShape.IsEmpty || Math.Abs(fixedShape.Area - shape.Area) > 1e-6)
                throw new InvalidDataException($"SLD #{number}");
            shape = fixedShape;
        }

        uint[]? fDwords = load.FDwords is { Length: 3 } && (load.FDwords[0] != 0 || load.FDwords[1] != 0 || load.FDwords[2] != 0)
            ? (uint[])load.FDwords.Clone()
            : null;
        int[]? subItems = load.SubItems is { Count: > 0 } ? load.SubItems.ToArray() : null;

        var c = shape.Centroid;
        var q = GroundUnits.TfPerM2ToKpa(load.Pressure);
        return (shape, new SldElement(
            Number: number,
            SourceId: load.Id,
            Nodes: nodes,
            X: c.X,
            Y: c.Y,
            Area: shape.Area,
            Q: q,
            N: q * shape.Area,
            Pressure: load.Pressure,
            HasCenter: center,
            Closed: points[center ? 1 : 0] == points[^1],
            BaseX: load.BaseX,
            BaseY: load.BaseY,
            LocalCenter: center ? load.Points[0] : null,
            Role: SldRecordRole.Calculation,
            U3: load.U3,
            U4: load.U4,
            Flt3Bits: flt3Bits,
            ShortVal: load.ShortVal,
            U1: load.U1,
            U2: load.U2,
            U5: load.U5,
            Flt0: load.Flt0,
            Flt1: load.Flt1,
            Flt2: load.Flt2,
            FDwords: fDwords,
            SubItems: subItems));
    }

    static Point2d[] Ring(LineString ring) =>
        ring.Coordinates.SkipLast(1).Select(c => new Point2d(c.X, c.Y)).ToArray();

    static void AddRaft(
        SldMappedSite site,
        float z,
        Polygon polygon,
        List<SldElement> cells,
        List<SldElement> aux,
        string[]? warningCodes)
    {
        int id = site.Foundations.Count + 1;
        var mesh = new SldMesh(
            cells.ToArray(),
            polygon.Holes.Select(Ring).ToArray(),
            aux.Count > 0 ? aux.ToArray() : null,
            warningCodes);
        var c = polygon.Centroid;
        site.Foundations.Add(new GroundFoundation
        {
            Id = id, Num = id, Name = $"ПФ-{id}", Kind = GroundFoundationKind.Raft,
            X = c.X, Y = c.Y, Fl = Math.Round(z, 4),
            B = polygon.EnvelopeInternal.Width, L = polygon.EnvelopeInternal.Height,
            ContourJson = JsonSerializer.Serialize(Ring(polygon.ExteriorRing).Select(p => new[] { p.X, p.Y })),
            ParamsJson = JsonSerializer.Serialize(new { sldMesh = mesh })
        });
        if (cells.Any(e => e.Pressure != 0))
        {
            var n = cells.Sum(e => e.N);
            var footprintArea = polygon.Area;
            site.Loads.Add(new GroundFoundationLoad
            {
                FoundationId = id, Num = 1, Name = $"SLD-{id}", InFoot = true, IsGoverning = true,
                Q = Math.Round(footprintArea > 1e-9 ? n / footprintArea : 0.0, 4), N = Math.Round(n, 4)
            });
        }
    }

    internal IEnumerable<(int Number, SoilLoad Load)> ExportWithNumbers(GroundFoundation foundation)
    {
        var all = AuxiliaryRecords is { Length: > 0 }
            ? Elements.Concat(AuxiliaryRecords)
            : Elements;
        foreach (var e in all)
            yield return (e.Number, ToSoilLoad(e, foundation));
    }

    internal IEnumerable<SoilLoad> Export(GroundFoundation foundation) =>
        ExportWithNumbers(foundation).OrderBy(x => x.Number).Select(x => x.Load);

    static SoilLoad ToSoilLoad(SldElement e, GroundFoundation foundation)
    {
        float x = e.BaseX, y = e.BaseY;
        var pts = e.Nodes.Select(p => new ContourPoint((float)(p.X - x), (float)(p.Y - y))).ToList();
        if (e.Closed) pts.Add(pts[0]);
        if (e.LocalCenter is { } center) pts.Insert(0, center);
        var load = new SoilLoad
        {
            Id = e.SourceId,
            Pressure = e.Pressure,
            ZBase = (float)(foundation.Fl ?? 0),
            BaseX = x,
            BaseY = y,
            Flt0 = e.Flt0,
            Flt1 = e.Flt1,
            Flt2 = e.Flt2,
            ShortVal = e.ShortVal,
            U1 = e.U1,
            U2 = e.U2,
            U3 = e.U3,
            U4 = e.U4,
            U5 = e.U5,
            FDwords = e.FDwords is { Length: 3 } ? (uint[])e.FDwords.Clone() : new uint[3],
            Points = pts,
            SubItems = e.SubItems?.ToList() ?? []
        };
        load.Flt3Bits = e.Flt3Bits;
        return load;
    }
}
