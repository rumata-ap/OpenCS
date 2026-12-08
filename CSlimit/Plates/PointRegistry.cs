using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Реестр точек разбивки со слиянием совпадающих (в пределах tol).</summary>
internal sealed class PointRegistry(double tol)
{
    readonly Dictionary<(long, long), List<int>> _cells = [];
    readonly double _cell = 4 * tol;
    public List<Pt> Points { get; } = [];

    (long, long) Key(Pt p) => ((long)Math.Floor(p.X / _cell), (long)Math.Floor(p.Y / _cell));

    public int? Find(Pt p)
    {
        var (kx, ky) = Key(p);
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                if (_cells.TryGetValue((kx + dx, ky + dy), out var list))
                    foreach (int i in list)
                        if ((Points[i] - p).Length <= tol) return i;
        return null;
    }

    public int Get(Pt p) => Find(p) is int i ? i : Add(p);

    /// <summary>Добавить без слияния (точки заведомо различны) — номер совпадает с порядком добавления.</summary>
    public int Add(Pt p)
    {
        Points.Add(p);
        var key = Key(p);
        if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = [];
        list.Add(Points.Count - 1);
        return Points.Count - 1;
    }
}
