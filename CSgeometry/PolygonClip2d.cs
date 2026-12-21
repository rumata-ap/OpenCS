namespace CSgeometry;

/// <summary>Полуплоскость <c>Nx·x + Ny·y ≥ C</c>.</summary>
public readonly record struct HalfPlane2d(double Nx, double Ny, double C)
{
    public double Eval(Vec2d p) => Nx * p.X + Ny * p.Y - C;
}

/// <summary>
/// Отсечение полигонов (в т. ч. с отверстиями и несвязным результатом) полуплоскостью,
/// выпуклым окном или треугольником. Обобщение алгоритма <c>CScore.Planar.PlanarHalfPlaneClip</c>.
/// </summary>
public static class PolygonClip2d
{
    const double LineTolerance = 1e-12;

    /// <summary>
    /// Часть простого кольца слева (<paramref name="keepLeft"/>) или справа от направленной прямой a→b.
    /// </summary>
    public static Vec2d[] ClipRingByHalfPlane(IReadOnlyList<Vec2d> ring, Vec2d a, Vec2d b, bool keepLeft, double lineTol = LineTolerance)
    {
        double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        if (len < 1e-15 || ring.Count == 0) return ring is Vec2d[] arr ? arr : ring.ToArray();

        double Side(Vec2d q)
        {
            double s = Predicates2d.Orient2d(a, b, q) / len;
            if (Math.Abs(s) <= lineTol) return 0.0;
            return keepLeft ? s : -s;
        }

        var result = new List<Vec2d>(ring.Count + 2);
        for (int i = 0; i < ring.Count; i++)
        {
            var cur = ring[i];
            var next = ring[(i + 1) % ring.Count];
            double sc = Side(cur), sn = Side(next);
            if (sc >= 0.0) result.Add(cur);
            if ((sc > 0.0 && sn < 0.0) || (sc < 0.0 && sn > 0.0))
            {
                double t = sc / (sc - sn);
                result.Add(new Vec2d(cur.X + (next.X - cur.X) * t, cur.Y + (next.Y - cur.Y) * t));
            }
        }
        return PolygonOps2d.DedupRing(result, lineTol);
    }

    /// <summary>Сазерленд–Ходжмен: часть простого кольца внутри выпуклого окна.</summary>
    public static Vec2d[] ClipRingByConvex(IReadOnlyList<Vec2d> subject, IReadOnlyList<Vec2d> convexWindow, double lineTol = LineTolerance)
    {
        var window = PolygonOps2d.EnsureCcw(convexWindow);
        IReadOnlyList<Vec2d> result = subject;
        for (int i = 0; i < window.Length && result.Count > 0; i++)
            result = ClipRingByHalfPlane(result, window[i], window[(i + 1) % window.Length], keepLeft: true, lineTol);
        return result.Count >= 3 ? (result is Vec2d[] arr ? arr : result.ToArray()) : [];
    }

