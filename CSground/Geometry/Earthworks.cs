using CSgeometry;

namespace CSground.Geometry;

/// <summary>Площадь покрытия и геометрические объёмы в м² и м³.</summary>
public readonly record struct EarthVolume(double Area, double Cut, double Fill)
{
    public double Balance => Fill - Cut;
    public static EarthVolume operator +(EarthVolume a, EarthVolume b) =>
        new(a.Area + b.Area, a.Cut + b.Cut, a.Fill + b.Fill);
}

public sealed record EarthCell(double X, double Y, EarthVolume Volume)
{
    public double MeanDepth => Volume.Cut / Volume.Area;
}
internal sealed record PitFace(Vec2d[] Ring, Vec2d Origin, Vec2d Normal);
public sealed record EarthPatch(Vec2d[] Ring, int Sign);
public sealed record EarthMap(EarthVolume Total, double Uncovered, double Step,
    IReadOnlyList<EarthCell> Cells, IReadOnlyList<EarthPatch> Patches,
    IReadOnlyDictionary<Vec2d, double> Marks)
{
    public Polygon2d? Floor { get; init; }
    /// <summary>Открытые части объединённого дна, сгруппированные по отметкам.</summary>
    public Vec2d[][][] FloorGroups { get; init; } = [];
    public List<(Vec2d A, Vec2d B)> Crest { get; init; } = [];
    public double MaxDepth { get; init; }
    public IReadOnlyList<EarthPatch> DepthBands { get; init; } = [];
    public double SlopeCut { get; init; }
    public bool IncompleteSlopes { get; init; }

    public bool Overlaps(EarthMap other)
    {
        var index = new SpatialIndex2d<Vec2d[]>();
        foreach (var p in other.Patches.Where(p => p.Sign < 0))
            index.Insert(Bounds2d.FromPoints(p.Ring), p.Ring);
        index.Build();
        foreach (var p in Patches.Where(p => p.Sign < 0))
            foreach (var q in index.Query(Bounds2d.FromPoints(p.Ring)))
                if (Math.Abs(PolygonOps2d.SignedArea(PolygonClip2d.ClipRingByConvex(p.Ring, q))) > 1e-8)
                    return true;
        return false;
    }
}

/// <summary>Пересечение двух независимых сеток либо выемка до горизонтального дна.</summary>
public static class Earthworks
{
    const double MinArea = 1e-10;
    static Vec2d[] Ring(Triangle2d t) => [new(t.A.X,t.A.Y), new(t.B.X,t.B.Y), new(t.C.X,t.C.Y)];

    static double Area(SurfaceMesh mesh) => mesh.Triangles.Sum(t =>
    {
        var p = Ring(t);
        return Math.Abs((p[1]-p[0]).Cross(p[2]-p[0])) / 2;
    });

    public static EarthMap Grade(SurfaceMesh natural, SurfaceMesh design, double step, Polygon2d? limit = null) =>
        Calculate(natural, design, limit, 0, step);

    /// <summary>Только выемка. Участки ниже дна входят в покрытие с нулевым объёмом.</summary>
    public static EarthMap Pit(SurfaceMesh source, Polygon2d limit, double bottom, double step,
        double margin = 0, double slope = 0, bool footprintOnly = false)
        => Calculate(source, null, Floor(limit, margin, slope), bottom, step, slope, footprintOnly);

    /// <summary>Отметка границы выемки по тем же граням, что и на картограмме.</summary>
    internal static Func<Vec2d, double?> CutSurface(Polygon2d floor, double bottom, double slope, SurfaceMesh? source,
        List<Polygon2d> slopes)
    {
        if (slope == 0) return p => floor.Covers(p) ? bottom : null;
        if (source == null) throw new ArgumentException(nameof(source));
        var faces = Faces(floor, Reach(source, bottom, slope)).ToArray();
        slopes.AddRange(faces.Select(f => new Polygon2d(f.Ring,null,true)));
        return p =>
        {
            if (floor.Covers(p)) return bottom;
            var face = faces.FirstOrDefault(f => Predicates2d.LocateInRing(f.Ring, p) != Location2d.Exterior);
            return face == null ? null : bottom + face.Normal.Dot(p - face.Origin) / slope;
        };
    }

