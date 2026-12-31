using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Domain;

namespace CSground.Interpolation;

/// <summary>Проблемная вертикаль внутри пятна контакта. Код соответствует диагностике расчёта.</summary>
public sealed record ContactIssue(Vec2d Point, string Key, double? Gap);

public sealed partial class DesignGeology
{
    readonly record struct Edge(Vec2d A, Vec2d B)
    {
        public double Y(double x) => A.Y + (B.Y - A.Y) * ((x - A.X) / (B.X - A.X));
    }

    // Между соседними абсциссами вершин и пересечений порядок рёбер неизменен.
    // В каждой открытой трапеции набор работ постоянен, отметки поверхностей могут меняться.
    internal static IEnumerable<Vec2d> InteriorSamples(Polygon2d plate, IEnumerable<Polygon2d> boundaries) =>
        InteriorCells(plate, boundaries).Select(cell => cell.Point);

    static IEnumerable<(Vec2d Point, Edge Lower, Edge Upper, double Left, double Right)> InteriorCells(
        Polygon2d plate, IEnumerable<Polygon2d> boundaries)
    {
        const double tol = 1e-9;
        var bounds = plate.Bounds;
        var xs = new SortedSet<double> { bounds.MinX, bounds.MaxX };
        var edges = new List<Edge>();
        foreach (var polygon in boundaries.Prepend(plate))
        {
            if (!bounds.Intersects(polygon.Bounds)) continue;
            foreach (var ring in polygon.AllRings())
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                if (a.X > b.X) (a,b) = (b,a);
                if (b.X < bounds.MinX || a.X > bounds.MaxX ||
                    Math.Max(a.Y,b.Y) < bounds.MinY || Math.Min(a.Y,b.Y) > bounds.MaxY) continue;
                if (a.X >= bounds.MinX) xs.Add(a.X);
                if (b.X <= bounds.MaxX) xs.Add(b.X);
                if (b.X - a.X > tol) edges.Add(new(a,b));
            }
        }
        edges.Sort((a,b) => a.A.X.CompareTo(b.A.X));
        for (int i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            for (int j = i + 1; j < edges.Count && edges[j].A.X < e.B.X; j++)
            {
                var f = edges[j];
                if (Predicates2d.TrySegmentProperIntersection(e.A, e.B, f.A, f.B, out _, out _, out var p)
                    && bounds.Contains(p)) xs.Add(p.X);
            }
        }
        double left = bounds.MinX;
        foreach (double right in xs)
        {
            double x = (left + right) / 2;
            if (right - left <= 2 * tol) continue;
            double start = left;
            left = right;
            var ys = edges.Where(e => e.A.X < x && x < e.B.X).OrderBy(e => e.Y(x)).ToArray();
            for (int i = 1; i < ys.Length; i++)
            {
                if (ys[i].Y(x) - ys[i-1].Y(x) <= 2 * tol) continue;
                var point = new Vec2d(x, (ys[i].Y(x) + ys[i-1].Y(x)) / 2);
                if (plate.ContainsInterior(point)) yield return (point, ys[i-1], ys[i], start, right);
            }
        }
    }

    /// <summary>Объединение контуров обратной засыпки без пятен всех фундаментов. Отверстия сохраняются.</summary>
    public Geometry.Point2d[][] BackfillCells()
    {
        var excluded = new List<Polygon2d>(foundations);
        var cells = new List<Geometry.Point2d[]>();
        foreach (var area in areas.Where(a => a.Work.Kind == GroundWorkKind.Backfill))
        {
            foreach (var (point, lo, hi, l, r) in InteriorCells(area.Boundary, excluded))
            {
                if (excluded.Any(p => p.ContainsInterior(point))) continue;
                cells.Add([new(l,lo.Y(l)), new(r,lo.Y(r)), new(r,hi.Y(r)), new(l,hi.Y(l))]);
            }
            excluded.Add(area.Boundary);
        }
        return cells.ToArray();
    }

    /// <summary>Пятно подошвы с учётом отверстий и отметка контакта с учётом подготовки.</summary>
    public (Polygon2d Plate, double Level) Contact(GroundFoundation foundation)
    {
        var plate = Footprint(foundation);
        if (foundation.Fl is not double fl || plate.IsEmpty || !plate.IsValid())
            throw new GroundInputException("GroundCalcGeometry");
        var pad = areas.FirstOrDefault(a => a.Work.Kind == GroundWorkKind.Preparation &&
            a.Work.FoundationId == foundation.Id);
        return (plate, fl - (pad?.Work.Thickness ?? 0));
    }

    /// <summary>Область контроля работ с выпуском подготовки. Расчётное пятно давления не меняется.</summary>
    public Polygon2d WorkPlate(GroundFoundation foundation) =>
        areas.FirstOrDefault(a => a.Work.Kind == GroundWorkKind.Preparation &&
            a.Work.FoundationId == foundation.Id)?.Boundary ?? Footprint(foundation);

    /// <summary>Контроль контакта и покрытия обязательными местными работами по всей площади подготовки.</summary>
    public IEnumerable<ContactIssue> CheckWorks(GroundFoundation foundation, Func<double,double,VirtualBorehole> natural)
    {
        var (_,level) = Contact(foundation);
        var plate = WorkPlate(foundation);
        foreach (var issue in CheckCoverage(foundation)) yield return issue;
        foreach (var issue in CheckContact(plate,level,natural,foundation.AlfaDeg ?? 0)) yield return issue;
    }

    /// <summary>Покрытие обязательными работами независимо от наличия скважин.</summary>
    public IEnumerable<ContactIssue> CheckCoverage(GroundFoundation foundation)
    {
        var required = areas.Where(a => a.Work.RequiredIds?.Contains(foundation.Id) == true ||
            a.Work.FoundationId == foundation.Id && a.Work.Group != null &&
            a.Work.Kind is GroundWorkKind.Replace or GroundWorkKind.ReplaceToLayer or GroundWorkKind.Fill).ToArray();
        if (required.Length == 0) yield break;
        var plate = WorkPlate(foundation);
        foreach (var a in required)
        {
            var members = a.Work.Group is { } group ? areas.Where(b => b.Work.Group?.Id == group.Id).ToArray() : [a];
            foreach (var point in InteriorSamples(plate, members.Select(b => b.Boundary)))
                if (!members.Any(b => b.Boundary.Covers(point)))
                    yield return new(point,"GeoUncovered",null);
        }
    }

    /// <summary>Есть ли на вертикали подошвы работы, для проверки которых нужна исходная колонка.</summary>
    public bool RequiresProfile(Vec2d point) => areas.Any(a => a.Cut != null
        ? a.Cut(point).HasValue
        : a.Work.Kind != GroundWorkKind.Backfill && a.Boundary.Covers(point));

    /// <summary>Контрольные вертикали подошвы, включая узкие области между границами работ.</summary>
    public static IEnumerable<Vec2d> ContactPoints(GroundFoundation foundation, DesignGeology? model)
    {
        var plate = Footprint(foundation);
        var grid = Controls(plate, (foundation.AlfaDeg ?? 0) * Math.PI / 180);
        if (model == null) return grid;
        // Covers включает общую грань с соседней заменой. Берём след изнутри прямоугольника.
        var center = new Vec2d(foundation.X!.Value, foundation.Y!.Value);
        var inner = grid.Select(p => plate.ContainsInterior(p) ? p : p + (center - p) * 1e-6);
        return InteriorSamples(plate, model.Boundaries).Concat(inner).Distinct();
    }

    // Дополняем проверку областей точками на границе и сеткой в осях фундамента.
    internal static IEnumerable<Vec2d> Controls(Polygon2d plate, double angle)
    {
        foreach (var ring in plate.AllRings())
        for (int i = 0; i < ring.Length; i++)
        {
            yield return ring[i];
            yield return (ring[i] + ring[(i+1) % ring.Length]) * .5;
        }
        var origin = plate.Outer[0];
        var u = new Vec2d(Math.Cos(angle), Math.Sin(angle));
        var v = new Vec2d(-u.Y, u.X);
        var bounds = Bounds2d.FromPoints(plate.Outer.Select(p => new Vec2d((p-origin).Dot(u), (p-origin).Dot(v))).ToArray());
        for (int i = 1; i < 8; i++)
        for (int j = 1; j < 8; j++)
        {
            var p = origin + u * (bounds.MinX + bounds.Width*i/8) + v * (bounds.MinY + bounds.Height*j/8);
            if (plate.ContainsInterior(p)) yield return p;
        }
    }

    /// <summary>Контроль по областям плана. Для переменных отметок проверяются только выбранные вертикали.</summary>
    public IEnumerable<ContactIssue> CheckContact(Polygon2d plate, double level,
        Func<double,double,VirtualBorehole> natural, double angleDegrees = 0)
    {
        var samples = InteriorSamples(plate, Boundaries).Concat(Controls(plate, angleDegrees * Math.PI / 180));
        foreach (var point in samples.Distinct())
        {
            ContactIssue? issue = null;
            try
            {
                var source = natural(point.X, point.Y);
                if (source.Layers.Count == 0) throw new GroundInputException("GroundCalcDepth");
                double gap = level - Evaluate(source).Final.ZTop;
                if (gap > 1e-6) issue = new(point, "GeoContactGap", gap);
            }
            catch (GroundInputException ex) { issue = ex.ContactError ?? new(point, ex.Message, null); }
            if (issue != null) yield return issue;
        }
    }
}
