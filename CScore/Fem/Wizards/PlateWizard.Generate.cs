using System.Globalization;
using CScore.Planar;

namespace CScore.Fem.Wizards;

public static partial class PlateWizard
{
    const double Kilo = 1000;   // кН → Н, кПа → Па

    /// <summary>
    /// Модель плиты по проверенным параметрам (<see cref="PlateWizardValidator"/>; иначе <see cref="ArgumentException"/>):
    /// узлы «1» и «2» — опорные вершины A и B контура (<see cref="AnchorPoints"/>: плита статически определима в своей
    /// плоскости, опоры не дают распора), затем колонны по рядам и точки сил (совпадающие точки — один узел, маски
    /// объединяются), все на отметке контура; область с отверстиями и пластинчатый КонЭ «P1» с ролью сечения пластины;
    /// линейные связи на каждую грань опёртых сторон (шарнир — Z и поворот вдоль грани, защемление — Z, UX, UY);
    /// равномерная нагрузка — одной нагрузкой на КЭ на загружение (Па, минус — вниз), силы — узловыми нагрузками суммой.
    /// </summary>
    public static FemWizardModel Generate(PlateWizardParams p)
    {
        var issues = PlateWizardValidator.Validate(p);
        if (issues.Count > 0)
            throw new ArgumentException(string.Join("; ", issues.Select(i => $"{i.Path}: {i.Key}")), nameof(p));

        var model = new FemWizardModel { MeshPlateStepM = p.MeshStepM };
        var nodeAt = new Dictionary<(double X, double Y), FemNode>();
        FemNode Node(double x, double y, int mask)
        {
            var key = (Key(x), Key(y));
            if (nodeAt.TryGetValue(key, out var existing))
            {
                existing.DofMask |= mask;
                return existing;
            }
            int n = model.Nodes.Count + 1;
            var node = new FemNode { Id = -n, NodeTag = n.ToString(CultureInfo.InvariantCulture), X = x, Y = y, Z = p.Contour.Z, DofMask = mask };
            model.Nodes.Add(node);
            nodeAt[key] = node;
            return node;
        }
        foreach (var (ax, ay, mask) in AnchorPoints(p)) Node(ax, ay, mask);
        var columns = Columns(p);
        var heads = columns.Select(c =>
        {
            var g = p.ColumnGroups[c.Group];
            return Node(c.X, c.Y, g.Kind == PlateColumnKind.Point ? ColumnMask(g.Support) : 0);
        }).ToList();

        // балки: узлы вершин (после колонн — номера плана как на эскизе); свободный конец — с маской опоры группы
        var (pieces, _) = PlateWallLayout.Pieces(p.Contour, p.Walls);
        var beamNodes = new List<List<List<FemNode>>>();
        for (int g = 0; g < p.Beams.Count; g++)
        {
            var lines = new List<List<FemNode>>();
            foreach (var line in p.Beams[g].Lines)
            {
                var nodes = new List<FemNode>();
                for (int k = 0; k < line.Points.Count; k++)
                {
                    var v = line.Points[k];
                    bool end = k == 0 || k == line.Points.Count - 1;
                    int mask = end && !BeamEndSupported(p, v[0], v[1], pieces) ? BeamEndMask(p.Beams[g].EndSupport) : 0;
                    nodes.Add(Node(v[0], v[1], mask));
                }
                lines.Add(nodes);
            }
            beamNodes.Add(lines);
        }

        // контур области — с вершинами в концах стен по кромке (опора кромки — только на куске стены)
        var contour = PlateWallLayout.WithBreaks(p.Contour,
            pieces.Where(q => q.Place == PlateWallPlace.Boundary).SelectMany(q => new[] { (q.X1, q.Y1), (q.X2, q.Y2) }));
        double z = p.Contour.Z;
        var frame = new Frame3D(new PlanarVector3(0, 0, z), new PlanarVector3(1, 0, 0), new PlanarVector3(0, 1, 0), new PlanarVector3(0, 0, 1));
        static Contour Loop(List<double[]> v) => new() { X = v.Select(q => q[0]).ToList(), Y = v.Select(q => q[1]).ToList() };
        var region = PlanarRegion.CreateFromContour(Loop(contour.Hull), contour.Holes.Select(Loop).ToList(),
            frame: frame, tag: MemberTag);
        region.MeshMaxElementSizeM = p.MeshStepM;
        model.Regions.Add(region);
        var member = new FemMember
        {
            Id = -1, ElemTag = MemberTag, ElemType = "shell", NodeIdsJson = "[]", Kind = "plate",
        };
        model.Members.Add(member);
        model.PlateRoles[MemberTag] = RolePlate;

        // стены-линии внутри плиты: ручная кривая области (вшивается в сетку) и связь на её отрезке
        var lineSupports = new List<FemLineSupport>();
        int innerNo = 0;
        foreach (var q in pieces.Where(q => q.Place == PlateWallPlace.Inner && p.Walls[q.Group].Kind == PlateWallKind.Line))
        {
            region.ConstraintObjects.Add(PlanarConstraintObject.Curve($"wall:{innerNo}", [new(q.X1, q.Y1), new(q.X2, q.Y2)],
                new PlanarStructuralFacet(PlanarStructuralKind.None), new PlanarMeshFacet(PlanarMeshKind.EmbeddedCurve), WallName(p, q.Group)));
            innerNo++;
        }
        var allEdges = FemLineSupportGeometry.Edges(member, region);
        int k0 = 0;
        foreach (var q in pieces.Where(q => q.Place == PlateWallPlace.Inner && p.Walls[q.Group].Kind == PlateWallKind.Line))
        {
            var support = p.Walls[q.Group].Support;
            var s = new FemLineSupport { Mask = WallLineMask(support), FixEdgeRotation = support == PlateWallSupport.Pinned };
            s.AssignEdge(allEdges.Single(e => e.Key.Loop == BoundaryLoop.Inner && e.Key.HoleIndex == k0));
            lineSupports.Add(s);
            k0++;
        }

        // связи граней контура: стороны (грани нумеруются по нормализованному обходу области; условие стороны — по
        // концам) и стены по кромке; на одной грани условия объединяются
        var byEdge = new Dictionary<FemPlateEdgeKey, FemLineSupport>();
        void EdgeSupport(FemPlateEdge edge, int mask, bool fixRotation)
        {
            if (!byEdge.TryGetValue(edge.Key, out var s))
            {
                byEdge[edge.Key] = s = new FemLineSupport();
                s.AssignEdge(edge);
            }
            s.Mask |= mask;
            s.FixEdgeRotation = (s.FixEdgeRotation || fixRotation) && (s.Mask & (UX | UY)) != (UX | UY);
        }
        var outer = allEdges.Where(e => e.Key.Loop == BoundaryLoop.Outer).ToList();
        var hull = PlanHull(new PlateWizardParams { Contour = contour });
        foreach (var side in PlateContourSides.Split(hull))
        {
            var support = PlateContourSides.SupportOf(side, p.Sides);
            if (support == PlateEdgeSupport.Free) continue;
            foreach (int i in PlateContourSides.Edges(side, hull.Count))
                EdgeSupport(outer.Single(e => e.Key.StartVertex == i), EdgeMask(support), support == PlateEdgeSupport.Pinned);
        }
        foreach (var q in pieces.Where(q => q.Place == PlateWallPlace.Boundary && p.Walls[q.Group].Kind == PlateWallKind.Line))
        {
            var support = p.Walls[q.Group].Support;
            var loop = q.Loop < 0 ? BoundaryLoop.Outer : BoundaryLoop.Hole;
            foreach (var e in allEdges.Where(e => e.Key.Loop == loop && (loop == BoundaryLoop.Outer || e.Key.HoleIndex == q.Loop)
                                                  && OnPiece(q, e.A) && OnPiece(q, e.B)))
                EdgeSupport(e, WallLineMask(support), support == PlateWallSupport.Pinned);
        }
        model.LineSupports.AddRange(byEdge.Values.OrderBy(s => s.Loop).ThenBy(s => s.HoleIndex).ThenBy(s => s.StartVertex));
        model.LineSupports.AddRange(lineSupports);

        // стены-пластины: вертикальная область на кусок вниз на высоту, низ закреплён
        int wallNo = 0;
        foreach (var q in pieces.Where(q => p.Walls[q.Group].Kind == PlateWallKind.Plate))
        {
            var g = p.Walls[q.Group];
            string tag = "W" + (++wallNo).ToString(CultureInfo.InvariantCulture);
            double len = q.Length;
            var ex = new PlanarVector3((q.X2 - q.X1) / len, (q.Y2 - q.Y1) / len, 0);
            var ey = new PlanarVector3(0, 0, 1);
            var wallFrame = new Frame3D(new PlanarVector3(q.X1, q.Y1, z - g.Height), ex, ey, ex.Cross(ey));
            var wall = PlanarRegion.CreateFromContour(new Contour { X = [0, len, len, 0], Y = [0, 0, g.Height, g.Height] },
                [], frame: wallFrame, tag: tag);
            wall.MeshMaxElementSizeM = p.MeshStepM;
            model.Regions.Add(wall);
            var wm = new FemMember
            {
                Id = -(model.Members.Count + 1), ElemTag = tag, ElemType = "shell", NodeIdsJson = "[]", Kind = "wall",
            };
            model.Members.Add(wm);
            model.PlateRoles[tag] = WallRole(q.Group);
            var bottom = FemLineSupportGeometry.Edges(wm, wall).Single(e => e.Key.Loop == BoundaryLoop.Outer
                && Math.Abs(e.A.Z - (z - g.Height)) < 1e-9 && Math.Abs(e.B.Z - (z - g.Height)) < 1e-9);
            var s = new FemLineSupport { Mask = WallBottomMask(g.Support) };
            s.AssignEdge(bottom);
            model.LineSupports.Add(s);
        }

        for (int ci = 0; ci < p.LoadCases.Count; ci++)
        {
            var lcp = p.LoadCases[ci];
            var (sp20, type) = FemWizardLoadCaseParams.Map(lcp.Kind);
            var lc = new FemLoadCase
            {
                Id = -(ci + 1), Tag = lcp.Tag.Trim(), Sp20Type = sp20, LoadType = type, GammaFUnfav = lcp.GammaF,
                SelfWeightFactor = lcp.SelfWeight ? 1.0 : null,
            };
            model.LoadCases.Add(lc);

            double q = lcp.Loads.Where(l => l.Kind == PlateLoadKind.Uniform).Sum(l => l.Q);
            if (q != 0)
            {
                var load = new FemElementLoad
                {
                    LoadCaseId = lc.Id, TargetKind = FemLoadTargetKinds.Members, LoadKind = FemElementLoadKinds.Uniform,
                    CoordinateSystem = "global", Axis = "z",
                };
                load.SetTargetTags([MemberTag]);
                load.SetValues([-q * Kilo]);
                model.ElementLoads.Add(load);
            }

            // по зонам и линиям: одна нагрузка на КЭ на зону (q одной зоны в загружении суммируются); зона вне плиты — пропуск
            foreach (var g in lcp.Loads.Where(l => l.Kind is PlateLoadKind.Zone or PlateLoadKind.Line)
                         .GroupBy(l => (l.Kind, Name: l.Zone.Trim().ToLowerInvariant())))
            {
                double qz = g.Sum(l => l.Q);
                var kind = g.Key.Kind == PlateLoadKind.Zone ? PlateZoneKind.Area : PlateZoneKind.Line;
                var zone = p.Zones.First(z => z.Kind == kind && PlateWizardValidator.SameName(z.Name, g.Key.Name));
                if (qz == 0 || PlateZoneLayout.Placement(p.Contour, zone) == PlateZonePlacement.Outside) continue;
                var load = new FemElementLoad
                {
                    LoadCaseId = lc.Id, CoordinateSystem = "global", Axis = "z",
                    TargetKind = kind == PlateZoneKind.Area ? FemLoadTargetKinds.Region : FemLoadTargetKinds.Members,
                    LoadKind = kind == PlateZoneKind.Area ? FemElementLoadKinds.Uniform : FemElementLoadKinds.Line,
                };
                load.SetTargetTags([MemberTag]);
                load.SetValues([-qz * Kilo]);
                load.SetGeometry(zone.Points.Select(v => (v[0], v[1])));
                model.ElementLoads.Add(load);
            }

            var nodeLoads = new Dictionary<int, FemNodeLoad>();
            foreach (var l in lcp.Loads)
            {
                if (l.Kind != PlateLoadKind.Point || l.F == 0) continue;
                var node = Node(l.X, l.Y, 0);
                if (!nodeLoads.TryGetValue(node.Id, out var nl))
                    nodeLoads[node.Id] = nl = new FemNodeLoad { LoadCaseId = lc.Id, NodeId = node.Id };
                nl.Fz -= l.F * Kilo;
            }
            model.NodeLoads.AddRange(nodeLoads.Values.OrderBy(n => -n.NodeId));
        }

        // колонны-стержни: узлы низа, затем верха (после узлов плана — номера плана как на эскизе); КонЭ «C…» — нижние
        // (I — низ, J — плита), затем верхние (I — плита, J — верх); сторона b — по углу колонны
        FemNode End(double x, double y, double zz, int mask)
        {
            int n = model.Nodes.Count + 1;
            var node = new FemNode { Id = -n, NodeTag = n.ToString(CultureInfo.InvariantCulture), X = x, Y = y, Z = zz, DofMask = mask };
            model.Nodes.Add(node);
            return node;
        }
        var bars = columns.Select((c, k) => (c, Head: heads[k], G: p.ColumnGroups[c.Group]))
            .Where(b => b.G.Kind == PlateColumnKind.Bar).ToList();
        var below = bars.Select(b => End(b.c.X, b.c.Y, z - b.G.HeightBelow, ColumnEndMask(b.G.Support))).ToList();
        var above = bars.Select(b => b.G.Above ? End(b.c.X, b.c.Y, z + b.G.HeightAbove, ColumnEndMask(b.G.Support)) : null).ToList();
        int tagNo = 0;
        void Bar(FemNode i, FemNode j, PlateColumnAt c)
        {
            string tag = "C" + (++tagNo).ToString(CultureInfo.InvariantCulture);
            double a = c.AngleDeg * Math.PI / 180;
            var rot = BeamLocalAxisConvention.RotationDeg(new PlanarVector3(i.X, i.Y, i.Z), new PlanarVector3(j.X, j.Y, j.Z),
                new PlanarVector3(Math.Cos(a), Math.Sin(a), 0)) ?? 0;
            model.Members.Add(new FemMember
            {
                Id = -(model.Members.Count + 1), ElemTag = tag, ElemType = "beam", NodeIdsJson = $"[{i.NodeTag},{j.NodeTag}]",
                RotationDeg = Math.Abs(rot) < 1e-9 ? 0 : rot,
            });
            model.MemberRoles[tag] = ColumnRole(c.Group);
        }
        for (int k = 0; k < bars.Count; k++) Bar(below[k], bars[k].Head, bars[k].c);
        for (int k = 0; k < bars.Count; k++)
            if (above[k] is { } top) Bar(bars[k].Head, top, bars[k].c);

        // балки: КонЭ «B…» по отрезкам ломаных в срединной плоскости; сторона b — горизонтально поперёк оси
        int beamNo = 0;
        for (int g = 0; g < beamNodes.Count; g++)
            foreach (var nodes in beamNodes[g])
                for (int k = 0; k + 1 < nodes.Count; k++)
                {
                    var (i, j) = (nodes[k], nodes[k + 1]);
                    double dx = j.X - i.X, dy = j.Y - i.Y, len = Math.Sqrt(dx * dx + dy * dy);
                    string tag = "B" + (++beamNo).ToString(CultureInfo.InvariantCulture);
                    var rot = BeamLocalAxisConvention.RotationDeg(new PlanarVector3(i.X, i.Y, i.Z), new PlanarVector3(j.X, j.Y, j.Z),
                        new PlanarVector3(-dy / len, dx / len, 0)) ?? 0;
                    model.Members.Add(new FemMember
                    {
                        Id = -(model.Members.Count + 1), ElemTag = tag, ElemType = "beam", NodeIdsJson = $"[{i.NodeTag},{j.NodeTag}]",
                        RotationDeg = Math.Abs(rot) < 1e-9 ? 0 : rot,
                    });
                    model.MemberRoles[tag] = BeamRole(g);
                }

        DisplacementFields(p, model);
        return model;
    }

    /// <summary>Точка лежит на куске стены (± допуск раскладки).</summary>
    static bool OnPiece(PlateWallPiece q, PlanarVector3 a)
    {
        double dx = q.X2 - q.X1, dy = q.Y2 - q.Y1, len2 = dx * dx + dy * dy;
        double t = Math.Clamp(((a.X - q.X1) * dx + (a.Y - q.Y1) * dy) / len2, 0, 1);
        double ex = q.X1 + t * dx - a.X, ey = q.Y1 + t * dy - a.Y;
        return ex * ex + ey * ey <= PlateWallLayout.Tolerance * PlateWallLayout.Tolerance * 4;
    }

    /// <summary>Ключ координаты узла: суммы шагов с плавающей точкой округляются до нанометра.</summary>
    static double Key(double v) => Math.Round(v, 9);
}
