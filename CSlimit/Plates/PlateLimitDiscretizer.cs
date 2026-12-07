using CSlimit.Geometry;
using TriangleNet;
using TriangleNet.Geometry;
using TriangleNet.Meshing;

namespace CSlimit.Plates;

/// <summary>Скрытая разбивка плиты: узор «конверт» с шагом h в глубине области, контуры, отверстия,
/// следы колонн и стен, границы зон и нагрузок — обязательными сторонами; триангуляция Triangle.NET
/// с ограничениями (без точек Штейнера).</summary>
public static class PlateLimitDiscretizer
{
    public static PlateLimitMesh Build(PlateLimitModel model, double h)
    {
        var dom = new PlateDomain(model);
        var reg = new PointRegistry(dom.Tol);
        var segs = new List<(int A, int B)>();
        var pieces = new List<(Pt A, Pt B)>(); // обязательные отрезки до разбиения — для проверки пересечений

        void AddPiece(Pt a, Pt b)
        {
            pieces.Add((a, b));
            int n = Math.Max(1, (int)Math.Ceiling((b - a).Length / h - 1e-9));
            int prev = reg.Get(a);
            for (int k = 1; k <= n; k++)
            {
                int cur = reg.Get(k == n ? b : a + ((double)k / n) * (b - a));
                segs.Add((prev, cur));
                prev = cur;
            }
        }

        foreach (var e in dom.LoopEdges) AddPiece(e.A, e.B);
        foreach (var poly in InnerPolygons(model))
            for (int i = 0; i < poly.Count; i++)
                foreach (var (a, b) in dom.Clip(poly[i], poly[(i + 1) % poly.Count])) AddPiece(a, b);
        var wallPieces = model.Walls.SelectMany(w => dom.Clip(w.A, w.B)).ToList();
        foreach (var (a, b) in wallPieces) AddPiece(a, b);
        foreach (var p in model.PointSupports) reg.Get(p);
        foreach (var f in model.PointLoads) reg.Get(f.At);

        AddLattice(model, dom, reg, segs, pieces, h);
        return Assemble(model, dom, reg, segs, wallPieces, h);
    }

    static IEnumerable<IReadOnlyList<Pt>> InnerPolygons(PlateLimitModel m) =>
        m.Columns.Select(c => c.Polygon)
            .Concat(m.Zones.Select(z => z.Polygon))
            .Concat(m.AreaLoads.Where(l => l.Polygon is not null).Select(l => l.Polygon!));

    static void AddLattice(PlateLimitModel model, PlateDomain dom, PointRegistry reg,
        List<(int A, int B)> segs, List<(Pt A, Pt B)> pieces, double h)
    {
        double minX = dom.Outer.Min(p => p.X), minY = dom.Outer.Min(p => p.Y);
        int nx = (int)Math.Ceiling((dom.Outer.Max(p => p.X) - minX) / h - 1e-9);
        int ny = (int)Math.Ceiling((dom.Outer.Max(p => p.Y) - minY) / h - 1e-9);
        double clear = 0.3 * h;

        int Keep(Pt p)
        {
            if (reg.Find(p) is int existing) return existing; // совпала с точкой контура или следа
            if (!dom.ContainsStrict(p) || dom.DistanceToLoops(p) < clear) return -1;
            foreach (var (a, b) in pieces) if (Geom2D.DistanceToSegment(p, a, b) < clear) return -1;
            foreach (var c in model.Columns) if (Geom2D.InsidePolygon(p, c.Polygon)) return -1;
            return reg.Get(p);
        }

        var corner = new int[nx + 1, ny + 1];
        var center = new int[nx, ny];
        for (int i = 0; i <= nx; i++)
            for (int j = 0; j <= ny; j++) corner[i, j] = Keep(new Pt(minX + i * h, minY + j * h));
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++) center[i, j] = Keep(new Pt(minX + (i + 0.5) * h, minY + (j + 0.5) * h));

        void Edge(int a, int b)
        {
            if (a < 0 || b < 0 || a == b) return;
            Pt pa = reg.Points[a], pb = reg.Points[b], mid = 0.5 * (pa + pb);
            if (!dom.ContainsStrict(mid)) return; // вдоль контура, через отверстие или вне плиты
            foreach (var (c, d) in pieces)
                if (Geom2D.ProperlyCross(pa, pb, c, d, dom.Tol) || Geom2D.DistanceToSegment(mid, c, d) <= dom.Tol) return;
            segs.Add((a, b));
        }

