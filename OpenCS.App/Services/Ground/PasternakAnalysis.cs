using CSfea.Core;
using CSground.Calculations.Sp22;
using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Formats.Sld;
using CSground.Geometry;
using CSground.Interpolation;
using CSground.Loads;
using NetTopologySuite.Geometries;

namespace OpenCS.Services.Ground;

/// <summary>Совместный расчёт штампа или упругой плиты и грунтовой области в CSfea.</summary>
public static class PasternakAnalysis
{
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
        var warnings = new List<string> { "GroundCalcBilateral" };
        var contour = SiteLoadFieldBuilder.ResolveShallowFootprint(f, SldMesh.Read(f), out var holes);
        if (contour.Length < 3) throw new GroundInputException("GroundCalcGeometry");
        var plate = PasternakMesh.PolygonOf(contour, holes);
        var bounds = new Envelope(plate.EnvelopeInternal);
        var neighbors = site.AllPatches.Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - fl) < 1e-5).ToArray();
        var otherLevels = site.AllPatches.Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - fl) >= 1e-5).ToArray();
        var shifted = new BoussinesqStressField(otherLevels);
        if (otherLevels.Length > 0) warnings.Add("GroundCalcLevel");
        var depths = profile == null ? null : new DepthTree(profile.Points, 0);
        if (otherLevels.Length > 0 && depths == null) throw new GroundInputException("GroundCalcDepth");
        double Background(double x, double y)
        {
            if (otherLevels.Length == 0) return 0;
            double hc = depths!.Nearest(x, y).Hc;
            double top = fl, settlement = 0;
            foreach (var layer in geology(x, y).Layers)
            {
                if (layer.AbsBot >= top) continue;
                if (layer.AbsTop < top - 1e-6) break;
                if (!layer.Props.TryGetValue("E", out double e) || !(e > 0)) throw new GroundInputException("GroundCalcSoil");
                double bottom = Math.Max(fl - hc, layer.AbsBot);
                // Интегрирование по средним точкам. Ниже подошвы источника z = FLист − Z.
                double step = Math.Min(options.Step, .4 * Math.Min(plate.EnvelopeInternal.Width, plate.EnvelopeInternal.Height));
                int n = Math.Max(1, (int)Math.Ceiling((top - bottom) / step));
                double dz = (top - bottom) / n;
                for (int i = 0; i < n; i++) settlement += .8 * dz * shifted.At(x, y, top - (i + .5) * dz) / (1000 * e);
                top = bottom;
                if (top <= fl - hc + 1e-7) return settlement;
            }
            throw new GroundInputException("GroundCalcDepth");
        }
        if (neighbors.Length > 0) warnings.Add("GroundCalcAdjacent");
        foreach (var p in neighbors)
            foreach (var t in p.OuterRing) bounds.ExpandToInclude(t.X, t.Y);
        if (field.SourceKind == LoadFieldSourceKind.SldMeshElements) warnings.Add("GroundCalcEquivalent");

        LinearLaminateResponse? section = null;
        if (settings.PlateEMPa is double e)
        {
            double nu = settings.PlateNu, h = settings.Thickness ?? f.H ?? 0;
            if (!(e > 0 && h > 0 && nu >= 0 && nu < .5 && double.IsFinite(e + h)))
                throw new GroundInputException("GroundCalcPlate");
            double young = e * 1e6;
            section = new(new Laminate([new Ply(new OrthotropicMaterial(young, young, nu, young / (2 * (1 + nu))), 0, h)]));
        }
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
            var method = new PasternakMethod(false);
            bed = (x, y) =>
            {
                double hc = depths!.Nearest(x, y).Hc;
                var layers = new List<BedLayer>();
                double top = fl;
                foreach (var layer in geology(x, y).Layers)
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
                return method.Compute(0, 0, layers);
            };
        }
        var env = plate.EnvelopeInternal;
        double step = Math.Min(Math.Min(env.Width, env.Height) / options.Grid, scale / 3);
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
            var applied = own.Zip(adjacent, (p, q) => p + q).ToArray();
            var free = nodes.Select(t => Background(t[0], t[1])).ToArray();
            var solution = PasternakSolver.Solve(nodes, soil, applied, section, free);
            var output = new PasternakNode[nodes.Length];
            double contact = 0;
            for (int i = 0; i < nodes.Length; i++)
            {
                double area = solution.ContactArea[i];
                double r = (solution.Reaction[i] - adjacent[i]) / 1000;
                if (area > 0) contact += r;
                output[i] = new(nodes[i][0], nodes[i][1], solution.Settlement[i] * 1000,
                    area > 0 ? r / area : null, solution.Reaction[i] / 1000, applied[i] / 1000, area, free[i] * 1000);
            }
            double mean = output.Sum(t => t.Wmm * t.Area) / plate.Area;
            var (tx, ty) = ShallowCalculation.FitTilt(output.Select(p => (new Point2d(p.X, p.Y), p.Wmm / 1000, p.Area)));
            double balance = Math.Max(Math.Abs(solution.InsideForce + solution.OutsideForce - solution.Load) / Math.Max(1, Math.Abs(solution.Load)),
                Math.Abs(contact - own.Sum() / 1000) / field.Summary.TotalForceN);
            if (balance > 1e-5 || solution.RelativeResidual > 1e-5 || tx == null || ty == null)
                throw new GroundInputException("GroundCalcTransfer");
            return new(output, soil.Select(t => new PasternakCell(t.A, t.B, t.C, t.Plate, t.C1 / 1000, t.C2 / 1000)).ToArray(),
                solution.Load / 1000, solution.InsideForce / 1000, solution.OutsideForce / 1000, contact, balance,
                solution.RelativeResidual, pad, 0, mean, tx.Value, ty.Value);
        }
        double smaller = Solve((settings.Padding - 2) * scale).MeanWmm;
        var result = Solve(settings.Padding * scale);
        double change = Math.Abs(result.MeanWmm - smaller) / Math.Max(1e-10, Math.Abs(result.MeanWmm));
        result = result with { DomainChange = change };
        if (change > .005) warnings.Add("GroundCalcPadWarning");
        if (result.Nodes.Any(p => p.ContactKpa < -.001)) warnings.Add("GroundCalcTension");
        return new(options, null, profile?.Layers ?? [], profile?.Smm ?? 0, profile?.Hc ?? 0, result.TiltX, result.TiltY,
            profile?.Points ?? [], warnings.ToArray(), result);
    }

    // Ближайшая исследованная вертикаль задаёт только Hc. Свойства слоёв определяются в центре КЭ грунта.
    sealed class DepthTree
    {
        readonly FieldPoint point;
        readonly DepthTree? left, right;
        readonly bool splitX;
        public DepthTree(FieldPoint[] samples, int depth)
        {
            splitX = depth % 2 == 0;
            var sorted = samples.OrderBy(p => splitX ? p.X : p.Y).ToArray();
            int mid = sorted.Length / 2;
            point = sorted[mid];
            if (mid > 0) left = new(sorted[..mid], depth + 1);
            if (mid + 1 < sorted.Length) right = new(sorted[(mid + 1)..], depth + 1);
        }
        public FieldPoint Nearest(double x, double y)
        {
            double best = double.PositiveInfinity;
            FieldPoint closest = point;
            void Visit(DepthTree? node)
            {
                if (node == null) return;
                double dx = x - node.point.X, dy = y - node.point.Y, d = node.splitX ? dx : dy;
                if (dx * dx + dy * dy < best) { best = dx * dx + dy * dy; closest = node.point; }
                Visit(d < 0 ? node.left : node.right);
                if (d * d <= best) Visit(d < 0 ? node.right : node.left);
            }
            Visit(this);
            return closest;
        }
    }
}
