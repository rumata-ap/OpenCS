using CSlimit.Geometry;

namespace OpenCS.Services.Limit;

/// <summary>Контур объединения: внешний (против часовой стрелки) и отверстия (по часовой); Pieces — номера частей.</summary>
public sealed record PlanarOutline(IReadOnlyList<Pt> Outer, IReadOnlyList<IReadOnlyList<Pt>> Holes, IReadOnlyList<int> Pieces);

/// <summary>
/// Объединение непересекающихся многоугольников, касающихся по сторонам (части перекрытия после импорта, КЭ с одной
/// нагрузкой). Стороны делятся вершинами соседей, общие стороны взаимно уничтожаются, остаток сшивается в контуры.
/// Части, связанные общими сторонами, — одна компонента (касание в одной точке не связывает).
/// </summary>
public static class PlanarOutlineUnion
{
    public static (IReadOnlyList<PlanarOutline> Outlines, string? Error) Union(IReadOnlyList<IReadOnlyList<Pt>> pieces, double tol = 1e-3)
    {
        // 1. Общие вершины (сшивка в пределах tol) и части против часовой стрелки.
        var points = new List<Pt>();
        var grid = new Dictionary<(long, long), List<int>>();
        int Vertex(Pt p)
        {
            long gx = (long)Math.Floor(p.X / tol), gy = (long)Math.Floor(p.Y / tol);
            for (long i = gx - 1; i <= gx + 1; i++)
                for (long j = gy - 1; j <= gy + 1; j++)
                    if (grid.TryGetValue((i, j), out var list))
                        foreach (int k in list)
                            if ((points[k] - p).Length <= tol) return k;
            points.Add(p);
            if (!grid.TryGetValue((gx, gy), out var l)) grid[(gx, gy)] = l = [];
            l.Add(points.Count - 1);
            return points.Count - 1;
        }

        var loops = new List<int[]>();
        double piecesArea = 0;
        foreach (var raw in pieces)
        {
            var p = raw.Count > 1 && raw[0] == raw[^1] ? raw.Take(raw.Count - 1).ToList() : raw.ToList();
            double a = Geom2D.SignedArea(p);
            if (a < 0) p.Reverse();
            piecesArea += Math.Abs(a);
            var ids = new List<int>();
            foreach (var q in p)
            {
                int v = Vertex(q);
                if (ids.Count == 0 || ids[^1] != v) ids.Add(v);
            }
            if (ids.Count > 1 && ids[0] == ids[^1]) ids.RemoveAt(ids.Count - 1);
            loops.Add([.. ids]);
        }

        // 2. Стороны, разделённые вершинами, лежащими на них.
        var cell = new Dictionary<(long, long), List<int>>();
        double binSize = Math.Max(tol, Extent(points) / 256);
        for (int k = 0; k < points.Count; k++)
        {
            var key = ((long)Math.Floor(points[k].X / binSize), (long)Math.Floor(points[k].Y / binSize));
            if (!cell.TryGetValue(key, out var l)) cell[key] = l = [];
            l.Add(k);
        }
        var directed = new Dictionary<(int, int), List<int>>(); // сторона → части (с кратностью)
        for (int pi = 0; pi < loops.Count; pi++)
        {
            var loop = loops[pi];
            for (int i = 0; i < loop.Length; i++)
            {
                int a = loop[i], b = loop[(i + 1) % loop.Length];
                var chain = Split(points, cell, binSize, a, b, tol);
                for (int k = 0; k + 1 < chain.Count; k++)
                {
                    var e = (chain[k], chain[k + 1]);
                    if (!directed.TryGetValue(e, out var owners)) directed[e] = owners = [];
                    owners.Add(pi);
                }
            }
        }

        // 3. Взаимное уничтожение общих сторон; связность частей — по ним.
        var parent = Enumerable.Range(0, loops.Count).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        var remaining = new List<(int A, int B, int Piece)>();
        foreach (var ((a, b), owners) in directed)
        {
            directed.TryGetValue((b, a), out var back);
            int cancel = Math.Min(owners.Count, back?.Count ?? 0);
            for (int k = 0; k < cancel; k++) parent[Find(owners[k])] = Find(back![k]);
            for (int k = cancel; k < owners.Count; k++) remaining.Add((a, b, owners[k]));
        }

        // 4. Сшивка оставшихся сторон в контуры.
        var outgoing = new Dictionary<int, List<int>>();
        for (int k = 0; k < remaining.Count; k++)
        {
            if (!outgoing.TryGetValue(remaining[k].A, out var l)) outgoing[remaining[k].A] = l = [];
            l.Add(k);
        }
        var used = new bool[remaining.Count];
        var rings = new List<(List<Pt> Points, int Piece)>();
        for (int s = 0; s < remaining.Count; s++)
        {
            if (used[s]) continue;
            var ring = new List<int>();
            int e = s;
            while (!used[e])
            {
                used[e] = true;
                ring.Add(remaining[e].A);
                int v = remaining[e].B;
                var next = outgoing.TryGetValue(v, out var cands) ? cands.Where(c => !used[c]).ToList() : [];
                if (next.Count == 0) break;
                e = next.Count == 1 ? next[0] : Tightest(points, remaining[e].A, v, next.Select(c => (c, remaining[c].B)).ToList());
            }
            if (ring.Count >= 3) rings.Add((RemoveCollinear(ring.Select(i => points[i]).ToList(), tol), remaining[s].Piece));
        }

        // 5. Внешние контуры и отверстия по компонентам.
        var outlines = new List<PlanarOutline>();
        double unionArea = 0;
        var byComponent = rings.GroupBy(r => Find(r.Piece));
        foreach (var comp in byComponent)
        {
            var outers = comp.Where(r => Geom2D.SignedArea(r.Points) > 0).Select(r => r.Points).ToList();
            var holes = comp.Where(r => Geom2D.SignedArea(r.Points) < 0).Select(r => r.Points).ToList();
            var members = Enumerable.Range(0, loops.Count).Where(i => Find(i) == comp.Key).ToList();
            foreach (var outer in outers)
            {
                var own = holes.Where(h => Geom2D.InsideOrOn(h[0], outer, tol) && h.All(q => Geom2D.InsideOrOn(q, outer, tol))).ToList();
                unionArea += Geom2D.SignedArea(outer) + own.Sum(h => Geom2D.SignedArea(h));
                outlines.Add(new PlanarOutline(outer, own, members));
            }
        }

        if (FirstOverlap(loops.Select(l => l.Select(i => points[i]).ToList()).ToList(), tol) is var (i1, i2) && i1 >= 0)
            return ([], $"Части плиты {i1 + 1} и {i2 + 1} перекрываются.");

        double perimeter = loops.Sum(l => Enumerable.Range(0, l.Length).Sum(i => (points[l[(i + 1) % l.Length]] - points[l[i]]).Length));
        if (Math.Abs(unionArea - piecesArea) > 10 * tol * Math.Max(perimeter, 1))
            return ([], $"Части плиты перекрываются или пересекаются: площадь частей {piecesArea:F3} м², объединения {unionArea:F3} м².");
        return (outlines, null);
    }

