namespace CScore.Fem;

/// <summary>
/// Закреплённые узлы сетки, как их видит расчёт: опоры узлов сетки (с линейными связями, уже разложенными на узлы) и
/// маски узлов схемы на их узлах сетки (<see cref="FemSchemaNodeMeshMap"/>). Тег узла сетки → маска DOF (бит d — DOF d).
/// Цели полей заданных смещений.
/// </summary>
public static class FemConstrainedNodes
{
    public static Dictionary<string, int> Of(IReadOnlyList<FemMeshNodeSupport> supports, IReadOnlyList<FemNode> nodes,
        IReadOnlyList<FemMeshNode> meshNodes)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string tag, int mask)
        {
            if (mask == 0) return;
            result[tag] = result.GetValueOrDefault(tag) | mask;
        }
        foreach (var s in supports) Add(s.NodeTag, s.Mask);
        var withMask = nodes.Where(n => n.DofMask != 0).ToList();
        if (withMask.Count > 0)
        {
            var map = new FemSchemaNodeMeshMap(meshNodes, nodes);
            foreach (var n in withMask)
                foreach (var tag in map.Find(n.NodeTag)) Add(tag, n.DofMask);
        }
        return result;
    }
}
