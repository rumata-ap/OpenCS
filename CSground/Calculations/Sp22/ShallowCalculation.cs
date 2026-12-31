using CSgeometry;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;

namespace CSground.Calculations.Sp22;

/// <summary>Послойная осадка отдельной вертикали с геологией в точке запроса.</summary>
public sealed record GroundVertical(Point2d Point, StressRow[] Rows, double Fl, VirtualBorehole Bore)
{
    public double Hc => Rows[^1].Z;
    public double SpMm => Rows.Sum(r => r.SiMm);
}

public sealed record FieldPoint(double X, double Y, double Q, double Smm, double Hc, double C1, double C2);
/// <summary>Границы области, к центру которой относится значение поля.</summary>
public sealed record FieldCell(Point2d[] Outer, Point2d[][] Holes);
/// <summary>Отметка подошвы и напряжения в начале расчётной вертикали при z = 0.</summary>
public sealed record BaseStress(double Fl, double SigmaG, double SigmaP, double SigmaY);
public enum WeakStatus { NotApplicable, Unsupported, Missing, Review, Passed, Failed }

/// <summary>Кровля слоя. Отметки и размеры в м, сила в кН, напряжения и запас в кПа.</summary>
public sealed record WeakLayerRow(int IgeId, string Name, double Z, double Elevation, double SigmaP,
    double SigmaY, double SigmaG, double OwnP, double N, double SigmaZ, double? Bz, double? Rz,
    WeakStatus Status, string? Issue)
{
    public double? Margin => Rz - SigmaZ;
}

public sealed record WeakLayerCheck(WeakStatus Status, WeakLayerRow[] Rows);

public sealed record GroundReport(Sp22Options Options, Resistance? Resistance, StressRow[] Layers,
    double Smm, double Hc, double? TiltX, double? TiltY, FieldPoint[] Points, string[] Warnings,
    PasternakReport? Coupled = null)
{
    /// <summary>Толщина подтверждённой подготовки и ширина для (5.7), м.</summary>
    public double? PreparationThickness { get; init; }
    public double? ResistanceWidth { get; init; }
    /// <summary>Проверка центральной вертикали по п. 5.6.25. В прежних отчётах отсутствует.</summary>
    public WeakLayerCheck? WeakLayers { get; init; }
    /// <summary>Порядок совпадает с Points. У старых отчётов границы неизвестны.</summary>
    public FieldCell[]? FieldCells { get; init; }
    /// <summary>Контур отсечения регулярных ячеек у кромки и отверстий.</summary>
    public FieldCell? FieldBoundary { get; init; }
    /// <summary>Полная подошва до ограничения области давления при частичном контакте.</summary>
    public FieldCell? Footprint { get; init; }
    /// <summary>Названия котлованов на момент расчёта.</summary>
    public string[]? PitNames { get; init; }
    /// <summary>Площадь приложения дополнительного давления обратной засыпки, м².</summary>
    public double? BackfillArea { get; init; }
    public BackfillSchedule? Schedule { get; init; }
    /// <summary>У прежних отчётов напряжения на подошве неизвестны.</summary>
    public BaseStress? AtBase { get; init; }
    /// <summary>Заготовка для п. 6.1 по центральной вертикали до Hc. Состояние грунта подтверждает инженер.</summary>
    public CollapseNode[]? CollapseProfile { get; init; }
    public double? CollapseWidth { get; init; }
    public double? CollapsePressure { get; init; }
}

