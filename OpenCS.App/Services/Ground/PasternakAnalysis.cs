using CSfea.Core;
using CSgeometry;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;

namespace OpenCS.Services.Ground;

/// <summary>Совместный расчёт штампа или упругой плиты и грунтовой области в CSfea.</summary>
public static class PasternakAnalysis
{
    internal static LinearLaminateResponse? BuildPlateSection(GroundFoundation f, PasternakSettings settings,
        bool isTarget = true)
    {
        var saved = f.GetPlateParams();
        double? eOpt = isTarget
            ? settings.PlateEMPa ?? saved?.PlateEMPa
            : saved?.PlateEMPa ?? (f.Kind == GroundFoundationKind.Raft && f.H > 0 ? settings.PlateEMPa : null);
        if (eOpt is not double e) return null;
        double nu = isTarget && settings.PlateEMPa != null ? settings.PlateNu : (saved?.PlateNu ?? settings.PlateNu);
        double h = (isTarget ? settings.Thickness : null) ?? f.H ?? 0;
        if (!(e > 0 && h > 0 && nu >= 0 && nu < .5 && double.IsFinite(e + h)))
            throw new GroundInputException("GroundCalcPlate");
        double young = e * 1e6;
        return new(new Laminate([new Ply(new OrthotropicMaterial(young, young, nu, young / (2 * (1 + nu))), 0, h)]));
    }

    internal static List<BedLayer> ExtractBedLayers(VirtualBorehole bore, double fl, double hc)
    {
        var layers = new List<BedLayer>();
        double top = fl;
        foreach (var layer in bore.Layers)
        {
            if (layer.AbsBot >= top) continue;
            if (layer.AbsTop < top - 1e-6) break;
            double bottom = Math.Max(fl - hc, layer.AbsBot);
            if (!layer.Props.TryGetValue("E", out double e) || !layer.Props.TryGetValue("Nu", out double nu)
                || !(e > 0 && nu >= 0 && nu < .5)) throw new GroundInputException("GroundCalcSoil");
            layers.Add(new(top - bottom, e * 1000, nu));
            top = bottom;
            if (top <= fl - hc + 1e-7) break;
        }
        if (top > fl - hc + 1e-6) throw new GroundInputException("GroundCalcDepth");
        return layers;
    }

    internal static Moduli ComputeLayeredModuli(VirtualBorehole bore, double fl, double hc, PasternakMethod method) =>
        method.Compute(0, 0, ExtractBedLayers(bore, fl, hc));

    /// <summary>Строит развёртку НДС массива грунта по глубине по К. Г. Шашкину (1999, ф. 8) в точке (x, y).</summary>
    public static SoilDepthProfileRow[]? BuildDepthProfileAt(
        PasternakReport rep, double x, double y, double fl, double hc, VirtualBorehole bore, double stepM = 0.25)
    {
        if (rep.BedMode == 4 || rep.Cells.Length == 0 || !(hc > 0)) return null;
        double w0M = 0, pressureKpa = 0, gradX = 0, gradY = 0;
        bool found = false;
        foreach (var cell in rep.Cells)
        {
            var a = rep.Nodes[cell.A]; var b = rep.Nodes[cell.B]; var c = rep.Nodes[cell.C];
            double dx1 = b.X - a.X, dy1 = b.Y - a.Y, dx2 = c.X - a.X, dy2 = c.Y - a.Y;
            double det = dx1 * dy2 - dy1 * dx2;
            if (Math.Abs(det) <= 1e-16) continue;
            double px = x - a.X, py = y - a.Y;
            double lb = (px * dy2 - py * dx2) / det;
            double lc = (dx1 * py - dy1 * px) / det;
            double la = 1 - lb - lc;
            if (la >= -1e-6 && lb >= -1e-6 && lc >= -1e-6)
            {
                double wa = (a.Wmm - a.BackgroundMm) / 1000.0;
                double wb = (b.Wmm - b.BackgroundMm) / 1000.0;
                double wc = (c.Wmm - c.BackgroundMm) / 1000.0;
                w0M = la * wa + lb * wb + lc * wc;
                double qa = cell.Plate ? Math.Max(0, a.ContactKpa ?? 0) : 0;
                double qb = cell.Plate ? Math.Max(0, b.ContactKpa ?? 0) : 0;
                double qc = cell.Plate ? Math.Max(0, c.ContactKpa ?? 0) : 0;
                pressureKpa = la * qa + lb * qb + lc * qc;
                gradX = ((wb - wa) * dy2 - (wc - wa) * dy1) / det;
                gradY = ((wc - wa) * dx1 - (wb - wa) * dx2) / det;
                found = true;
                break;
            }
        }
        if (!found)
        {
            var nearest = rep.Nodes.OrderBy(n => (n.X - x) * (n.X - x) + (n.Y - y) * (n.Y - y)).First();
            w0M = (nearest.Wmm - nearest.BackgroundMm) / 1000.0;
            pressureKpa = nearest.Area > 0 ? Math.Max(0, nearest.ContactKpa ?? 0) : 0;
        }
        try
        {
            var layers = ExtractBedLayers(bore, fl, hc);
            return ShashkinUnfolding.Compute(layers, w0M, pressureKpa, gradX, gradY, stepM);
        }
        catch (GroundInputException) { return null; }
    }

