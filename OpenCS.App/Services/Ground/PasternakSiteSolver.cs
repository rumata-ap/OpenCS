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

/// <summary>Итерационный оркестратор совместного расчёта фундаментов площадки по Пастернаку
/// (демпфированный Якоби, односторонний отрыв, взаимовлияние на разных и одинаковых отметках, Метод 2 и Метод 3 КРОСС).</summary>
public static class PasternakSiteSolver
{
    sealed class ParticipantState
    {
        public required GroundFoundation Foundation { get; init; }
        public required GroundStructure Structure { get; init; }
        public required IReadOnlyList<GroundPlanningVertex> Planning { get; init; }
        public required double Fl { get; init; }
        public required Polygon2d Plate { get; init; }
        public required Bounds2d Bounds { get; init; }
        public required double MinPlateSpan { get; init; }
        public required LinearLaminateResponse? Section { get; init; }
        public required IReadOnlyList<ContactPressurePatch> InitialOwnPatches { get; init; }
        public required double TotalOwnForceKn { get; init; }
        public required bool IsSldEquivalent { get; init; }
        public required bool HasSameLevelNeighbors { get; init; }
        public required bool HasOtherLevelNeighbors { get; init; }

        // Кэш сетки и геологии между внешними итерациями
        public double[][]? Nodes { get; set; }
        public List<(int A, int B, int C, bool Plate)>? Cells { get; set; }
        public double[]? OwnForces { get; set; }
        public VirtualBorehole[]? CellBores { get; set; }
        public VirtualBorehole[]? NodeBores { get; set; }
        public double CachedScale { get; set; }
        public double Step { get; set; }

        // Итерационное состояние
        public GroundReport? LastProfile { get; set; }
        public PasternakReport? LastReport { get; set; }
        public double[]? PrevNodeQ { get; set; }
        public double[]? PrevPlateW { get; set; }
        public double PrevHc { get; set; }
        public int PrevContactCount { get; set; } = -1;
        public PasternakAnalysis.DepthTree? ShapeTree { get; set; }
        public PasternakAnalysis.DepthTree? WinklerC1Tree { get; set; }
        public double MeanMu { get; set; } = 1.0;
        public double MaxBottomZ { get; set; } = double.PositiveInfinity;
    }

    static (double WpMm, double W0Mm, bool InContact) SamplePlateAt(PasternakReport rep,
        SpatialIndex2d<PasternakCell> triTree, double x, double y)
    {
        var env = new Bounds2d(x - 1e-6, y - 1e-6, x + 1e-6, y + 1e-6);
        foreach (var cell in triTree.Query(env))
        {
            var a = rep.Nodes[cell.A]; var b = rep.Nodes[cell.B]; var c = rep.Nodes[cell.C];
            double dx1 = b.X - a.X, dy1 = b.Y - a.Y;
            double dx2 = c.X - a.X, dy2 = c.Y - a.Y;
            double det = dx1 * dy2 - dy1 * dx2;
            if (Math.Abs(det) <= 1e-16) continue;
            double px = x - a.X, py = y - a.Y;
            double lb = (px * dy2 - py * dx2) / det;
            double lc = (dx1 * py - dy1 * px) / det;
            double la = 1 - lb - lc;
            if (la >= -1e-6 && lb >= -1e-6 && lc >= -1e-6)
            {
                double wa = a.PlateWmm ?? a.Wmm, wb = b.PlateWmm ?? b.Wmm, wc = c.PlateWmm ?? c.Wmm;
                double wp = la * wa + lb * wb + lc * wc;
                double w0 = la * a.BackgroundMm + lb * b.BackgroundMm + lc * c.BackgroundMm;
                bool contact = (a.InContact && la > 1e-4) || (b.InContact && lb > 1e-4) || (c.InContact && lc > 1e-4);
                return (wp, w0, contact);
            }
        }
        // Фоллбэк: ближайший узел плиты
        PasternakNode best = rep.Nodes[0];
        double bestDist = double.PositiveInfinity;
        foreach (var n in rep.Nodes)
        {
            if (n.Area <= 0) continue;
            double d = (n.X - x) * (n.X - x) + (n.Y - y) * (n.Y - y);
            if (d < bestDist) { bestDist = d; best = n; }
        }
        return (best.PlateWmm ?? best.Wmm, best.BackgroundMm, best.InContact);
    }

