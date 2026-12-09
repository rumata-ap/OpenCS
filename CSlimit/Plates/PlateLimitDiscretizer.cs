using CSlimit.Geometry;
using TriangleNet;
using TriangleNet.Geometry;
using TriangleNet.Meshing;

namespace CSlimit.Plates;

/// <summary>Узор скрытой разбивки: «конверт» (по умолчанию) или неструктурированная разбивка Делоне с ограничением качества.</summary>
public enum MeshPattern
{
    /// <summary>Автоматически: несколько узоров параллельно, берётся наименьшее λ (наиболее неблагоприятный механизм).</summary>
    Auto,
    /// <summary>«Конверт» с шагом h (обе диагонали каждой ячейки); Jitter сдвигает его точки.</summary>
    CrissCross,
    /// <summary>Неструктурированная разбивка Делоне с ограничением качества.</summary>
    Unstructured,
    /// <summary>Только схема излома пользователя: изгиб — по его линиям и опорным контурам, между ними — жёсткие диски.</summary>
    UserLines,
}

/// <summary>Скрытая разбивка плиты: узор «конверт» с шагом h в глубине области, контуры, отверстия,
/// следы колонн и стен, границы зон и нагрузок — обязательными сторонами; триангуляция Triangle.NET
/// с ограничениями (без точек Штейнера).</summary>
public static class PlateLimitDiscretizer
{
    /// <param name="pattern">Узор разбивки в глубине области (экспериментально).</param>
    /// <param name="jitter">Сдвиг точек «конверта» в долях h (0 — правильный узор).</param>
    /// <param name="angleDeg">Поворот узора «конверт», градусы.</param>
    /// <param name="includeUserLines">Линии излома пользователя — обязательными сторонами (в Auto — нет).</param>
    public static PlateLimitMesh Build(PlateLimitModel model, double h,
        MeshPattern pattern = MeshPattern.CrissCross, double jitter = 0, double angleDeg = 0, bool includeUserLines = true)
        => Build(model, h, pattern, jitter, angleDeg, includeUserLines, null);

