using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Loads;

namespace CSground.Interpolation;

/// <summary>Три состояния одной вертикали. Подготовка хранится отдельно от ИГЭ.</summary>
public sealed record DesignColumn(VirtualBorehole Natural, VirtualBorehole Excavated,
    VirtualBorehole Final, GroundWork? Preparation, double? PreparationTop, GroundWork? Replacement);

/// <summary>Преобразование после интерполяции. Геометрия готовится один раз на вариант.</summary>
public sealed partial class DesignGeology
{
    const double Eps = 1e-7;
    readonly List<Area> areas = [];
    readonly List<Polygon2d> slopes = [];
    readonly List<Polygon2d> foundations = [];
    readonly SurfaceMesh? design;
    sealed record Area(GroundWork Work, Polygon2d Boundary, Func<Vec2d, double?>? Cut,
        InterpolationLayer? Material, double? Fl);

    static Polygon2d Footprint(GroundFoundation f)
    {
        var outer = SiteLoadFieldBuilder.ResolveShallowFootprint(f, SldMesh.Read(f), out var holes);
        static Vec2d[] Ring(Point2d[] points) => points.Select(p => new Vec2d(p.X, p.Y)).ToArray();
        return new(Ring(outer), holes.Select(Ring).ToArray(), true);
    }