    static SpatialIndex2d<PasternakCell> BuildPlateTriTree(PasternakReport rep)
    {
        var tree = new SpatialIndex2d<PasternakCell>();
        foreach (var cell in rep.Cells)
        {
            if (!cell.Plate) continue;
            var a = rep.Nodes[cell.A]; var b = rep.Nodes[cell.B]; var c = rep.Nodes[cell.C];
            var env = Bounds2d.FromPoint(new Vec2d(a.X, a.Y))
                .ExpandToInclude(b.X, b.Y)
                .ExpandToInclude(c.X, c.Y);
            tree.Insert(env, cell);
        }
        tree.Build();
        return tree;
    }

    static void EnsureMesh(ParticipantState state, double scale, Sp22Options options,
        PasternakSettings settings, bool isManualBed, Func<double, double, VirtualBorehole> geology)
    {
        bool isWinklerCross = settings.BedMode == 4;
        if (isWinklerCross)
        {
            if (state.Nodes != null) return;
            double wStep = state.MinPlateSpan / options.Grid;
            if (!(wStep > 0 && double.IsFinite(wStep))) throw new GroundInputException("GroundCalcSize");
            var (wNodes, wCells) = PasternakMesh.BuildPlateOnly(state.Plate, wStep);
            var wOwn = PasternakMesh.Forces(wNodes, wCells, state.InitialOwnPatches);
            state.Nodes = wNodes;
            state.Cells = wCells;
            state.OwnForces = wOwn;
            state.CellBores = null;
            state.NodeBores = null;
            state.CachedScale = 0;
            state.Step = wStep;
            state.PrevNodeQ = null;
            state.PrevPlateW = null;
            state.PrevContactCount = -1;
            return;
        }
        if (state.Nodes != null && Math.Abs(scale - state.CachedScale) / Math.Max(1e-9, state.CachedScale) <= 0.20)
            return;

        double step = Math.Min(state.MinPlateSpan / options.Grid, scale / 3);
        if (!(step > 0 && double.IsFinite(scale)))
            throw new GroundInputException("GroundCalcConstants");

        double pad = settings.Padding * scale;
        var (nodes, cells) = PasternakMesh.Build(state.Plate, state.Bounds, step, pad, scale);
        var own = PasternakMesh.Forces(nodes, cells, state.InitialOwnPatches);

        VirtualBorehole[]? cellBores = null;
        if (!isManualBed)
        {
            cellBores = new VirtualBorehole[cells.Count];
            Parallel.For(0, cells.Count, i =>
            {
                var (a, b, c, _) = cells[i];
                cellBores[i] = geology(
                    (nodes[a][0] + nodes[b][0] + nodes[c][0]) / 3,
                    (nodes[a][1] + nodes[b][1] + nodes[c][1]) / 3);
            });
        }

        VirtualBorehole[]? nodeBores = null;
        if (state.HasOtherLevelNeighbors)
        {
            nodeBores = new VirtualBorehole[nodes.Length];
            Parallel.For(0, nodes.Length, i => nodeBores[i] = geology(nodes[i][0], nodes[i][1]));
        }

        state.Nodes = nodes;
        state.Cells = cells;
        state.OwnForces = own;
        state.CellBores = cellBores;
        state.NodeBores = nodeBores;
        state.CachedScale = scale;
        state.Step = step;
        // При перестроении сетки сбрасываем поузловые массивы прошлого шага
        state.PrevNodeQ = null;
        state.PrevPlateW = null;
        state.PrevContactCount = -1;
    }

