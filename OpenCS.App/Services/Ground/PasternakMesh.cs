using CSground.Calculations.Sp22;
using CSground.Geometry;
using CSground.Loads;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.Triangulate;

namespace OpenCS.Services.Ground;

/// <summary>Согласованная сетка плиты и окружающего грунта. Отверстия в плите заполнены грунтом.</summary>
internal static class PasternakMesh
{
    internal static Polygon PolygonOf(Point2d[] outer, Point2d[][] holes)
    {
        static LinearRing Ring(Point2d[] p)
        {
            var coords = p.Select(t => new Coordinate(t.X, t.Y)).ToList();
            if (!coords[0].Equals2D(coords[^1])) coords.Add(coords[0].Copy());
            return new LinearRing(coords.ToArray());
        }
        var shape = new Polygon(Ring(outer), holes.Select(Ring).ToArray());
        if (!shape.IsValid || shape.Area <= 0) throw new GroundInputException("GroundCalcGeometry");
        return shape;
    }

    // Вне фундамента шаг растёт, чтобы не распространять мелкую сетку на всю внешнюю область.
    static double[] Axis(double min, double max, double step, double pad, double scale)
    {
        var n = Math.Ceiling((max - min) / step);
        if (n > 1500) throw new GroundInputException("GroundCalcSize");
        var values = Enumerable.Range(0, (int)n + 1).Select(i => min + (max - min) * i / n).ToList();
        double distance = 0;
        while (distance < pad)
        {
            distance = Math.Min(pad, distance + step);
            if (pad - distance < step * .3) distance = pad;
            values.Add(min - distance); values.Add(max + distance);
            step = Math.Min(step * 1.22, Math.Max(step, scale * .55));
            if (values.Count > 2000) throw new GroundInputException("GroundCalcSize");
        }
        return values.ToArray();
    }

    internal static (double[][] Nodes, List<(int A, int B, int C, bool Plate)> Cells) Build(
        Polygon plate, Envelope bounds, double step, double pad, double scale)
    {
        var gf = plate.Factory;
        var xs = Axis(bounds.MinX, bounds.MaxX, step, pad, scale);
        var ys = Axis(bounds.MinY, bounds.MaxY, step, pad, scale);
        if ((long)xs.Length * ys.Length > 120000) throw new GroundInputException("GroundCalcSize");
        var sites = new List<Coordinate>();
        var boundary = plate.Boundary;
        var lines = new List<LineString>();
        for (int r = 0; r < boundary.NumGeometries; r++)
        {
            var coords = boundary.GetGeometryN(r).Coordinates;
            var dense = new List<Coordinate>();
            for (int j = 1; j < coords.Length; j++)
            {
                var a = coords[j - 1]; var b = coords[j];
                int n = (int)Math.Ceiling(a.Distance(b) / step);
                for (int k = 0; k < n; k++) dense.Add(new(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n));
            }
            dense.Add(dense[0].Copy());
            lines.Add(gf.CreateLineString(dense.ToArray()));
        }
        var buffer = NetTopologySuite.Geometries.Prepared.PreparedGeometryFactory.Prepare(boundary.Buffer(.22 * step));
        foreach (double x in xs)
            foreach (double y in ys)
            {
                var c = new Coordinate(x, y);
                if (!buffer.Covers(gf.CreatePoint(c))) sites.Add(c);
            }
        var builder = new ConformingDelaunayTriangulationBuilder
        {
            Constraints = gf.CreateMultiLineString(lines.ToArray()),
            Tolerance = step * 1e-8
        };
        builder.SetSites(gf.CreateMultiPointFromCoords(sites.ToArray()));
        var triangles = builder.GetTriangles(gf);
        var prepared = NetTopologySuite.Geometries.Prepared.PreparedGeometryFactory.Prepare(plate);
        var lookup = new Dictionary<(double, double), int>();
        var nodes = new List<double[]>();
        int Id(Coordinate c)
        {
            if (lookup.TryGetValue((c.X, c.Y), out int id)) return id;
            lookup[(c.X, c.Y)] = id = nodes.Count;
            nodes.Add([c.X, c.Y, 0]);
            return id;
        }
        var cells = new List<(int, int, int, bool)>();
        double covered = 0;
        for (int i = 0; i < triangles.NumGeometries; i++)
        {
            var t = triangles.GetGeometryN(i);
            var p = t.Coordinates;
            bool inside = prepared.Covers(t.Centroid);
            if (inside) covered += t.Area;
            cells.Add((Id(p[0]), Id(p[1]), Id(p[2]), inside));
        }
        if (Math.Abs(covered - plate.Area) > 1e-6 * plate.Area) throw new GroundInputException("GroundCalcGeometry");
        return (nodes.ToArray(), cells);
    }

