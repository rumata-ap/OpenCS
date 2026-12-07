using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Отрезки в корзинах равной сетки — быстрый поиск ближайших.</summary>
internal sealed class SegmentIndex
{
    readonly double _cell;
    readonly Dictionary<(int, int), List<int>> _buckets = [];
    readonly List<(Pt A, Pt B)> _segs;

    public SegmentIndex(List<(Pt A, Pt B)> segs, double cell)
    {
        _segs = segs; _cell = cell;
        for (int k = 0; k < segs.Count; k++) Insert(k, 0);
    }

    (int, int) Key(double x, double y) => ((int)Math.Floor(x / _cell), (int)Math.Floor(y / _cell));

    /// <summary>Отрезок кладётся во все корзины его габарита, расширенного на pad.</summary>
    void Insert(int k, double pad)
    {
        var (a, b) = _segs[k];
        var (i0, j0) = Key(Math.Min(a.X, b.X) - pad, Math.Min(a.Y, b.Y) - pad);
        var (i1, j1) = Key(Math.Max(a.X, b.X) + pad, Math.Max(a.Y, b.Y) + pad);
        for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
            {
                if (!_buckets.TryGetValue((i, j), out var l)) _buckets[(i, j)] = l = [];
                l.Add(k);
            }
    }

    public bool AnyCloser(Pt p, double d)
    {
        int r = (int)Math.Ceiling(d / _cell);
        var (ci, cj) = Key(p.X, p.Y);
        for (int i = ci - r; i <= ci + r; i++)
            for (int j = cj - r; j <= cj + r; j++)
                if (_buckets.TryGetValue((i, j), out var l))
                    foreach (int k in l)
                        if (Geom2D.DistanceToSegment(p, _segs[k].A, _segs[k].B) < d) return true;
        return false;
    }
}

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
