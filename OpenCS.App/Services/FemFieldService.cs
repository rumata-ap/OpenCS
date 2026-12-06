using CScore.Fem;
using CScore.Fem.Fields;
using CScore.Fem.Fragment;
using OpenCS.Utilites;

namespace OpenCS.Services;

/// <summary>
/// Эффективные C1 и пружины схемы: импорт + поля из таблиц + ручные правки (<see cref="FemFieldOverlay"/>). Все
/// потребители этих величин читают их отсюда, а не из сырых <see cref="FemElement.FoundationC1"/> и пружин БД.
/// </summary>
public static class FemFieldService
{
    // Effective пишет пересчитанный кэш в БД и зовётся из фоновых задач (глифы ГУ, строки узлов, проверки) на общем
    // соединении: без замка два вызова после смены сетки пересчитали бы поле дважды и открыли вложенные транзакции.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DatabaseService, object> Gates = new();

    static object Gate(DatabaseService db) => Gates.GetValue(db, _ => new object());

    /// <summary>Сетка схемы для полей; <paramref name="constrained"/> — с закреплёнными узлами (цели полей смещений; читает
    /// линейные связи).</summary>
    public static FemFieldMeshContext LoadContext(DatabaseService db, int schemaId, bool constrained = true)
    {
        var ctx = Context(db, schemaId, db.GetFemMeshElements(schemaId), db.GetFemSprings(schemaId));
        return constrained ? ctx with { Constrained = ConstrainedNodes(db, schemaId) } : ctx;
    }

    /// <summary>Закреплённые узлы сетки схемы, как их видит расчёт (<see cref="FemConstrainedNodes"/>): опоры узлов сетки,
    /// линейные связи, маски узлов схемы.</summary>
    public static Dictionary<string, int> ConstrainedNodes(DatabaseService db, int schemaId)
    {
        var data = FemCheckSchemaData.Load(db, schemaId);
        var lines = db.ResolveFemLineSupports(schemaId, data.Members, data.MeshNodes, data.Mesh, data.Regions);
        var (supports, _) = lines.AppendTo(db.GetFemMeshNodeSupports(schemaId), []);
        return FemConstrainedNodes.Of(supports, db.GetFemNodes(schemaId), data.MeshNodes);
    }

    /// <summary>
    /// Заданные перемещения узлов сетки из включённых полей смещений (<see cref="FemFieldKinematics"/>): поля считаются на
    /// текущей сетке без кэша; <paramref name="ctx"/> — с закреплёнными узлами. Замечания переноса — с именем поля.
    /// </summary>
    public static FemFieldKinematicsResult Kinematic(DatabaseService db, int schemaId, FemFieldMeshContext ctx,
        IReadOnlyCollection<int> loadCaseIds)
    {
        var fields = db.GetFemFields(schemaId).Where(f => f.Enabled && f.Quantity == FemFieldQuantities.Displacement).ToList();
        if (fields.Count == 0) return new([], []);
        var layers = new List<FemFieldLayer>(fields.Count);
        var diags = new List<FieldDiagnostic>();
        foreach (var f in fields)
        {
            var computed = FemFieldEvaluator.Compute(f, ctx);
            layers.Add(new FemFieldLayer(f, computed.Values));
            // «узлы без точки таблицы» у смещений — норма (смещается часть опор); прочее — с именем поля
            foreach (var d in computed.Evaluation.Diagnostics.Where(d => d.Code != "field_node_unmatched"))
                diags.Add(d with { Message = $"Поле смещений «{f.Name}»: {d.Message}" });
        }
        var r = FemFieldKinematics.Build(layers, ctx.Constrained ?? new Dictionary<string, int>(), loadCaseIds);
        return r with { Diagnostics = [.. diags, .. r.Diagnostics] };
    }

    static FemFieldMeshContext Context(DatabaseService db, int schemaId, IReadOnlyList<FemElement> elements, IReadOnlyList<FemSpring> springs) =>
        new(db.GetFemMeshNodes(schemaId), elements,
            db.FemSchemas.FirstOrDefault(s => s.Id == schemaId)?.MemberGroups.ToList() ?? [],
            db.GetFemMembers(schemaId), springs);

    /// <summary>Пересчитывает поле на текущей сетке и записывает кэш значений с подписью целей.</summary>
    public static FemFieldComputed Recompute(DatabaseService db, FemField field, FemFieldMeshContext? ctx = null)
    {
        lock (Gate(db))
        {
            ctx ??= LoadContext(db, field.SchemaId, field.Quantity == FemFieldQuantities.Displacement);
            var computed = FemFieldEvaluator.Compute(field, ctx);
            db.ReplaceFemFieldValues(field.Id, computed.Values, computed.Signature);
            field.MeshSignature = computed.Signature;
            return computed;
        }
    }

