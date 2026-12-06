using System.Globalization;

namespace CScore.Fem.Fields;

/// <summary>
/// Перенос точек таблицы на узлы-цели «ближайшей точкой» или обратными расстояниями (<see cref="FieldMethod.Nearest"/>,
/// <see cref="FieldMethod.Idw"/>) в пределах <see cref="FieldSettings.MaxDistance"/> (без Z — в плане): сплошное поле
/// (осадки по сетке точек, смещения вдоль стены) на все узлы рядом, а не один к одному.
/// </summary>
public static class NodeFieldInterpolator
{
    public static FieldEvaluation Evaluate(IReadOnlyList<FieldPoint> points, bool hasZ, IReadOnlyList<FieldNode> nodes, FieldSettings s)
    {
        FieldVec3 Flat(FieldVec3 p) => hasZ ? p : p with { Z = 0 };
        var tree = new KdTree3(points.Select(p => Flat(p.P)).ToList());
        var used = new bool[points.Count];
        var targets = new List<FieldTargetValue>(nodes.Count);
        var orphans = new List<string>();
        foreach (var n in nodes)
        {
            var v = Value(n.Tag, Flat(n.P), points, tree, s, used);
            if (v.Values == null) orphans.Add(n.Tag);
            targets.Add(v);
        }
        var diags = new List<FieldDiagnostic>();
        if (orphans.Count > 0)
            diags.Add(new("field_node_unmatched", string.Create(CultureInfo.InvariantCulture,
                $"Узлы дальше {s.MaxDistance:0.###} м от точек таблицы — без значения; узлы"), orphans));
        int unused = used.Count(u => !u);
        return new FieldEvaluation(targets, diags, [], points.Count, unused);
    }

    static FieldTargetValue Value(string tag, FieldVec3 q, IReadOnlyList<FieldPoint> points, KdTree3 tree, FieldSettings s, bool[] used)
    {
        if (tree.Count == 0) return new FieldTargetValue(tag, null, FieldHow.None, double.PositiveInfinity);
        var nearest = tree.Nearest(q);
        if (nearest.Distance > s.MaxDistance) return new FieldTargetValue(tag, null, FieldHow.None, nearest.Distance);
        if (s.Method == FieldMethod.Nearest || nearest.Distance < 1e-9)
        {
            used[nearest.Index] = true;
            return new FieldTargetValue(tag, (double[])points[nearest.Index].Values.Clone(),
                s.Method == FieldMethod.Nearest ? FieldHow.Nearest : FieldHow.Idw, nearest.Distance);
        }
        var near = tree.KNearest(q, Math.Max(1, s.IdwK)).Where(x => x.Distance <= s.MaxDistance).ToList();
        var vals = new double[points[near[0].Index].Values.Length];
        double sw = 0;
        foreach (var (index, d) in near)
        {
            used[index] = true;
            double w = 1 / Math.Pow(d, s.IdwPower);
            var pv = points[index].Values;
            for (int k = 0; k < vals.Length; k++) vals[k] += w * pv[k];
            sw += w;
        }
        for (int k = 0; k < vals.Length; k++) vals[k] /= sw;
        return new FieldTargetValue(tag, vals, FieldHow.Idw, nearest.Distance);
    }
}
