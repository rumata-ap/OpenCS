using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Geometry;
using CSground.Loads;
using CSTriangulation.Ruppert;

namespace OpenCS.Services.Ground;

/// <summary>Согласованная сетка плиты и окружающего грунта. Отверстия в плите заполнены грунтом.</summary>
internal static class PasternakMesh
{
    internal static Polygon2d PolygonOf(Point2d[] outer, Point2d[][] holes)
    {
        if (outer.Length < 3) throw new GroundInputException("GroundCalcGeometry");
        var outVec = new Vec2d[outer.Length];
        for (int i = 0; i < outer.Length; i++) outVec[i] = new Vec2d(outer[i].X, outer[i].Y);
        var holeVecs = new Vec2d[holes.Length][];
        for (int h = 0; h < holes.Length; h++)
        {
            var src = holes[h];
            var dst = new Vec2d[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = new Vec2d(src[i].X, src[i].Y);
            holeVecs[h] = dst;
        }
        var shape = new Polygon2d(outVec, holeVecs, normalizeOrientation: true);
        if (!shape.IsValid() || shape.Area <= 0) throw new GroundInputException("GroundCalcGeometry");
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
        values.Sort();
        return values.ToArray();
    }

    static Vec2 ToVec2(Vec2d v) => new(v.X, v.Y);

    static void AddDenseRingSegments(CDT cdt, Vec2d[] ring, double step)
    {
        int n = ring.Length;
        for (int i = 0; i < n; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % n];
            double len = a.DistanceTo(b);
            int segs = Math.Max(1, (int)Math.Ceiling(len / step));
            var prev = ToVec2(a);
            for (int k = 1; k <= segs; k++)
            {
                var next = k == segs
                    ? ToVec2(b)
                    : new Vec2(a.X + (b.X - a.X) * k / segs, a.Y + (b.Y - a.Y) * k / segs);
                cdt.AddSegment(prev, next);
                prev = next;
            }
        }
    }