    /// <summary>
    /// Пересечение произвольного полигона с отверстиями с выпуклым окном (например, треугольником КЭ).
    /// Сохраняет отверстия и несвязные компоненты.
    /// </summary>
    public static MultiPolygon2d ClipByConvex(Polygon2d polygon, IReadOnlyList<Vec2d> convexWindow, double tol = 1e-10, double minArea = 1e-14)
    {
        if (polygon.IsEmpty || convexWindow.Count < 3) return MultiPolygon2d.Empty;
        var window = PolygonOps2d.EnsureCcw(convexWindow);
        var winBounds = Bounds2d.FromPoints(window);
        if (!polygon.Bounds.Intersects(winBounds, tol)) return MultiPolygon2d.Empty;

        // Быстрый путь: без отверстий и окно целиком внутри полигона.
        if (polygon.Holes.Length == 0 && PolygonOps2d.IsConvex(polygon.Outer, tol))
        {
            var clipped = ClipRingByConvex(polygon.Outer, window, tol);
            if (clipped.Length < 3) return MultiPolygon2d.Empty;
            var poly = new Polygon2d(clipped, null, normalizeOrientation: true);
            return poly.Area >= minArea ? new MultiPolygon2d([poly]) : MultiPolygon2d.Empty;
        }

        var pieces = new List<Polygon2d> { polygon };
        for (int i = 0; i < window.Length && pieces.Count > 0; i++)
        {
            var a = window[i];
            var b = window[(i + 1) % window.Length];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-15) continue;
            // Нормаль влево от ребра a->b: (-dy, dx)/len
            double nx = -dy / len, ny = dx / len;
            var hp = new HalfPlane2d(nx, ny, nx * a.X + ny * a.Y);

            var next = new List<Polygon2d>(pieces.Count);
            foreach (var p in pieces)
                next.AddRange(ClipByHalfPlane(p, hp, tol, minArea));
            pieces = next;
        }
        return pieces.Count == 0 ? MultiPolygon2d.Empty : new MultiPolygon2d(pieces);
    }

    /// <summary>
    /// Отсечение полигона с отверстиями полуплоскостью <paramref name="keep"/>: внешний контур против часовой,
    /// отверстия по часовой; порядок — по (min Y, min X). Отверстие, пересечённое прямой, становится вырезом;
    /// несвязный остаток возвращается несколькими полигонами.
    /// </summary>
    public static List<Polygon2d> ClipByHalfPlane(Polygon2d polygon, HalfPlane2d keep, double tol = 1e-10, double minArea = 1e-12)
    {
        if (polygon.IsEmpty) return [];
        double norm = Math.Sqrt(keep.Nx * keep.Nx + keep.Ny * keep.Ny);
        if (norm < 1e-15) throw new ArgumentException("Нормаль полуплоскости нулевая.", nameof(keep));

        // Сдвиг к центру полигона для сохранения точности на больших геодезических координатах.
        double ox = polygon.Bounds.CenterX, oy = polygon.Bounds.CenterY;
        double nx = keep.Nx / norm, ny = keep.Ny / norm;
        double cLocal = keep.C / norm - (nx * ox + ny * oy);
        var h = new HalfPlane2d(nx, ny, cLocal);
        double tu = h.Ny, tv = -h.Nx;

        var contours = new List<Vec2d[]>(1 + polygon.Holes.Length)
        {
            ShiftAndOrient(polygon.Outer, ox, oy, ccw: true)
        };
        foreach (var hole in polygon.Holes)
            if (hole.Length >= 3)
                contours.Add(ShiftAndOrient(hole, ox, oy, ccw: false));

        // Быстрая проверка: всё внутри или всё снаружи.
        bool anyPos = false, anyNeg = false;
        foreach (var ring in contours)
        {
            for (int i = 0; i < ring.Length; i++)
            {
                int s = Side(h.Eval(ring[i]), tol);
                if (s > 0) anyPos = true;
                else if (s < 0) anyNeg = true;
            }
        }
        if (!anyPos) return [];
        if (!anyNeg) return [polygon];

        var segments = new List<(Vec2d P, Vec2d Q)>();
        foreach (var contour in contours)
        {
            int n = contour.Length;
            for (int i = 0; i < n; i++)
            {
                var p = contour[i];
                var q = contour[(i + 1) % n];
                int sp = Side(h.Eval(p), tol), sq = Side(h.Eval(q), tol);
                if (sp >= 0 && sq >= 0)
                {
                    if (sp == 0 && sq == 0 && (q.X - p.X) * tu + (q.Y - p.Y) * tv < 0.0) continue;
                    segments.Add((p, q));
                }
                else if (sp > 0 && sq < 0)
                {
                    var x = Cross(p, q, h);
                    if (p.DistanceSquaredTo(x) > tol * tol) segments.Add((p, x));
                }
                else if (sp < 0 && sq > 0)
                {
                    var x = Cross(p, q, h);
                    if (x.DistanceSquaredTo(q) > tol * tol) segments.Add((x, q));
                }
            }
        }

        if (segments.Count == 0) return [];

        // Квантуем концы на сетке tol, чтобы точки пересечения и вершины на прямой точно склеивались.
        double snap = Math.Max(tol * 0.5, 1e-12);
        var vertexCoords = new List<Vec2d>();
        var vertexMap = new Dictionary<(long, long), int>();
        int GetId(Vec2d v)
        {
            var key = ((long)Math.Round(v.X / snap), (long)Math.Round(v.Y / snap));
            if (vertexMap.TryGetValue(key, out int id)) return id;
            id = vertexCoords.Count;
            vertexCoords.Add(v);
            vertexMap[key] = id;
            return id;
        }

        var idSegs = new List<(int P, int Q)>(segments.Count);
        var balance = new Dictionary<int, int>();
        foreach (var (p, q) in segments)
        {
            int ip = GetId(p), iq = GetId(q);
            if (ip == iq) continue;
            idSegs.Add((ip, iq));
            balance[ip] = balance.GetValueOrDefault(ip) + 1;
            balance[iq] = balance.GetValueOrDefault(iq) - 1;
        }

        var ends = balance
            .Where(kv => kv.Value != 0)
            .OrderBy(kv => vertexCoords[kv.Key].X * tu + vertexCoords[kv.Key].Y * tv)
            .ToList();

        // Раскладываем вершины с кратностью |balance| для корректной обработки касаний на прямой.
        var closing = new List<(int Id, int Bal)>();
        foreach (var kv in ends)
        {
            int count = Math.Abs(kv.Value);
            int sign = Math.Sign(kv.Value);
            for (int k = 0; k < count; k++) closing.Add((kv.Key, sign));
        }

        if (closing.Count % 2 != 0)
            throw new InvalidOperationException("Контур не замыкается при отсечении полуплоскостью.");

        for (int i = 0; i < closing.Count; i += 2)
        {
            if (closing[i].Bal >= 0 || closing[i + 1].Bal <= 0)
                throw new InvalidOperationException("Контур не замыкается при отсечении полуплоскостью.");
            if (closing[i].Id != closing[i + 1].Id)
                idSegs.Add((closing[i].Id, closing[i + 1].Id));
        }

        var loops = AssembleLoops(vertexCoords, idSegs);
        var outers = new List<Vec2d[]>();
        var holes = new List<Vec2d[]>();
        foreach (var loop in loops)
        {
            double area = PolygonOps2d.SignedArea(loop);
            if (area > minArea) outers.Add(loop);
            else if (area < -minArea) holes.Add(loop);
        }

        var holesOf = outers.Select(_ => new List<Vec2d[]>()).ToArray();
        var outerAreas = outers.Select(o => PolygonOps2d.SignedArea(o)).ToArray();
        foreach (var hole in holes)
        {
            int owner = -1;
            double bestArea = double.PositiveInfinity;
            for (int oi = 0; oi < outers.Count; oi++)
            {
                bool inside = hole.Any(v => Predicates2d.LocateInRing(outers[oi], v, tol) == Location2d.Interior)
                              || hole.All(v => Predicates2d.LocateInRing(outers[oi], v, tol) != Location2d.Exterior);
                if (inside && outerAreas[oi] < bestArea)
                {
                    bestArea = outerAreas[oi];
                    owner = oi;
                }
            }
            if (owner < 0 && outers.Count > 0) owner = 0;
            if (owner >= 0) holesOf[owner].Add(hole);
        }

        var result = new List<Polygon2d>(outers.Count);
        for (int oi = 0; oi < outers.Count; oi++)
        {
            var gOuter = ShiftBack(outers[oi], ox, oy);
            var gHoles = holesOf[oi].Select(hl => ShiftBack(hl, ox, oy)).ToArray();
            var poly = new Polygon2d(gOuter, gHoles);
            if (poly.Area >= minArea) result.Add(poly);
        }

        result.Sort((p1, p2) =>
        {
            int cy = p1.Bounds.MinY.CompareTo(p2.Bounds.MinY);
            return cy != 0 ? cy : p1.Bounds.MinX.CompareTo(p2.Bounds.MinX);
        });
        return result;
    }

    /// <summary>Выпуклые куски разности convex \ hole (перенос из <c>CScore.Planar.PlanarPolygonOps</c>).</summary>
    public static List<Vec2d[]> SubtractFromConvex(IReadOnlyList<Vec2d> convex, IReadOnlyList<Vec2d> hole, double minArea)
    {
        var cutters = PolygonOps2d.IsConvex(hole)
            ? new List<Vec2d[]> { PolygonOps2d.EnsureCcw(hole) }
            : PolygonOps2d.TriangulateEarClip(hole);

        var pieces = new List<Vec2d[]> { PolygonOps2d.EnsureCcw(convex) };
        foreach (var cutter in cutters)
        {
            var cutterBounds = Bounds2d.FromPoints(cutter);
            var next = new List<Vec2d[]>();
            foreach (var piece in pieces)
            {
                if (!Bounds2d.FromPoints(piece).Intersects(cutterBounds)) { next.Add(piece); continue; }
                var rest = piece;
                for (int i = 0; i < cutter.Length && rest.Length >= 3; i++)
                {
                    var a = cutter[i];
                    var b = cutter[(i + 1) % cutter.Length];
                    var outside = ClipRingByHalfPlane(rest, a, b, keepLeft: false);
                    if (outside.Length >= 3 && Math.Abs(PolygonOps2d.SignedArea(outside)) >= minArea)
                        next.Add(outside);
                    rest = ClipRingByHalfPlane(rest, a, b, keepLeft: true);
                }
            }
            pieces = next;
        }
        return pieces;
    }

    static Vec2d[] ShiftAndOrient(IReadOnlyList<Vec2d> ring, double ox, double oy, bool ccw)
    {
        var arr = new Vec2d[ring.Count];
        for (int i = 0; i < ring.Count; i++) arr[i] = new(ring[i].X - ox, ring[i].Y - oy);
        double a = PolygonOps2d.SignedArea(arr);
        if ((ccw && a < 0.0) || (!ccw && a > 0.0)) Array.Reverse(arr);
        return arr;
    }

    static Vec2d[] ShiftBack(Vec2d[] ring, double ox, double oy)
    {
        var arr = new Vec2d[ring.Length];
        for (int i = 0; i < ring.Length; i++) arr[i] = new(ring[i].X + ox, ring[i].Y + oy);
        return arr;
    }

    static int Side(double f, double tol) => f > tol ? 1 : f < -tol ? -1 : 0;

    static Vec2d Cross(Vec2d p, Vec2d q, HalfPlane2d h)
    {
        double fp = h.Eval(p), fq = h.Eval(q);
        double t = fp / (fp - fq);
        return new Vec2d(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t);
    }

    static List<Vec2d[]> AssembleLoops(List<Vec2d> coords, List<(int P, int Q)> segments)
    {
        var outgoing = new Dictionary<int, List<int>>();
        for (int i = 0; i < segments.Count; i++)
        {
            if (!outgoing.TryGetValue(segments[i].P, out var list))
                outgoing[segments[i].P] = list = [];
            list.Add(i);
        }

        var used = new bool[segments.Count];
        var loops = new List<Vec2d[]>();
        for (int start = 0; start < segments.Count; start++)
        {
            if (used[start]) continue;
            var loop = new List<Vec2d>();
            int current = start;
            int startVertex = segments[start].P;
            for (int guard = 0; guard <= segments.Count; guard++)
            {
                used[current] = true;
                var (p, q) = segments[current];
                loop.Add(coords[p]);
                if (q == startVertex) break;
                if (!outgoing.TryGetValue(q, out var candidates)) break;

                int next = -1;
                double best = double.NegativeInfinity;
                double du = coords[q].X - coords[p].X;
                double dv = coords[q].Y - coords[p].Y;
                foreach (int k in candidates)
                {
                    if (used[k]) continue;
                    int r = segments[k].Q;
                    double eu = coords[r].X - coords[q].X;
                    double ev = coords[r].Y - coords[q].Y;
                    double angle = Math.Atan2(du * ev - dv * eu, du * eu + dv * ev);
                    if (angle > best) { best = angle; next = k; }
                }
                if (next < 0) break;
                current = next;
            }
            if (loop.Count >= 3) loops.Add(loop.ToArray());
        }
        return loops;
    }
}