    /// <summary>Разбивка с местным шагом: field задаёт уровень l (шаг h·2^l) в каждой точке; «конверт» — иерархический,
    /// переходы между уровнями строит триангуляция Делоне.</summary>
    internal static PlateLimitMesh Build(PlateLimitModel model, double h, MeshPattern pattern, double jitter, double angleDeg,
        bool includeUserLines, RefinementField? field)
    {
        if (pattern == MeshPattern.Auto) throw new ArgumentException("Auto — режим решателя, а не узор разбивки.", nameof(pattern));
        if (pattern == MeshPattern.UserLines) includeUserLines = true;
        var dom = new PlateDomain(model);
        var reg = new PointRegistry(dom.Tol);
        var segs = new List<(int A, int B)>();
        var pieces = new List<(Pt A, Pt B)>(); // обязательные отрезки до разбиения — для проверки пересечений

        void AddPiece(Pt a, Pt b)
        {
            pieces.Add((a, b));
            double len = (b - a).Length;
            // Местный шаг вдоль отрезка: точки ставятся по шагу уровня в текущей точке, последний участок выравнивается.
            var ts = new List<double> { 0 };
            if (field is null)
            {
                int n = Math.Max(1, (int)Math.Ceiling(len / h - 1e-9));
                for (int k = 1; k <= n; k++) ts.Add((double)k / n);
            }
            else
            {
                double t0 = 0;
                while (true)
                {
                    double step = field.Step(a + t0 * (b - a)) / len;
                    if (t0 + step >= 1 - 1e-9) { ts.Add(1); break; }
                    t0 += step; ts.Add(t0);
                }
            }
            int prev = reg.Get(a);
            for (int k = 1; k < ts.Count; k++)
            {
                int cur = reg.Get(k == ts.Count - 1 ? b : a + ts[k] * (b - a));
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
        var userPieces = includeUserLines
            ? SplitAtVertices(SplitAtCrossings(SnapUserLines(model, dom, UserSnapShare * h)), ObligatoryVertices(model, dom), UserSnapShare * h)
                .SelectMany(s => dom.Clip(s.A, s.B)).ToList()
            : [];
        foreach (var (a, b) in userPieces) AddPiece(a, b);
        // Погонные нагрузки: внутренние части — обязательные стороны (шарнир может пройти точно под нагрузкой);
        // части на контуре уже совпадают с его сторонами, силы по ним разносятся в Assemble.
        foreach (var (a, b) in LinePolylines(model).SelectMany(s => dom.Clip(s.A, s.B))) AddPiece(a, b);
        foreach (var p in model.PointSupports) reg.Get(p);
        foreach (var f in model.PointLoads) reg.Get(f.At);

        if (pattern == MeshPattern.CrissCross && field is not null) AddLevelLattice(model, dom, reg, segs, pieces, h, angleDeg, field);
        else if (pattern == MeshPattern.CrissCross) AddLattice(model, dom, reg, segs, pieces, h, jitter, angleDeg);
        var mesh = Assemble(model, dom, reg, segs, wallPieces, h, pattern == MeshPattern.Unstructured);
        return pattern == MeshPattern.UserLines ? RestrictToUserLines(mesh, userPieces, dom.Tol) : mesh;
    }

    /// <summary>Доля шага h, в пределах которой вершина линии пользователя притягивается к контуру.</summary>
    internal const double UserSnapShare = 0.01;

    /// <summary>
    /// Вершины линий пользователя, притянутые к вершинам и сторонам контура, отверстий, колонн, зон и стен ближе snap:
    /// координаты, округлённые при вводе («Взять из результата» — до 1 мм), иначе промахиваются мимо контура на доли
    /// миллиметра, и разбивка получает треугольники-иглы площадью ~1e-18 м², на которых ЛП не решается.
    /// </summary>
    internal static List<UserYieldLine> SnapUserLines(PlateLimitModel model, PlateDomain dom, double snap)
    {
        if (model.UserYieldLines.Count == 0 || !(snap > dom.Tol)) return model.UserYieldLines;
        var segs = dom.LoopEdges.Select(e => (e.A, e.B))
            .Concat(InnerPolygons(model).SelectMany(p => Enumerable.Range(0, p.Count).Select(i => (p[i], p[(i + 1) % p.Count]))))
            .Concat(model.Walls.Select(w => (w.A, w.B)))
            .ToList();
        Pt Snap(Pt p)
        {
            // Сначала вершины (угол контура важнее проекции на сторону), затем ближайшая сторона.
            Pt? best = null; double bestD = snap;
            foreach (var (a, b) in segs)
                foreach (var v in new[] { a, b })
                {
                    double d = (v - p).Length;
                    if (d <= bestD) { bestD = d; best = v; }
                }
            if (best is { } corner) return corner;
            foreach (var (a, b) in segs)
            {
                var ab = b - a;
                double l2 = Geom2D.Dot(ab, ab);
                if (l2 <= 0) continue;
                double t = Math.Clamp(Geom2D.Dot(p - a, ab) / l2, 0, 1);
                var q = a + t * ab;
                double d = (q - p).Length;
                if (d <= bestD) { bestD = d; best = q; }
            }
            return best ?? p;
        }
        return model.UserYieldLines.Select(l => new UserYieldLine(l.Points.Select(Snap).ToArray())).ToList();
    }

    /// <summary>Отрезки ломаных пользователя, разбитые в точках взаимного пересечения и примыкания.</summary>
    internal static List<(Pt A, Pt B)> SplitAtCrossings(IEnumerable<UserYieldLine> lines)
    {
        var raw = new List<(Pt A, Pt B)>();
        foreach (var l in lines)
            for (int i = 0; i + 1 < l.Points.Count; i++)
                if ((l.Points[i + 1] - l.Points[i]).Length > 0) raw.Add((l.Points[i], l.Points[i + 1]));
        var result = new List<(Pt A, Pt B)>();
        for (int i = 0; i < raw.Count; i++)
        {
            var (a, b) = raw[i];
            double len = (b - a).Length;
            var ts = new List<double> { 0, 1 };
            for (int j = 0; j < raw.Count; j++)
            {
                if (j == i) continue;
                var (c, d) = raw[j];
                if (Geom2D.LineIntersection(a, b, c, d, out double t, out double u)
                    && t > 1e-12 && t < 1 - 1e-12 && u >= -1e-12 && u <= 1 + 1e-12) ts.Add(t);
                foreach (var v in new[] { c, d })
                    if (Geom2D.DistanceToSegment(v, a, b) <= 1e-12 * len) ts.Add(Math.Clamp(Geom2D.Dot(v - a, b - a) / (len * len), 0, 1));
            }
            ts.Sort();
            for (int k = 0; k + 1 < ts.Count; k++)
                if ((ts[k + 1] - ts[k]) * len > 1e-12 * len) result.Add((a + ts[k] * (b - a), a + ts[k + 1] * (b - a)));
        }
        return result;
    }

    /// <summary>Вершины обязательных отрезков: контур, отверстия, колонны и зоны, концы стен.</summary>
    static List<Pt> ObligatoryVertices(PlateLimitModel model, PlateDomain dom) =>
        [.. dom.LoopEdges.SelectMany(e => new[] { e.A, e.B }), .. InnerPolygons(model).SelectMany(p => p),
         .. model.Walls.SelectMany(w => new[] { w.A, w.B })];

    /// <summary>
    /// Отрезки пользователя, проходящие ближе <paramref name="snap"/> мимо вершины контура, колонны или стены (не у своих
    /// концов), разбиваются в этой вершине: линия «через угол колонны» в плавающей точке проходит в 1e-16 м от него, и
    /// разбивка получает треугольник-иглу. Вершина ставится точно — линия чуть изламывается.
    /// </summary>
    internal static List<(Pt A, Pt B)> SplitAtVertices(List<(Pt A, Pt B)> segments, IReadOnlyList<Pt> vertices, double snap)
    {
        if (vertices.Count == 0 || !(snap > 0)) return segments;
        var result = new List<(Pt A, Pt B)>(segments.Count);
        foreach (var (a, b) in segments)
        {
            var ab = b - a;
            double l2 = Geom2D.Dot(ab, ab);
            if (l2 <= 0) { result.Add((a, b)); continue; }
            var hits = new List<(double T, Pt P)>();
            foreach (var v in vertices)
            {
                if ((v - a).Length <= snap || (v - b).Length <= snap) continue;
                double t = Geom2D.Dot(v - a, ab) / l2;
                if (t <= 0 || t >= 1 || Geom2D.DistanceToSegment(v, a, b) > snap) continue;
                if (hits.All(q => (q.P - v).Length > snap)) hits.Add((t, v));
            }
            if (hits.Count == 0) { result.Add((a, b)); continue; }
            var prev = a;
            foreach (var (_, p) in hits.OrderBy(q => q.T)) { result.Add((prev, p)); prev = p; }
            result.Add((prev, b));
        }
        return result;
    }

    /// <summary>Изгиб разрешён только на сторонах по линиям пользователя, защемлённых краях и контурах колонн.</summary>
    static PlateLimitMesh RestrictToUserLines(PlateLimitMesh mesh, List<(Pt A, Pt B)> userPieces, double tol)
    {
        var allowed = new bool[mesh.Edges.Length];
        for (int e = 0; e < allowed.Length; e++)
        {
            var edge = mesh.Edges[e];
            if (edge.Kind == MeshEdgeKind.ClampedBoundary
                || mesh.RigidTriangle[edge.Left] || (edge.Right >= 0 && mesh.RigidTriangle[edge.Right]))
            { allowed[e] = true; continue; }
            Pt pa = mesh.Vertices[edge.A], pb = mesh.Vertices[edge.B];
            allowed[e] = userPieces.Any(s => Geom2D.DistanceToSegment(pa, s.A, s.B) <= tol && Geom2D.DistanceToSegment(pb, s.A, s.B) <= tol);
        }
        return new PlateLimitMesh
        {
            Vertices = mesh.Vertices, Triangles = mesh.Triangles, FixedVertex = mesh.FixedVertex,
            RigidTriangle = mesh.RigidTriangle, TriangleZone = mesh.TriangleZone, TriangleMoments = mesh.TriangleMoments, TriangleLoad = mesh.TriangleLoad,
            VertexForce = mesh.VertexForce, Edges = mesh.Edges, H = mesh.H, Scale = mesh.Scale,
            UnmatchedBoundaryEdges = mesh.UnmatchedBoundaryEdges, HingeAllowed = allowed,
        };
    }

    /// <summary>Иерархический «конверт»: углы и центры ячеек уровня l (шаг h·2^l) там, где field требует уровень ≤ l.
    /// Только точки: стороны строит триангуляция Делоне (на однородном участке она и есть «конверт»).</summary>
    static void AddLevelLattice(PlateLimitModel model, PlateDomain dom, PointRegistry reg, List<(int A, int B)> segs,
        List<(Pt A, Pt B)> pieces, double h, double angleDeg, RefinementField field)
    {
        Pt origin = new(dom.Outer.Min(p => p.X), dom.Outer.Min(p => p.Y));
        double cs = Math.Cos(angleDeg * Math.PI / 180), sn = Math.Sin(angleDeg * Math.PI / 180);
        double U(Pt p) => (p.X - origin.X) * cs + (p.Y - origin.Y) * sn;
        double V(Pt p) => -(p.X - origin.X) * sn + (p.Y - origin.Y) * cs;
        double u0 = dom.Outer.Min(U), v0 = dom.Outer.Min(V);
        Pt Map(double u, double v) => new(origin.X + u * cs - v * sn, origin.Y + u * sn + v * cs);
        double spanU = dom.Outer.Max(U) - u0, spanV = dom.Outer.Max(V) - v0;
        var pieceIndex = new SegmentIndex(pieces, Math.Max(h, dom.Scale / 64));
        var columns = ColumnIndex(model, dom, h);

        void Keep(Pt p, double step)
        {
            if (reg.Find(p) is not null) return;
            double clear = 0.3 * step;
            if (!dom.ContainsStrict(p) || dom.NearLoops(p, clear)) return;
            if (pieceIndex.AnyCloser(p, clear)) return;
            if (columns.AnyInside(p)) return;
            reg.Get(p);
        }

        var cells = new List<(Pt C, Pt[] Corners, int Level)>(); // ячейки уровня l, центр которых нужен
        for (int l = field.MaxLevel; l >= 0; l--)
        {
            double s = h * (1 << l);
            int nx = (int)Math.Ceiling(spanU / s - 1e-9), ny = (int)Math.Ceiling(spanV / s - 1e-9);
            for (int i = 0; i <= nx; i++)
                for (int j = 0; j <= ny; j++)
                {
                    var p = Map(u0 + i * s, v0 + j * s);
                    if (field.Level(p) <= l) Keep(p, s);
                    if (i < nx && j < ny)
                    {
                        var c = Map(u0 + (i + 0.5) * s, v0 + (j + 0.5) * s);
                        if (field.Level(c) <= l)
                        {
                            Keep(c, s);
                            cells.Add((c, [Map(u0 + i * s, v0 + j * s), Map(u0 + (i + 1) * s, v0 + j * s),
                                Map(u0 + (i + 1) * s, v0 + (j + 1) * s), Map(u0 + i * s, v0 + (j + 1) * s)], l));
                        }
                    }
                }
        }

        // Стороны «конверта» — явными отрезками: у решётки точки вырожденно лежат на окружностях, и Делоне по одним
        // точкам переворачивает часть сторон. Уровни вложены, поэтому крупные стороны идут по мелким.
        var seen = new HashSet<(int, int)>();
        // Отрезок уровня l делится по точкам мелких уровней на нём (доли k/2^l) — без расчёта на округление в Triangle.NET.
        void Split(Pt pa, Pt pb, int level)
        {
            int n = 1 << level;
            Pt prev = pa;
            for (int k = 1; k <= n; k++)
            {
                Pt p = k == n ? pb : pa + ((double)k / n) * (pb - pa);
                if (k < n && reg.Find(p) is null) continue;
                Edge(prev, p);
                prev = p;
            }
        }
        void Edge(Pt pa, Pt pb)
        {
            if (reg.Find(pa) is not int a || reg.Find(pb) is not int b || a == b) return;
            if (!seen.Add((Math.Min(a, b), Math.Max(a, b)))) return;
            Pt mid = 0.5 * (pa + pb);
            if (!dom.ContainsStrict(mid)) return;
            if (pieceIndex.CrossesOrContainsMid(pa, pb, dom.Tol)) return;
            if (columns.AnyInside(mid)) return;
            segs.Add((a, b));
        }
        foreach (var (c, k, l) in cells)
            for (int q = 0; q < 4; q++)
            {
                Split(c, k[q], l);
                Split(k[q], k[(q + 1) % 4], l);
            }
    }

    static PolygonIndex ColumnIndex(PlateLimitModel model, PlateDomain dom, double h) =>
        new([.. model.Columns.Select(c => c.Polygon)], Math.Max(h, dom.Scale / 64));

    /// <summary>Отрезки ломаных погонных нагрузок с интенсивностью.</summary>
    static IEnumerable<(Pt A, Pt B, double Q)> LinePolylines(PlateLimitModel m) =>
        m.LineLoads.SelectMany(l => Enumerable.Range(0, Math.Max(0, l.Points.Count - 1))
            .Select(i => (l.Points[i], l.Points[i + 1], l.Q)));

    /// <summary>Погонные нагрузки → силы в вершинах: по каждой стороне разбивки, лежащей на отрезке нагрузки, —
    /// точные доли ∫q·N ds линейных функций формы по общей части стороны и отрезка.</summary>
    static void AddLineLoadForces(PlateLimitModel model, PlateDomain dom, Pt[] vertices,
        IEnumerable<(int A, int B)> sides, double[] force, double cell)
    {
        var pieces = LinePolylines(model)
            .SelectMany(s => dom.ClipClosed(s.A, s.B).Select(c => (c.A, c.B, s.Q))).Where(p => p.Q != 0).ToList();
        if (pieces.Count == 0) return;
        var index = new SegmentIndex([.. pieces.Select(p => (p.A, p.B))], cell);
        double tol = dom.Tol;
        foreach (var (a, b) in sides)
        {
            Pt pa = vertices[a], pb = vertices[b];
            var d = pb - pa;
            double len = d.Length;
            if (len <= tol) continue;
            foreach (int k in index.Near(pa, pb, tol))
            {
                var (sa, sb, q) = pieces[k];
                // сторона на прямой отрезка нагрузки
                if (Geom2D.DistanceToLine(pa, sa, sb) > tol || Geom2D.DistanceToLine(pb, sa, sb) > tol) continue;
                double t0 = Geom2D.Dot(sa - pa, d) / (len * len), t1 = Geom2D.Dot(sb - pa, d) / (len * len);
                if (t0 > t1) (t0, t1) = (t1, t0);
                t0 = Math.Max(t0, 0); t1 = Math.Min(t1, 1);
                if ((t1 - t0) * len <= tol) continue;
                // ∫(1 − t)dt и ∫t dt на [t0; t1], умноженные на q·len
                force[a] += q * len * ((t1 - t0) - (t1 * t1 - t0 * t0) / 2);
                force[b] += q * len * (t1 * t1 - t0 * t0) / 2;
            }
        }
    }

    static IEnumerable<IReadOnlyList<Pt>> InnerPolygons(PlateLimitModel m) =>
        m.Columns.Select(c => c.Polygon)
            .Concat(m.Zones.Select(z => z.Polygon))
            .Concat(m.MomentField?.Boundaries ?? [])
            .Concat(m.AreaLoads.Where(l => l.Polygon is not null).Select(l => l.Polygon!));

    static void AddLattice(PlateLimitModel model, PlateDomain dom, PointRegistry reg,
        List<(int A, int B)> segs, List<(Pt A, Pt B)> pieces, double h, double jitter, double angleDeg)
    {
        // Детерминированный сдвиг точки решётки (i, j, k): k = 0 — угол ячейки, 1 — центр.
        Pt Shift(int i, int j, int k)
        {
            if (jitter <= 0) return new Pt(0, 0);
            uint s = (uint)(i * 73856093) ^ (uint)(j * 19349663) ^ (uint)(k * 83492791);
            s ^= s << 13; s ^= s >> 17; s ^= s << 5;
            double a = (s & 0xFFFF) / 65535.0 * 2 - 1;
            s ^= s << 13; s ^= s >> 17; s ^= s << 5;
            double b = (s & 0xFFFF) / 65535.0 * 2 - 1;
            return new Pt(a * jitter * h, b * jitter * h);
        }
        // Решётка в повёрнутых осях (u, v) от угла габарита; при angleDeg = 0 — оси x, y.
        Pt origin = new(dom.Outer.Min(p => p.X), dom.Outer.Min(p => p.Y));
        double cs = Math.Cos(angleDeg * Math.PI / 180), sn = Math.Sin(angleDeg * Math.PI / 180);
        double U(Pt p) => (p.X - origin.X) * cs + (p.Y - origin.Y) * sn;
        double V(Pt p) => -(p.X - origin.X) * sn + (p.Y - origin.Y) * cs;
        double u0 = dom.Outer.Min(U), v0 = dom.Outer.Min(V);
        Pt Map(double u, double v) => new(origin.X + u * cs - v * sn, origin.Y + u * sn + v * cs);
        int nx = (int)Math.Ceiling((dom.Outer.Max(U) - u0) / h - 1e-9);
        int ny = (int)Math.Ceiling((dom.Outer.Max(V) - v0) / h - 1e-9);
        double clear = 0.3 * h;
        var pieceIndex = new SegmentIndex(pieces, Math.Max(h, dom.Scale / 64));
        var columns = ColumnIndex(model, dom, h);

        int Keep(Pt p)
        {
            if (reg.Find(p) is int existing) return existing; // совпала с точкой контура или следа
            if (!dom.ContainsStrict(p) || dom.NearLoops(p, clear)) return -1;
            if (pieceIndex.AnyCloser(p, clear)) return -1;
            if (columns.AnyInside(p)) return -1;
            return reg.Get(p);
        }

        var corner = new int[nx + 1, ny + 1];
        var center = new int[nx, ny];
        for (int i = 0; i <= nx; i++)
            for (int j = 0; j <= ny; j++) corner[i, j] = Keep(Map(u0 + i * h, v0 + j * h) + Shift(i, j, 0));
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++) center[i, j] = Keep(Map(u0 + (i + 0.5) * h, v0 + (j + 0.5) * h) + Shift(i, j, 1));

        void Edge(int a, int b)
        {
            if (a < 0 || b < 0 || a == b) return;
            Pt pa = reg.Points[a], pb = reg.Points[b], mid = 0.5 * (pa + pb);
            if (!dom.ContainsStrict(mid)) return; // вдоль контура, через отверстие или вне плиты
            if (pieceIndex.CrossesOrContainsMid(pa, pb, dom.Tol)) return;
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
        List<(int A, int B)> segs, List<(Pt A, Pt B)> wallPieces, double h, bool quality)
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
        var mesh = quality
            ? (Mesh)new GenericMesher(config).Triangulate(poly, new ConstraintOptions { ConformingDelaunay = false },
                new QualityOptions { MaximumArea = h * h / 4, MinimumAngle = 28 })
            : (Mesh)new GenericMesher(config).Triangulate(poly, new ConstraintOptions { ConformingDelaunay = false });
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

        // Поиск через корзины: на каждую вершину — только ближние участки контура, стены и колонны.
        double cell = Math.Max(h, dom.Scale / 64);
        var supported = new SegmentIndex([.. dom.LoopEdges.Where(e => e.Support != EdgeSupport.Free).Select(e => (e.A, e.B))], cell);
        var walls = new SegmentIndex(wallPieces, cell);
        var columns = ColumnIndex(model, dom, h);
        var pointSupports = new PointRegistry(tol);
        foreach (var s in model.PointSupports) pointSupports.Get(s);
        bool IsFixed(Pt p) =>
            supported.AnyWithin(p, tol) || walls.AnyWithin(p, tol)
            || pointSupports.Find(p) is not null || columns.AnyInsideOrOn(p, tol);
        var fixedV = vertices.Select(IsFixed).ToArray(); 

        var vertexLookup = new PointRegistry(tol);
        foreach (var p in vertices) vertexLookup.Add(p);
        var force = new double[vertices.Length];
        foreach (var f in model.PointLoads)
        {
            if (vertexLookup.Find(f.At) is not int v)
                throw new InvalidOperationException($"Сила в точке {f.At} не попала в вершину разбивки.");
            force[v] += f.P;
        }

        var meshOut = new PlateLimitMesh
        {
            Vertices = vertices, Triangles = triangles, FixedVertex = fixedV,
            RigidTriangle = new bool[triangles.Length], TriangleZone = new int[triangles.Length], TriangleMoments = new PlateMoments?[triangles.Length],
            TriangleLoad = new double[triangles.Length], VertexForce = force,
            Edges = [], H = h, Scale = dom.Scale,
        };
        var zones = new PolygonIndex([.. model.Zones.Select(z => z.Polygon)], cell);
        var localLoads = model.AreaLoads.Where(l => l.Polygon is not null).ToList();
        var loadPolys = new PolygonIndex([.. localLoads.Select(l => l.Polygon!)], cell);
        double[] loadQ = [.. localLoads.Select(l => l.Q)];
        double everywhere = model.AreaLoads.Where(l => l.Polygon is null).Sum(l => l.Q);
        for (int t = 0; t < triangles.Length; t++)
        {
            Pt c = meshOut.Centroid(t);
            meshOut.RigidTriangle[t] = columns.AnyInside(c);
            meshOut.TriangleZone[t] = zones.LastInside(c);
            meshOut.TriangleLoad[t] = everywhere + loadPolys.SumInside(c, loadQ);
            if (!meshOut.RigidTriangle[t])
                meshOut.TriangleMoments[t] = model.MomentField?.At(c)
                    ?? (meshOut.TriangleZone[t] >= 0 ? model.Zones[meshOut.TriangleZone[t]].Moments : model.Moments);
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
        AddLineLoadForces(model, dom, vertices, edges.Select(e => (e.A, e.B)).Concat(open.Values.Select(o => (o.From, o.To))), force, cell);

        int unmatched = 0;
        foreach (var (u, v, t) in open.Values)
        {
            Pt pu = vertices[u], pv = vertices[v];
            LoopEdge? loop = null;
            int first = int.MaxValue; // первый подходящий участок контура — как при переборе по порядку
            foreach (int k in dom.LoopIndex.Near(pu, pv, tol))
            {
                var e = dom.LoopEdges[k];
                if (k < first && Geom2D.DistanceToSegment(pu, e.A, e.B) <= tol && Geom2D.DistanceToSegment(pv, e.A, e.B) <= tol)
                { first = k; loop = e; }
            }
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
            RigidTriangle = meshOut.RigidTriangle, TriangleZone = meshOut.TriangleZone, TriangleMoments = meshOut.TriangleMoments,
            TriangleLoad = meshOut.TriangleLoad, VertexForce = force,
            Edges = [.. edges], H = h, Scale = dom.Scale, UnmatchedBoundaryEdges = unmatched,
        };
    }
}
