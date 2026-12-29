using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Domain;
using CSground.Geometry;

namespace CSground.Interpolation;

/// <summary>Отметки пересечения прослоя с заданным интервалом контроля.</summary>
public sealed record ResidualLayer(double Top, double Bottom)
{
    public double Thickness => Top - Bottom;
}

public sealed record ResidualPoint(Vec2d Point, double Area, ResidualLayer[] Layers, bool Zero, string? Error);

/// <summary>Оценки площадей независимы. В неполной колонке возможен установленный остаток.</summary>
public sealed record ResidualSurvey(ResidualPoint[] Points)
{
    /// <summary>Сравнение сводки и совпадающих вертикалей, включая изменение состава прослоев.</summary>
    public bool Changed(ResidualSurvey other)
    {
        if (Math.Abs(Maximum-other.Maximum)>1e-7 || Math.Abs(FoundArea-other.FoundArea)>1e-7 ||
            Math.Abs(UnknownArea-other.UnknownArea)>1e-7 || Math.Abs(ZeroArea-other.ZeroArea)>1e-7 ||
            Points.Any(p => p.Zero) != other.Points.Any(p => p.Zero) ||
            !Points.Select(p => p.Error).ToHashSet().SetEquals(other.Points.Select(p => p.Error))) return true;
        var map = Points.ToDictionary(p => p.Point);
        return other.Points.Any(p => map.TryGetValue(p.Point,out var q) &&
            (p.Error != q.Error || p.Zero != q.Zero || !p.Layers.SequenceEqual(q.Layers)));
    }


    public double Maximum => Points.SelectMany(p => p.Layers).Select(l => l.Thickness).DefaultIfEmpty().Max();
    public double FoundArea => Points.Where(p => p.Layers.Length > 0).Sum(p => p.Area);
    public double UnknownArea => Points.Where(p => p.Error != null).Sum(p => p.Area);
    public double ZeroArea => Points.Where(p => p.Zero).Sum(p => p.Area);
}

public sealed record WorkQuantity(GroundWorkKind Kind, string Material, string Stages, string Owners, double Volume);
public sealed record SurveyError(Vec2d Point, double Area, string Key);
public sealed record VolumeSurvey(double Area, WorkQuantity[] Rows, SurveyError[] Errors);

public sealed partial class DesignGeology
{
    /// <summary>Локальная ось через вертикаль замечания. Сама вертикаль всегда является станцией.</summary>
    public Point2d[] SurveyLine(GroundFoundation f, Vec2d p, bool transverse)
    {
        double angle = ((f.AlfaDeg ?? 0)+(transverse ? 90 : 0))*Math.PI/180;
        var axis = new Vec2d(Math.Cos(angle),Math.Sin(angle));
        var distances = WorkPlate(f).Outer.Select(q => (q-p).Dot(axis)).ToArray();
        Point2d At(double d) => new(p.X+d*axis.X,p.Y+d*axis.Y);
        return [At(Math.Min(0,distances.Min())-.5),At(0),At(Math.Max(0,distances.Max())+.5)];
    }