/// <summary>Расчёты площадки по единому снимку нагрузок, геологии и планировки.</summary>
public static class ShallowCalculation
{
    // Угол наклона аппроксимирующей плоскости по осадкам в центрах КЭ или ячеек.
    public static (double? X, double? Y) FitTilt(IEnumerable<(Point2d Point, double S, double Area)> samples)
    {
        var data = samples.ToArray();
        double area = data.Sum(t => t.Area);
        if (area <= 0) return (null, null);
        double x = data.Sum(t => t.Area * t.Point.X) / area, y = data.Sum(t => t.Area * t.Point.Y) / area;
        double xx = 0, yy = 0, xy = 0, xs = 0, ys = 0;
        foreach (var (point, s, w) in data)
        {
            double dx = point.X - x, dy = point.Y - y;
            xx += w * dx * dx; yy += w * dy * dy; xy += w * dx * dy;
            xs += w * dx * s; ys += w * dy * s;
        }
        double det = xx * yy - xy * xy;
        if (det <= 1e-12 * xx * yy) return (null, null);
        return ((xs * yy - ys * xy) / det, (ys * xx - xs * xy) / det);
    }

    /// <summary>Тот же прямоугольник разгрузки, что и при расчёте осадки без выбранных котлованов.</summary>
    public static Vec2d[] UnloadingRectangle(GroundFoundation f, double margin)
    {
        if (!(margin >= 0 && double.IsFinite(margin))) throw new GroundInputException("GroundCalcGeometry");
        var ring = SiteLoadFieldBuilder.ResolveShallowFootprint(f, SldMesh.Read(f), out var holes);
        if (ring.Length < 3) throw new GroundInputException("GroundCalcGeometry");
        var shape = PolygonMoments.Compute(ring, holes);
        double x = shape.CentroidX, y = shape.CentroidY, angle = (f.AlfaDeg ?? 0) * Math.PI / 180;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double U(Point2d p) => (p.X - x) * cos + (p.Y - y) * sin;
        double V(Point2d p) => (p.Y - y) * cos - (p.X - x) * sin;
        double a = ring.Max(U) - ring.Min(U), b = ring.Max(V) - ring.Min(V);
        double width = Math.Min(a, b), length = Math.Max(a, b);
        if (!(width > 0 && shape.Area > 0)) throw new GroundInputException("GroundCalcGeometry");
        Point2d Global(double u, double v) => new(x + u * cos - v * sin, y + u * sin + v * cos);
        return Rectangle(Global, a, b, margin).Select(t => new Vec2d(t.X,t.Y)).ToArray();
    }

    static Point2d[] Rectangle(Func<double,double,Point2d> global, double a, double b, double margin)
    {
        double pa = a / 2 + margin, pb = b / 2 + margin;
        return [global(-pa,-pb), global(pa,-pb), global(pa,pb), global(-pa,pb)];
    }

    public static GroundReport Run(GroundCalcKind kind, GroundFoundation f, GroundStructure structure,
        SiteLoadField site, IReadOnlyList<GroundIge> soils, Func<double, double, VirtualBorehole> geology,
        IReadOnlyList<GroundPlanningVertex> vertices, Sp22Options options, Vec2d[][]? floors = null,
        Point2d[][]? backfill = null, BackfillSchedule? schedule = null, CancellationToken token = default) =>
        Evaluate(kind, f, structure, site, soils, geology, vertices, options, null, token, floors, backfill, schedule).Report!;

    /// <summary>Рассчитывает только заданную вертикаль без построения сетки и определения крена.</summary>
    public static GroundVertical Probe(GroundFoundation f, SiteLoadField site,
        Func<double, double, VirtualBorehole> geology, IReadOnlyList<GroundPlanningVertex> vertices,
        Sp22Options options, Point2d point, CancellationToken token = default, Vec2d[][]? floors = null,
        Point2d[][]? backfill = null, BackfillSchedule? schedule = null) =>
        Evaluate(GroundCalcKind.Sp22Settlement, f, new(), site, [], geology, vertices, options, point, token, floors, backfill, schedule).Probe!;

    /// <summary>Осадка в центре тяжести подошвы по той же вертикали, что в отчёте, без крена и поля.</summary>
    public static double CenterSettlementMm(GroundFoundation f, SiteLoadField site,
        Func<double, double, VirtualBorehole> geology, IReadOnlyList<GroundPlanningVertex> vertices,
        Sp22Options options, Vec2d[][]? floors, BackfillSchedule schedule, CancellationToken token) =>
        Evaluate(GroundCalcKind.Sp22Settlement, f, new(), site, [], geology, vertices, options,
            null, token, floors, null, schedule, centerOnly: true).Probe!.Rows.Sum(row => row.SiMm);