    internal static Polygon2d Floor(Polygon2d limit, double margin, double slope)
    {
        if (!double.IsFinite(margin) || margin < 0 || !double.IsFinite(slope) || slope < 0)
            throw new ArgumentOutOfRangeException(nameof(margin));
        if (!limit.IsValid() || limit.IsEmpty) throw new ArgumentException(nameof(limit));
        var floor = new Polygon2d(limit.Outer, limit.Holes, true);
        if (margin > 0)
            floor = new(Offset(floor.Outer, margin), floor.Holes.Select(h => Offset(h, margin)).ToArray(), true);
        if (!floor.IsValid() || floor.IsEmpty) throw new ArgumentException(nameof(margin));
        return floor;
    }

    static double Reach(SurfaceMesh source, double bottom, double slope) =>
        slope == 0 ? 0 : slope * Math.Max(0, source.Triangles
            .Select(t => Math.Max(t.Za, Math.Max(t.Zb,t.Zc))).DefaultIfEmpty(bottom).Max() - bottom);

    /// <summary>Линии выемки и бровки в координатах разреза. Разрывы съёмки остаются пустыми.</summary>
    public static (TerrainSegment[] Lines, (double D, double Z)[] Crests) PitProfile(
        SurfaceMesh source, Polygon2d limit, double bottom, double margin, double slope, IReadOnlyList<Point2d> path)
    {
        if (!double.IsFinite(bottom)) throw new ArgumentOutOfRangeException(nameof(bottom));
        var floor = Floor(limit, margin, slope);
        var faces = Faces(floor, Reach(source, bottom, slope)).ToArray();
        var lines = new List<TerrainSegment>();
        var crests = new List<(double D, double Z)>();
        const double eps = 1e-8;
        double distance = 0;
        for (int i = 1; i < path.Count; i++)
        {
            var a = new Vec2d(path[i-1].X, path[i-1].Y);
            var delta = new Vec2d(path[i].X, path[i].Y) - a;
            double length = delta.Length;
            if (length < 1e-10) continue;
            Vec2d At(double d) => a + delta * (d / length);

            // Между пересечениями с рёбрами и границами треугольников обе отметки линейны.
            var cuts = new SortedSet<double>();
            foreach (var ring in floor.Holes.Prepend(floor.Outer).Concat(faces.Select(f => f.Ring)))
                for (int j = 0; j < ring.Length; j++)
                {
                    var p = ring[j] - a;
                    var q = ring[(j+1)%ring.Length] - a;
                    double u = delta.Cross(p), v = delta.Cross(q);
                    if (Math.Abs(u) <= eps*length) cuts.Add(delta.Dot(p)/length);
                    if (u*v < 0) cuts.Add(delta.Dot(p + (q-p)*(u/(u-v)))/length);
                }
            foreach (var t in TerrainProfile.Trace(source, [path[i-1], path[i]]))
            {
                double Ground(double d) => t.Z0 + (t.Z1-t.Z0)*((d-t.D0)/(t.D1-t.D0));
                double start = t.D0;
                foreach (double end in cuts.GetViewBetween(t.D0,t.D1).Append(t.D1))
                {
                    double left = start, right = end;
                    start = end;
                    if (right-left < eps) continue;
                    var mid = At((left+right)/2);
                    PitFace? face = null;
                    if (!floor.Covers(mid))
                    {
                        face = faces.FirstOrDefault(f => Predicates2d.LocateInRing(f.Ring,mid) != Location2d.Exterior);
                        if (face == null) continue;
                    }
                    double Z(double d) => face == null ? bottom : bottom + face.Normal.Dot(At(d)-face.Origin)/slope;
                    double h0 = Ground(left)-Z(left), h1 = Ground(right)-Z(right);
                    if (Math.Max(h0,h1) <= eps) continue;
                    if (h0 < 0) left += (right-left)*h0/(h0-h1);
                    else if (h1 < 0) right -= (right-left)*h1/(h1-h0);
                    if (right-left < eps) continue;
                    lines.Add(new(distance+left,Z(left),distance+right,Z(right)));
                    Mark(left);
                    Mark(right);

                    void Mark(double d)
                    {
                        double top = Ground(d), station = distance+d;
                        if (top-Z(d) > eps)
                        {
                            if (slope != 0 || floor.DistanceToBoundary(At(d)) > eps) return;
                            lines.Add(new(station,bottom,station,top));
                        }
                        if (!crests.Any(c => Math.Abs(c.D-station) < eps)) crests.Add((station,top));
                    }
                }
            }
            distance += length;
        }
        return (lines.Distinct().OrderBy(s => s.D0).ToArray(), crests.OrderBy(c => c.D).ToArray());
    }