    /// <summary>
    /// Эффективные КЭ и пружины. Без полей и правок — сырые данные без лишних чтений; поле, чья подпись целей не
    /// совпала с сеткой (перестроение, повторный импорт), пересчитывается с замечанием <c>field_recomputed</c>.
    /// </summary>
    public static FemFieldOverlayResult Effective(DatabaseService db, int schemaId)
    {
        // Под замком: второй вызов читает подписи уже после пересчёта первым и не пересчитывает повторно.
        lock (Gate(db)) return EffectiveCore(db, schemaId);
    }

    static FemFieldOverlayResult EffectiveCore(DatabaseService db, int schemaId)
    {
        var raw = db.GetFemMeshElements(schemaId);
        var elements = WithParentC1(db, schemaId, raw);
        var springs = db.GetFemSprings(schemaId);
        // поля смещений — не свойства КЭ и пружин: их считает Kinematic при подготовке расчёта
        var fields = db.GetFemFields(schemaId).Where(f => f.Enabled && f.Quantity != FemFieldQuantities.Displacement).ToList();
        var overrides = db.GetFemParamOverrides(schemaId);
        if (fields.Count == 0 && overrides.Count == 0) return FemFieldOverlay.Apply(elements, springs, [], []);

        var ctx = Context(db, schemaId, raw, springs);
        var layers = new List<FemFieldLayer>(fields.Count);
        var diags = new List<FieldDiagnostic>();
        foreach (var f in fields)
        {
            if (FemFieldEvaluator.Signature(f, ctx) != f.MeshSignature)
            {
                var computed = FemFieldEvaluator.Compute(f, ctx);
                TrySaveCache(db, f, computed);
                diags.Add(new FieldDiagnostic("field_recomputed", $"Поле «{f.Name}» пересчитано: сетка изменилась.", []));
                layers.Add(new FemFieldLayer(f, computed.Values));
            }
            else layers.Add(new FemFieldLayer(f, db.GetFemFieldValues(f.Id)));
        }
        var result = FemFieldOverlay.Apply(elements, springs, layers, overrides);
        return result with { Diagnostics = [.. diags, .. result.Diagnostics] };
    }

    /// <summary>
    /// Нижний слой c1 фрагмента этажа: пластина без своего c1 берёт c1 КЭ родителя по опорной сетке
    /// (<see cref="FragmentParentMap"/>); поля и ручные правки — поверх. Не фрагмент или у родителя нет c1 — как есть.
    /// </summary>
    static IReadOnlyList<FemElement> WithParentC1(DatabaseService db, int schemaId, IReadOnlyList<FemElement> elements)
    {
        if (elements.Count == 0 || !db.HasFragmentRefFoundationC1(schemaId)) return elements;
        var nodes = new Dictionary<string, FemMeshNode>(StringComparer.Ordinal);
        foreach (var n in db.GetFemMeshNodes(schemaId)) nodes.TryAdd(n.NodeTag, n);
        var map = FragmentParentMap.Build(elements.Where(e => e.ElemType == "shell"), nodes,
            new ParentMeshMapper(db.GetFragmentRefElements(schemaId)));
        return map.ApplyFoundationC1(elements);
    }

    /// <summary>
    /// Кэш пересчитанного поля — по возможности: Effective зовётся и из фоновых задач, а соединение общее; если UI-поток
    /// в это время держит свою транзакцию, запись не удаётся — значения берутся из пересчёта, кэш обновится при
    /// следующем вызове.
    /// </summary>
    static void TrySaveCache(DatabaseService db, FemField field, FemFieldComputed computed)
    {
        try
        {
            db.ReplaceFemFieldValues(field.Id, computed.Values, computed.Signature);
            field.MeshSignature = computed.Signature;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            System.Diagnostics.Debug.WriteLine($"Кэш поля «{field.Name}» не записан: {ex.Message}");
        }
    }

    /// <summary>Эффективные пружины; без полей и правок — прямое чтение пружин, без чтения КЭ сетки.</summary>
    public static IReadOnlyList<FemSpring> EffectiveSprings(DatabaseService db, int schemaId) =>
        db.HasFemFieldLayers(schemaId) ? Effective(db, schemaId).Springs : db.GetFemSprings(schemaId);

    /// <summary>Число КЭ с действующим C1 &gt; 0; без полей и правок — подсчёт в БД без чтения КЭ.</summary>
    public static int FoundationElementCount(DatabaseService db, int schemaId) =>
        db.HasFemFieldLayers(schemaId)
            ? Effective(db, schemaId).Elements.Count(e => e.FoundationC1 is > 0)
            : db.GetFemFoundationElementCount(schemaId);
}