    static (GroundReport? Report, GroundVertical? Probe) Evaluate(GroundCalcKind kind, GroundFoundation f,
        GroundStructure structure, SiteLoadField site, IReadOnlyList<GroundIge> soils,
        Func<double, double, VirtualBorehole> geology, IReadOnlyList<GroundPlanningVertex> vertices,
        Sp22Options options, Point2d? point, CancellationToken token, Vec2d[][]? floors, Point2d[][]? backfill, BackfillSchedule? schedule,
        bool centerOnly = false)
    {
        token.ThrowIfCancellationRequested();
        var field = site.Foundations.Single(t => t.FoundationId == f.Id);
        var s = field.Summary;
        if (f.Kind == GroundFoundationKind.Pile || s.BaseElevationZ is not double fl ||
           f.Fl == null || s.AvgPressureQ <= 0 || field.Patches.Count == 0 ||
           site.Diagnostics.Any(d => d.Severity == ValidationSeverity.Error))
            throw new GroundInputException("GroundCalcLoad");
        if (options.Method is not (1 or 2) || options.Grid is < 2 or > 201 ||
           !(options.PitMargin >= 0 && options.EeRatio > 0 && options.Step > 0 &&
             double.IsFinite(options.PitMargin + options.EeRatio + options.Step)))
            throw new GroundInputException("GroundCalcGeometry");
        var ring = SiteLoadFieldBuilder.ResolveShallowFootprint(f, SldMesh.Read(f), out var holes);
        if (ring.Length < 3) throw new GroundInputException("GroundCalcGeometry");
        var shape = PolygonMoments.Compute(ring, holes);
        double x = shape.CentroidX, y = shape.CentroidY, angle = (f.AlfaDeg ?? 0) * Math.PI / 180;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double U(Point2d p) => (p.X - x) * cos + (p.Y - y) * sin;
        double V(Point2d p) => (p.Y - y) * cos - (p.X - x) * sin;
        Point2d Global(double u, double v) => new(x + u * cos - v * sin, y + u * sin + v * cos);
        double u0 = ring.Min(U), v0 = ring.Min(V), a = ring.Max(U) - u0, b = ring.Max(V) - v0;
        double width = Math.Min(a, b), length = Math.Max(a, b);
        if (!(width > 0 && shape.Area > 0)) throw new GroundInputException("GroundCalcGeometry");
        bool rect = holes.Length == 0 && Math.Abs(shape.Area - a * b) < 1e-5 * a * b;
        SurfaceMesh Surface(GroundPlanningKind k)
        {
            var v = vertices.Where(t => t.Kind == k && t.RingIndex == 0).ToArray();
            return FanTriangulator.Triangulate(v.Select(t => new Point2d(t.X, t.Y)).ToArray(), v.Select(t => t.Z).ToArray());
        }
        var red = Surface(GroundPlanningKind.Red); var black = Surface(GroundPlanningKind.Black);
        var warnings = new List<string>();
        if (options.VariantId.HasValue)
            warnings.Add(kind == GroundCalcKind.Sp22RP
                ? options.SideGamma.HasValue ? "GeoSideManual" : "GeoSideColumn"
                : "GeoStressNote");
        // Контакт уже перенесён на низ. Поправка к d₁ включена в DL − fl.
        // В смешанном варианте смещение определяем только для текущей опоры.
        double pad = f.Fl.Value - fl;
        bool prepared = options.Preparation != PreparationMaterial.Unspecified;
        bool regular = rect && field.Patches.Count == 1 && !s.HasPartialLiftOff;
        bool eligible = regular && f.Kind is (GroundFoundationKind.Column or GroundFoundationKind.Strip) &&
            options.ReactionsFrom == null && !f.Basement && field.SourceKind != LoadFieldSourceKind.SldMeshElements;
        if (prepared)
        {
            if (!eligible || !options.ContactAtPreparation || !options.VariantId.HasValue ||
                !(pad > 0 && double.IsFinite(pad)) ||
                options.Preparation is not (PreparationMaterial.Concrete or PreparationMaterial.CrushedStone) ||
                kind != GroundCalcKind.Sp22RP && (kind != GroundCalcKind.Sp22Settlement || options.SettlementModel != SettlementModel.Sp22))
                throw new GroundInputException("GeoPreparationInvalid");
            if (!(options.SideGamma is > 0 && double.IsFinite(options.SideGamma.Value)))
                throw new GroundInputException("GeoOverburden");
        }
        bool neighborsOnly = options.ContactAtPreparation && options.VariantId.HasValue && pad == 0;
        if (options.ContactAtPreparation && !neighborsOnly && kind == GroundCalcKind.Sp22RP && !prepared)
            throw new GroundInputException("GeoContactRequired");
        if (options.ContactAtPreparation) warnings.Add(neighborsOnly ? "GeoNeighborPad" : "GeoTransferredContact");
        if (site.Diagnostics.Count > 0) warnings.Add("GroundCalcReview");
        if (!rect) warnings.Add("GroundCalcBounds");
        if (kind == GroundCalcKind.Sp22RP && field.SourceKind == LoadFieldSourceKind.SldMeshElements) warnings.Add("GroundCalcMesh");
        double Design(Point2d t, double natural, VirtualBorehole sample) => sample.Surface.Design ?? red.TrySampleElevation(t.X, t.Y) ??
            (f.D1 is double depth ? f.Fl.Value + depth : f.Dl ?? natural);
        double Natural(Point2d t, VirtualBorehole bore) =>
            bore.Surface.Natural ?? black.TrySampleElevation(t.X, t.Y) ?? f.Nl ?? bore.NaturalColumn?.ZTop ?? bore.ZTop;
        Sp22Column Column(Point2d t, bool resistance = false, VirtualBorehole? sample = null)
        {
            var bore = sample ?? geology(t.X, t.Y);
            if (bore.NaturalColumn != null && bore.ZTop < fl - 1e-6)
                throw new GroundInputException("GeoContactGap");
            double nl = Natural(t, bore);
            double dl = Design(t, nl, bore);
            if (prepared && !(dl >= f.Fl.Value))
                throw new GroundInputException("GeoPreparationInvalid");
            if (resistance && f.Kind == GroundFoundationKind.Raft)
                dl = Math.Min(dl, ring.Min(p =>
                {
                    var corner = geology(p.X, p.Y);
                    return Design(p, Natural(p, corner), corner);
                }));
            if (resistance && options.SideGamma == null && bore.NaturalColumn != null && dl > bore.ZTop + 1e-7)
                throw new GroundInputException("GeoOverburden");
            return new(bore, fl, dl, nl, options);
        }

        Point2d center = new(x, y);
        // Контрольные вертикали дополняют расчётные точки, но не гарантируют сплошное покрытие.
        if (options.VariantId.HasValue && point == null)
        {
            foreach (var loop in holes.Prepend(ring))
            for (int i = 0; i < loop.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var p = loop[i];
                var q = loop[(i + 1) % loop.Length];
                _ = Column(p);
                _ = Column(new((p.X + q.X) / 2, (p.Y + q.Y) / 2));
            }
            if (rect)
                for (int i = 1; i < 8; i++)
                for (int j = 1; j < 8; j++)
                {
                    token.ThrowIfCancellationRequested();
                    _ = Column(Global(u0 + a * i / 8, v0 + b * j / 8));
                }
        }
        if (kind == GroundCalcKind.Sp22RP)
        {
            var l = geology(x, y).Layers.FirstOrDefault(t => t.AbsTop >= fl && t.AbsBot < fl);
            int soil = soils.FirstOrDefault(t => t.Id == l?.IgeId)?.GroundTypeIdx ?? 0;
            if (soil == 5) warnings.Add("GeoLooseSand");
            double edge = s.MaxPressureQ;
            if (rect && field.Patches.Count == 1)
            {
                var patch = field.Patches[0];
                edge = new[] { Global(a / 2, 0), Global(-a / 2, 0), Global(0, b / 2), Global(0, -b / 2) }
                    .Max(t => patch.EvaluatePressureAt(t.X, t.Y));
            }
            var column = Column(center, true);
            // Только (5.7) и глубина осреднения по 5.6.10. Пятно давления не меняется.
            double resistanceWidth = prepared ? width + 2 * pad : width;
            Resistance r;
            try
            {
                r = column.Check(f, structure, resistanceWidth, soil, s.AvgPressureQ, s.MinPressureQ,
                    edge, s.MaxPressureQ, s.HasPartialLiftOff);
            }
            catch (GroundInputException ex) when (ex.Message == "GroundCalcSoil")
            {
                ex.SoilIssues = column.Diagnose(f, center, resistanceWidth, soil, ex).ToArray();
                throw;
            }
            // П. 5.6.27. Полный контакт ещё не гарантирует допустимый эксцентриситет.
            if (rect && field.SourceKind == LoadFieldSourceKind.GoverningLoad && r.R < 150 &&
                (!r.FullContact || r.Min < (.25 - 1e-12) * r.Max))
                warnings.Add("GeoLowRatio");
            return (new(options, r, [], 0, 0, null, null, [], warnings.ToArray())
                { PreparationThickness = prepared ? pad : null, ResistanceWidth = resistanceWidth }, null);
        }

        if (options.BackfillStep.HasValue != (schedule != null) ||
            schedule != null && (options.BackfillKpa.HasValue || options.UniformKpa is not (null or 0)))
            throw new GroundInputException("GeoDuplicate");
        if (schedule?.OutsideArea > 0) throw new GroundInputException("GeoOutsideAuto");
        if (schedule?.Area == 0) warnings.Add("GeoNoFill");
        double qFill = options.BackfillKpa ?? 0, qUniform = options.UniformKpa ?? 0;
        if (!(qFill >= 0 && qUniform >= 0 && double.IsFinite(qFill + qUniform)) ||
            qFill > 0 && backfill is not { Length: > 0 })
            throw new GroundInputException("GeoLoadInvalid");
        Point2d[][]? plan = null;
        double pitWidth = 0, pitLength = 0;
        if (options.PitIds is { Length: > 0 })
        {
            if (floors == null) throw new GroundInputException("GroundPitInvalid");
            static Vec2d[] ConvertRing(Point2d[] r) => r.Select(t => new Vec2d(t.X,t.Y)).ToArray();
            var footprint = new Polygon2d(ConvertRing(ring), holes.Select(ConvertRing).ToArray(), true);
            var triangles = Earthworks.FloorUnion([new(footprint, fl)]);
            double covered = triangles.Sum(t => floors.Sum(part =>
                Math.Abs(PolygonOps2d.SignedArea(PolygonClip2d.ClipRingByConvex(t,part)))));
            if (Math.Abs(covered - shape.Area) > 1e-8 * Math.Max(1,shape.Area))
                throw new GroundInputException("GroundPitCoverage");
            plan = floors.Select(part => part.Select(v => new Point2d(v.X,v.Y)).ToArray()).ToArray();
            // Для прямоугольника произвольного поворота на центральной вертикали сохраняем таблицу 5.8.
            var vertices2d = floors.SelectMany(part => part).ToArray();
            var axis = (floors[0][1] - floors[0][0]).Normalized();
            var offsets = vertices2d.Select(v => v-new Vec2d(x,y)).ToArray();
            double u = offsets.Max(v => Math.Abs(axis.Dot(v)));
            double vMax = offsets.Max(v => Math.Abs(axis.Cross(v)));
            double area = floors.Sum(part => Math.Abs(PolygonOps2d.SignedArea(part)));
            if (Math.Abs(4*u*vMax-area) <= 1e-8*area)
            {
                pitWidth = 2*Math.Min(u,vMax);
                pitLength = 2*Math.Max(u,vMax);
            }
            warnings.Add("GroundPitModel");
        }
        var own = new BoussinesqStressField(field.Patches);
        var nearby = new BoussinesqStressField(site.AllPatches.Where(t => t.FoundationId != f.Id));
        double pa = a / 2 + options.PitMargin, pb = b / 2 + options.PitMargin;
        var pit = Rectangle(Global, a, b, options.PitMargin);
        double? fillArea = null;
        if (qFill > 0 && point == null)
        {
            // Геометрия нагрузки независима от плана разгрузки. За его пределами возможен повторный учёт веса.
            var unloading = floors != null && plan != null ? floors :
                [pit.Select(v => new Vec2d(v.X, v.Y)).ToArray()];
            fillArea = backfill!.Sum(cell => PolygonMoments.Compute(cell).Area);
            double covered = 0;
            foreach (var cell in backfill!)
            {
                var outline = cell.Select(v => new Vec2d(v.X, v.Y)).ToArray();
                covered += unloading.Sum(part =>
                    Math.Abs(PolygonOps2d.SignedArea(PolygonClip2d.ClipRingByConvex(outline, part))));
            }
            if (fillArea.Value - covered > 1e-8 * Math.Max(1, fillArea.Value))
                warnings.Add("GeoOutsidePit");
        }
        double CentralPressure(double z) => z <= 6 * width
            ? s.AvgPressureQ * Sp22Tables.Alpha(2 * z / width, length / width)
            : own.At(x, y, fl - z);
        bool rectangularTilt = rect && length / width <= 10;
        IEnumerable<Point2d> TiltGrid()
        {
            for (int i = 0; i < 9; i++)
                for (int j = 0; j < 9; j++)
                {
                    var t = Global(u0 + a * (i + .5) / 9, v0 + b * (j + .5) / 9);
                    if (BoussinesqStressField.Integral(ring, t.X, t.Y, 0) > .5 &&
                        !holes.Any(h => BoussinesqStressField.Integral(h, t.X, t.Y, 0) > .5))
                        yield return t;
                }
        }

        List<StressRow> Vertical(Point2d t, bool uniform = false, VirtualBorehole? sample = null,
            Action<BaseStress>? captureBase = null)
        {
            bool central = t == center;
            double Pit(double z)
            {
                if (plan == null)
                    return central && z <= 6 * Math.Min(2 * pa, 2 * pb)
                        ? Sp22Tables.Alpha(z / Math.Min(pa, pb), Math.Max(pa / pb, pb / pa))
                        : BoussinesqStressField.Integral(pit, t.X, t.Y, z);
                if (central && pitWidth > 0 && z <= 6 * pitWidth)
                    return Sp22Tables.Alpha(2*z/pitWidth, pitLength/pitWidth);
                return Math.Clamp(plan.Sum(part => BoussinesqStressField.Integral(part,t.X,t.Y,z)),0,1);
            }
            double Stress(double z)
            {
                token.ThrowIfCancellationRequested();
                double local = central && regular && z <= 6 * width
                    ? CentralPressure(z)
                    : uniform ? s.AvgPressureQ * BoussinesqStressField.Integral(ring, t.X, t.Y, z)
                    : own.At(t.X, t.Y, fl - z);
                // Пп. 5.6.38–39. Давления вне пятна не меняют реакцию подошвы и разгрузку.
                double extra = qUniform;
                if (qFill > 0 && z > 0)
                    extra += qFill * Math.Clamp(backfill!.Sum(cell =>
                        BoussinesqStressField.Integral(cell, t.X, t.Y, z)), 0, 1);
                if (schedule != null && z > 0)
                    extra += schedule.Stress(t, z);
                return local + nearby.At(t.X, t.Y, fl - z) + extra;
            }
            var column = Column(t, sample: sample);
            try
            {
                return column.Settle(width, s.AvgPressureQ, Stress, Pit, captureBase);
            }
            catch (GroundInputException ex) when (ex.Message == "GroundCalcSoil")
            {
                var issues = column.Diagnose(f, t, width, null, ex).ToList();
                // При остановке до расчёта крена проверяем также остальные его вертикали.
                if (point == null && (kind == GroundCalcKind.Sp22Settlement || (rectangularTilt && (central || uniform))))
                {
                    IEnumerable<Point2d> tilt = rectangularTilt
                        ? [Global(a / 4, 0), Global(-a / 4, 0), Global(0, b / 4), Global(0, -b / 4)]
                        : TiltGrid();
                    foreach (var other in tilt.Prepend(center).Distinct())
                    {
                        token.ThrowIfCancellationRequested();
                        if (other != t)
                            issues.AddRange(Column(other).Diagnose(f, other, width, null, null));
                    }
                }
                ex.SoilIssues = issues;
                throw;
            }
        }
        if (centerOnly)
        {
            var bore = geology(center.X, center.Y);
            return (null, new(center, Vertical(center, sample: bore).ToArray(), fl, bore));
        }
        if (point is { } p0)
        {
            if (!double.IsFinite(p0.X) || !double.IsFinite(p0.Y) ||
                !PolygonMoments.Covers(ring, holes, p0))
                throw new GroundInputException("GrOutsideFoot");
            var bore = geology(p0.X, p0.Y);
            return (null, new(p0, Vertical(p0, sample: bore).ToArray(), fl, bore));
        }
        BaseStress? atBase = null;
        var centralBore = geology(x, y);
        var rows = Vertical(center, sample: centralBore, captureBase: value => atBase = value);
        WeakLayerCheck? weak = null;
        if (kind == GroundCalcKind.Sp22Settlement)
            weak = eligible && options.SettlementModel == SettlementModel.Sp22 &&
                (!options.ContactAtPreparation || neighborsOnly || prepared)
                ? Column(center, sample: centralBore).CheckWeakLayers(f, structure, soils, rows, width, length,
                    s.TotalForceN, CentralPressure, token)
                : new(WeakStatus.Unsupported, []);
        double? tx = null, ty = null;
        if (rectangularTilt)
        {
            // Отдельно определяем крен от момента и уклон осадок при центральной нагрузке.
            double Background(double u, double v) => Vertical(Global(u, v), true).Sum(r => r.SiMm) / 1000;
            Point2d resultant = new(s.ResultantX, s.ResultantY);
            double tu = Sp22Column.Tilt(rows, s.TotalForceN * U(resultant), a, b)
                       + (Background(a / 4, 0) - Background(-a / 4, 0)) / (a / 2);
            double tv = Sp22Column.Tilt(rows, s.TotalForceN * V(resultant), b, a)
                       + (Background(0, b / 4) - Background(0, -b / 4)) / (b / 2);
            tx = tu * cos - tv * sin; ty = tu * sin + tv * cos;
        }
        else if (kind == GroundCalcKind.Sp22Settlement)
        {
            var sample = new List<(Point2d, double, double)>();
            foreach (var t in TiltGrid())
                sample.Add((t, Vertical(t).Sum(r => r.SiMm) / 1000, 1));
            (tx, ty) = FitTilt(sample);
        }

        FieldPoint[] points = [];
        List<FieldCell>? cells = null;
        FieldCell? boundary = null;
        if (kind == GroundCalcKind.SubgradeField)
        {
            cells = [];
            warnings.Add("GroundCalcLocalOnly");
            if (options.Method == 1) warnings.Add("GroundCalcSecant");
            var samples = new List<(Point2d Point, double Q)>();
            bool mesh = field.Patches.Count > 1 || field.SourceKind is LoadFieldSourceKind.SldMeshElements or LoadFieldSourceKind.FemReactions;
            if (mesh)
            {
                foreach (var p in field.Patches)
                {
                    samples.Add((new(p.CentroidX, p.CentroidY), p.PressureAvg));
                    cells.Add(new(p.OuterRing,p.Holes));
                }
            }
            else
            {
                var patch = field.Patches[0];
                boundary = new(patch.OuterRing,patch.Holes);
                Point2d Corner(int i,int j) => Global(u0+a*i/options.Grid,v0+b*j/options.Grid);
                for (int i = 0; i < options.Grid; i++)
                    for (int j = 0; j < options.Grid; j++)
                    {
                        var t = Global(u0 + a * (i + .5) / options.Grid, v0 + b * (j + .5) / options.Grid);
                        if (BoussinesqStressField.Integral(patch.OuterRing, t.X, t.Y, 0) > .5 &&
                           !patch.Holes.Any(h => BoussinesqStressField.Integral(h, t.X, t.Y, 0) > .5))
                        {
                            samples.Add((t, patch.EvaluatePressureAt(t.X, t.Y)));
                            cells.Add(new([Corner(i,j),Corner(i+1,j),Corner(i+1,j+1),Corner(i,j+1)],[]));
                        }
                    }
            }
            if (samples.Count == 0) throw new GroundInputException("GroundCalcGeometry");
            points = new FieldPoint[samples.Count];
            ISubgradeModulusMethod method = new PasternakMethod(options.Method == 1, options.BedFormula);
            try
            {
                Parallel.For(0, samples.Count, i =>
                {
                    var (t, q) = samples[i];
                    var profile = Vertical(t);
                    double mm = profile.Sum(r => r.SiMm);
                    if (!(mm > 0 && q >= 0)) throw new GroundInputException("GroundCalcSettlement");
                    var m = method.Compute(q, mm / 1000, profile.Select(r => new BedLayer(r.H, r.E, r.Nu)).ToArray());
                    points[i] = new(t.X, t.Y, q, mm, profile[^1].Z, m.C1, m.C2);
                });
            }
            catch (AggregateException ex) when (ex.InnerException is GroundInputException input) { throw input; }
            if (tx == null)
                (tx, ty) = FitTilt(points.Select((p, i) => (new Point2d(p.X, p.Y), p.Smm / 1000, mesh ? field.Patches[i].Area : 1)));
        }
        if (!rect || length / width > 10) warnings.Add(tx == null ? "GroundCalcNoTilt" : "GroundCalcFit");
        CollapseNode[]? profile = null;
        if (eligible && kind == GroundCalcKind.Sp22Settlement && !options.ContactAtPreparation &&
            options.SettlementModel == SettlementModel.Sp22 && atBase != null)
        {
            var layers = centralBore.Layers.Where(l => l.AbsBot < fl).OrderByDescending(l => l.AbsTop).ToArray();
            int layer = 0;
            string Soil(double z)
            {
                while (layer < layers.Length && layers[layer].AbsBot >= fl-z-1e-8) layer++;
                return layer < layers.Length ? layers[layer].IgeId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
            }
            profile = [new(0,atBase.SigmaG,atBase.SigmaG+atBase.SigmaP-atBase.SigmaY,Soil(0)),
                ..rows.Select(r => new CollapseNode(r.Z,r.SigmaG,r.SigmaG+r.SigmaP-r.SigmaY,Soil(r.Z)))];
        }
        return (new(options, null, rows.ToArray(), rows.Sum(r => r.SiMm), rows[^1].Z, tx, ty, points, warnings.ToArray())
            { PreparationThickness = prepared ? pad : null, WeakLayers=weak, AtBase=atBase, CollapseProfile=profile,
                CollapseWidth=profile == null ? null : width, CollapsePressure=profile == null ? null : s.AvgPressureQ, Schedule=schedule, BackfillArea=schedule?.Area ?? fillArea, FieldCells=cells?.ToArray(), FieldBoundary=boundary, Footprint=new(ring,holes) }, null);
    }
}