    /// <summary>Первая пара перекрывающихся частей (стороны пересекаются собственно или вершина одной строго внутри
    /// другой, или внутренняя точка одной внутри другой — совпадающие части); (−1, −1) — перекрытий нет. Пары — по габаритам.</summary>
    static (int, int) FirstOverlap(List<List<Pt>> polys, double tol)
    {
        var box = polys.Select(p => (X0: p.Min(q => q.X), X1: p.Max(q => q.X), Y0: p.Min(q => q.Y), Y1: p.Max(q => q.Y))).ToArray();
        var order = Enumerable.Range(0, polys.Count).OrderBy(i => box[i].X0).ToArray();
        bool StrictlyInside(Pt q, List<Pt> p) => Geom2D.InsidePolygon(q, p) && Geom2D.DistanceToBoundary(q, p) > tol;
        // точка внутри части (против часовой стрелки): середина первой стороны, сдвинутая влево на 3·tol
        Pt Center(List<Pt> p)
        {
            Pt d = p[1] - p[0];
            double l = d.Length;
            return new((p[0].X + p[1].X) / 2 - 3 * tol * d.Y / l, (p[0].Y + p[1].Y) / 2 + 3 * tol * d.X / l);
        }
        for (int a = 0; a < order.Length; a++)
        {
            int i = order[a];
            for (int b = a + 1; b < order.Length && box[order[b]].X0 < box[i].X1 - tol; b++)
            {
                int j = order[b];
                if (box[j].Y0 >= box[i].Y1 - tol || box[i].Y0 >= box[j].Y1 - tol) continue;
                List<Pt> p = polys[i], q = polys[j];
                bool overlap = p.Any(v => StrictlyInside(v, q)) || q.Any(v => StrictlyInside(v, p))
                    || StrictlyInside(Center(p), q) || StrictlyInside(Center(q), p);
                for (int s = 0; !overlap && s < p.Count; s++)
                    for (int t = 0; !overlap && t < q.Count; t++)
                        overlap = Geom2D.ProperlyCross(p[s], p[(s + 1) % p.Count], q[t], q[(t + 1) % q.Count], tol);
                if (overlap) return (Math.Min(i, j), Math.Max(i, j));
            }
        }
        return (-1, -1);
    }

