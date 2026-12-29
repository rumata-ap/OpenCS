using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Geometry;
using CSground.Loads;
using System.Text.Json.Serialization;

namespace CSground.Interpolation;

/// <summary>Фактически уложенный интервал обратной засыпки в центре тяжести ячейки.</summary>
public sealed record BackfillLayer(int Stage, int IgeId, string Material, double Bottom, double Top,
    double Gamma, double Height, double Wet)
{
    [JsonIgnore] public double Pressure => Gamma * Height - Sp22Column.Water * Wet;
}

public sealed record BackfillCell(Point2d[] Ring, Point2d Center, double Area, double? Water,
    bool Inside, BackfillLayer[] Layers)
{
    [JsonIgnore] public double Pressure { get; } = Layers.Sum(l => l.Pressure);
    [JsonIgnore] public double Height => Layers.Sum(l => l.Height);
}

/// <summary>План и ведомость на момент расчёта. Нулевые ячейки сохраняются для контроля.</summary>
public sealed record BackfillSchedule(double Contact, double Step, Point2d[][] Unloading,
    Point2d[][] Foundations, BackfillCell[] Cells)
{
    [JsonIgnore] public double Area => Cells.Where(c => c.Pressure > 0).Sum(c => c.Area);
    [JsonIgnore] public double OutsideArea => Cells.Where(c => !c.Inside && c.Pressure > 0).Sum(c => c.Area);
    [JsonIgnore] public double Volume => Cells.Sum(c => c.Height * c.Area);
    [JsonIgnore] public double Force => Cells.Sum(c => c.Pressure * c.Area);

    internal double Stress(Point2d point, double z)
    {
        double sum = 0;
        foreach (var cell in Cells)
            if (cell.Pressure > 0)
                sum += cell.Pressure * BoussinesqStressField.Integral(cell.Ring, point.X, point.Y, z);
        return sum;
    }
}

public sealed partial class DesignGeology
{
    /// <summary>Разбиение по границам всех стадий и разгрузки, затем по шагу.
    /// На переменных поверхностях используется квадратура по центру тяжести трапеции.</summary>
    public BackfillSchedule Schedule(GroundFoundation f, Func<double,double,VirtualBorehole> natural,
        Vec2d[][] unloading, double step, CancellationToken token = default)
    {
        if (!(step > 0 && double.IsFinite(step))) throw new GroundInputException("GeoGrid");
        var (_, contact) = Contact(f);
        var pits = unloading.Select(r => new Polygon2d(r, null, true)).ToArray();
        var cuts = Boundaries.Concat(foundations).Concat(pits).ToArray();
        var excluded = new List<Polygon2d>(foundations);
        var mesh = Mesh(areas.Where(a => a.Work.Kind == GroundWorkKind.Backfill).Select(a => a.Boundary),
            cuts, excluded, pits, step, token);
        var cells = new BackfillCell[mesh.Count];
        var errors = new GroundInputException?[mesh.Count];
        Parallel.For(0, mesh.Count, new ParallelOptions { CancellationToken = token }, i =>
        {
            var (ring, shape, inside) = mesh[i];
            var p = new Point2d(shape.CentroidX, shape.CentroidY);
            try
            {
                var bore = natural(p.X,p.Y);
                if (Math.Abs(bore.X-p.X) > Eps || Math.Abs(bore.Y-p.Y) > Eps)
                    throw new GroundInputException("GeoCoverage");
                var layers = new List<BackfillLayer>();
                Evaluate(bore, (stage, layer) =>
                {
                    double bottom = Math.Max(contact, layer.AbsBot);
                    double h = layer.AbsTop - bottom;
                    if (h <= 0) return;
                    double wet = bore.Wl is double wl ? Math.Max(0, Math.Min(wl, layer.AbsTop) - bottom) : 0;
                    if (!layer.Props.TryGetValue("RoII", out double gamma) ||
                        !(gamma > (wet > 0 ? Sp22Column.Water : 0) && double.IsFinite(gamma + wet)))
                        throw new GroundInputException("GeoWeight");
                    layers.Add(new(stage, layer.IgeId, layer.Name, layer.AbsBot, layer.AbsTop, gamma, h, wet));
                });
                cells[i] = new(ring, p, shape.Area, bore.Wl, inside, layers.ToArray());
            }
            catch (GroundInputException e)
            {
                errors[i] = new(e.Message) { ContactError = new(new(p.X,p.Y), e.Message, null) };
            }
        });
        if (errors.FirstOrDefault(e => e != null) is { } error) throw error;
        static Point2d[] Ring(Vec2d[] r) => r.Select(v => new Point2d(v.X,v.Y)).ToArray();
        return new(contact, step, unloading.Select(Ring).ToArray(),
            foundations.SelectMany(p => p.AllRings()).Select(Ring).ToArray(), cells);
    }

    static List<(Point2d[] Ring, PolygonSectionProps Shape, bool Inside)> Mesh(
        IEnumerable<Polygon2d> polygons, Polygon2d[] cuts, List<Polygon2d> excluded,
        Polygon2d[] pits, double step, CancellationToken token)
    {
        if (!(step > 0 && double.IsFinite(step))) throw new GroundInputException("GeoGrid");
        const int limit = 50000;
        int Parts(double span) => span / step > limit ? throw new GroundInputException("GeoGrid")
            : Math.Max(1, (int)Math.Ceiling(span / step));
        var mesh = new List<(Point2d[] Ring, PolygonSectionProps Shape, bool Inside)>();
        foreach (var polygon in polygons)
        {
            foreach (var (point, lo, hi, l, r) in InteriorCells(polygon, cuts))
            {
                if (excluded.Any(p => p.ContainsInterior(point))) continue;
                bool inside = pits.Any(p => p.ContainsInterior(point));
                int nx = Parts(Math.Max(r-l, Math.Max(Math.Abs(lo.Y(r)-lo.Y(l)), Math.Abs(hi.Y(r)-hi.Y(l)))));
                for (int i = 0; i < nx; i++)
                {
                    double a = l + (r-l)*i/nx, b = l + (r-l)*(i+1)/nx;
                    int ny = Parts(Math.Max(hi.Y(a)-lo.Y(a), hi.Y(b)-lo.Y(b)));
                    Point2d At(double x, int j) => new(x, lo.Y(x) + (hi.Y(x)-lo.Y(x))*j/ny);
                    for (int j = 0; j < ny; j++)
                    {
                        if ((mesh.Count & 255) == 0) token.ThrowIfCancellationRequested();
                        if (mesh.Count >= limit) throw new GroundInputException("GeoGrid");
                        Point2d[] ring = [At(a,j), At(b,j), At(b,j+1), At(a,j+1)];
                        var shape = PolygonMoments.Compute(ring);
                        if (shape.Area > 0) mesh.Add((ring, shape, inside));
                    }
                }
            }
            excluded.Add(polygon);
        }
        return mesh;
    }
}
