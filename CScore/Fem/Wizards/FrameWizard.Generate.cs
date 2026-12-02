using System.Globalization;
using CScore.Fem.Editing;

namespace CScore.Fem.Wizards;

public static partial class FrameWizard
{
    const double Kilo = 1000;   // кН → Н, кН/м → Н/м, кН·м → Н·м

    /// <summary>
    /// Модель рамы по проверенным параметрам (<see cref="FrameWizardValidator"/>; иначе <see cref="ArgumentException"/>):
    /// узлы по уровням снизу вверх (уровень 0 — опоры по осям колонн; выше — концы консолей и оси), колонны «C…» снизу
    /// вверх по этажам, ригели «B…» по этажам слева направо (консоли — свои КонЭ), шарниры пролётных ригелей при
    /// <see cref="FrameJoints.Pinned"/>, распределённые нагрузки — равномерные на КонЭ ригелей в общих осях, узловые —
    /// суммой в узле. Вертикальные нагрузки мастера «плюс вниз» пишутся с минусом по Z.
    /// </summary>
    public static FemWizardModel Generate(FrameWizardParams p)
    {
        var issues = FrameWizardValidator.Validate(p);
        if (issues.Count > 0)
            throw new ArgumentException(string.Join("; ", issues.Select(i => $"{i.Path}: {i.Key}")), nameof(p));

        var axes = AxisXs(p);
        var levels = Levels(p);
        var segments = Segments(p);
        var model = new FemWizardModel { MeshBarStepM = p.MeshStepM };
        var nodeAt = new Dictionary<(int Level, double X), FemNode>();

        void AddNode(int level, double x, int mask)
        {
            int n = model.Nodes.Count + 1;
            var node = new FemNode
            {
                Id = -n, NodeTag = n.ToString(CultureInfo.InvariantCulture), X = x, Z = levels[level], DofMask = mask,
            };
            model.Nodes.Add(node);
            nodeAt[(level, Key(x))] = node;
        }
        foreach (double x in axes) AddNode(0, x, BaseMask(p));
        for (int k = 1; k < levels.Count; k++)
        {
            if (p.ConsoleLeft != null) AddNode(k, 0, 0);
            foreach (double x in axes) AddNode(k, x, 0);
            if (p.ConsoleRight is double cr) AddNode(k, axes[^1] + cr, 0);
        }

        FemMember AddMember(string tag, FemNode i, FemNode j, string role)
        {
            var m = new FemMember
            {
                Id = -(model.Members.Count + 1), ElemTag = tag, ElemType = "beam", NodeIdsJson = $"[{i.NodeTag},{j.NodeTag}]",
            };
            model.Members.Add(m);
            model.MemberRoles[tag] = role;
            return m;
        }
        int c = 0;
        for (int k = 1; k < levels.Count; k++)
            foreach (double x in axes)
                AddMember($"C{++c}", nodeAt[(k - 1, Key(x))], nodeAt[(k, Key(x))], RoleColumn);
        var beamAt = new Dictionary<(int Level, string Segment), FemMember>();
        int b = 0;
        for (int k = 1; k < levels.Count; k++)
            foreach (var seg in segments)
            {
                var m = AddMember($"B{++b}", nodeAt[(k, Key(seg.Start))], nodeAt[(k, Key(seg.End))], RoleBeam);
                if (p.Joints == FrameJoints.Pinned && seg.Key is not ("left" or "right"))
                    m.ReleaseI = m.ReleaseJ = MemberReleasesSummary.Hinge;
                beamAt[(k, seg.Key)] = m;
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
            var nodeLoads = new Dictionary<int, FemNodeLoad>();
            foreach (var l in lcp.Loads)
                foreach (int k in StoreyTargets(p, l.Storey))
                {
                    if (l.Kind == FrameLoadKind.Distributed)
                    {
                        if (l.Q == 0) continue;
                        foreach (var seg in BeamWizard.Targets(segments, l.Span))
                            model.MemberLoads.Add(new FemMemberLoad
                            {
                                LoadCaseId = lc.Id, MemberId = beamAt[(k, seg.Key)].Id, CoordinateSystem = "global",
                                DistributionType = "uniform", QzStart = -l.Q * Kilo, QzEnd = -l.Q * Kilo,
                            });
                        continue;
                    }
                    if (l.Fx == 0 && l.Fz == 0 && l.My == 0) continue;
                    foreach (double x in AxisTargets(p, l.Axis))
                    {
                        var node = nodeAt[(k, Key(x))];
                        if (!nodeLoads.TryGetValue(node.Id, out var nl))
                            nodeLoads[node.Id] = nl = new FemNodeLoad { LoadCaseId = lc.Id, NodeId = node.Id };
                        nl.Fx += l.Fx * Kilo;
                        nl.Fz -= l.Fz * Kilo;
                        nl.My += l.My * Kilo;
                    }
                }
            model.NodeLoads.AddRange(nodeLoads.Values.OrderBy(n => -n.NodeId));
        }
        return model;
    }

    /// <summary>Ключ абсциссы узла: суммы пролётов с плавающей точкой округляются до нанометра.</summary>
    static double Key(double x) => Math.Round(x, 9);
}
