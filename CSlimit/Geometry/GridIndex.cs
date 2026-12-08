namespace CSlimit.Geometry;

/// <summary>Корзины равной сетки по габаритам элементов: быстрый отбор кандидатов вблизи точки или отрезка.
/// Не потокобезопасен (общий буфер отбора) — один индекс на один поток.</summary>
internal sealed class GridIndex
{
    readonly double _cell;
    readonly Dictionary<(int, int), List<int>> _buckets = [];
    int[] _stamp = [];
    int _tick;

    public GridIndex(double cell) => _cell = cell > 0 ? cell : 1;

    (int, int) Key(double x, double y) => ((int)Math.Floor(x / _cell), (int)Math.Floor(y / _cell));

    /// <summary>Элемент id кладётся во все корзины габарита [x0, x1] × [y0, y1].</summary>
    public void Add(int id, double x0, double y0, double x1, double y1)
    {
        if (id >= _stamp.Length) Array.Resize(ref _stamp, Math.Max(id + 1, 2 * _stamp.Length));
        var (i0, j0) = Key(x0, y0);
        var (i1, j1) = Key(x1, y1);
        for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
            {
                if (!_buckets.TryGetValue((i, j), out var l)) _buckets[(i, j)] = l = [];
                l.Add(id);
            }
    }

    /// <summary>Кандидаты, чьи корзины пересекают габарит запроса; каждый — один раз. result очищается.</summary>
    public void Query(double x0, double y0, double x1, double y1, List<int> result)
    {
        result.Clear();
        if (++_tick == int.MaxValue) { Array.Clear(_stamp); _tick = 1; }
        var (i0, j0) = Key(x0, y0);
        var (i1, j1) = Key(x1, y1);
        for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
                if (_buckets.TryGetValue((i, j), out var l))
                    foreach (int id in l)
                        if (_stamp[id] != _tick) { _stamp[id] = _tick; result.Add(id); }
    }
}

/// <summary>Отрезки в корзинах: близость точки, пересечение отрезком.</summary>
internal sealed class SegmentIndex
{
    readonly IReadOnlyList<(Pt A, Pt B)> _segs;
    readonly GridIndex _grid;
    readonly List<int> _buf = [];

    public SegmentIndex(IReadOnlyList<(Pt A, Pt B)> segs, double cell)
    {
        _segs = segs;
        _grid = new GridIndex(cell);
        for (int k = 0; k < segs.Count; k++)
        {
            var (a, b) = segs[k];
            _grid.Add(k, Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }
    }

    public int Count => _segs.Count;

    /// <summary>Отрезки, габарит которых ближе d к габариту ab (кандидаты, без точной проверки).</summary>
    public List<int> Near(Pt a, Pt b, double d)
    {
        _grid.Query(Math.Min(a.X, b.X) - d, Math.Min(a.Y, b.Y) - d, Math.Max(a.X, b.X) + d, Math.Max(a.Y, b.Y) + d, _buf);
        return _buf;
    }

    public (Pt A, Pt B) this[int k] => _segs[k];

    /// <summary>Есть отрезок ближе d к точке p (строго).</summary>
    public bool AnyCloser(Pt p, double d)
    {
        foreach (int k in Near(p, p, d))
            if (Geom2D.DistanceToSegment(p, _segs[k].A, _segs[k].B) < d) return true;
        return false;
    }

    /// <summary>Есть отрезок не дальше d от точки p.</summary>
    public bool AnyWithin(Pt p, double d)
    {
        foreach (int k in Near(p, p, d))
            if (Geom2D.DistanceToSegment(p, _segs[k].A, _segs[k].B) <= d) return true;
        return false;
    }

    /// <summary>Отрезок ab пересекает какой-либо отрезок индекса во внутренней точке или его середина лежит на нём.</summary>
    public bool CrossesOrContainsMid(Pt a, Pt b, double tol)
    {
        Pt mid = 0.5 * (a + b);
        foreach (int k in Near(a, b, tol))
        {
            var (c, d) = _segs[k];
            if (Geom2D.ProperlyCross(a, b, c, d, tol) || Geom2D.DistanceToSegment(mid, c, d) <= tol) return true;
        }
        return false;
    }
}

/// <summary>Многоугольники в корзинах по габаритам: какой из них содержит точку.</summary>
internal sealed class PolygonIndex
{
    readonly IReadOnlyList<IReadOnlyList<Pt>> _polys;
    readonly (double X0, double Y0, double X1, double Y1)[] _box;
    readonly GridIndex _grid;
    readonly List<int> _buf = [];

    public PolygonIndex(IReadOnlyList<IReadOnlyList<Pt>> polys, double cell)
    {
        _polys = polys;
        _box = new (double, double, double, double)[polys.Count];
        _grid = new GridIndex(cell);
        for (int k = 0; k < polys.Count; k++)
        {
            var p = polys[k];
            _box[k] = (p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X), p.Max(q => q.Y));
            _grid.Add(k, _box[k].X0, _box[k].Y0, _box[k].X1, _box[k].Y1);
        }
    }

    List<int> Candidates(Pt p, double pad)
    {
        _grid.Query(p.X - pad, p.Y - pad, p.X + pad, p.Y + pad, _buf);
        _buf.RemoveAll(k => p.X < _box[k].X0 - pad || p.X > _box[k].X1 + pad || p.Y < _box[k].Y0 - pad || p.Y > _box[k].Y1 + pad);
        return _buf;
    }

    /// <summary>Точка строго внутри какого-либо многоугольника (луч, чётность).</summary>
    public bool AnyInside(Pt p)
    {
        foreach (int k in Candidates(p, 0)) if (Geom2D.InsidePolygon(p, _polys[k])) return true;
        return false;
    }

    /// <summary>Точка внутри или на контуре (в пределах tol) какого-либо многоугольника.</summary>
    public bool AnyInsideOrOn(Pt p, double tol)
    {
        foreach (int k in Candidates(p, tol)) if (Geom2D.InsideOrOn(p, _polys[k], tol)) return true;
        return false;
    }

    /// <summary>Сумма values[k] по многоугольникам, строго содержащим точку (по возрастанию k).</summary>
    public double SumInside(Pt p, double[] values)
    {
        var c = Candidates(p, 0);
        c.Sort();
        double s = 0;
        foreach (int k in c) if (Geom2D.InsidePolygon(p, _polys[k])) s += values[k];
        return s;
    }

    /// <summary>Наибольший номер многоугольника, строго содержащего точку; −1 — ни одного.</summary>
    public int LastInside(Pt p)
    {
        int best = -1;
        foreach (int k in Candidates(p, 0)) if (k > best && Geom2D.InsidePolygon(p, _polys[k])) best = k;
        return best;
    }
}
