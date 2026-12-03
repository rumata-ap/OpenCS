using System.Globalization;
using CScore.Planar;

namespace CScore.Fem.Wizards;

public static partial class PlateWizard
{
    const double Kilo = 1000;   // кН → Н, кПа → Па

    const int X = 1 << 0, Y = 1 << 1;

    /// <summary>
    /// Модель плиты по проверенным параметрам (<see cref="PlateWizardValidator"/>; иначе <see cref="ArgumentException"/>):
    /// узлы «1…4» в углах против часовой (узел 1 закреплён по X и Y, узел 2 — по Y: плита статически определима в своей
    /// плоскости, опоры не дают распора), затем колонны по рядам и точки сил (совпадающие точки — один узел, маски
    /// объединяются); область и пластинчатый КонЭ «P1» с ролью сечения пластины; линейные связи опёртых кромок
    /// (шарнир — Z и поворот вдоль кромки, защемление — Z, UX, UY); равномерная нагрузка — одной нагрузкой на КЭ на
    /// загружение (Па, минус — вниз), силы — узловыми нагрузками суммой.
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
            var node = new FemNode { Id = -n, NodeTag = n.ToString(CultureInfo.InvariantCulture), X = x, Y = y, DofMask = mask };
            model.Nodes.Add(node);
            nodeAt[key] = node;
            return node;
        }
        var corners = Corners(p);
        int[] cornerMasks = [X | Y, Y, 0, 0];
        for (int i = 0; i < 4; i++) Node(corners[i].X, corners[i].Y, cornerMasks[i]);
        if (p.Columns is { } columns)
            foreach (var (cx, cy) in ColumnPoints(p)) Node(cx, cy, ColumnMask(columns.Support));

        var frame = new Frame3D(PlanarVector3.Zero, new PlanarVector3(1, 0, 0), new PlanarVector3(0, 1, 0), new PlanarVector3(0, 0, 1));
        var region = PlanarRegion.CreateFromContour(new Contour { X = [0, Size(p).A, Size(p).A, 0], Y = [0, 0, Size(p).B, Size(p).B] },
            frame: frame, tag: MemberTag);
        region.MeshMaxElementSizeM = p.MeshStepM;
        model.Regions.Add(region);
        var member = new FemMember
        {
            Id = -1, ElemTag = MemberTag, ElemType = "shell", NodeIdsJson = "[]", Kind = "plate",
        };
        model.Members.Add(member);
        model.PlateRoles[MemberTag] = RolePlate;

        var edges = FemLineSupportGeometry.Edges(member, region);
        var supports = RectSupports(p);
        for (int i = 0; i < 4; i++)
        {
            if (supports[i] == PlateEdgeSupport.Free) continue;
            var s = new FemLineSupport { Mask = EdgeMask(supports[i]), FixEdgeRotation = supports[i] == PlateEdgeSupport.Pinned };
            s.AssignEdge(edges.Single(e => e.Key.StartVertex == i));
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
        return model;
    }

    /// <summary>Ключ координаты узла: суммы шагов с плавающей точкой округляются до нанометра.</summary>
    static double Key(double v) => Math.Round(v, 9);
}