    /// <summary>Оценивает минимальную абсолютную отметку влияния соседей, заложенных ниже fl.</summary>
    internal static double EstimateDeepNeighborFloor(SiteLoadField site, int targetId, double fl,
        Func<double, double, VirtualBorehole> geology, Sp22Options options,
        IReadOnlyDictionary<int, double>? knownBottoms = null)
    {
        double floor = double.PositiveInfinity;
        foreach (var neighbor in site.Foundations)
        {
            if (neighbor.FoundationId == targetId || neighbor.ExcludedFromInteraction || neighbor.Patches.Count == 0)
                continue;
            if (neighbor.Summary.BaseElevationZ is not double nFl || nFl >= fl - 1e-5)
                continue;

            if (knownBottoms != null && knownBottoms.TryGetValue(neighbor.FoundationId, out double known))
            {
                floor = Math.Min(floor, known);
                continue;
            }

            double area = Math.Max(0.25, neighbor.Summary.FootprintArea > 0 ? neighbor.Summary.FootprintArea : neighbor.Summary.ActiveArea);
            double width = Math.Sqrt(area);
            double minHc = Math.Min(10.0, width <= 10 ? width / 2 : 4 + 0.1 * width);
            try
            {
                double cx = neighbor.Summary.ResultantX, cy = neighbor.Summary.ResultantY;
                var bore = geology(cx, cy);
                var field = new BoussinesqStressField(neighbor.Patches);
                var col = new Sp22Column(bore, nFl, bore.ZTop, bore.ZTop, options with { PitMargin = 0 });
                var rows = col.Settle(width, Math.Max(1.0, neighbor.Summary.AvgPressureQ),
                    z => field.At(cx, cy, nFl - z), _ => 0);
                double hc = rows.Count > 0 ? rows[^1].Z : minHc;
                floor = Math.Min(floor, nFl - Math.Max(minHc, hc));
            }
            catch (GroundInputException)
            {
                floor = Math.Min(floor, nFl - minHc);
            }
        }
        return floor;
    }

    static double NaturalStressAt(VirtualBorehole bore, double elevation)
    {
        double top = bore.ZTop;
        if (top <= elevation) return 0;
        double sum = 0;
        foreach (var layer in bore.Layers)
        {
            if (layer.AbsBot >= top) continue;
            if (layer.AbsTop < top - 1e-6) break;
            double end = Math.Max(elevation, layer.AbsBot);
            if (!layer.Props.TryGetValue("RoII", out double gamma) || !(gamma > 0)) break;
            double wet = bore.Wl is double wl ? Math.Max(0, Math.Min(wl, top) - end) : 0;
            sum += Math.Max(0, gamma * (top - end) - 9.81 * wet);
            top = end;
            if (top <= elevation + 1e-7) break;
        }
        return sum;
    }