    static Vec2[] DensifyRing(Vec2d[] ring, double step)
    {
        var dense = new List<Vec2>(ring.Length * 2);
        int n = ring.Length;
        for (int i = 0; i < n; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % n];
            int segs = Math.Max(1, (int)Math.Ceiling(a.DistanceTo(b) / step));
            for (int k = 0; k < segs; k++)
                dense.Add(new Vec2(a.X + (b.X - a.X) * k / segs, a.Y + (b.Y - a.Y) * k / segs));
        }
        return dense.ToArray();
    }

    internal static (double[][] Nodes, List<(int A, int B, int C, bool Plate)> Cells) Build(
        Polygon2d plate, Bounds2d bounds, double step, double pad, double scale)
    {
        var xs = Axis(bounds.MinX, bounds.MaxX, step, pad, scale);
        var ys = Axis(bounds.MinY, bounds.MaxY, step, pad, scale);
        if ((long)xs.Length * ys.Length > 120000) throw new GroundInputException("GroundCalcSize");

        var cdt = new CDT();
        // Внешний прямоугольник области грунта (гарантирует выпуклое замыкание и точное покрытие отступа).
        double xMin = xs[0], xMax = xs[^1], yMin = ys[0], yMax = ys[^1];
        cdt.SetOuter([new(xMin, yMin), new(xMax, yMin), new(xMax, yMax), new(xMin, yMax)]);

        // Внутренние ограничения — границы плиты и отверстий (отверстия остаются заполненными грунтом).
        AddDenseRingSegments(cdt, plate.Outer, step);
        foreach (var hole in plate.Holes)
            AddDenseRingSegments(cdt, hole, step);

        double minDist = 0.22 * step;
        foreach (double x in xs)
        {
            foreach (double y in ys)
            {
                var p = new Vec2d(x, y);
                if (plate.DistanceToBoundary(p) > minDist)
                    cdt.AddPoint(new Vec2(x, y));
            }
        }

        var mesh = cdt.Build();
        var (verts, tris) = mesh.Export();

        var nodes = new double[verts.Length][];
        for (int i = 0; i < verts.Length; i++)
            nodes[i] = [verts[i].X, verts[i].Y, 0];

        var cells = new List<(int A, int B, int C, bool Plate)>(tris.Length);
        double covered = 0;
        foreach (var (a, b, c) in tris)
        {
            var va = verts[a]; var vb = verts[b]; var vc = verts[c];
            double area2 = (vb.X - va.X) * (vc.Y - va.Y) - (vb.Y - va.Y) * (vc.X - va.X);
            if (Math.Abs(area2) <= 1e-18) continue;
            var centroid = new Vec2d((va.X + vb.X + vc.X) / 3.0, (va.Y + vb.Y + vc.Y) / 3.0);
            bool inside = plate.Bounds.Contains(centroid) && plate.Covers(centroid);
            if (inside) covered += 0.5 * Math.Abs(area2);
            cells.Add(area2 > 0 ? (a, b, c, inside) : (a, c, b, inside));
        }

        if (Math.Abs(covered - plate.Area) > 1e-6 * plate.Area)
            throw new GroundInputException("GroundCalcGeometry");
        return (nodes, cells);
    }

    /// <summary>Триангуляция строго внутри контура плиты без законтурной области (для алгоритма Шварца / КРОСС при C₂ = 0).</summary>
    internal static (double[][] Nodes, List<(int A, int B, int C, bool Plate)> Cells) BuildPlateOnly(
        Polygon2d plate, double step)
    {
        var env = plate.Bounds;
        int nx = (int)Math.Ceiling(env.Width / step);
        int ny = (int)Math.Ceiling(env.Height / step);
        if (nx > 1500 || ny > 1500 || (long)(nx + 1) * (ny + 1) > 120000)
            throw new GroundInputException("GroundCalcSize");

        var cdt = new CDT();
        cdt.SetOuter(DensifyRing(plate.Outer, step));
        foreach (var hole in plate.Holes)
            cdt.AddHole(DensifyRing(hole, step));

        double minDist = 0.22 * step;
        for (int ix = 0; ix <= nx; ix++)
        {
            double x = env.MinX + env.Width * ix / Math.Max(1, nx);
            for (int iy = 0; iy <= ny; iy++)
            {
                double y = env.MinY + env.Height * iy / Math.Max(1, ny);
                var pt = new Vec2d(x, y);
                if (plate.Covers(pt) && plate.DistanceToBoundary(pt) > minDist)
                    cdt.AddPoint(new Vec2(x, y));
            }
        }

        var mesh = cdt.Build();
        var (verts, tris) = mesh.Export();

        var nodes = new double[verts.Length][];
        for (int i = 0; i < verts.Length; i++)
            nodes[i] = [verts[i].X, verts[i].Y, 0];

        var cells = new List<(int A, int B, int C, bool Plate)>(tris.Length);
        double covered = 0;
        foreach (var (a, b, c) in tris)
        {
            var va = verts[a]; var vb = verts[b]; var vc = verts[c];
            double area2 = (vb.X - va.X) * (vc.Y - va.Y) - (vb.Y - va.Y) * (vc.X - va.X);
            if (Math.Abs(area2) <= 1e-18) continue;
            var centroid = new Vec2d((va.X + vb.X + vc.X) / 3.0, (va.Y + vb.Y + vc.Y) / 3.0);
            if (!plate.Covers(centroid)) continue;
            covered += 0.5 * Math.Abs(area2);
            cells.Add(area2 > 0 ? (a, b, c, true) : (a, c, b, true));
        }

        if (cells.Count == 0 || Math.Abs(covered - plate.Area) > 1e-6 * plate.Area)
            throw new GroundInputException("GroundCalcGeometry");
        return (nodes, cells);
    }

    /// <summary>Согласованные силы от линейных эпюр на пересечениях с КЭ. Интегрируются и сила, и первые моменты.</summary>
    internal static double[] Forces(double[][] nodes, IEnumerable<(int A, int B, int C, bool Plate)> cells,
        IReadOnlyList<ContactPressurePatch> patches)
    {
        var tree = new SpatialIndex2d<(Polygon2d Polygon, ContactPressurePatch Patch)>();
        foreach (var p in patches)
        {
            var polygon = PolygonOf(p.OuterRing, p.Holes);
            tree.Insert(polygon.Bounds, (polygon, p));
        }
        tree.Build();

        var f = new double[nodes.Length];
        static Point2d[] ToPoints(Vec2d[] ring)
        {
            var pts = new Point2d[ring.Length];
            for (int i = 0; i < ring.Length; i++) pts[i] = new Point2d(ring[i].X, ring[i].Y);
            return pts;
        }

        foreach (var (a, b, c, _) in cells)
        {
            var va = new Vec2d(nodes[a][0], nodes[a][1]);
            var vb = new Vec2d(nodes[b][0], nodes[b][1]);
            var vc = new Vec2d(nodes[c][0], nodes[c][1]);
            var triBounds = Bounds2d.FromPoint(va).ExpandToInclude(vb).ExpandToInclude(vc);
            var candidates = tree.Query(triBounds);
            if (candidates.Count == 0) continue;

            Vec2d[] triRing = [va, vb, vc];
            Polygon2d? triPoly = null;

            foreach (var (polygon, patch) in candidates)
            {
                if (!triBounds.Intersects(polygon.Bounds)) continue;
                MultiPolygon2d cut;
                triPoly ??= new Polygon2d(triRing, null, normalizeOrientation: true);
                if (polygon.Covers(triPoly))
                    cut = new MultiPolygon2d([triPoly]);
                else
                    cut = PolygonClip2d.ClipByConvex(polygon, triRing, tol: 1e-10, minArea: 1e-14);

                foreach (var part in cut.Polygons)
                {
                    if (part.Area <= 1e-14) continue;
                    var holes = part.Holes.Length == 0 ? [] : part.Holes.Select(ToPoints).ToArray();
                    var m = PolygonMoments.Compute(ToPoints(part.Outer), holes);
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