    /// <summary>Одна выемка и только фактические приращения заполнений на объединении контуров.</summary>
    public VolumeSurvey WorkVolumes(Func<double,double,VirtualBorehole> natural, double step,
        CancellationToken token = default)
    {
        var polygons = Boundaries.Concat(slopes).ToArray();
        var mesh = Mesh(polygons,polygons.Concat(foundations).ToArray(),[],[],step,token);
        var rows = new List<WorkQuantity>[mesh.Count];
        var errors = new SurveyError?[mesh.Count];
        Parallel.For(0,mesh.Count,new ParallelOptions { CancellationToken=token }, i =>
        {
            var shape = mesh[i].Shape;
            var p = new Vec2d(shape.CentroidX,shape.CentroidY);
            var result = rows[i] = [];
            try
            {
                var source = SourceAt(natural,p);
                var active = areas.Where(a => a.Cut != null ? a.Cut(p).HasValue : a.Boundary.Covers(p)).ToArray();
                void Add(GroundWorkKind kind, string material, IEnumerable<Area> parts, double height)
                {
                    if (height <= Eps) return;
                    var group = parts.ToArray();
                    var ids = group.SelectMany(a => a.Work.FoundationId is int id ? new[] { id } :
                        a.Work.RequiredIds ?? Array.Empty<int>()).Distinct().Order();
                    result.Add(new(kind,material,string.Join(", ",group.Select(a => areas.IndexOf(a)+1)),
                        string.Join(", ",ids),shape.Area*height));
                }
                var state = Evaluate(source,null,(a,h) =>
                {
                    var members = a.Work.Group == null ? [a] :
                        active.Where(b => b.Work.Group?.Id == a.Work.Group.Id).ToArray();
                    Add(a.Work.Kind,a.Material!.Name,members,h);
                });
                Add(GroundWorkKind.Excavation,"",active.Where(a => a.Cut != null ||
                    a.Work.Kind is GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer or GroundWorkKind.Preparation),
                    source.ZTop-state.Excavated.ZTop);
                if (state.Preparation is { } pad)
                    Add(pad.Kind,pad.Grade!,active.Where(a => a.Work==pad),pad.Thickness!.Value);
            }
            catch (GroundInputException ex)
            {
                result.Clear();
                errors[i] = new(p,shape.Area,ex.Message);
            }
        });
        var totals = rows.SelectMany(r => r).GroupBy(r => r with { Volume=0 })
            .Select(g => g.Key with { Volume=g.Sum(r => r.Volume) }).OrderBy(r => r.Kind).ToArray();
        return new(mesh.Sum(c => c.Shape.Area),totals,errors.OfType<SurveyError>().ToArray());
    }

    /// <summary>Глубины отсчитываются вниз от контакта. Граничные точки не получают площади.</summary>
    public ResidualSurvey Residuals(GroundFoundation f, Func<double,double,VirtualBorehole> natural,
        int ige, double from, double to, double step, CancellationToken token = default)
    {
        if (!(from >= 0 && to > from && double.IsFinite(to))) throw new GroundInputException("GeoInterval");
        var (_, contact) = Contact(f);
        var plate = WorkPlate(f);
        var mesh = Mesh([plate], Boundaries.Concat(slopes).Concat(foundations).ToArray(), [], [], step, token);
        var samples = mesh.Select(c => (Point: new Vec2d(c.Shape.CentroidX,c.Shape.CentroidY), c.Shape.Area))
            .Concat(Controls(plate,(f.AlfaDeg ?? 0)*Math.PI/180).Select(p => (Point:p,Area:0d)))
            .DistinctBy(s => s.Point).ToArray();
        double upper = contact-from, lower = contact-to;
        var points = new ResidualPoint[samples.Length];
        Parallel.For(0,points.Length,new ParallelOptions { CancellationToken=token }, i =>
        {
            var (p,area) = samples[i];
            try
            {
                var state = Evaluate(SourceAt(natural,p));
                bool zero = state.Replacement is { } w && Math.Abs(w.Top!.Value-state.Excavated.ZTop) <= Eps;
                var layers = new List<ResidualLayer>();
                double cursor = upper;
                string? error = state.Final.ZTop < contact-Eps ? "GeoContactGap" : null;
                foreach (var layer in state.Final.Layers)
                {
                    double top = Math.Min(upper,layer.AbsTop), bottom = Math.Max(lower,layer.AbsBot);
                    if (!(top > bottom)) continue;
                    if (Math.Abs(top-cursor) > Eps) error = "GroundCalcDepth";
                    cursor = bottom;
                    if (layer.IgeId != ige) continue;
                    if (layers.Count > 0 && Math.Abs(layers[^1].Bottom-top) <= Eps)
                        layers[^1] = layers[^1] with { Bottom=bottom };
                    else layers.Add(new(top,bottom));
                }
                if (cursor > lower+Eps) error ??= "GroundCalcDepth";
                points[i] = new(p,area,layers.ToArray(),zero,error);
            }
            catch (GroundInputException ex) { points[i] = new(p,area,[],false,ex.Message); }
        });
        return new(points);
    }

    static VirtualBorehole SourceAt(Func<double,double,VirtualBorehole> natural, Vec2d p)
    {
        var b = natural(p.X,p.Y);
        if (b.MissingNaturalSurface) throw new GroundInputException("GeoSurveyTerrain");
        if (b.Layers.Count == 0 || !double.IsFinite(b.ZTop) ||
            !(Math.Abs(b.X-p.X) <= Eps && Math.Abs(b.Y-p.Y) <= Eps))
            throw new GroundInputException("GroundCalcDepth");
        return b;
    }
}