    static SoilTriangle[] AssembleSoil(
        ParticipantState state,
        double[][] nodes,
        List<(int A, int B, int C, bool Plate)> cells,
        VirtualBorehole[]? cellBores,
        Func<double, double, VirtualBorehole> geology,
        PasternakSettings settings,
        PasternakAnalysis.DepthTree? depths,
        PasternakMethod method)
    {
        var soil = new SoilTriangle[cells.Count];
        if (settings.BedMode == 4)
        {
            var c1Tree = state.WinklerC1Tree ?? throw new GroundInputException("GroundCalcSettlement");
            for (int i = 0; i < cells.Count; i++)
            {
                var (a, b, c, under) = cells[i];
                double cx = (nodes[a][0] + nodes[b][0] + nodes[c][0]) / 3;
                double cy = (nodes[a][1] + nodes[b][1] + nodes[c][1]) / 3;
                double c1 = Math.Max(10.0, c1Tree.NearestWithValue(cx, cy).Value);
                soil[i] = new(a, b, c, c1 * 1000, 0.0, under);
            }
            return soil;
        }
        bool isManual = settings.C1 != null && settings.C2 != null;
        if (isManual)
        {
            double c1 = settings.C1!.Value * 1000, c2 = settings.C2!.Value * 1000;
            for (int i = 0; i < cells.Count; i++)
            {
                var (a, b, c, under) = cells[i];
                soil[i] = new(a, b, c, c1, c2, under);
            }
            return soil;
        }

        var shapeTree = settings.BedMode == 3 ? state.ShapeTree : null;
        double meanMu = settings.BedMode == 3 ? state.MeanMu : 1.0;
        try
        {
            Parallel.For(0, cells.Count, i =>
            {
                var (a, b, c, under) = cells[i];
                double cx = (nodes[a][0] + nodes[b][0] + nodes[c][0]) / 3;
                double cy = (nodes[a][1] + nodes[b][1] + nodes[c][1]) / 3;
                var bore = cellBores != null ? cellBores[i] : geology(cx, cy);
                double hc = depths!.Nearest(cx, cy).Hc;
                var mod = PasternakAnalysis.ComputeLayeredModuli(bore, state.Fl, hc, method);
                // Под плитой — локальная калибровка КРОСС (MeanMu * shape), за контуром — средний множитель плиты.
                double mu = under && shapeTree != null ? meanMu * shapeTree.NearestWithValue(cx, cy).Value : meanMu;
                soil[i] = new(a, b, c, mod.C1 * mu * 1000, mod.C2 * mu * 1000, under);
            });
        }
        catch (AggregateException ex) when (ex.InnerException is GroundInputException input)
        {
            throw input;
        }
        return soil;
    }

