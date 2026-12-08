using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Поле уровней местного шага разбивки: уровень l — шаг h·2^l. Вне отметок — MaxLevel (грубо);
/// отметка — отрезок (линия излома прошлого шага) с уровнем и радиусом полосы вокруг него.</summary>
internal sealed class RefinementField(double h, int maxLevel, double scale)
{
    readonly List<(Pt A, Pt B, int Level, double Radius)> _marks = [];
    readonly Dictionary<(int, int), List<int>> _buckets = [];
    readonly double _cell = Math.Max(h, scale / 64);

    public double H { get; } = h;
    public int MaxLevel { get; } = maxLevel;
    public int Marks => _marks.Count;

    (int, int) Key(double x, double y) => ((int)Math.Floor(x / _cell), (int)Math.Floor(y / _cell));

    public void Mark(Pt a, Pt b, int level, double radius)
    {
        _marks.Add((a, b, level, radius));
        int k = _marks.Count - 1;
        var (i0, j0) = Key(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius);
        var (i1, j1) = Key(Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius);
        for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
            {
                if (!_buckets.TryGetValue((i, j), out var l)) _buckets[(i, j)] = l = [];
                l.Add(k);
            }
    }

    public int Level(Pt p)
    {
        int best = MaxLevel;
        if (_buckets.TryGetValue(Key(p.X, p.Y), out var l))
            foreach (int k in l)
            {
                var m = _marks[k];
                if (m.Level < best && Geom2D.DistanceToSegment(p, m.A, m.B) <= m.Radius) best = m.Level;
            }
        return best;
    }

    public double Step(Pt p) => H * (1 << Level(p));
}
