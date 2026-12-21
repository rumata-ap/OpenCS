using CSground.Calculations.Sp22;
using CSground.Geometry;

namespace OpenCS.Services.Ground;

/// <summary>Локальное восстановление значений в вершинах. Веер треугольников сохраняет значение в центре ячейки.</summary>
internal static class GroundCellInterpolation
{
    internal static bool Supports(FieldCell cell, GroundProbe sample)
    {
        if (cell.Holes.Length > 0 || cell.Outer.Length < 3) return false;
        int orientation = 0;
        for (int i = 0; i < cell.Outer.Length; i++)
        {
            var a = cell.Outer[i];
            var b = cell.Outer[(i + 1) % cell.Outer.Length];
            if (a == b) continue;
            int sign = Math.Sign((b.X - a.X) * (sample.Y - a.Y) - (b.Y - a.Y) * (sample.X - a.X));
            if (sign == 0 || orientation != 0 && sign != orientation) return false;
            orientation = sign;
        }
        return orientation != 0;
    }

    readonly record struct Corner(int Cell, Point2d Before, Point2d After);
    public static GroundFace[] Build(FieldCell[] cells, GroundProbe[] samples)
    {
        // Общая вершина сама по себе не доказывает связность двух участков.
        Dictionary<Point2d, List<Corner>> stars = [];
        var offsets = new int[cells.Length + 1];
        for (int i = 0; i < cells.Length; i++)
        {
            var ring = cells[i].Outer;
            int n = ring.Length - (ring[0] == ring[^1] ? 1 : 0);
            offsets[i + 1] = offsets[i] + n;
            for (int j = 0; j < n; j++)
            {
                if (!stars.TryGetValue(ring[j], out var list)) stars.Add(ring[j], list = []);
                list.Add(new(i, ring[(j + n - 1) % n], ring[(j + 1) % n]));
            }
        }
        GroundProbe Recover(Point2d p, int owner)
        {
            var star = stars[p];
            Span<bool> seen = star.Count < 64 ? stackalloc bool[star.Count] : new bool[star.Count];
            seen.Clear();
            for (int i = 0; i < star.Count; i++) seen[i] = star[i].Cell == owner;
            bool changed;
            do
            {
                changed = false;
                for (int i = 0; i < star.Count; i++)
                {
                    if (!seen[i]) continue;
                    var a = star[i];
                    for (int j = 0; j < star.Count; j++)
                    {
                        if (seen[j]) continue;
                        var b = star[j];
                        if (a.Before == b.Before || a.Before == b.After || a.After == b.Before || a.After == b.After)
                            changed = seen[j] = true;
                    }
                }
            } while (changed);
            double sum = 0, weights = 0;
            for (int i = 0; i < star.Count; i++)
            {
                if (!seen[i]) continue;
                var s = samples[star[i].Cell];
                double dx = p.X - s.X, dy = p.Y - s.Y;
                double weight = 1 / (dx * dx + dy * dy);
                sum += weight * s.Value;
                weights += weight;
            }
            return new(p.X, p.Y, sum / weights, ProbeKind.Idw, owner);
        }

        var faces = new GroundFace[offsets[^1]];
        Parallel.For(0, cells.Length, i =>
        {
            var ring = cells[i].Outer;
            int n = offsets[i + 1] - offsets[i];
            var first = Recover(ring[0], i);
            var left = first;
            for (int j = 0; j < n; j++)
            {
                var right = j + 1 == n ? first : Recover(ring[j + 1], i);
                faces[offsets[i] + j] = new(samples[i], left, right, i, true);
                left = right;
            }
        });
        return faces;
    }
}
