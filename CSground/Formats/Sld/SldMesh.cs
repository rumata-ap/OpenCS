using System.Text.Json;
using CSground.Domain;
using CSground.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.Operation.OverlayNG;

namespace CSground.Formats.Sld;

/// <summary>Исходный элемент нагрузки SLD. Номер записи уникален в файле, Id ЛИРА может повторяться.</summary>
public sealed record SldElement(int Number, int SourceId, Point2d[] Nodes, double X, double Y,
    double Area, double Q, double N, float Pressure, bool HasCenter, bool Closed, float BaseX, float BaseY, ContourPoint? LocalCenter);

/// <summary>Сетка плиты в параметрах фундамента. Внутренние кольца ограничивают отверстия.</summary>
public sealed record SldMesh(SldElement[] Elements, Point2d[][] Holes)
{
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
            var cells = level.Select(x => Parse(x.load, x.index + 1)).ToArray();
            // Сетка точности 0,1 мм устраняет шум координат single при переходе из локальных осей.
            var union = UnaryUnionNG.Union(cells.Select(x => x.Shape), new PrecisionModel(10000));
            var index = new STRtree<(IPreparedGeometry Shape, List<SldElement> Cells)>();
            var groups = new List<(Polygon Shape, List<SldElement> Cells)>();
            for (int i = 0; i < union.NumGeometries; i++)
            {
                var polygon = (Polygon)union.GetGeometryN(i);
                var members = new List<SldElement>();
                groups.Add((polygon, members));
                index.Insert(polygon.EnvelopeInternal, (PreparedGeometryFactory.Prepare(polygon), members));
            }
            foreach (var cell in cells)
            {
                // У вогнутого КЭ центр тяжести может лежать за пределами контура.
                var point = cell.Shape.InteriorPoint;
                var group = index.Query(point.EnvelopeInternal).Single(g => g.Shape.Covers(point));
                group.Cells.Add(cell.Element);
            }
            foreach (var (polygon, members) in groups.Where(g => g.Cells.Count > 0).OrderBy(g => g.Cells[0].Number))
                AddRaft(site, level.Key, polygon, members);
        }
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
        bool center = false;
        if (points.Count >= 4 && (points.Count >= 5 || points[1] != points[^1]))
        {
            var candidate = Shape(1);
            center = candidate.Area > 0 && candidate.Centroid.Coordinate.Distance(new Coordinate(points[0].X, points[0].Y)) < 0.00001;
        }
        var shape = Shape(center ? 1 : 0);
        var nodes = Ring(shape.ExteriorRing);
        if (!shape.IsValid)
        {
            // Самокасание кольца может кодировать отверстие. Не теряем исходный обход для экспорта.
            if (NetTopologySuite.Geometries.Utilities.GeometryFixer.Fix(shape) is not Polygon fixedShape
                || fixedShape.IsEmpty || Math.Abs(fixedShape.Area - shape.Area) > 1e-6)
                throw new InvalidDataException($"SLD #{number}");
            shape = fixedShape;
        }
        var c = shape.Centroid;
        var q = GroundUnits.TfPerM2ToKpa(load.Pressure);
        return (shape, new SldElement(number, load.Id, nodes, c.X, c.Y,
            shape.Area, q, q * shape.Area, load.Pressure, center, points[center ? 1 : 0] == points[^1],
            load.BaseX, load.BaseY, center ? load.Points[0] : null));
    }

    static Point2d[] Ring(LineString ring) =>
        ring.Coordinates.SkipLast(1).Select(c => new Point2d(c.X, c.Y)).ToArray();

    static void AddRaft(SldMappedSite site, float z, Polygon polygon, List<SldElement> cells)
    {
        int id = site.Foundations.Count + 1;
        var mesh = new SldMesh(cells.ToArray(), polygon.Holes.Select(Ring).ToArray());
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
            site.Loads.Add(new GroundFoundationLoad
            {
                FoundationId = id, Num = 1, Name = $"SLD-{id}", InFoot = true,
                Q = Math.Round(n / cells.Sum(e => e.Area), 4), N = Math.Round(n, 4)
            });
        }
    }

    internal IEnumerable<SoilLoad> Export(GroundFoundation foundation)
    {
        foreach (var e in Elements)
        {
            float x = e.BaseX, y = e.BaseY;
            var pts = e.Nodes.Select(p => new ContourPoint((float)(p.X - x), (float)(p.Y - y))).ToList();
            if (e.Closed) pts.Add(pts[0]);
            if (e.LocalCenter is { } center) pts.Insert(0, center);
            yield return new SoilLoad
            {
                Id = e.SourceId, Pressure = e.Pressure, ZBase = (float)(foundation.Fl ?? 0),
                BaseX = x, BaseY = y, Points = pts
            };
        }
    }
}