    /// <summary>Триангуляция строго внутри контура плиты без законтурной области (для алгоритма Шварца / КРОСС при C₂ = 0).</summary>
    internal static (double[][] Nodes, List<(int A, int B, int C, bool Plate)> Cells) BuildPlateOnly(
        Polygon plate, double step)
    {
        var gf = plate.Factory;
        var env = plate.EnvelopeInternal;
        int nx = (int)Math.Ceiling(env.Width / step);
        int ny = (int)Math.Ceiling(env.Height / step);
        if (nx > 1500 || ny > 1500 || (long)(nx + 1) * (ny + 1) > 120000)
            throw new GroundInputException("GroundCalcSize");

        var boundary = plate.Boundary;
        var lines = new List<LineString>();
        for (int r = 0; r < boundary.NumGeometries; r++)
        {
            var coords = boundary.GetGeometryN(r).Coordinates;
            var dense = new List<Coordinate>();
            for (int j = 1; j < coords.Length; j++)
            {
                var a = coords[j - 1]; var b = coords[j];
                int n = Math.Max(1, (int)Math.Ceiling(a.Distance(b) / step));
                for (int k = 0; k < n; k++) dense.Add(new(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n));
            }
            dense.Add(dense[0].Copy());
            lines.Add(gf.CreateLineString(dense.ToArray()));
        }

        var preparedPlate = NetTopologySuite.Geometries.Prepared.PreparedGeometryFactory.Prepare(plate);
        var buffer = NetTopologySuite.Geometries.Prepared.PreparedGeometryFactory.Prepare(boundary.Buffer(.22 * step));
        var sites = new List<Coordinate>();
        for (int ix = 0; ix <= nx; ix++)
        {
            double x = env.MinX + env.Width * ix / Math.Max(1, nx);
            for (int iy = 0; iy <= ny; iy++)
            {
                double y = env.MinY + env.Height * iy / Math.Max(1, ny);
                var pt = gf.CreatePoint(new Coordinate(x, y));
                if (preparedPlate.Covers(pt) && !buffer.Covers(pt))
                    sites.Add(new Coordinate(x, y));
            }
        }

        var builder = new ConformingDelaunayTriangulationBuilder
        {
            Constraints = gf.CreateMultiLineString(lines.ToArray()),
            Tolerance = step * 1e-8
        };
        if (sites.Count > 0)
            builder.SetSites(gf.CreateMultiPointFromCoords(sites.ToArray()));
        var triangles = builder.GetTriangles(gf);
        var lookup = new Dictionary<(double, double), int>();
        var nodes = new List<double[]>();
        int Id(Coordinate c)
        {
            if (lookup.TryGetValue((c.X, c.Y), out int id)) return id;
            lookup[(c.X, c.Y)] = id = nodes.Count;
            nodes.Add([c.X, c.Y, 0]);
            return id;
        }

        var cells = new List<(int, int, int, bool)>();
        double covered = 0;
        for (int i = 0; i < triangles.NumGeometries; i++)
        {
            var t = triangles.GetGeometryN(i);
            if (!preparedPlate.Covers(t.Centroid)) continue;
            var p = t.Coordinates;
            covered += t.Area;
            cells.Add((Id(p[0]), Id(p[1]), Id(p[2]), true));
        }
        if (cells.Count == 0 || Math.Abs(covered - plate.Area) > 1e-6 * plate.Area)
            throw new GroundInputException("GroundCalcGeometry");
        return (nodes.ToArray(), cells);
    }

    /// <summary>Согласованные силы от линейных эпюр на пересечениях с КЭ. Интегрируются и сила, и первые моменты.</summary>
    internal static double[] Forces(double[][] nodes, IEnumerable<(int A, int B, int C, bool Plate)> cells,
        IReadOnlyList<ContactPressurePatch> patches)
    {
        var tree = new STRtree<(Polygon, ContactPressurePatch)>();
        foreach (var p in patches)
        {
            var polygon = PolygonOf(p.OuterRing, p.Holes);
            tree.Insert(polygon.EnvelopeInternal, (polygon, p));
        }
        var f = new double[nodes.Length];
        Coordinate Coord(int i) => new(nodes[i][0], nodes[i][1]);
        static Point2d[] Ring(LineString ring) => ring.Coordinates.Select(t => new Point2d(t.X, t.Y)).ToArray();
        foreach (var (a, b, c, _) in cells)
        {
            var tri = new Polygon(new LinearRing([Coord(a), Coord(b), Coord(c), Coord(a)]));
            foreach (var (polygon, patch) in tree.Query(tri.EnvelopeInternal))
            {
                var cut = polygon.Covers(tri) ? tri : polygon.Intersection(tri);
                for (int j = 0; j < cut.NumGeometries; j++)
                {
                    if (cut.GetGeometryN(j) is not Polygon part || part.Area <= 1e-14) continue;
                    var m = PolygonMoments.Compute(Ring(part.ExteriorRing),
                        Enumerable.Range(0, part.NumInteriorRings).Select(k => Ring(part.GetInteriorRingN(k))).ToArray());
                    double force = m.Area * patch.EvaluatePressureAt(m.CentroidX, m.CentroidY);
                    double sx = m.Iyy * patch.GradientX + m.Ixy * patch.GradientY;
                    double sy = m.Ixy * patch.GradientX + m.Ixx * patch.GradientY;
                    void Add(int i, int k, int l)
                    {
                        double dx = nodes[k][1] - nodes[l][1], dy = nodes[l][0] - nodes[k][0];
                        double det = dx * (nodes[i][0] - nodes[l][0]) + dy * (nodes[i][1] - nodes[l][1]);
                        f[i] += 1000 * (dx * ((m.CentroidX - nodes[l][0]) * force + sx)
                            + dy * ((m.CentroidY - nodes[l][1]) * force + sy)) / det;
                    }
                    Add(a, b, c); Add(b, c, a); Add(c, a, b);
                }
            }
        }
        double expected = patches.Sum(p => p.ForceN);
        if (Math.Abs(f.Sum() / 1000 - expected) > 1e-4 * Math.Max(1, Math.Abs(expected)))
            throw new GroundInputException("GroundCalcTransfer");
        return f;
    }
}