    static double Extent(List<Pt> p) =>
        p.Count == 0 ? 1 : Math.Max(p.Max(q => q.X) - p.Min(q => q.X), p.Max(q => q.Y) - p.Min(q => q.Y));

    /// <summary>Сторона a → b с вершинами, лежащими на ней (по порядку).</summary>
    static List<int> Split(List<Pt> points, Dictionary<(long, long), List<int>> cell, double bin, int a, int b, double tol)
    {
        Pt pa = points[a], pb = points[b], d = pb - pa;
        double len2 = Geom2D.Dot(d, d);
        var on = new List<(double T, int V)>();
        long x0 = (long)Math.Floor((Math.Min(pa.X, pb.X) - tol) / bin), x1 = (long)Math.Floor((Math.Max(pa.X, pb.X) + tol) / bin);
        long y0 = (long)Math.Floor((Math.Min(pa.Y, pb.Y) - tol) / bin), y1 = (long)Math.Floor((Math.Max(pa.Y, pb.Y) + tol) / bin);
        for (long i = x0; i <= x1; i++)
            for (long j = y0; j <= y1; j++)
                if (cell.TryGetValue((i, j), out var list))
                    foreach (int v in list)
                    {
                        if (v == a || v == b) continue;
                        if (Geom2D.DistanceToSegment(points[v], pa, pb) > tol) continue;
                        double t = Geom2D.Dot(points[v] - pa, d) / len2;
                        if (t > 0 && t < 1) on.Add((t, v));
                    }
        on.Sort((p, q) => p.T.CompareTo(q.T));
        var chain = new List<int> { a };
        foreach (var (_, v) in on) if (chain[^1] != v) chain.Add(v);
        if (chain[^1] != b) chain.Add(b);
        return chain;
    }

    /// <summary>В точке касания нескольких контуров — исходящая сторона с наименьшим поворотом по часовой стрелке от
    /// обратного входящего направления: обход держит область слева и не перескакивает на соседний контур.</summary>
    static int Tightest(List<Pt> points, int from, int at, List<(int Edge, int To)> cands)
    {
        Pt r = points[from] - points[at];
        double ar = Math.Atan2(r.Y, r.X);
        int best = cands[0].Edge;
        double bestAngle = double.MaxValue;
        foreach (var (edge, to) in cands)
        {
            Pt d = points[to] - points[at];
            double ang = ar - Math.Atan2(d.Y, d.X);
            while (ang <= 0) ang += 2 * Math.PI;
            while (ang > 2 * Math.PI) ang -= 2 * Math.PI;
            if (ang < bestAngle) { bestAngle = ang; best = edge; }
        }
        return best;
    }

    static List<Pt> RemoveCollinear(List<Pt> ring, double tol)
    {
        bool changed = true;
        while (changed && ring.Count > 3)
        {
            changed = false;
            for (int i = 0; i < ring.Count && ring.Count > 3; i++)
            {
                Pt prev = ring[(i + ring.Count - 1) % ring.Count], p = ring[i], next = ring[(i + 1) % ring.Count];
                if ((next - prev).Length > 0 && Geom2D.DistanceToSegment(p, prev, next) <= tol * 0.1
                    && Geom2D.Dot(p - prev, next - p) > 0)
                { ring.RemoveAt(i); changed = true; i--; }
            }
        }
        return ring;
    }
}
