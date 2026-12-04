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

        double z = p.Contour.Z;
        var frame = new Frame3D(new PlanarVector3(0, 0, z), new PlanarVector3(1, 0, 0), new PlanarVector3(0, 1, 0), new PlanarVector3(0, 0, 1));
        static Contour Loop(List<double[]> v) => new() { X = v.Select(q => q[0]).ToList(), Y = v.Select(q => q[1]).ToList() };
        var region = PlanarRegion.CreateFromContour(Loop(p.Contour.Hull), p.Contour.Holes.Select(Loop).ToList(),
            frame: frame, tag: MemberTag);
        region.MeshMaxElementSizeM = p.MeshStepM;
        model.Regions.Add(region);
        var member = new FemMember
        {
            Id = -1, ElemTag = MemberTag, ElemType = "shell", NodeIdsJson = "[]", Kind = "plate",
        };
        model.Members.Add(member);
        model.PlateRoles[MemberTag] = RolePlate;

        // грани линейных связей нумеруются по нормализованному (против часовой) обходу области — стороны считаем по нему же;
        // условие стороны ищется по концам, разворот обхода его не теряет
        var edges = FemLineSupportGeometry.Edges(member, region).Where(e => e.Key.Loop == BoundaryLoop.Outer).ToList();
        var hull = PlanHull(p);
        foreach (var side in PlateContourSides.Split(hull))
        {
            var support = PlateContourSides.SupportOf(side, p.Sides);
            if (support == PlateEdgeSupport.Free) continue;
            foreach (int i in PlateContourSides.Edges(side, hull.Count))
            {
                var s = new FemLineSupport { Mask = EdgeMask(support), FixEdgeRotation = support == PlateEdgeSupport.Pinned };
                s.AssignEdge(edges.Single(e => e.Key.StartVertex == i));
                model.LineSupports.Add(s);
            }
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
        return model;
    }

    /// <summary>Ключ координаты узла: суммы шагов с плавающей точкой округляются до нанометра.</summary>
    static double Key(double v) => Math.Round(v, 9);
}