    public DesignGeology(GeologyVariant variant, IReadOnlyList<GroundIge> soils,
        IReadOnlyList<GroundPit> pits, IReadOnlyDictionary<int, List<GroundPlanningVertex>> planning,
        IReadOnlyList<GroundFoundation> bases, SiteTerrain terrain)
    {
        design = terrain.Design;
        if (variant.Works.Length == 0) throw new GroundInputException("GeoEmpty");
        if (variant.Works.Any(w => w.Kind == GroundWorkKind.Backfill))
            foundations.AddRange(bases.Select(Footprint).Select(p => Earthworks.Floor(p, 0, 0)));
        var pads = variant.Works.Where(w => w.Kind == GroundWorkKind.Preparation).ToLookup(w => w.FoundationId);
        if (pads.Any(g => g.Count() > 1)) throw new GroundInputException("GeoConflict");
        var byId = bases.ToDictionary(f => f.Id);
        foreach (var input in variant.Works)
        {
            var w = input;
            var pit = pits.FirstOrDefault(p => p.Id == w.PitId);
            var f = w.FoundationId is int idBase ? byId.GetValueOrDefault(idBase) : null;
            if (w.RequiredIds is { } ids && (ids.Length == 0 || w.Outline == null || w.Group != null ||
                w.Kind is not (GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer or GroundWorkKind.Fill) ||
                ids.Any(i => !byId.ContainsKey(i)))) throw new GroundInputException("GeoInvalid");
            if (w.ToContact)
            {
                if (f?.Fl == null || w.Kind is not (GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer or GroundWorkKind.Fill))
                    throw new GroundInputException("GeoInvalid");
                w = w with { Top = f.Fl - (pads[f.Id].FirstOrDefault()?.Thickness ?? 0) };
            }
            if (!Enum.IsDefined(w.Kind) || w.PitId.HasValue && pit == null || w.Margin < 0 ||
                w.FoundationId.HasValue && f == null ||
                new[] { w.PitId.HasValue, w.StructureId.HasValue, w.Outline != null, w.FoundationId.HasValue }.Count(x => x) != 1 ||
                w.Kind == GroundWorkKind.Preparation && (f?.Fl == null || !(w.Thickness > 0) || string.IsNullOrWhiteSpace(w.Grade)) ||
                w.Kind == GroundWorkKind.ReplaceToLayer && !soils.Any(s => s.Id == w.TargetId) ||
                w.Kind == GroundWorkKind.Replace && !(w.Top > w.Bottom) ||
                w.Kind == GroundWorkKind.ReplaceToLayer && w.Top == null ||
                w.Kind == GroundWorkKind.Excavation && pit == null && w.Bottom == null ||
                w.Compaction is <= 0 ||
                new[] { w.Top, w.Bottom, w.Thickness, w.Compaction }.Any(v => v.HasValue && !double.IsFinite(v.Value)))
                throw new GroundInputException("GeoInvalid");
            Polygon2d? polygon = null;
            if (f != null) polygon = Footprint(f);
            else if (w.Outline is { } ring && ring.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)))
                polygon = new(ring.Select(p => new Vec2d(p.X,p.Y)).ToArray(), null, true);
            else if ((pit?.StructureId ?? w.StructureId) is int id && planning.TryGetValue(id, out var vertices))
                polygon = StructureVertex.Boundary(StructureVertex.Combine(vertices));
            if (polygon == null) throw new GroundInputException("GeoInvalid");
            var floor = Earthworks.Floor(polygon, (pit?.Margin ?? 0) + w.Margin, 0);
            Func<Vec2d,double?>? cut = null;
            InterpolationLayer? material = null;
            if (w.Kind == GroundWorkKind.Excavation)
                cut = Earthworks.CutSurface(floor, pit?.Bottom ?? w.Bottom!.Value, pit?.Slope ?? 0,
                    pit?.Design == true ? terrain.Design : terrain.Natural, slopes);
            else if (w.Kind != GroundWorkKind.Preparation)
            {
                var soil = soils.FirstOrDefault(s => s.Id == w.MaterialId) ?? throw new GroundInputException("GeoInvalid");
                int index = soils.TakeWhile(s => s.Id != soil.Id).Count() + 1;
                material = new() { IgeId = soil.Id, Color = IgePalette.Resolve(soil.Color, index),
                    Name = IgeNaming.TreeTitle(soil, index), Props = BoreholeMapper.BuildLayerProps(soil, null),
                    DepthFrom = 0, DepthTo = 0 };
            }
            areas.Add(new(w, floor, cut, material, f?.Fl));
        }
    }

    /// <summary>Контуры работ в порядке варианта с учётом отступов, без откосов.</summary>
    public IEnumerable<Polygon2d> Boundaries => areas.Select(a => a.Boundary);

    /// <summary>Дополнительные станции по обе стороны границ работ, включая узкие подушки.</summary>
    public IEnumerable<double> Crossings(Point2d start, Point2d end)
    {
        var a = new Vec2d(start.X, start.Y);
        var d = new Vec2d(end.X, end.Y) - a;
        foreach (var polygon in areas.Select(x => x.Boundary).Concat(foundations))
        foreach (var ring in polygon.Holes.Prepend(polygon.Outer))
        for (int i = 0; i < ring.Length; i++)
        {
            var v = ring[i] - a;
            var edge = ring[(i+1)%ring.Length] - ring[i];
            double det = d.Cross(edge);
            if (Math.Abs(det) < 1e-12) continue;
            double t = v.Cross(edge)/det, u = v.Cross(d)/det;
            if (t is >= 0 and <= 1 && u is >= 0 and <= 1) yield return t*d.Length;
        }
    }

    public DesignColumn Evaluate(VirtualBorehole source) => Evaluate(source, null);

    DesignColumn Evaluate(VirtualBorehole source, Action<int, VirtualLayer>? placed, Action<Area, double>? volume = null)
    {
        var p = new Vec2d(source.X, source.Y);
        double bottom = source.ZTop;
        Area? replacement = null, preparation = null;
        double? replaceBottom = null;
        var fills = new List<Area>();
        foreach (var area in areas)
        {
            var w = area.Work;
            if (area.Cut != null)
            {
                if (area.Cut(p) is double z) bottom = Math.Min(bottom,z);
                continue;
            }
            if (!area.Boundary.Covers(p)) continue;
            if (w.Kind == GroundWorkKind.Preparation)
            {
                if (preparation != null) throw new GroundInputException("GeoConflict");
                preparation = area;
                bottom = Math.Min(bottom, area.Fl!.Value - w.Thickness!.Value);
            }
            else if (w.Kind is GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer)
            {
                if (replacement != null)
                {
                    var previous = replacement.Work;
                    if (w.Group != null && previous.Group?.Id == w.Group.Id && w.Kind == previous.Kind &&
                        w.MaterialId == previous.MaterialId && w.Compaction == previous.Compaction &&
                        w.TargetId == previous.TargetId && w.Bottom == previous.Bottom &&
                        Math.Abs(w.Top!.Value - previous.Top!.Value) <= Eps) continue;
                    throw new GroundInputException("GeoConflict");
                }
                replacement = area;
                double top = w.Top!.Value;
                if (top > source.ZTop + Eps) throw new GroundInputException("GeoAbove");
                // Первое вхождение от верха замены вниз, включая слой, в котором уже находится верх.
                replaceBottom = w.Kind == GroundWorkKind.Replace ? w.Bottom :
                    source.Layers.Where(l => l.IgeId == w.TargetId && l.AbsBot < top - Eps)
                        .OrderByDescending(l => l.AbsTop).Select(l => (double?)Math.Min(top, l.AbsTop)).FirstOrDefault()
                        ?? throw new GroundInputException("GeoTarget");
                bottom = Math.Min(bottom, replaceBottom!.Value);
            }
            else if (w.Kind != GroundWorkKind.Backfill || !foundations.Any(poly => poly.Covers(p)))
            {
                if (w.Group != null && fills.FirstOrDefault(x => x.Work.Group?.Id == w.Group.Id) is { } placedArea)
                {
                    var other = placedArea.Work;
                    if (w.MaterialId != other.MaterialId || w.Compaction != other.Compaction || w.Top != other.Top)
                        throw new GroundInputException("GeoConflict");
                    continue;
                }
                fills.Add(area);
            }
        }
        GroundInputException Gap(double dz) => new("GeoGap")
        {
            ContactError = new(p, "GeoGap", dz > 0 ? dz : null)
        };
        if (replacement != null && bottom < replaceBottom - Eps) throw Gap(replaceBottom!.Value - bottom);
        if (bottom < source.ZTop - Eps && !source.Layers.Any(l => l.AbsTop + Eps >= bottom && l.AbsBot < bottom - Eps))
            throw new GroundInputException("GroundCalcDepth");
        VirtualBorehole Copy(double z) => new()
        {
            X = source.X, Y = source.Y, Id = source.Id, Strategy = source.Strategy, Surface = source.Surface,
            Wl = source.Wl, NaturalColumn = source, ZTop = z
        };
        var cut = Copy(source.ZTop);
        cut.Layers = [..source.Layers];
        cut.FitSurface(bottom);
        double level = bottom;
        var added = new List<VirtualLayer>();
        void Place(Area area)
        {
            double top = area.Work.Top ?? design?.TrySampleElevation(p.X,p.Y) ?? throw new GroundInputException("GeoCoverage");
            if (top < level - Eps) throw new GroundInputException("GeoConflict");
            if (top <= level + Eps) return;
            var m = area.Material!;
            added.Add(new() { IgeId = m.IgeId, Name = m.Name, Color = m.Color, Props = m.Props,
                AbsTop = top, AbsBot = level, DepthFrom = 0, DepthTo = top-level });
            if (area.Work.Kind == GroundWorkKind.Backfill)
                placed?.Invoke(areas.IndexOf(area) + 1, added[^1]);
            volume?.Invoke(area,top-level);
            level = top;
        }
        if (replacement != null) Place(replacement);
        foreach (var fill in fills) Place(fill);
        if (preparation != null)
        {
            double dz = preparation.Fl!.Value - preparation.Work.Thickness!.Value - level;
            if (Math.Abs(dz) > Eps) throw Gap(dz);
        }
        var final = Copy(level);
        final.Layers = added.AsEnumerable().Reverse().Concat(cut.Layers).Select(l => new VirtualLayer
        {
            IgeId = l.IgeId, Name = l.Name, Color = l.Color, Props = l.Props,
            AbsTop = l.AbsTop, AbsBot = l.AbsBot, DepthFrom = level-l.AbsTop, DepthTo = level-l.AbsBot
        }).ToList();
        return new(source, cut, final, preparation?.Work, preparation?.Fl, replacement?.Work);
    }
}