    /// <summary>Параллельный расчёт свободной осадки w₀ (м) от разноуровневых соседей в узлах сетки.</summary>
    internal static double[] ComputeBackgroundSettlements(
        double[][] nodes,
        VirtualBorehole[]? cachedColumns,
        Func<double, double, VirtualBorehole> geology,
        double fl,
        DepthTree depths,
        BoussinesqStressField shifted,
        double deepNeighborFloor,
        double minPlateSpan,
        double stepOption)
    {
        var free = new double[nodes.Length];
        double maxStep = Math.Min(stepOption, .4 * Math.Max(0.1, minPlateSpan));
        bool hasDeep = double.IsFinite(deepNeighborFloor) && deepNeighborFloor < fl - 1e-5;
        try
        {
            Parallel.For(0, nodes.Length, i =>
            {
                double x = nodes[i][0], y = nodes[i][1];
                double hc = depths.Nearest(x, y).Hc;
                double hcLimit = fl - hc;
                double targetFloor = hasDeep ? Math.Min(hcLimit, deepNeighborFloor) : hcLimit;
                var bore = cachedColumns != null ? cachedColumns[i] : geology(x, y);
                double top = fl, settlement = 0;
                double sigmaG = NaturalStressAt(bore, fl);
                double lastStress = 0;

                foreach (var layer in bore.Layers)
                {
                    if (layer.AbsBot >= top) continue;
                    if (layer.AbsTop < top - 1e-6) break;
                    if (!layer.Props.TryGetValue("E", out double e) || !(e > 0))
                        throw new GroundInputException("GroundCalcSoil");
                    double gamma = layer.Props.TryGetValue("RoII", out double ro) && ro > 0 ? ro : 18.0;
                    double bottom = Math.Max(targetFloor, layer.AbsBot);
                    int n = Math.Max(1, (int)Math.Ceiling((top - bottom) / maxStep));
                    double dz = (top - bottom) / n;
                    for (int k = 0; k < n; k++)
                    {
                        double zTopStep = top - k * dz;
                        double zBotStep = zTopStep - dz;
                        double zMid = 0.5 * (zTopStep + zBotStep);
                        double sp = shifted.At(x, y, zMid);
                        lastStress = sp;
                        if (sp > 0) settlement += .8 * dz * sp / (1000 * e);
                        double wet = bore.Wl is double wl ? Math.Max(0, Math.Min(wl, zTopStep) - zBotStep) : 0;
                        sigmaG += Math.Max(0, gamma * dz - 9.81 * wet);
                    }
                    top = bottom;
                    if (top <= targetFloor + 1e-7) break;
                }

                // В пределах собственной сжимаемой толщи Hc нехватка геологии всегда блокирует расчёт.
                if (top > hcLimit + 1e-6) throw new GroundInputException("GroundCalcDepth");
                // Ниже Hc для глубокого соседа требуем геологию, только если вклад на забое ещё существенен.
                if (top > targetFloor + 1e-6 && lastStress > 0.05 * Math.Max(1.0, sigmaG))
                    throw new GroundInputException("GroundCalcDepth");

                free[i] = settlement;
            });
        }
        catch (AggregateException ex) when (ex.InnerException is GroundInputException input)
        {
            throw input;
        }
        return free;
    }

    internal static PasternakReport SolveOnMesh(
        double[][] nodes,
        List<(int A, int B, int C, bool Plate)> cells,
        double[] ownForces,
        double[] adjacentForces,
        double[] freeSettlement,
        SoilTriangle[] soil,
        LinearLaminateResponse? section,
        Polygon2d plate,
        double totalOwnForceKn,
        double padMeters,
        bool allowLiftOff)
    {
        PasternakSolution solution;
        try
        {
            solution = PasternakSolver.Solve(nodes, soil, ownForces, section, freeSettlement, adjacentForces, allowLiftOff);
        }
        catch (PasternakOverturningException)
        {
            throw new GroundInputException("GroundCalcOverturning");
        }

        var output = new PasternakNode[nodes.Length];
        double contact = 0;
        var plateW = solution.PlateSettlement ?? solution.Settlement;
        var contactR = solution.ContactReaction ?? solution.Reaction;
        var inContact = solution.InContact;

        for (int i = 0; i < nodes.Length; i++)
        {
            double area = solution.ContactArea[i];
            double rcKn = area > 0 ? contactR[i] / 1000 : 0;
            if (area > 0) contact += rcKn;
            double wSoilMm = solution.Settlement[i] * 1000;
            double? wPlateMm = area > 0 ? plateW[i] * 1000 : null;
            double gapMm = area > 0 ? Math.Max(0, wSoilMm - plateW[i] * 1000) : 0;
            bool nodeContact = area <= 0 || inContact == null || inContact[i];
            output[i] = new(
                nodes[i][0], nodes[i][1], wSoilMm,
                area > 0 ? rcKn / area : null,
                solution.Reaction[i] / 1000,
                (ownForces[i] + adjacentForces[i]) / 1000,
                area, freeSettlement[i] * 1000,
                wPlateMm, gapMm, nodeContact);
        }

        double mean = output.Where(t => t.Area > 0).Sum(t => t.PlateWmm!.Value * t.Area) / plate.Area;
        var (tx, ty) = ShallowCalculation.FitTilt(output.Where(p => p.Area > 0)
            .Select(p => (new Point2d(p.X, p.Y), p.PlateWmm!.Value / 1000, p.Area)));
        double balance = Math.Max(
            Math.Abs(solution.InsideForce + solution.OutsideForce - solution.Load) / Math.Max(1, Math.Abs(solution.Load)),
            Math.Abs(contact - totalOwnForceKn) / Math.Max(1, totalOwnForceKn));
        if (balance > 1e-4 || solution.RelativeResidual > 1e-4 || solution.MomentBalance > 1e-4 || tx == null || ty == null)
            throw new GroundInputException("GroundCalcTransfer");

        return new(output, soil.Select(t => new PasternakCell(t.A, t.B, t.C, t.Plate, t.C1 / 1000, t.C2 / 1000)).ToArray(),
            solution.Load / 1000, solution.InsideForce / 1000, solution.OutsideForce / 1000, contact, balance,
            solution.RelativeResidual, padMeters, 0, mean, tx.Value, ty.Value,
            solution.MomentBalance, solution.LiftOffAreaRatio, solution.ContactIterations,
            1, 0, true, allowLiftOff, 2, false);
    }