    public static Dictionary<int, GroundReport> Solve(
        GroundSiteBundle b,
        SiteLoadField initialField,
        Sp22Options options,
        int? targetFoundationId)
    {
        var settings = options.Pasternak ?? new();
        if (!(settings.Padding >= 3 && settings.Padding <= 20 && options.Grid >= 3 && options.Grid <= 201))
            throw new GroundInputException("GroundCalcSize");
        if (settings.BedMode is not (2 or 3 or 4) || settings.MaxIterations is < 1 or > 50 ||
            !(settings.Tolerance > 0 && settings.Tolerance <= 0.1 && settings.Relaxation > 0 && settings.Relaxation <= 1.0 &&
              double.IsFinite(settings.Tolerance + settings.Relaxation)))
            throw new GroundInputException("GroundCalcGeometry");
        bool isManualBed = settings.C1 != null || settings.C2 != null;
        if (isManualBed)
        {
            if (settings.BedMode is 3 or 4 || !(settings.C1 > 0 && settings.C2 > 0 && double.IsFinite(settings.C1.Value + settings.C2.Value)))
                throw new GroundInputException("GroundCalcConstants");
        }
        if (initialField.Diagnostics.Any(d => d.Severity == ValidationSeverity.Error))
            throw new GroundInputException("GroundCalcLoad");

        bool coupledSite = targetFoundationId == null || settings.CoupledNeighbors;
        var activeFields = initialField.Foundations
            .Where(ff => !ff.ExcludedFromInteraction && ff.Kind != GroundFoundationKind.Pile &&
                         ff.Patches.Count > 0 && ff.Summary.TotalForceN > 0)
            .ToList();

        List<FoundationLoadField> selectedFields;
        if (coupledSite)
        {
            selectedFields = activeFields;
            if (targetFoundationId is int tid && selectedFields.All(ff => ff.FoundationId != tid))
                throw new GroundInputException("GroundCalcLoad");
        }
        else
        {
            var only = activeFields.SingleOrDefault(ff => ff.FoundationId == targetFoundationId!.Value)
                ?? throw new GroundInputException("GroundCalcLoad");
            selectedFields = [only];
        }
        if (selectedFields.Count == 0)
            throw new GroundInputException("GroundCalcLoad");

        var (mapped, interpolation) = b.Geology();
        bool needGeology = !isManualBed || initialField.AllPatches.Select(p => p.BaseElevationZ).Distinct().Count() > 1;
        if (needGeology && (mapped.Count == 0 || mapped.Any(m => m.Layers.Count == 0)))
            throw new GroundInputException("GroundCalcDepth");


        var structuresById = b.Structures.ToDictionary(s => s.Id);
        var foundationsById = b.AllFoundations.ToDictionary(f => f.Id);

        var Geology = b.Columns(options.VariantId, mapped, interpolation,
            selectedFields.Select(ff => foundationsById[ff.FoundationId]));
        var participants = new List<ParticipantState>(selectedFields.Count);
        foreach (var ff in selectedFields)
        {
            var f = foundationsById[ff.FoundationId];
            if (f.Fl is not double fl) throw new GroundInputException("GroundCalcLoad");
            var contour = SiteLoadFieldBuilder.ResolveShallowFootprint(f, SldMesh.Read(f), out var holes);
            if (contour.Length < 3) throw new GroundInputException("GroundCalcGeometry");
            var plate = PasternakMesh.PolygonOf(contour, holes);
            var bounds = plate.Bounds;
            var sameLevel = initialField.AllPatches.Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - fl) < 1e-5).ToArray();
            var otherLevel = initialField.AllPatches.Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - fl) >= 1e-5).ToArray();
            foreach (var p in sameLevel)
                foreach (var pt in p.OuterRing) bounds = bounds.ExpandToInclude(pt.X, pt.Y);

            participants.Add(new ParticipantState
            {
                Foundation = f,
                Structure = structuresById[f.StructureId],
                Planning = b.PlanningByStructure[f.StructureId],
                Fl = fl,
                Plate = plate,
                Bounds = bounds,
                MinPlateSpan = Math.Min(plate.Bounds.Width, plate.Bounds.Height),
                Section = PasternakAnalysis.BuildPlateSection(f, settings, isTarget: targetFoundationId == f.Id),
                InitialOwnPatches = ff.Patches,
                TotalOwnForceKn = ff.Summary.TotalForceN,
                IsSldEquivalent = ff.SourceKind == LoadFieldSourceKind.SldMeshElements,
                HasSameLevelNeighbors = sameLevel.Length > 0,
                HasOtherLevelNeighbors = otherLevel.Length > 0
            });
        }

        bool isWinklerCross = settings.BedMode == 4;
        var sp22Opts = options with { Method = isWinklerCross ? 1 : 2, Pasternak = settings };
        var method2 = new PasternakMethod(false, options.BedFormula);
        var currentField = initialField;
        double relaxEff = settings.Relaxation;
        double prevMetric = double.PositiveInfinity;
        int shrinkCooldown = 0;
        int outerIter = 0;
        double outerResidual = 0;
        bool converged = false;

        var parallelOpts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(participants.Count, Environment.ProcessorCount))
        };

        for (int iter = 1; iter <= settings.MaxIterations; iter++)
        {
            outerIter = iter;
            var knownBottoms = participants
                .Where(p => double.IsFinite(p.MaxBottomZ))
                .ToDictionary(p => p.Foundation.Id, p => p.MaxBottomZ);

            var stepReports = new PasternakReport[participants.Count];
            var stepProfiles = new GroundReport?[participants.Count];
            var stepMuDelta = new double[participants.Count];

            void RunOne(int idx)
            {
                var st = participants[idx];
                var f = st.Foundation;
                bool needProfile = !isManualBed || st.HasOtherLevelNeighbors;
                GroundReport? profile = needProfile
                    ? ShallowCalculation.Run(GroundCalcKind.SubgradeField, f, st.Structure,
                        currentField, b.Iges, Geology, st.Planning, sp22Opts)
                    : null;
                stepProfiles[idx] = profile;
                if (profile != null && profile.Points.Length > 0)
                    st.MaxBottomZ = st.Fl - profile.Points.Max(pt => pt.Hc);

                var depths = profile != null ? new PasternakAnalysis.DepthTree(profile.Points, 0) : null;

                // В режиме Метод 3 (КРОСС) обновляем глобальный MeanMu и локальную форму shape(x, y) ∈ [0.5, 2.0]
                if (settings.BedMode == 3 && iter >= 2 && profile != null && st.LastReport != null && profile.Points.Length > 0)
                {
                    var triTree = BuildPlateTriTree(st.LastReport);
                    var prevShapeTree = st.ShapeTree;
                    var compressedPts = new List<FieldPoint>();
                    var prevShapes = new List<double>();
                    var ownPs = new List<double>();
                    var ownSs = new List<double>();
                    foreach (var pt in profile.Points)
                    {
                        var (wpMm, w0Mm, inContact) = SamplePlateAt(st.LastReport, triTree, pt.X, pt.Y);
                        if (!inContact || pt.Q <= 1e-3) continue;
                        double ownP = wpMm - w0Mm;
                        double ownS = pt.Smm - w0Mm;
                        if (ownP <= 1e-4 || ownS <= 1e-4) continue;
                        double prevShape = prevShapeTree != null ? prevShapeTree.NearestWithValue(pt.X, pt.Y).Value : 1.0;
                        compressedPts.Add(pt);
                        prevShapes.Add(prevShape);
                        ownPs.Add(ownP);
                        ownSs.Add(ownS);
                    }
                    if (compressedPts.Count > 0)
                    {
                        double avgOwnP = ownPs.Average();
                        double avgOwnS = ownSs.Average();
                        double globRatio = Math.Clamp(avgOwnP / avgOwnS, 0.25, 4.0);
                        double prevMean = st.MeanMu;
                        double globStep = Math.Min(0.8, Math.Max(relaxEff, 0.6));
                        double nextMeanMu = Math.Clamp(
                            prevMean * Math.Pow(globRatio, globStep),
                            0.05, 20.0);

                        var nextShapes = new double[compressedPts.Count];
                        for (int k = 0; k < compressedPts.Count; k++)
                        {
                            double relRatio = Math.Clamp((ownPs[k] / avgOwnP) / (ownSs[k] / avgOwnS), 0.5, 2.0);
                            nextShapes[k] = Math.Clamp(prevShapes[k] * Math.Pow(relRatio, relaxEff), 0.5, 2.0);
                        }
                        st.MeanMu = nextMeanMu;
                        st.ShapeTree = new PasternakAnalysis.DepthTree(compressedPts.ToArray(), 0, nextShapes);
                        stepMuDelta[idx] = Math.Abs(nextMeanMu - prevMean) / Math.Max(1e-6, nextMeanMu);
                    }
                }

                // В режиме Метод 4 (Шварц / КРОСС, Федоровский–Безволев, ф. 1–2): переменный C1 = q / Sp при C2 = 0
                if (isWinklerCross && profile != null && profile.Points.Length > 0)
                {
                    var prevTree = st.WinklerC1Tree;
                    var pts = new List<FieldPoint>();
                    var nextVals = new List<double>();
                    double diffSq = 0, normSq = 0;
                    foreach (var pt in profile.Points)
                    {
                        if (pt.Q <= 1e-3 || pt.Smm <= 1e-4) continue;
                        double targetC1 = Math.Max(10.0, pt.Q / (pt.Smm / 1000.0));
                        double nextC1;
                        if (prevTree == null)
                        {
                            nextC1 = targetC1;
                        }
                        else
                        {
                            double prevC1 = prevTree.NearestWithValue(pt.X, pt.Y).Value;
                            double bounded = Math.Clamp(targetC1, 0.2 * prevC1, 5.0 * prevC1);
                            nextC1 = Math.Max(10.0, prevC1 + relaxEff * (bounded - prevC1));
                            double d = nextC1 - prevC1;
                            diffSq += d * d;
                            normSq += nextC1 * nextC1;
                        }
                        pts.Add(pt);
                        nextVals.Add(nextC1);
                    }
                    if (pts.Count == 0) throw new GroundInputException("GroundCalcSettlement");
                    st.WinklerC1Tree = new PasternakAnalysis.DepthTree(pts.ToArray(), 0, nextVals.ToArray());
                    if (prevTree != null)
                        stepMuDelta[idx] = Math.Sqrt(diffSq) / Math.Max(1e-6, Math.Sqrt(normSq));
                }

                double scale = isWinklerCross
                    ? 0.0
                    : isManualBed
                        ? Math.Sqrt(settings.C2!.Value / settings.C1!.Value)
                        : profile!.Points.Max(p => Math.Sqrt(p.C2 / p.C1));

                EnsureMesh(st, scale, options, settings, isManualBed, Geology);

                double[] adjacent;
                double[] free;
                if (isWinklerCross)
                {
                    // В алгоритме Шварца (C2 = 0) всё взаимовлияние всех отметок учтено в Sp = L(q) => C1 = q/Sp.
                    adjacent = new double[st.Nodes!.Length];
                    free = new double[st.Nodes!.Length];
                }
                else
                {
                    var samePatches = currentField.AllPatches
                        .Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - st.Fl) < 1e-5)
                        .ToArray();
                    var otherPatches = currentField.AllPatches
                        .Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - st.Fl) >= 1e-5)
                        .ToArray();

                    adjacent = samePatches.Length == 0
                        ? new double[st.Nodes!.Length]
                        : PasternakMesh.Forces(st.Nodes!, st.Cells!, samePatches);

                    if (otherPatches.Length == 0)
                    {
                        free = new double[st.Nodes!.Length];
                    }
                    else
                    {
                        var shifted = new BoussinesqStressField(otherPatches);
                        double deepFloor = PasternakAnalysis.EstimateDeepNeighborFloor(
                            currentField, f.Id, st.Fl, Geology, sp22Opts, knownBottoms);
                        free = PasternakAnalysis.ComputeBackgroundSettlements(
                            st.Nodes!, st.NodeBores, Geology, st.Fl, depths!, shifted, deepFloor, st.MinPlateSpan, options.Step);
                    }
                }

                var soil = AssembleSoil(st, st.Nodes!, st.Cells!, st.CellBores, Geology, settings, depths, method2);
                double padMeters = isWinklerCross ? 0.0 : settings.Padding * st.CachedScale;
                stepReports[idx] = PasternakAnalysis.SolveOnMesh(
                    st.Nodes!, st.Cells!, st.OwnForces!, adjacent, free, soil,
                    st.Section, st.Plate, st.TotalOwnForceKn, padMeters, settings.AllowLiftOff);
            }

            try
            {
                if (participants.Count == 1) RunOne(0);
                else Parallel.For(0, participants.Count, parallelOpts, RunOne);
            }
            catch (AggregateException ex) when (ex.InnerException is GroundInputException input)
            {
                throw input;
            }

            // Вычисление глобальных невязок по всем участникам и релаксация давлений
            double maxDw = 0, maxDq = 0, maxDh = 0, maxDmu = stepMuDelta.Length > 0 ? stepMuDelta.Max() : 0;
            bool contactStable = true;

            var newQByParticipant = new double[participants.Count][];
            for (int idx = 0; idx < participants.Count; idx++)
            {
                var st = participants[idx];
                var rep = stepReports[idx];
                var prof = stepProfiles[idx];

                var qNew = new double[rep.Nodes.Length];
                var wNew = new double[rep.Nodes.Length];
                int contactCount = 0;
                for (int i = 0; i < rep.Nodes.Length; i++)
                {
                    var node = rep.Nodes[i];
                    if (node.Area <= 0) continue;
                    qNew[i] = Math.Max(0, node.ContactKpa ?? 0);
                    wNew[i] = node.PlateWmm ?? node.Wmm;
                    if (node.InContact) contactCount++;
                }
                newQByParticipant[idx] = qNew;

                if (st.PrevPlateW != null && st.PrevPlateW.Length == wNew.Length && st.PrevNodeQ != null)
                {
                    double wMax = Math.Max(1e-6, wNew.Max(Math.Abs));
                    double wDiff = 0, qDiff2 = 0, qNorm2 = 0;
                    for (int i = 0; i < wNew.Length; i++)
                    {
                        wDiff = Math.Max(wDiff, Math.Abs(wNew[i] - st.PrevPlateW[i]));
                        double dq = qNew[i] - st.PrevNodeQ[i];
                        qDiff2 += dq * dq;
                        qNorm2 += qNew[i] * qNew[i];
                    }
                    maxDw = Math.Max(maxDw, wDiff / wMax);
                    maxDq = Math.Max(maxDq, Math.Sqrt(qDiff2) / Math.Max(1e-3, Math.Sqrt(qNorm2)));
                    if (prof != null && st.PrevHc > 0)
                        maxDh = Math.Max(maxDh, Math.Abs(prof.Hc - st.PrevHc) / Math.Max(0.1, prof.Hc));
                    if (st.PrevContactCount != contactCount) contactStable = false;
                }
                else
                {
                    contactStable = false;
                }

                st.LastProfile = prof;
                st.LastReport = rep;
                st.PrevPlateW = wNew;
                st.PrevHc = prof?.Hc ?? 0;
                st.PrevContactCount = contactCount;
            }

            outerResidual = Math.Max(Math.Max(maxDw, maxDq), Math.Max(maxDh, maxDmu));

            // Адаптивное управление релаксацией (в режиме 3 даём 4 стартовых шага на выход с метода 2).
            double metric = Math.Max(maxDw, maxDq);
            int adaptStart = settings.BedMode is 3 or 4 ? 5 : 3;
            if (iter >= adaptStart && metric > prevMetric * 1.05 && shrinkCooldown == 0)
            {
                relaxEff = Math.Max(0.2, relaxEff * 0.6);
                shrinkCooldown = 2;
            }
            else if (iter >= adaptStart && metric < prevMetric * 0.85 && relaxEff < settings.Relaxation)
            {
                relaxEff = Math.Min(settings.Relaxation, relaxEff * 1.15);
            }
            if (shrinkCooldown > 0) shrinkCooldown--;
            if (iter >= 2) prevMetric = metric;

            if (iter >= 2 && outerResidual < settings.Tolerance && contactStable)
            {
                converged = true;
                break;
            }

            if (iter == settings.MaxIterations)
                break;

            // Обновляем согласованное поле контактных давлений для следующей итерации (релаксация по узлам)
            var updatedFoundations = currentField.Foundations.ToArray();
            var patchReplacement = new Dictionary<int, List<ContactPressurePatch>>(participants.Count);
            for (int idx = 0; idx < participants.Count; idx++)
            {
                var st = participants[idx];
                var qNew = newQByParticipant[idx];
                double[] qApplied;
                if (iter == 1 || st.PrevNodeQ == null || st.PrevNodeQ.Length != qNew.Length)
                {
                    qApplied = qNew;
                }
                else
                {
                    // На одиночном фундаменте в Методах 3 и 4 петля уже демпфирована через μ / C1, избегаем двойного замедления.
                    double qRelax = participants.Count == 1 && settings.BedMode is 3 or 4 ? Math.Max(0.75, relaxEff) : relaxEff;
                    qApplied = new double[qNew.Length];
                    for (int i = 0; i < qNew.Length; i++)
                        qApplied[i] = (1.0 - qRelax) * st.PrevNodeQ[i] + qRelax * qNew[i];
                }
                st.PrevNodeQ = qApplied;

                var patches = GroundCalculationService.BuildReactionPatches(st.Foundation, st.LastReport!, qApplied);
                patchReplacement[st.Foundation.Id] = patches;

                int fIdx = Array.FindIndex(updatedFoundations, t => t.FoundationId == st.Foundation.Id);
                var orig = updatedFoundations[fIdx];
                var summary = LoadFieldSummary.FromPatches(patches, orig.Summary.FootprintArea);
                double refN = 0, sumX = 0, sumY = 0;
                var repNodes = st.LastReport!.Nodes;
                for (int i = 0; i < repNodes.Length; i++)
                {
                    if (repNodes[i].Area <= 0) continue;
                    double r = repNodes[i].Area * qApplied[i];
                    refN += r; sumX += repNodes[i].X * r; sumY += repNodes[i].Y * r;
                }
                double rx = sumX / Math.Max(1e-9, refN);
                double ry = sumY / Math.Max(1e-9, refN);
                updatedFoundations[fIdx] = orig with
                {
                    Patches = patches,
                    SourceKind = LoadFieldSourceKind.FemReactions,
                    Summary = summary with
                    {
                        ResultantX = rx,
                        ResultantY = ry,
                        HasPartialLiftOff = st.LastReport.LiftOffRatio > 1e-6
                    }
                };
            }

            var allPatches = new List<ContactPressurePatch>();
            foreach (var ff in updatedFoundations)
                if (!ff.ExcludedFromInteraction)
                    allPatches.AddRange(ff.Patches);
            currentField = currentField with
            {
                Foundations = updatedFoundations,
                AllPatches = allPatches,
                Summary = LoadFieldSummary.FromPatches(allPatches, currentField.Summary.FootprintArea)
            };
        }

        // Формирование финальных отчётов + однократная проверка расширения границы (pad - 2 vs pad)
        var results = new Dictionary<int, GroundReport>(participants.Count);
        var finalKnownBottoms = participants
            .Where(p => double.IsFinite(p.MaxBottomZ))
            .ToDictionary(p => p.Foundation.Id, p => p.MaxBottomZ);

        var targetsToBuild = targetFoundationId is int onlyId
            ? participants.Where(p => p.Foundation.Id == onlyId).ToList()
            : participants;

        foreach (var st in targetsToBuild)
        {
            var f = st.Foundation;
            var prof = st.LastProfile;
            var rep = st.LastReport!;
            var depths = prof != null ? new PasternakAnalysis.DepthTree(prof.Points, 0) : null;

            // Контрольный проход с (Padding - 2) * scale один раз в конце (не нужен для C2 = 0 без законтурной области)
            double domainChange = 0;
            if (!isWinklerCross)
            {
                double smallerPad = (settings.Padding - 2) * st.CachedScale;
                var (smallNodes, smallCells) = PasternakMesh.Build(st.Plate, st.Bounds, st.Step, smallerPad, st.CachedScale);
                var smallOwn = PasternakMesh.Forces(smallNodes, smallCells, st.InitialOwnPatches);
                var samePatches = currentField.AllPatches
                    .Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - st.Fl) < 1e-5).ToArray();
                var otherPatches = currentField.AllPatches
                    .Where(p => p.FoundationId != f.Id && Math.Abs(p.BaseElevationZ - st.Fl) >= 1e-5).ToArray();
                var smallAdj = samePatches.Length == 0
                    ? new double[smallNodes.Length]
                    : PasternakMesh.Forces(smallNodes, smallCells, samePatches);
                double[] smallFree;
                if (otherPatches.Length == 0)
                {
                    smallFree = new double[smallNodes.Length];
                }
                else
                {
                    var shifted = new BoussinesqStressField(otherPatches);
                    double deepFloor = PasternakAnalysis.EstimateDeepNeighborFloor(
                        currentField, f.Id, st.Fl, Geology, sp22Opts, finalKnownBottoms);
                    smallFree = PasternakAnalysis.ComputeBackgroundSettlements(
                        smallNodes, null, Geology, st.Fl, depths!, shifted, deepFloor, st.MinPlateSpan, options.Step);
                }
                var smallSoil = AssembleSoil(st, smallNodes, smallCells, null, Geology, settings, depths, method2);
                double smallerMean = PasternakAnalysis.SolveOnMesh(
                    smallNodes, smallCells, smallOwn, smallAdj, smallFree, smallSoil,
                    st.Section, st.Plate, st.TotalOwnForceKn, smallerPad, settings.AllowLiftOff).MeanWmm;
                domainChange = Math.Abs(rep.MeanWmm - smallerMean) / Math.Max(1e-10, Math.Abs(rep.MeanWmm));
            }

            SoilDepthProfileRow[]? depthProfile = null;
            if (!isWinklerCross && !isManualBed && depths != null)
            {
                var c = st.Plate.Centroid;
                depthProfile = PasternakAnalysis.BuildDepthProfileAt(
                    rep, c.X, c.Y, st.Fl, depths.Nearest(c.X, c.Y).Hc, Geology(c.X, c.Y), Math.Max(0.2, options.Step));
            }

            var finalRep = rep with
            {
                DomainChange = domainChange,
                OuterIterations = outerIter,
                OuterResidual = outerResidual,
                Converged = converged,
                LiftOffEnabled = settings.AllowLiftOff,
                BedMode = settings.BedMode,
                CoupledSite = coupledSite && participants.Count > 1,
                DepthProfile = depthProfile
            };

            var warnings = new List<string>();
            if (options.VariantId.HasValue) warnings.Add("GeoCalcNote");
            if (options.BackfillKpa == 0) warnings.Add("GeoFillZero");
            if (!settings.AllowLiftOff) warnings.Add("GroundCalcBilateral");
            if (!isWinklerCross && st.HasOtherLevelNeighbors) warnings.Add("GroundCalcLevel");
            if (!isWinklerCross && st.HasSameLevelNeighbors) warnings.Add("GroundCalcAdjacent");
            if (st.IsSldEquivalent) warnings.Add("GroundCalcEquivalent");
            if (!isWinklerCross && !isManualBed) warnings.Add("GroundCalcExtension");
            if (domainChange > .005) warnings.Add("GroundCalcPadWarning");
            if (settings.AllowLiftOff && finalRep.LiftOffRatio > 1e-6) warnings.Add("GroundCalcLiftOffDetected");
            if (!settings.AllowLiftOff && finalRep.Nodes.Any(p => p.ContactKpa < -.001)) warnings.Add("GroundCalcTension");
            if (!converged) warnings.Add("GroundCalcNotConverged");

            var savedOptions = options with { Method = isWinklerCross ? 1 : 2, Pasternak = settings };
            results[f.Id] = new GroundReport(savedOptions, null, prof?.Layers ?? [], prof?.Smm ?? 0, prof?.Hc ?? 0,
                finalRep.TiltX, finalRep.TiltY, prof?.Points ?? [], warnings.ToArray(), finalRep)
                { FieldCells=prof?.FieldCells, FieldBoundary=prof?.FieldBoundary, Footprint=prof?.Footprint };
        }

        return results;
    }
}