    static Vec2d Normal(Vec2d a, Vec2d b) => new Vec2d(b.Y-a.Y, a.X-b.X).Normalized();

    // Пересечение параллельно сдвинутых смежных прямых. Смена топологии требует другого контура.
    static Vec2d[] Offset(Vec2d[] ring, double distance)
    {
        int n = ring.Length;
        var result = new Vec2d[n];
        for (int i = 0; i < n; i++)
        {
            var a = Normal(ring[(i+n-1)%n], ring[i]);
            var b = Normal(ring[i], ring[(i+1)%n]);
            result[i] = ring[i] + (a+b)*(distance/(1+a.Dot(b)));
            if (!result[i].IsFinite) throw new ArgumentException("margin");
        }
        for (int i = 0; i < n; i++)
        {
            int j = (i+1)%n;
            if ((result[j]-result[i]).Dot(ring[j]-ring[i]) <= 0) throw new ArgumentException("margin");
        }
        if (!new Polygon2d(result).IsValid()) throw new ArgumentException("margin");
        return result;
    }

    static IEnumerable<PitFace> Faces(Polygon2d floor, double reach)
    {
        if (reach <= 0) yield break;
        foreach (var ring in floor.Holes.Prepend(floor.Outer))
        {
            // В выпуклом внутреннем дворе откос заканчивается на биссектрисе ближайших стенок.
            bool courtyard = ring != floor.Outer && PolygonOps2d.IsConvex(ring);
            var top = courtyard ? null : Offset(ring, reach);
            for (int i = 0; i < ring.Length; i++)
            {
                int j = (i+1)%ring.Length;
                var a = ring[i]; var b = ring[j];
                var normal = Normal(a,b);
                Vec2d[] face;
                if (top != null) face = [a,b,top[j],top[i]];
                else
                {
                    face = Split(ring, p => reach - normal.Dot(p-a), 1);
                    for (int k = 0; k < ring.Length && face.Length >= 3; k++)
                    {
                        if (k == i) continue;
                        var c = ring[k];
                        var inward = Normal(c, ring[(k+1)%ring.Length]);
                        face = Split(face, p => inward.Dot(p-c) - normal.Dot(p-a), 1);
                    }
                }
                if (face.Length >= 3) yield return new(face,a,normal);
            }
        }
    }

    public sealed record Excavation(Polygon2d Boundary, double Bottom, double Margin = 0, double Slope = 0);
    sealed record Plane(Vec2d[] Ring, int Owner, Func<Vec2d,double> Level, bool Side);

    static List<Vec2d[]> Pieces(Polygon2d polygon)
    {
        var pieces = PolygonOps2d.IsConvex(polygon.Outer)
            ? new List<Vec2d[]> { polygon.Outer } : PolygonOps2d.TriangulateEarClip(polygon.Outer);
        foreach (var hole in polygon.Holes)
            pieces = pieces.SelectMany(p => PolygonClip2d.SubtractFromConvex(p, hole, MinArea)).ToList();
        return pieces;
    }

    // На каждой грани вырезаем участки, где другая грань ниже. При совпадении
    // плоскостей приоритет имеет первый вариант. Линия равенства разрезает оба откоса.
    static Plane[] Envelope(List<Plane> planes)
    {
        var index = new SpatialIndex2d<Plane>();
        foreach (var f in planes) index.Insert(Bounds2d.FromPoints(f.Ring), f);
        index.Build();
        var result = new List<Plane>[planes.Count];
        Parallel.For(0, planes.Count, i =>
        {
            var f = planes[i];
            List<Vec2d[]> pieces = [f.Ring];
            foreach (var g in index.Query(Bounds2d.FromPoints(f.Ring)))
            {
                if (f.Owner == g.Owner) continue;
                var overlap = PolygonClip2d.ClipRingByConvex(f.Ring, g.Ring);
                if (Math.Abs(PolygonOps2d.SignedArea(overlap)) <= MinArea) continue;
                double Difference(Vec2d p) => f.Level(p) - g.Level(p);
                if (overlap.All(p => Math.Abs(Difference(p)) < 1e-9))
                {
                    if (f.Owner < g.Owner) continue;
                }
                else overlap = Split(overlap, Difference, 1);
                if (Math.Abs(PolygonOps2d.SignedArea(overlap)) <= MinArea) continue;
                pieces = pieces.SelectMany(r => PolygonClip2d.SubtractFromConvex(r, overlap, MinArea)).ToList();
                if (pieces.Count == 0) break;
            }
            result[i] = pieces.Select(r => f with { Ring = r }).ToList();
        });
        return result.SelectMany(x => x).ToArray();
    }

