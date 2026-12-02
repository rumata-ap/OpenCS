using System.Globalization;

namespace CScore.Fem.Wizards.Sketch;

/// <summary>Эскиз мастера фермы (вид XZ): стержни, опоры, шарниры, номера узлов и теги стержней, размеры, нагрузки.</summary>
public static class TrussWizardSketch
{
    const double Eps = 1e-9;

    /// <summary>
    /// Сцена по проверенным параметрам (U = X, V = Z): стержни, опоры в крайних узлах пояса опирания (слева неподвижная,
    /// справа подвижная), шарниры (узел, где освобождены все концы, — один кружок в узле; иначе у каждого освобождённого
    /// конца), номера узлов и теги стержней, размеры (панели нижнего пояса с крайними участками, пролёт; высота на
    /// правой опоре и наибольшая), нагрузки загружения <paramref name="loadCaseIndex"/> (вне списка — без нагрузок).
    /// </summary>
    public static WizardSketch Build(TrussWizardParams p, int loadCaseIndex)
    {
        var t = TrussWizard.Layout(p);
        var tags = TrussWizard.BarTags(t);
        double vMax = t.Nodes.Max(n => n.Z);
        var s = new WizardSketch { UMin = 0, UMax = p.Span, VMin = 0, VMax = vMax };

        foreach (var b in t.Bars)
            s.Items.Add(new SketchMember(t.Nodes[b.A].X, t.Nodes[b.A].Z, t.Nodes[b.B].X, t.Nodes[b.B].Z));

        var (left, right) = TrussWizard.SupportNodes(t, p);
        s.Items.Add(new SketchSupport(t.Nodes[left].X, SketchSupportGlyph.Pinned, t.Nodes[left].Z));
        s.Items.Add(new SketchSupport(t.Nodes[right].X, SketchSupportGlyph.Roller, t.Nodes[right].Z));

        AddHinges(s, p, t, tags);

        for (int b = 0; b < t.Bars.Count; b++)
        {
            var (na, nb) = (t.Nodes[t.Bars[b].A], t.Nodes[t.Bars[b].B]);
            s.Items.Add(new SketchLabel((na.X + nb.X) / 2, (na.Z + nb.Z) / 2, tags[b], SketchLabelKind.Member));
        }
        for (int i = 0; i < t.Nodes.Count; i++)
        {
            var n = t.Nodes[i];
            s.Items.Add(new SketchLabel(n.X, n.Z, (i + 1).ToString(CultureInfo.InvariantCulture), SketchLabelKind.Node,
                Below: !n.OnTop));
        }

        AddDimensions(s, p, t, vMax);

        if (loadCaseIndex < 0 || loadCaseIndex >= p.LoadCases.Count) return s;
        foreach (var l in p.LoadCases[loadCaseIndex].Loads)
        {
            if (l.Kind == TrussLoadKind.Distributed)
            {
                if (l.Q == 0) continue;
                var chord = TrussWizard.ChordNodes(t, l.Chord);
                s.Items.Add(new SketchDistributed(t.Nodes[chord[0]].X, t.Nodes[chord[^1]].X, l.Q, l.Q,
                    chord.Max(i => t.Nodes[i].Z)));
                continue;
            }
            foreach (int node in TrussWizard.NodeTargets(t, l.Chord, l.Node))
            {
                var n = t.Nodes[node];
                if (l.Fz != 0) s.Items.Add(new SketchPoint(n.X, SketchPointKind.ForceV, l.Fz, n.Z));
                if (l.Fx != 0) s.Items.Add(new SketchPoint(n.X, SketchPointKind.ForceU, l.Fx, n.Z));
            }
        }
        return s;
    }

    /// <summary>Шарниры: как в <see cref="TrussWizard.Generate"/> (<see cref="TrussWizard.Released"/>).</summary>
    static void AddHinges(WizardSketch s, TrussWizardParams p, TrussLayout t, string[] tags)
    {
        var (members, nodes) = TrussWizard.HingeSets(p);
        // По узлу — концы сходящихся стержней: (стержень, освобождён ли конец в этом узле).
        var ends = new List<(int Bar, bool Released)>[t.Nodes.Count];
        for (int i = 0; i < ends.Length; i++) ends[i] = [];
        for (int b = 0; b < t.Bars.Count; b++)
        {
            var (relI, relJ) = TrussWizard.Released(p, t, b, tags[b], members, nodes);
            ends[t.Bars[b].A].Add((b, relI));
            ends[t.Bars[b].B].Add((b, relJ));
        }
        for (int i = 0; i < ends.Length; i++)
        {
            var n = t.Nodes[i];
            if (ends[i].Count == 0 || !ends[i].Any(e => e.Released)) continue;
            if (ends[i].All(e => e.Released))
            {
                s.Items.Add(new SketchHinge(n.X, n.Z, 0, 0));
                continue;
            }
            foreach (var (b, _) in ends[i].Where(e => e.Released))
            {
                var bar = t.Bars[b];
                var other = t.Nodes[bar.A == i ? bar.B : bar.A];
                double du = other.X - n.X, dv = other.Z - n.Z, len = Math.Sqrt(du * du + dv * dv);
                s.Items.Add(new SketchHinge(n.X, n.Z, du / len, dv / len));
            }
        }
    }

    /// <summary>Горизонтальные размеры по нижнему поясу (ряд 0, с крайними участками до 0 и пролёта) и пролёт (ряд 1);
    /// вертикальные — высота на правой опоре (столбец 0) и наибольшая (столбец 1, если больше).</summary>
    static void AddDimensions(WizardSketch s, TrussWizardParams p, TrussLayout t, double vMax)
    {
        var xs = t.Bottom.Select(i => t.Nodes[i].X).ToList();
        if (xs[0] > Eps) xs.Insert(0, 0);
        if (xs[^1] < p.Span - Eps) xs.Add(p.Span);
        for (int k = 1; k < xs.Count; k++) s.Items.Add(new SketchDimension(xs[k - 1], xs[k], 0, xs[k] - xs[k - 1]));
        s.Items.Add(new SketchDimension(0, p.Span, 1, p.Span));

        double hRight = TrussWizard.HeightAt(p, p.Panels);
        if (hRight > Eps) s.Items.Add(new SketchDimensionV(0, hRight, 0, hRight));
        if (vMax > hRight + Eps) s.Items.Add(new SketchDimensionV(0, vMax, 1, vMax));
    }
}
