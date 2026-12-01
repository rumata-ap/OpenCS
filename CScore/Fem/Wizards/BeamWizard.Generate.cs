using System.Globalization;

namespace CScore.Fem.Wizards;

public static partial class BeamWizard
{
    const double Kilo = 1000;   // кН → Н, кН/м → Н/м, кН·м → Н·м
    const double Tol = 1e-6;    // м: совпадение точек

    /// <summary>
    /// Модель схемы по проверенным параметрам (<see cref="BeamWizardValidator"/>; иначе <see cref="ArgumentException"/>):
    /// узлы — концы, опоры и точки сосредоточенных нагрузок (теги «1»… слева направо), КонЭ «B1»… между соседними
    /// узлами, загружения в порядке параметров, распределённые нагрузки — кусками по КонЭ в общих осях, сосредоточенные —
    /// узловыми (сумма в узле). Вертикальные нагрузки мастера «плюс вниз» пишутся с минусом по Z.
    /// </summary>
    public static FemWizardModel Generate(BeamWizardParams p)
    {
        var issues = BeamWizardValidator.Validate(p);
        if (issues.Count > 0)
            throw new ArgumentException(string.Join("; ", issues.Select(i => $"{i.Path}: {i.Key}")), nameof(p));

        var segments = Segments(p);
        var supports = SupportXs(p);
        var model = new FemWizardModel { MeshBarStepM = p.MeshStepM };

        // Точки: концы, опоры, ненулевые сосредоточенные нагрузки.
        var xs = new List<double> { segments[0].Start, segments[^1].End };
        xs.AddRange(supports);
        foreach (var lc in p.LoadCases)
            foreach (var l in lc.Loads.Where(l => l.Kind == BeamLoadKind.Point && !IsZeroPoint(p, l)))
                xs.Add(Targets(segments, l.Span)[0].Start + l.X);
        xs.Sort();
        var points = new List<double>();
        foreach (double x in xs)
            if (points.Count == 0 || x - points[^1] > Tol) points.Add(x);

        for (int k = 0; k < points.Count; k++)
        {
            int si = supports.FindIndex(s => Math.Abs(s - points[k]) <= Tol);
            model.Nodes.Add(new FemNode
            {
                Id = -(k + 1), NodeTag = (k + 1).ToString(CultureInfo.InvariantCulture), X = points[k],
                DofMask = si >= 0 ? SupportMask(p, si) : 0,
            });
        }
        for (int k = 0; k + 1 < points.Count; k++)
        {
            string tag = $"B{k + 1}";
            model.Members.Add(new FemMember
            {
                Id = -(k + 1), ElemTag = tag, ElemType = "beam",
                NodeIdsJson = $"[{k + 1},{k + 2}]", RotationDeg = p.RotationDeg,
            });
            model.MemberRoles[tag] = RoleBeam;
        }

        for (int c = 0; c < p.LoadCases.Count; c++)
        {
            var lcp = p.LoadCases[c];
            var (sp20, type) = FemWizardLoadCaseParams.Map(lcp.Kind);
            var lc = new FemLoadCase
            {
                Id = -(c + 1), Tag = lcp.Tag.Trim(), Sp20Type = sp20, LoadType = type, GammaFUnfav = lcp.GammaF,
                SelfWeightFactor = lcp.SelfWeight ? 1.0 : null,
            };
            model.LoadCases.Add(lc);
            var nodeLoads = new Dictionary<int, FemNodeLoad>();
            foreach (var l in lcp.Loads)
            {
                if (l.Kind == BeamLoadKind.Distributed)
                {
                    foreach (var seg in Targets(segments, l.Span)) AddDistributed(p, model, lc.Id, seg, l);
                    continue;
                }
                if (IsZeroPoint(p, l)) continue;
                double x = Targets(segments, l.Span)[0].Start + l.X;
                var node = model.Nodes.First(n => Math.Abs(n.X - x) <= Tol);
                if (!nodeLoads.TryGetValue(node.Id, out var nl))
                    nodeLoads[node.Id] = nl = new FemNodeLoad { LoadCaseId = lc.Id, NodeId = node.Id };
                nl.Fx += l.Fx * Kilo;
                nl.Fz -= l.Fz * Kilo;
                nl.My += l.My * Kilo;
                if (p.Spatial)
                {
                    nl.Fy += l.Fy * Kilo;
                    nl.Mx += l.Mx * Kilo;
                    nl.Mz += l.Mz * Kilo;
                }
            }
            model.NodeLoads.AddRange(nodeLoads.Values.OrderBy(n => -n.NodeId));
        }
        return model;
    }

    /// <summary>Сосредоточенная нагрузка без действующих компонент (с учётом плоского режима).</summary>
    static bool IsZeroPoint(BeamWizardParams p, BeamLoadParams l) =>
        l.Fx == 0 && l.Fz == 0 && l.My == 0 && (!p.Spatial || (l.Fy == 0 && l.Mx == 0 && l.Mz == 0));

    static void AddDistributed(BeamWizardParams p, FemWizardModel model, int caseId, Segment seg, BeamLoadParams l)
    {
        if (l.Direction == BeamLoadDirection.Y && !p.Spatial) return;
        double q1 = l.Q1, q2 = l.Q2 ?? l.Q1;
        if (q1 == 0 && q2 == 0) return;
        double a = seg.Start + (l.From ?? 0), b = seg.Start + (l.To ?? seg.Length);
        double Q(double x) => q1 + (q2 - q1) * (x - a) / (b - a);
        for (int k = 0; k + 1 < model.Nodes.Count; k++)
        {
            double xi = model.Nodes[k].X, xj = model.Nodes[k + 1].X;
            double lo = Math.Max(a, xi), hi = Math.Min(b, xj);
            if (hi - lo <= Tol) continue;
            double qa = Q(lo), qb = Q(hi);
            bool uniform = Math.Abs(qa - qb) <= 1e-12 * Math.Max(1, Math.Abs(qa));
            if (uniform) qb = qa;
            var load = new FemMemberLoad
            {
                LoadCaseId = caseId, MemberId = model.Members[k].Id, CoordinateSystem = "global",
                DistributionType = uniform ? "uniform" : "trapezoidal",
                StartOffsetM = lo - xi, EndOffsetM = xj - hi,
            };
            if (l.Direction == BeamLoadDirection.Z) { load.QzStart = -qa * Kilo; load.QzEnd = -qb * Kilo; }
            else { load.QyStart = qa * Kilo; load.QyEnd = qb * Kilo; }
            model.MemberLoads.Add(load);
        }
    }
}