    static List<Plane> Planes(IReadOnlyList<Excavation> pits, SurfaceMesh? source)
    {
        if (pits.Count == 0) throw new ArgumentException(nameof(pits));
        var planes = new List<Plane>();
        for (int i = 0; i < pits.Count; i++)
        {
            var pit = pits[i];
            if (!double.IsFinite(pit.Bottom)) throw new ArgumentException(nameof(pits));
            var floor = Floor(pit.Boundary, pit.Margin, pit.Slope);
            foreach (var piece in Pieces(floor))
                planes.Add(new(piece, i, _ => pit.Bottom, false));
            if (source == null) continue;
            foreach (var face in Faces(floor, Reach(source, pit.Bottom, pit.Slope)))
                planes.Add(new(face.Ring, i, p => pit.Bottom + face.Normal.Dot(p-face.Origin)/pit.Slope, true));
        }
        return planes;
    }

    /// <summary>Непересекающиеся выпуклые части объединённого дна с учётом дворов.</summary>
    public static Vec2d[][] FloorUnion(IReadOnlyList<Excavation> pits) =>
        Envelope(Planes(pits, null)).Select(p => p.Ring).ToArray();

    /// <summary>Суммарная выемка от одной поверхности до нижней из действующих граней.</summary>
    public static EarthMap Union(SurfaceMesh source, IReadOnlyList<Excavation> pits, double step)
    {
        var planes = Planes(pits, source);
        var lower = Envelope(planes);
        var floors = Envelope(planes.Where(p => !p.Side).ToList());
        var map = Calculate(source, null, null, 0, step, merged: lower);
        // Более глубокий откос может пройти через чужое дно. Покрытие дна проверяем независимо.
        var coverage = Calculate(source, null, null, 0, step, footprintOnly: true, merged: floors);
        return map with
        {
            Uncovered = coverage.Uncovered,
            FloorGroups = lower.Where(f => !f.Side).GroupBy(f => pits[f.Owner].Bottom)
                .Select(g => g.Select(f => f.Ring).ToArray()).ToArray()
        };
    }