    public static GroundReport Run(GroundFoundation f, SiteLoadField site, Sp22Options options,
        GroundReport? profile, Func<double, double, VirtualBorehole> geology)
    {
        var settings = options.Pasternak ?? new();
        var field = site.Foundations.Single(t => t.FoundationId == f.Id);
        if (f.Kind == GroundFoundationKind.Pile || f.Fl is not double fl || field.Patches.Count == 0 ||
            field.Summary.TotalForceN <= 0 || site.Diagnostics.Any(d => d.Severity == ValidationSeverity.Error))
            throw new GroundInputException("GroundCalcLoad");
        if (!(settings.Padding >= 3 && settings.Padding <= 20 && options.Grid >= 3 && options.Grid <= 201))
            throw new GroundInputException("GroundCalcSize");

        var warnings = new List<string>();
        if (options.VariantId.HasValue) warnings.Add("GeoCalcNote");
        if (options.BackfillKpa == 0) warnings.Add("GeoFillZero");
        if (!settings.AllowLiftOff) warnings.Add("GroundCalcBilateral");
        var contour = SiteLoadFieldBuilder.ResolveShallowFootprint(f, SldMesh.Read(f), out var holes);
        if (contour.Length < 3) throw new GroundInputException("GroundCalcGeometry");
        var plate = PasternakMesh.PolygonOf(contour, holes);
        var bounds = plate.Bounds;
        var neighbors = site.AllPatches.Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - fl) < 1e-5).ToArray();
        var otherLevels = site.AllPatches.Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - fl) >= 1e-5).ToArray();
        var shifted = new BoussinesqStressField(otherLevels);
        if (otherLevels.Length > 0) warnings.Add("GroundCalcLevel");
        var depths = profile == null ? null : new DepthTree(profile.Points, 0);
        if (otherLevels.Length > 0 && depths == null) throw new GroundInputException("GroundCalcDepth");
        double deepFloor = otherLevels.Length > 0
            ? EstimateDeepNeighborFloor(site, f.Id, fl, geology, options)
            : double.PositiveInfinity;

        if (neighbors.Length > 0) warnings.Add("GroundCalcAdjacent");
        foreach (var p in neighbors)
            foreach (var t in p.OuterRing) bounds = bounds.ExpandToInclude(t.X, t.Y);
        if (field.SourceKind == LoadFieldSourceKind.SldMeshElements) warnings.Add("GroundCalcEquivalent");

        var section = BuildPlateSection(f, settings, isTarget: true);
        double scale;
        Func<double, double, Moduli> bed;
        if (settings.C1 != null || settings.C2 != null)
        {
            if (!(settings.C1 > 0 && settings.C2 > 0 && double.IsFinite(settings.C1.Value + settings.C2.Value)))
                throw new GroundInputException("GroundCalcConstants");
            var value = new Moduli(settings.C1.Value, settings.C2.Value);
            bed = (_, _) => value;
            scale = Math.Sqrt(value.C2 / value.C1);
        }
        else
        {
            warnings.Add("GroundCalcExtension");
            var samples = profile?.Points ?? throw new GroundInputException("GroundCalcDepth");
            scale = samples.Max(p => Math.Sqrt(p.C2 / p.C1));
            var method = new PasternakMethod(false, options.BedFormula);
            bed = (x, y) => ComputeLayeredModuli(geology(x, y), fl, depths!.Nearest(x, y).Hc, method);
        }

        var env = plate.Bounds;
        double minPlateSpan = Math.Min(env.Width, env.Height);
        double step = Math.Min(minPlateSpan / options.Grid, scale / 3);
        if (!(step > 0 && double.IsFinite(scale))) throw new GroundInputException("GroundCalcConstants");

        PasternakReport Solve(double pad)
        {
            var (nodes, cells) = PasternakMesh.Build(plate, bounds, step, pad, scale);
            var own = PasternakMesh.Forces(nodes, cells, field.Patches);
            var adjacent = neighbors.Length == 0 ? new double[nodes.Length] : PasternakMesh.Forces(nodes, cells, neighbors);
            var soil = new SoilTriangle[cells.Count];
            for (int i = 0; i < cells.Count; i++)
            {
                var (a, b, c, under) = cells[i];
                var mod = bed((nodes[a][0] + nodes[b][0] + nodes[c][0]) / 3, (nodes[a][1] + nodes[b][1] + nodes[c][1]) / 3);
                soil[i] = new(a, b, c, mod.C1 * 1000, mod.C2 * 1000, under);
            }
            var free = otherLevels.Length == 0
                ? new double[nodes.Length]
                : ComputeBackgroundSettlements(nodes, null, geology, fl, depths!, shifted, deepFloor, minPlateSpan, options.Step);
            return SolveOnMesh(nodes, cells, own, adjacent, free, soil, section, plate,
                own.Sum() / 1000, pad, settings.AllowLiftOff);
        }

        double smaller = Solve((settings.Padding - 2) * scale).MeanWmm;
        var result = Solve(settings.Padding * scale);
        double change = Math.Abs(result.MeanWmm - smaller) / Math.Max(1e-10, Math.Abs(result.MeanWmm));
        SoilDepthProfileRow[]? depthProfile = null;
        if (depths != null && settings.C1 == null && settings.C2 == null)
        {
            var c = plate.Centroid;
            double cx = c.X, cy = c.Y;
            depthProfile = BuildDepthProfileAt(result, cx, cy, fl, depths.Nearest(cx, cy).Hc, geology(cx, cy), Math.Max(0.2, options.Step));
        }
        result = result with { DomainChange = change, BedMode = settings.BedMode, DepthProfile = depthProfile };
        if (change > .005) warnings.Add("GroundCalcPadWarning");
        if (settings.AllowLiftOff && result.LiftOffRatio > 1e-6) warnings.Add("GroundCalcLiftOffDetected");
        if (!settings.AllowLiftOff && result.Nodes.Any(p => p.ContactKpa < -.001)) warnings.Add("GroundCalcTension");

        return new(options, null, profile?.Layers ?? [], profile?.Smm ?? 0, profile?.Hc ?? 0, result.TiltX, result.TiltY,
            profile?.Points ?? [], warnings.ToArray(), result)
            { FieldCells=profile?.FieldCells, FieldBoundary=profile?.FieldBoundary, Footprint=profile?.Footprint };
    }

    // Ближайшая исследованная вертикаль задаёт Hc (и коэффициент калибровки в методе 3).
    internal sealed class DepthTree
    {
        readonly FieldPoint point;
        readonly double payload;
        readonly DepthTree? left, right;
        readonly bool splitX;

        public DepthTree(FieldPoint[] samples, int depth, double[]? payloads = null)
        {
            splitX = depth % 2 == 0;
            var indexed = samples.Select((p, i) => (Point: p, Val: payloads != null ? payloads[i] : 1.0))
                .OrderBy(t => splitX ? t.Point.X : t.Point.Y).ToArray();
            int mid = indexed.Length / 2;
            point = indexed[mid].Point;
            payload = indexed[mid].Val;
            if (mid > 0) left = new(indexed[..mid].Select(t => t.Point).ToArray(), depth + 1, indexed[..mid].Select(t => t.Val).ToArray());
            if (mid + 1 < indexed.Length) right = new(indexed[(mid + 1)..].Select(t => t.Point).ToArray(), depth + 1, indexed[(mid + 1)..].Select(t => t.Val).ToArray());
        }

        public FieldPoint Nearest(double x, double y) => NearestWithValue(x, y).Point;

        public (FieldPoint Point, double Value) NearestWithValue(double x, double y)
        {
            double best = double.PositiveInfinity;
            FieldPoint closest = point;
            double bestVal = payload;
            void Visit(DepthTree? node)
            {
                if (node == null) return;
                double dx = x - node.point.X, dy = y - node.point.Y, d = node.splitX ? dx : dy;
                if (dx * dx + dy * dy < best) { best = dx * dx + dy * dy; closest = node.point; bestVal = node.payload; }
                Visit(d < 0 ? node.left : node.right);
                if (d * d <= best) Visit(d < 0 ? node.right : node.left);
            }
            Visit(this);
            return (closest, bestVal);
        }
    }
}
