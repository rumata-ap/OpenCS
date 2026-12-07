using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Стороны с ненулевым поворотом одного знака сшиваются в ломаные через вершины степени 2.</summary>
internal static class YieldLineExtractor
{
    public static List<YieldLine> Extract(PlateLimitMesh mesh, double[] rotation, double[] work)
    {
        var lines = new List<YieldLine>();
        double max = rotation.Select(Math.Abs).DefaultIfEmpty(0).Max();
        if (max <= 0) return lines;
        double cut = 1e-6 * max, total = work.Sum();

        foreach (int sign in new[] { +1, -1 })
        {
            var adj = new Dictionary<int, List<int>>();
            void Link(int v, int e) { if (!adj.TryGetValue(v, out var l)) adj[v] = l = []; l.Add(e); }
            for (int e = 0; e < rotation.Length; e++)
                if (sign * rotation[e] > cut) { Link(mesh.Edges[e].A, e); Link(mesh.Edges[e].B, e); }

            var used = new HashSet<int>();
            var starts = adj.Keys.Where(v => adj[v].Count != 2).Concat(adj.Keys).ToList(); // концы и развилки, затем замкнутые
            foreach (int start in starts)
                foreach (int e0 in adj[start])
                {
                    if (used.Contains(e0)) continue;
                    var pts = new List<Pt> { mesh.Vertices[start] };
                    var chain = new List<int>();
                    int v = start, e = e0;
                    while (true)
                    {
                        used.Add(e); chain.Add(e);
                        v = mesh.Edges[e].A == v ? mesh.Edges[e].B : mesh.Edges[e].A;
                        pts.Add(mesh.Vertices[v]);
                        if (adj[v].Count != 2) break;
                        int next = adj[v][0] == e ? adj[v][1] : adj[v][0];
                        if (used.Contains(next)) break;
                        e = next;
                    }
                    double len = 0, rotLen = 0, rotMax = 0, w = 0;
                    foreach (int k in chain)
                    {
                        double l = (mesh.Vertices[mesh.Edges[k].B] - mesh.Vertices[mesh.Edges[k].A]).Length;
                        len += l; rotLen += l * Math.Abs(rotation[k]); rotMax = Math.Max(rotMax, Math.Abs(rotation[k])); w += work[k];
                    }
                    lines.Add(new YieldLine(sign, pts, len, rotLen / len, rotMax, w, total > 0 ? w / total : 0));
                }
        }
        return lines.OrderByDescending(l => l.Work).ToList();
    }
}