    static EarthMap Calculate(SurfaceMesh source, SurfaceMesh? target, Polygon2d? limit, double bottom, double step, double slope = 0, bool footprintOnly = false, Plane[]? merged = null)
    {
        if (!(step > 0 && double.IsFinite(step))) throw new ArgumentOutOfRangeException(nameof(step));
        if (!double.IsFinite(bottom)) throw new ArgumentOutOfRangeException(nameof(bottom));
        if (limit != null && (!limit.IsValid() || limit.IsEmpty)) throw new ArgumentException(nameof(limit));

        var index = new SpatialIndex2d<Triangle2d>();
        if (target != null)
        {
            foreach (var t in target.Triangles) index.Insert(Bounds2d.FromPoints(Ring(t)), t);
            index.Build();
        }

        var windows = new SpatialIndex2d<Vec2d[]>();
        if (limit != null)
        {
            var pieces = PolygonOps2d.TriangulateEarClip(limit.Outer);
            foreach (var hole in limit.Holes)
                pieces = pieces.SelectMany(p => PolygonClip2d.SubtractFromConvex(p, hole, MinArea)).ToList();
            foreach (var piece in pieces) windows.Insert(Bounds2d.FromPoints(piece), piece);
            windows.Build();
        }

        double reach = Reach(source, bottom, slope);
        var faces = new SpatialIndex2d<PitFace>();
        double envelope = 0;
        if (reach > 0)
            foreach (var face in Faces(limit!, reach))
            {
                faces.Insert(Bounds2d.FromPoints(face.Ring),face);
                envelope += Math.Abs(PolygonOps2d.SignedArea(face.Ring));
            }
        faces.Build();
        var unionIndex = new SpatialIndex2d<Plane>();
        double floorArea = 0;
        if (merged != null)
            foreach (var plane in merged)
            {
                unionIndex.Insert(Bounds2d.FromPoints(plane.Ring), plane);
                double area = Math.Abs(PolygonOps2d.SignedArea(plane.Ring));
                if (plane.Side) envelope += area;
                else floorArea += area;
            }
        unionIndex.Build();
        var sides = new List<(Vec2d[] Ring, Func<Vec2d,double> Height)>[source.Triangles.Count];
        var parts = new List<(Vec2d[] Ring, Func<Vec2d,double> Height)>[source.Triangles.Count];
        Parallel.For(0, parts.Length, i =>
        {
            var a = source.Triangles[i];
            var ring = Ring(a);
            var bounds = Bounds2d.FromPoints(ring);
            var list = parts[i] = [];
            var side = sides[i] = [];
            if (merged != null)
            {
                foreach (var plane in unionIndex.Query(bounds))
                {
                    var piece = PolygonClip2d.ClipRingByConvex(ring,plane.Ring);
                    if (piece.Length < 3) continue;
                    double Depth(Vec2d p)
                    {
                        double h = plane.Level(p) - Z(a,p);
                        return Math.Abs(h) < 1e-9 ? 0 : h;
                    }
                    (plane.Side ? side : list).Add((piece,Depth));
                }
                return;
            }
            if (reach > 0)
                foreach (var face in faces.Query(bounds))
                {
                    var piece = PolygonClip2d.ClipRingByConvex(ring,face.Ring);
                    if (piece.Length < 3) continue;
                    double Depth(Vec2d p)
                    {
                        double h = bottom + face.Normal.Dot(p-face.Origin)/slope - Z(a,p);
                        return Math.Abs(h) < 1e-9 ? 0 : h;
                    }
                    side.Add((piece,Depth));
                }
            if (limit != null && !limit.Bounds.Intersects(bounds)) return;
            void Add(Vec2d[] polygon, Triangle2d? b)
            {
                if (polygon.Length < 3) return;
                double Height(Vec2d p)
                {
                    double h = (b == null ? bottom : Z(b,p)) - Z(a,p);
                    return Math.Abs(h) < 1e-10 ? 0 : h;
                }
                if (limit == null) list.Add((polygon, Height));
                else foreach (var window in windows.Query(Bounds2d.FromPoints(polygon)))
                {
                    var piece = PolygonClip2d.ClipRingByConvex(polygon, window);
                    if (piece.Length >= 3) list.Add((piece, Height));
                }
            }
            if (target == null) Add(ring, null);
            else foreach (var b in index.Query(bounds)) Add(PolygonClip2d.ClipRingByConvex(ring, Ring(b)), b);
        });

        var total = new EarthVolume();
        var patches = new List<EarthPatch>();
        var depths = new List<(Vec2d[] Ring, Func<Vec2d,double> Height)>();
        double maxDepth = 0;
        var cells = new Dictionary<Vec2d, EarthVolume>();
        var marks = new Dictionary<Vec2d,double>();
        foreach (var (polygon, height) in parts.SelectMany(x => x))
        {
            bool cut = polygon.Any(p => height(p) < 0);
            bool fill = polygon.Any(p => height(p) > 0);
            if (cut && fill)
            {
                Accumulate(Split(polygon, height, -1), height, -1);
                Accumulate(Split(polygon, height, 1), height, target == null ? 0 : 1);
            }
            else Accumulate(polygon, height, cut ? -1 : fill && target != null ? 1 : 0);
        }

        double baseArea = total.Area, baseCut = total.Cut;
        var crest = new List<(Vec2d A, Vec2d B)>();
        foreach (var (polygon,height) in sides.SelectMany(x => x))
        {
            envelope -= Math.Abs(PolygonOps2d.SignedArea(polygon));
            if (!polygon.Any(p => height(p) < 0)) continue;
            var cut = Split(polygon,height,-1);
            for (int i = 0; i < cut.Length; i++)
            {
                var a = cut[i]; var b = cut[(i+1)%cut.Length];
                if (height(a) == 0 && height(b) == 0 && a.DistanceTo(b) > 1e-8)
                    crest.Add((a,b));
            }
            Accumulate(cut,height,-1);
        }

        // Полосы ограничены изолиниями глубины на каждой плоской грани.
        var bands = new List<EarthPatch>();
        foreach (var (polygon,height) in depths)
        {
            var rest = polygon;
            for (int level = 1; level <= 5 && rest.Length >= 3; level++)
            {
                double Difference(Vec2d p) => height(p) + maxDepth * level / 5;
                if (level == 5 || rest.All(p => Difference(p) >= 0))
                {
                    bands.Add(new(rest,-level));
                    break;
                }
                if (!rest.Any(p => Difference(p) > 0)) continue;
                bands.Add(new(Split(rest,Difference,1),-level));
                rest = Split(rest,Difference,-1);
            }
        }

        // Для площадки без границы работ непокрытая часть — симметрическая разность сеток.
        double missing = merged != null ? floorArea - baseArea : limit != null ? limit.Area - baseArea : Area(source) + Area(target!) - 2 * total.Area;
        return new(total, Math.Max(0, missing), step,
            cells.OrderByDescending(c => c.Key.Y).ThenBy(c => c.Key.X)
                .Select(c => new EarthCell(c.Key.X,c.Key.Y,c.Value)).ToArray(), patches, marks)
        {
            MaxDepth = maxDepth, DepthBands = bands,
            Floor = target == null ? limit : null, Crest = crest,
            SlopeCut = total.Cut - baseCut, IncompleteSlopes = envelope > 1e-6
        };

        void Accumulate(Vec2d[] ring, Func<Vec2d,double> height, int sign)
        {
            var v = Integrate(ring, height, sign);
            if (v.Area <= MinArea) return;
            total += v;
            patches.Add(new(ring, sign));
            if (footprintOnly) return;
            if (target == null && sign < 0)
            {
                depths.Add((ring,height));
                maxDepth = Math.Max(maxDepth,-ring.Min(height));
            }
            var box = Bounds2d.FromPoints(ring);
            double x0 = Math.Floor(box.MinX / step), y0 = Math.Floor(box.MinY / step);
            double nx = Math.Ceiling(box.MaxX / step) - x0, ny = Math.Ceiling(box.MaxY / step) - y0;
            if (!(nx * ny <= 250000)) throw new ArgumentOutOfRangeException(nameof(step));
            for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                double x = (x0+i)*step, y = (y0+j)*step, u = (x0+i+1)*step, w = (y0+j+1)*step;
                Vec2d[] square = [new(x,y),new(u,y),new(u,w),new(x,w)];
                var clipped = PolygonClip2d.ClipRingByConvex(ring, square);
                var part = Integrate(clipped, height, sign);
                if (part.Area <= MinArea) continue;
                cells[square[0]] = cells.GetValueOrDefault(square[0]) + part;
                if (cells.Count > 250000) throw new ArgumentOutOfRangeException(nameof(step));
                foreach (var node in square)
                    if (clipped.Any(p => p.DistanceSquaredTo(node) < 1e-16))
                        marks[node] = merged == null ? (sign == 0 ? 0 : height(node)) : Math.Min(marks.GetValueOrDefault(node), height(node));
            }
        }
    }

    static double Z(Triangle2d t, Vec2d p)
    {
        var ab = new Vec2d(t.B.X-t.A.X,t.B.Y-t.A.Y);
        var ac = new Vec2d(t.C.X-t.A.X,t.C.Y-t.A.Y);
        var ap = p - new Vec2d(t.A.X,t.A.Y);
        return t.Za + ((t.Zb-t.Za)*ap.Cross(ac) + (t.Zc-t.Za)*ab.Cross(ap)) / ab.Cross(ac);
    }

    static Vec2d[] Split(Vec2d[] ring, Func<Vec2d,double> height, int sign)
    {
        var result = new List<Vec2d>();
        var a = ring[^1];
        foreach (var b in ring)
        {
            double ha = height(a), hb = height(b);
            if (ha * hb < 0) result.Add(a + (b-a)*(ha/(ha-hb)));
            if (hb * sign >= 0) result.Add(b);
            a = b;
        }
        return result.ToArray();
    }

    static EarthVolume Integrate(Vec2d[] ring, Func<Vec2d,double> height, int sign)
    {
        double area = 0, volume = 0;
        for (int i = 2; i < ring.Length; i++)
        {
            var a = ring[0]; var b = ring[i-1]; var c = ring[i];
            double s = Math.Abs((b-a).Cross(c-a)) / 2;
            area += s;
            volume += s * (height(a)+height(b)+height(c)) / 3;
        }
        return new(area, sign < 0 ? Math.Max(0,-volume) : 0, sign > 0 ? Math.Max(0,volume) : 0);
    }
}
