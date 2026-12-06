namespace CScore.Fem.Fields;

/// <summary>Заданные перемещения узлов сетки из полей смещений и замечания сборки.</summary>
public sealed record FemFieldKinematicsResult(IReadOnlyList<FemMeshNodeKinematicLoad> Loads, IReadOnlyList<FieldDiagnostic> Diagnostics);

/// <summary>
/// Поля заданных смещений (<see cref="FemFieldQuantities.Displacement"/>) → заданные перемещения узлов сетки в загружениях
/// полей. Значение действует на закреплённый DOF узла (смещение опоры не меняет расчётную схему); на свободный — только
/// с <see cref="FemFieldDefinition.FixFreeDofs"/> (DOF становится закреплённым во всех загружениях). Поля — по порядку,
/// на одном DOF загружения последнее выигрывает. Нули на свободных DOF пропускаются молча (таблица задаёт все компоненты).
/// </summary>
public static class FemFieldKinematics
{
    public static FemFieldKinematicsResult Build(IEnumerable<FemFieldLayer> layers, IReadOnlyDictionary<string, int> constrained,
        IReadOnlyCollection<int> loadCaseIds)
    {
        var values = new Dictionary<(int Lc, string Tag, int Dof), (double V, int FieldId)>();
        var order = new List<(int Lc, string Tag, int Dof)>();
        var diags = new List<FieldDiagnostic>();
        var overlapped = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var layer in layers.Where(l => l.Field.Enabled && l.Field.Quantity == FemFieldQuantities.Displacement)
                     .OrderBy(l => l.Field.SortOrder).ThenBy(l => l.Field.Id))
        {
            var f = layer.Field;
            if (f.Definition.LoadCaseId is not int lc || !loadCaseIds.Contains(lc))
            {
                diags.Add(new("field_load_case_missing", f.Definition.LoadCaseId == null
                    ? $"Поле смещений «{f.Name}»: загружение не задано — поле не действует"
                    : $"Поле смещений «{f.Name}»: загружения нет в схеме — поле не действует", []));
                continue;
            }
            var free = new SortedSet<string>(StringComparer.Ordinal);
            var fixedFree = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var v in layer.Values)
            {
                if (v.Value is not double value) continue;
                int dof = Array.IndexOf(FemFieldQuantities.DisplacementComponents, v.Component);
                if (dof < 0) continue;
                bool isFixed = constrained.TryGetValue(v.TargetTag, out int mask) && (mask & 1 << dof) != 0;
                if (!isFixed)
                {
                    if (!f.Definition.FixFreeDofs)
                    {
                        if (value != 0) free.Add(v.TargetTag);
                        continue;
                    }
                    fixedFree.Add(v.TargetTag);
                }
                var key = (lc, v.TargetTag, dof);
                if (values.TryGetValue(key, out var prev))
                {
                    if (prev.FieldId != f.Id) overlapped.Add(v.TargetTag);
                }
                else order.Add(key);
                values[key] = (value, f.Id);
            }
            if (free.Count > 0)
                diags.Add(new("field_displacement_free_dof",
                    $"Поле смещений «{f.Name}»: смещения по незакреплённым степеням свободы не учтены (опоры там нет); узлы", free.ToList()));
            if (fixedFree.Count > 0)
                diags.Add(new("field_displacement_fixes_free",
                    $"Поле смещений «{f.Name}» закрепляет свободные степени свободы узлов (во всех загружениях); узлы", fixedFree.ToList()));
        }
        if (overlapped.Count > 0)
            diags.Add(new("field_displacement_overlap", "Поля смещений перекрываются — действует последнее по порядку; узлы", overlapped.ToList()));
        var loads = order.Select(k => new FemMeshNodeKinematicLoad(k.Lc, k.Tag, k.Dof + 1, values[k].V)).ToList();
        return new FemFieldKinematicsResult(loads, diags);
    }
}
