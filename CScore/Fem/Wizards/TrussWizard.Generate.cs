using System.Globalization;

namespace CScore.Fem.Wizards;

public static partial class TrussWizard
{
    const double Kilo = 1000;   // кН → Н, кН/м → Н/м

    /// <summary>
    /// Модель фермы по проверенным параметрам (<see cref="TrussWizardValidator"/>; иначе <see cref="ArgumentException"/>):
    /// узлы и стержни <see cref="Layout"/> (теги узлов «1…», КонЭ «BC…», «TC…», «W…»), опоры в крайних узлах пояса опирания,
    /// шарниры <see cref="InPlaneHinge"/> на обоих концах всех стержней при <see cref="TrussJoints.Pinned"/>; узловые нагрузки
    /// суммой в узле, погонная — в узлы по q·l/2 или равномерной на КонЭ пояса. Вертикальные «плюс вниз» — с минусом по Z.
    /// </summary>
    public static FemWizardModel Generate(TrussWizardParams p)
    {
        var issues = TrussWizardValidator.Validate(p);
        if (issues.Count > 0)
            throw new ArgumentException(string.Join("; ", issues.Select(i => $"{i.Path}: {i.Key}")), nameof(p));

        var t = Layout(p);
        var model = new FemWizardModel { MeshBarStepM = p.MeshStepM };
        var (left, right) = SupportNodes(t, p);
        for (int i = 0; i < t.Nodes.Count; i++)
            model.Nodes.Add(new FemNode
            {
                Id = -(i + 1), NodeTag = (i + 1).ToString(CultureInfo.InvariantCulture), X = t.Nodes[i].X, Z = t.Nodes[i].Z,
                DofMask = i == left ? BeamSupportPresets.PinnedFixed : i == right ? BeamSupportPresets.PinnedSliding : 0,
            });

        // Стержни топологии уже упорядочены: нижний пояс, верхний, решётка — теги BarTags.
        var barTags = BarTags(t);
        var (hingedMembers, hingedNodes) = HingeSets(p);
        var memberOf = new FemMember[t.Bars.Count];
        for (int b = 0; b < t.Bars.Count; b++)
        {
            var bar = t.Bars[b];
            var m = new FemMember
            {
                Id = -(b + 1), ElemTag = barTags[b], ElemType = "beam",
                NodeIdsJson = $"[{model.Nodes[bar.A].NodeTag},{model.Nodes[bar.B].NodeTag}]",
            };
            var (relI, relJ) = Released(p, t, b, barTags[b], hingedMembers, hingedNodes);
            if (relI) m.ReleaseI = InPlaneHinge;
            if (relJ) m.ReleaseJ = InPlaneHinge;
            model.Members.Add(m);
            model.MemberRoles[m.ElemTag] = bar.Kind == TrussBarKind.Web ? RoleWeb : RoleChord;
            memberOf[b] = m;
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
            void AddNodal(int node, double fx, double fz)
            {
                var id = model.Nodes[node].Id;
                if (!nodeLoads.TryGetValue(id, out var nl)) nodeLoads[id] = nl = new FemNodeLoad { LoadCaseId = lc.Id, NodeId = id };
                nl.Fx += fx * Kilo;
                nl.Fz -= fz * Kilo;
            }
            foreach (var l in lcp.Loads)
            {
                if (l.Kind == TrussLoadKind.Node)
                {
                    if (l.Fx == 0 && l.Fz == 0) continue;
                    foreach (int node in NodeTargets(t, l.Chord, l.Node)) AddNodal(node, l.Fx, l.Fz);
                    continue;
                }
                if (l.Q == 0) continue;
                var chordKind = l.Chord == TrussChord.Top ? TrussBarKind.TopChord : TrussBarKind.BottomChord;
                for (int b = 0; b < t.Bars.Count; b++)
                {
                    var bar = t.Bars[b];
                    if (bar.Kind != chordKind) continue;
                    if (l.ToNodes)
                    {
                        double half = l.Q * Length(t, bar) / 2;
                        AddNodal(bar.A, 0, half);
                        AddNodal(bar.B, 0, half);
                    }
                    else
                        model.MemberLoads.Add(new FemMemberLoad
                        {
                            LoadCaseId = lc.Id, MemberId = memberOf[b].Id, CoordinateSystem = "global",
                            DistributionType = "uniform", QzStart = -l.Q * Kilo, QzEnd = -l.Q * Kilo,
                        });
                }
            }
            model.NodeLoads.AddRange(nodeLoads.Values.OrderBy(n => -n.NodeId));
        }
        return model;
    }

    /// <summary>Множества точечных шарниров проверенных параметров: теги стержней (без учёта регистра) и индексы узлов
    /// (номер − 1).</summary>
    internal static (HashSet<string> Members, HashSet<int> Nodes) HingeSets(TrussWizardParams p) =>
        (p.HingedMembers.Select(s => s.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase),
         p.HingedNodes.Select(s => int.Parse(s.Trim(), CultureInfo.InvariantCulture) - 1).ToHashSet());

    /// <summary>Освобождены ли концы I и J стержня bar: режим узлов, шарниры стержней (оба конца) и узлов.</summary>
    internal static (bool I, bool J) Released(TrussWizardParams p, TrussLayout t, int bar, string tag,
        ISet<string> hingedMembers, ISet<int> hingedNodes)
    {
        var b = t.Bars[bar];
        bool whole = p.Joints == TrussJoints.Pinned || p.Joints == TrussJoints.ContinuousChords && b.Kind == TrussBarKind.Web
            || hingedMembers.Contains(tag);
        return (whole || hingedNodes.Contains(b.A), whole || hingedNodes.Contains(b.B));
    }

    static double Length(TrussLayout t, TrussLayoutBar b) =>
        Math.Sqrt(Math.Pow(t.Nodes[b.B].X - t.Nodes[b.A].X, 2) + Math.Pow(t.Nodes[b.B].Z - t.Nodes[b.A].Z, 2));
}
