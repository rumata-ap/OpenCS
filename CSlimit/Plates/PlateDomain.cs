using CSlimit.Geometry;

namespace CSlimit.Plates;

/// <summary>Участок контура: Loop = 0 — внешний, k ≥ 1 — отверстие k.</summary>
internal readonly record struct LoopEdge(Pt A, Pt B, EdgeSupport Support, int Loop);

/// <summary>Область плиты: внешний контур минус отверстия.</summary>
internal sealed class PlateDomain
{
    public IReadOnlyList<Pt> Outer { get; }
    public IReadOnlyList<IReadOnlyList<Pt>> Holes { get; }
    public IReadOnlyList<LoopEdge> LoopEdges { get; }
    /// <summary>Диагональ габарита внешнего контура, м.</summary>
    public double Scale { get; }
    /// <summary>Геометрический допуск: 1e-9·Scale.</summary>
    public double Tol { get; }

    public PlateDomain(PlateLimitModel m)
    {
        Outer = m.Outer.Points;
        Holes = m.Holes.Select(h => h.Points).ToList();
        var edges = new List<LoopEdge>();
        void AddLoop(PlateLoop loop, int index)
        {
            for (int i = 0; i < loop.Points.Count; i++)
                edges.Add(new LoopEdge(loop.Points[i], loop.Points[(i + 1) % loop.Points.Count], loop.Edges[i], index));
        }
        AddLoop(m.Outer, 0);
        for (int k = 0; k < m.Holes.Count; k++) AddLoop(m.Holes[k], k + 1);
        LoopEdges = edges;
        double w = Outer.Max(p => p.X) - Outer.Min(p => p.X), h = Outer.Max(p => p.Y) - Outer.Min(p => p.Y);
        Scale = Math.Sqrt(w * w + h * h);
        Tol = 1e-9 * Scale;
        _loopIndex = new(() => new SegmentIndex(edges.Select(e => (e.A, e.B)).ToList(), Math.Max(Scale / 128, 1e-9)));
    }

    /// <summary>Индекс сторон контура (номер — как в LoopEdges); строится при первом обращении.
    /// Не потокобезопасен — PlateDomain создаётся на каждую разбивку.</summary>
    readonly Lazy<SegmentIndex> _loopIndex;
    internal SegmentIndex LoopIndex => _loopIndex.Value;

    /// <summary>Есть сторона контура ближе d (строго).</summary>
    public bool NearLoops(Pt p, double d) => LoopIndex.AnyCloser(p, d);

    public double DistanceToLoops(Pt p)
    {
        double d = double.PositiveInfinity;
        foreach (var e in LoopEdges) d = Math.Min(d, Geom2D.DistanceToSegment(p, e.A, e.B));
        return d;
    }

    /// <summary>Строго внутри плиты: не на контуре и не в отверстии.</summary>
    public bool ContainsStrict(Pt p) =>
        Geom2D.InsidePolygon(p, Outer) && !Holes.Any(h => Geom2D.InsidePolygon(p, h)) && !LoopIndex.AnyWithin(p, Tol);

    /// <summary>Внутри или на контуре (внешнем и отверстий).</summary>
    public bool ContainsClosed(Pt p) =>
        Geom2D.InsideOrOn(p, Outer, Tol)
        && !Holes.Any(h => Geom2D.InsidePolygon(p, h) && Geom2D.DistanceToBoundary(p, h) > Tol);

    /// <summary>Части отрезка ab строго внутри плиты (части на контуре отбрасываются).</summary>
    public List<(Pt A, Pt B)> Clip(Pt a, Pt b) => Clip(a, b, closed: false);

    /// <summary>Части отрезка ab внутри плиты или на её контуре.</summary>
    public List<(Pt A, Pt B)> ClipClosed(Pt a, Pt b) => Clip(a, b, closed: true);

    List<(Pt A, Pt B)> Clip(Pt a, Pt b, bool closed)
    {
        double len = (b - a).Length;
        var pieces = new List<(Pt, Pt)>();
        if (len <= Tol) return pieces;
        var ts = new List<double> { 0, 1 };
        foreach (var e in LoopEdges)
        {
            if (Geom2D.LineIntersection(a, b, e.A, e.B, out double t, out double u)
                && t > 0 && t < 1 && u >= -1e-12 && u <= 1 + 1e-12)
                ts.Add(t);
            foreach (var v in new[] { e.A, e.B })
                if (Geom2D.DistanceToSegment(v, a, b) <= Tol)
                    ts.Add(Math.Clamp(Geom2D.Dot(v - a, b - a) / (len * len), 0, 1));
        }
        ts.Sort();
        var uniq = new List<double>();
        foreach (double t in ts)
            if (uniq.Count == 0 || (t - uniq[^1]) * len > Tol) uniq.Add(t);
        for (int i = 0; i + 1 < uniq.Count; i++)
        {
            Pt p = a + uniq[i] * (b - a), q = a + uniq[i + 1] * (b - a);
            if (closed ? ContainsClosed(0.5 * (p + q)) : ContainsStrict(0.5 * (p + q))) pieces.Add((p, q));
        }
        return pieces;
    }
}