        for (int i = 0; i <= nx; i++)
            for (int j = 0; j <= ny; j++)
            {
                if (i < nx) Edge(corner[i, j], corner[i + 1, j]);
                if (j < ny) Edge(corner[i, j], corner[i, j + 1]);
            }
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                Edge(center[i, j], corner[i, j]);
                Edge(center[i, j], corner[i + 1, j]);
                Edge(center[i, j], corner[i + 1, j + 1]);
                Edge(center[i, j], corner[i, j + 1]);
            }
    }

    static PlateLimitMesh Assemble(PlateLimitModel model, PlateDomain dom, PointRegistry reg,
        List<(int A, int B)> segs, List<(Pt A, Pt B)> wallPieces, double h)
    {
        var poly = new Polygon();
        var verts = reg.Points.Select(p => new Vertex(p.X, p.Y)).ToArray();
        foreach (var v in verts) poly.Add(v);
        var seen = new HashSet<(int, int)>();
        foreach (var (a, b) in segs)
            if (a != b && seen.Add((Math.Min(a, b), Math.Max(a, b))))
                poly.Add(new Segment(verts[a], verts[b]), false);
        foreach (var hole in dom.Holes)
            poly.Holes.Add(new Contour(hole.Select(p => new Vertex(p.X, p.Y))).FindInteriorPoint(5, 2e-5));

        // Свои предикаты на вызов — как в CSTriangulation.Ruppert.Triangulator (общий экземпляр не потокобезопасен).
        var config = new Configuration(() => new RobustPredicates(), () => new TrianglePool());
        var mesh = (Mesh)new GenericMesher(config).Triangulate(poly, new ConstraintOptions { ConformingDelaunay = false });
        mesh.Renumber();

        var vertices = new Pt[mesh.Vertices.Count];
        foreach (var v in mesh.Vertices) vertices[v.ID] = new Pt(v.X, v.Y);
        var tris = new List<(int, int, int)>();
        foreach (var t in mesh.Triangles)
        {
            int a = t.GetVertex(0).ID, b = t.GetVertex(1).ID, c = t.GetVertex(2).ID;
            if (Geom2D.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]) < 0) (b, c) = (c, b);
            tris.Add((a, b, c));
        }
        var triangles = tris.ToArray();
        double tol = dom.Tol;

        bool IsFixed(Pt p) =>
            dom.LoopEdges.Any(e => e.Support != EdgeSupport.Free && Geom2D.DistanceToSegment(p, e.A, e.B) <= tol)
            || wallPieces.Any(w => Geom2D.DistanceToSegment(p, w.A, w.B) <= tol)
            || model.PointSupports.Any(s => (s - p).Length <= tol)
            || model.Columns.Any(c => Geom2D.InsideOrOn(p, c.Polygon, tol));
        var fixedV = vertices.Select(IsFixed).ToArray();

        var force = new double[vertices.Length];
        foreach (var f in model.PointLoads)
        {
            int v = Array.FindIndex(vertices, p => (p - f.At).Length <= tol);
            if (v < 0) throw new InvalidOperationException($"Сила в точке {f.At} не попала в вершину разбивки.");
            force[v] += f.P;
        }

        var meshOut = new PlateLimitMesh
        {
            Vertices = vertices, Triangles = triangles, FixedVertex = fixedV,
            RigidTriangle = new bool[triangles.Length], TriangleZone = new int[triangles.Length],
            TriangleLoad = new double[triangles.Length], VertexForce = force,
            Edges = [], H = h, Scale = dom.Scale,
        };
        for (int t = 0; t < triangles.Length; t++)
        {
            Pt c = meshOut.Centroid(t);
            meshOut.RigidTriangle[t] = model.Columns.Any(col => Geom2D.InsidePolygon(c, col.Polygon));
            meshOut.TriangleZone[t] = model.Zones.FindLastIndex(z => Geom2D.InsidePolygon(c, z.Polygon));
            meshOut.TriangleLoad[t] = model.AreaLoads.Where(l => l.Polygon is null || Geom2D.InsidePolygon(c, l.Polygon)).Sum(l => l.Q);
        }

        var open = new Dictionary<(int, int), (int From, int To, int Tri)>();
        var edges = new List<MeshEdge>();
        for (int t = 0; t < triangles.Length; t++)
        {
            var (a, b, c) = triangles[t];
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = (Math.Min(u, v), Math.Max(u, v));
                if (open.Remove(key, out var first)) edges.Add(new MeshEdge(first.From, first.To, first.Tri, t, MeshEdgeKind.Interior));
                else open[key] = (u, v, t);
            }
        }
        int unmatched = 0;
        foreach (var (u, v, t) in open.Values)
        {
            Pt pu = vertices[u], pv = vertices[v];
            var loop = dom.LoopEdges.Where(e => Geom2D.DistanceToSegment(pu, e.A, e.B) <= tol && Geom2D.DistanceToSegment(pv, e.A, e.B) <= tol)
                .Select(e => (LoopEdge?)e).FirstOrDefault();
            if (loop is null) unmatched++;
            var kind = loop?.Support switch
            {
                EdgeSupport.Simple => MeshEdgeKind.SimpleBoundary,
                EdgeSupport.Clamped => MeshEdgeKind.ClampedBoundary,
                _ => MeshEdgeKind.FreeBoundary,
            };
            edges.Add(new MeshEdge(u, v, t, -1, kind));
        }

        return new PlateLimitMesh
        {
            Vertices = vertices, Triangles = triangles, FixedVertex = fixedV,
            RigidTriangle = meshOut.RigidTriangle, TriangleZone = meshOut.TriangleZone,
            TriangleLoad = meshOut.TriangleLoad, VertexForce = force,
            Edges = [.. edges], H = h, Scale = dom.Scale, UnmatchedBoundaryEdges = unmatched,
        };
    }
}
