namespace CScore.Fem.Editing;

public sealed class AddLoadCaseCommand(FemLoadCase loadCase) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session)
    {
        if (loadCase.Id == 0) loadCase.Id = session.AllocateTemporaryLoadCaseId();
        session.LoadCases.Add(loadCase);
    }
    public void Undo(FemSchemaEditSession session) => session.LoadCases.Remove(loadCase);
}

/// <summary>Копирует изменяемые поля newValues поверх target (Id/SchemaId не трогаются). Обратимо.</summary>
public sealed class EditLoadCaseCommand(FemLoadCase target, FemLoadCase newValues) : IFemEditCommand
{
    FemLoadCase _old = new();

    public void Do(FemSchemaEditSession session)
    {
        _old = Snapshot(target);
        Apply(target, newValues);
    }

    public void Undo(FemSchemaEditSession session) => Apply(target, _old);

    static FemLoadCase Snapshot(FemLoadCase source) => new()
    {
        Tag = source.Tag, LoadType = source.LoadType, Sp20Type = source.Sp20Type,
        Sp20Group = source.Sp20Group, GammaFUnfav = source.GammaFUnfav, GammaFFav = source.GammaFFav,
        Psi1 = source.Psi1, Psi2 = source.Psi2, SelfWeightFactor = source.SelfWeightFactor,
        LongTermShare = source.LongTermShare
    };

    static void Apply(FemLoadCase target, FemLoadCase source)
    {
        target.Tag = source.Tag;
        target.LoadType = source.LoadType;
        target.Sp20Type = source.Sp20Type;
        target.Sp20Group = source.Sp20Group;
        target.GammaFUnfav = source.GammaFUnfav;
        target.GammaFFav = source.GammaFFav;
        target.Psi1 = source.Psi1;
        target.Psi2 = source.Psi2;
        target.SelfWeightFactor = source.SelfWeightFactor;
        target.LongTermShare = source.LongTermShare;
    }
}

public sealed class DeleteLoadCaseCommand(FemLoadCase loadCase) : IFemEditCommand
{
    List<FemNodeLoad> _removedLoads = [];
    List<FemMemberLoad> _removedMemberLoads = [];
    List<FemKinematicLoad> _removedKinematicLoads = [];
    List<FemElementLoad> _removedElementLoads = [];
    List<FemMeshNodeLoad> _removedMeshNodeLoads = [];
    int _index;

    public void Do(FemSchemaEditSession session)
    {
        // Отмена возвращает загружение на прежнее место списка (номер загружения — его позиция).
        _index = session.LoadCases.IndexOf(loadCase);
        session.LoadCases.Remove(loadCase);
        _removedLoads = session.NodeLoads.Where(l => l.LoadCaseId == loadCase.Id).ToList();
        foreach (var l in _removedLoads) session.NodeLoads.Remove(l);
        _removedMemberLoads = session.MemberLoads.Where(l => l.LoadCaseId == loadCase.Id).ToList();
        foreach (var l in _removedMemberLoads) session.MemberLoads.Remove(l);
        _removedKinematicLoads = session.KinematicLoads.Where(l => l.LoadCaseId == loadCase.Id).ToList();
        foreach (var l in _removedKinematicLoads) session.KinematicLoads.Remove(l);
        _removedElementLoads = session.ElementLoads.Where(l => l.LoadCaseId == loadCase.Id).ToList();
        foreach (var l in _removedElementLoads) session.ElementLoads.Remove(l);
        _removedMeshNodeLoads = session.MeshNodeLoads.Where(l => l.LoadCaseId == loadCase.Id).ToList();
        foreach (var l in _removedMeshNodeLoads) session.MeshNodeLoads.Remove(l);
    }

    public void Undo(FemSchemaEditSession session)
    {
        session.LoadCases.Insert(Math.Clamp(_index, 0, session.LoadCases.Count), loadCase);
        foreach (var l in _removedLoads) session.NodeLoads.Add(l);
        foreach (var l in _removedMemberLoads) session.MemberLoads.Add(l);
        foreach (var l in _removedKinematicLoads) session.KinematicLoads.Add(l);
        foreach (var l in _removedElementLoads) session.ElementLoads.Add(l);
        foreach (var l in _removedMeshNodeLoads) session.MeshNodeLoads.Add(l);
    }
}

/// <summary>Добавляет сохранённое определение одиночного загружения или сочетания.</summary>
public sealed class AddLoadDefinitionCommand(FemLoadDefinition definition) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session) => session.LoadDefinitions.Add(definition);
    public void Undo(FemSchemaEditSession session) => session.LoadDefinitions.Remove(definition);
}

/// <summary>Удаляет определение нагрузки вместе с возможностью отмены операции.</summary>
public sealed class DeleteLoadDefinitionCommand(FemLoadDefinition definition) : IFemEditCommand
{
    int _index;
    public void Do(FemSchemaEditSession session)
    {
        _index = session.LoadDefinitions.IndexOf(definition);
        session.LoadDefinitions.Remove(definition);
    }
    public void Undo(FemSchemaEditSession session) =>
        session.LoadDefinitions.Insert(Math.Clamp(_index, 0, session.LoadDefinitions.Count), definition);
}

/// <summary>Заменяет изменяемые поля определения нагрузки, сохраняя идентификатор и схему.</summary>
public sealed class EditLoadDefinitionCommand(FemLoadDefinition target, FemLoadDefinition values) : IFemEditCommand
{
    FemLoadDefinition? _old;

    public void Do(FemSchemaEditSession session)
    {
        _old ??= Snapshot(target);
        Apply(target, values);
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_old != null) Apply(target, _old);
    }

    static FemLoadDefinition Snapshot(FemLoadDefinition source) => new()
    {
        Tag = source.Tag, Description = source.Description, ExpressionJson = source.ExpressionJson,
        SourceKind = source.SourceKind, CombinationType = source.CombinationType
    };

    static void Apply(FemLoadDefinition target, FemLoadDefinition source)
    {
        target.Tag = source.Tag;
        target.Description = source.Description;
        target.ExpressionJson = source.ExpressionJson;
        target.SourceKind = source.SourceKind;
        target.CombinationType = source.CombinationType;
    }
}

/// <summary>
/// Пересчитывает «авто»-слагаемые всех комбинаций под текущие параметры загружений
/// (<see cref="Combinations.FemCombinationCoefficients.Recompute"/>). Ставится в составную команду после правки
/// загружения или типа комбинации — коэффициенты не устаревают; отмена возвращает прежние формулы.
/// </summary>
public sealed class RecomputeAutoTermsCommand(CScore.Combinations.Sp20GammaDefaults defaults,
    CScore.Combinations.Sp20LoadValueKind kind) : IFemEditCommand
{
    readonly List<(FemLoadDefinition Definition, string Json)> _old = [];

    /// <summary>Комбинации, «авто»-слагаемые которых расходятся с пересчётом (без правки).</summary>
    public static IReadOnlyList<FemLoadDefinition> Stale(FemSchemaEditSession session,
        CScore.Combinations.Sp20GammaDefaults defaults, CScore.Combinations.Sp20LoadValueKind kind) =>
        session.LoadDefinitions.Where(d => Recomputed(d, session, defaults, kind) != null).ToList();

    public void Do(FemSchemaEditSession session)
    {
        _old.Clear();
        foreach (var definition in session.LoadDefinitions)
        {
            if (Recomputed(definition, session, defaults, kind) is not { } json) continue;
            _old.Add((definition, definition.ExpressionJson));
            definition.ExpressionJson = json;
        }
    }

    public void Undo(FemSchemaEditSession session)
    {
        foreach (var (definition, json) in _old) definition.ExpressionJson = json;
    }

    /// <summary>Новый JSON формулы; null — «авто»-слагаемых нет или коэффициенты актуальны.</summary>
    static string? Recomputed(FemLoadDefinition definition, FemSchemaEditSession session,
        CScore.Combinations.Sp20GammaDefaults defaults, CScore.Combinations.Sp20LoadValueKind kind)
    {
        var expression = definition.GetExpression();
        if (!expression.Terms.Any(t => t.IsAuto)) return null;
        var fresh = Combinations.FemCombinationCoefficients.Recompute(expression, session.LoadCases,
            definition.CombinationType ?? expression.CombinationType, kind, defaults);
        bool same = fresh.Terms.Zip(expression.Terms).All(p => Math.Abs(p.First.Coefficient - p.Second.Coefficient) < 1e-12);
        return same ? null : fresh.ToJson();
    }
}

/// <summary>Создаёт или обновляет единственную FemNodeLoad для пары (loadCaseId, nodeId). Обратимо.</summary>
public sealed class SetNodeLoadCommand(
    int loadCaseId, int nodeId,
    double fx, double fy, double fz, double mx, double my, double mz) : IFemEditCommand
{
    FemNodeLoad? _existing;
    FemNodeLoad? _old;
    FemNodeLoad? _created;

    public void Do(FemSchemaEditSession session)
    {
        _existing = session.NodeLoads.FirstOrDefault(l => l.LoadCaseId == loadCaseId && l.NodeId == nodeId);
        if (_existing != null)
        {
            _old = new FemNodeLoad
            {
                Fx = _existing.Fx, Fy = _existing.Fy, Fz = _existing.Fz,
                Mx = _existing.Mx, My = _existing.My, Mz = _existing.Mz
            };
            Apply(_existing);
        }
        else
        {
            _created = new FemNodeLoad
            {
                SchemaId = session.Schema.Id,
                LoadCaseId = loadCaseId,
                NodeId = nodeId
            };
            Apply(_created);
            session.NodeLoads.Add(_created);
        }
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_existing != null && _old != null)
        {
            _existing.Fx = _old.Fx; _existing.Fy = _old.Fy; _existing.Fz = _old.Fz;
            _existing.Mx = _old.Mx; _existing.My = _old.My; _existing.Mz = _old.Mz;
        }
        else if (_created != null)
        {
            session.NodeLoads.Remove(_created);
        }
    }

    void Apply(FemNodeLoad target)
    {
        target.Fx = fx; target.Fy = fy; target.Fz = fz;
        target.Mx = mx; target.My = my; target.Mz = mz;
    }
}

public sealed class DeleteNodeLoadCommand(FemNodeLoad load) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session) => session.NodeLoads.Remove(load);
    public void Undo(FemSchemaEditSession session) => session.NodeLoads.Add(load);
}

/// <summary>Создаёт или обновляет заданное перемещение/поворот для пары (загружение, узел, DOF).</summary>
public sealed class SetKinematicLoadCommand(int loadCaseId, int nodeId, int dof, double value) : IFemEditCommand
{
    FemKinematicLoad? _existing;
    FemKinematicLoad? _old;
    FemKinematicLoad? _created;

    public void Do(FemSchemaEditSession session)
    {
        _existing = session.KinematicLoads.FirstOrDefault(load =>
            load.LoadCaseId == loadCaseId && load.NodeId == nodeId && load.Dof == dof);
        if (_existing != null)
        {
            _old = new FemKinematicLoad { Value = _existing.Value };
            _existing.Value = value;
        }
        else
        {
            _created = new FemKinematicLoad
            {
                SchemaId = session.Schema.Id, LoadCaseId = loadCaseId,
                NodeId = nodeId, Dof = dof, Value = value
            };
            session.KinematicLoads.Add(_created);
        }
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_existing != null && _old != null)
            _existing.Value = _old.Value;
        else if (_created != null)
            session.KinematicLoads.Remove(_created);
    }
}

/// <summary>Удаляет заданное перемещение или поворот с возможностью отмены.</summary>
public sealed class DeleteKinematicLoadCommand(FemKinematicLoad load) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session) => session.KinematicLoads.Remove(load);
    public void Undo(FemSchemaEditSession session) => session.KinematicLoads.Add(load);
}

/// <summary>Создаёт или обновляет распределённую нагрузку конструктивного стержня. Обратимо.</summary>
public sealed class SetMemberLoadCommand(FemMemberLoad values) : IFemEditCommand
{
    FemMemberLoad? _existing;
    FemMemberLoad? _old;
    FemMemberLoad? _created;

    public void Do(FemSchemaEditSession session)
    {
        _existing = session.MemberLoads.FirstOrDefault(load => load.Id == values.Id && values.Id != 0);
        if (_existing != null)
        {
            _old = Snapshot(_existing);
            Apply(_existing, values);
        }
        else
        {
            _created = Snapshot(values);
            _created.SchemaId = session.Schema.Id;
            session.MemberLoads.Add(_created);
        }
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_existing != null && _old != null)
            Apply(_existing, _old);
        else if (_created != null)
            session.MemberLoads.Remove(_created);
    }

    /// <summary>Копия всех полей нагрузки (для правки в таблице).</summary>
    public static FemMemberLoad Copy(FemMemberLoad source) => Snapshot(source);

    internal static FemMemberLoad Snapshot(FemMemberLoad source) => new()
    {
        Id = source.Id, SchemaId = source.SchemaId, LoadCaseId = source.LoadCaseId,
        MemberId = source.MemberId, CoordinateSystem = source.CoordinateSystem,
        DistributionType = source.DistributionType, StartOffsetM = source.StartOffsetM,
        EndOffsetM = source.EndOffsetM, QxStart = source.QxStart, QyStart = source.QyStart,
        QzStart = source.QzStart, QxEnd = source.QxEnd, QyEnd = source.QyEnd, QzEnd = source.QzEnd,
        Mx = source.Mx, My = source.My, Mz = source.Mz
    };

    internal static void Apply(FemMemberLoad target, FemMemberLoad source)
    {
        target.LoadCaseId = source.LoadCaseId;
        target.MemberId = source.MemberId;
        target.CoordinateSystem = source.CoordinateSystem;
        target.DistributionType = source.DistributionType;
        target.StartOffsetM = source.StartOffsetM;
        target.EndOffsetM = source.EndOffsetM;
        target.QxStart = source.QxStart;
        target.QyStart = source.QyStart;
        target.QzStart = source.QzStart;
        target.QxEnd = source.QxEnd;
        target.QyEnd = source.QyEnd;
        target.QzEnd = source.QzEnd;
        target.Mx = source.Mx;
        target.My = source.My;
        target.Mz = source.Mz;
    }
}

/// <summary>
/// Меняет поля нагрузки стержня по ссылке (правка в таблице): в отличие от <see cref="SetMemberLoadCommand"/> работает
/// и с несохранённой нагрузкой (Id = 0). Id, схема, загружение и стержень не меняются.
/// </summary>
public sealed class EditMemberLoadCommand(FemMemberLoad target, FemMemberLoad values) : IFemEditCommand
{
    FemMemberLoad? _old;

    public void Do(FemSchemaEditSession session)
    {
        _old = SetMemberLoadCommand.Snapshot(target);
        var next = SetMemberLoadCommand.Snapshot(values);
        next.LoadCaseId = target.LoadCaseId;
        next.MemberId = target.MemberId;
        SetMemberLoadCommand.Apply(target, next);
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_old != null) SetMemberLoadCommand.Apply(target, _old);
    }
}

/// <summary>Удаляет распределённую нагрузку с возможностью отмены.</summary>
public sealed class DeleteMemberLoadCommand(FemMemberLoad load) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session) => session.MemberLoads.Remove(load);
    public void Undo(FemSchemaEditSession session) => session.MemberLoads.Add(load);
}

/// <summary>Удаляет нагрузку на узел сетки; отмена возвращает её на прежнее место.</summary>
public sealed class DeleteMeshNodeLoadCommand(FemMeshNodeLoad load) : IFemEditCommand
{
    int _index = -1;

    public void Do(FemSchemaEditSession session)
    {
        _index = session.MeshNodeLoads.IndexOf(load);
        session.MeshNodeLoads.Remove(load);
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_index >= 0 && _index <= session.MeshNodeLoads.Count) session.MeshNodeLoads.Insert(_index, load);
        else session.MeshNodeLoads.Add(load);
    }
}

/// <summary>Добавляет нагрузку на КЭ (сеточный уровень).</summary>
public sealed class AddElementLoadCommand(FemElementLoad load) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session) => session.ElementLoads.Add(load);
    public void Undo(FemSchemaEditSession session) => session.ElementLoads.Remove(load);
}

/// <summary>Заменяет нагрузку на КЭ другой на том же месте списка.</summary>
public sealed class ReplaceElementLoadCommand(FemElementLoad oldLoad, FemElementLoad newLoad) : IFemEditCommand
{
    public void Do(FemSchemaEditSession session) => Swap(session, oldLoad, newLoad);
    public void Undo(FemSchemaEditSession session) => Swap(session, newLoad, oldLoad);

    static void Swap(FemSchemaEditSession session, FemElementLoad from, FemElementLoad to)
    {
        int index = session.ElementLoads.IndexOf(from);
        if (index < 0) session.ElementLoads.Add(to);
        else session.ElementLoads[index] = to;
    }
}

/// <summary>Удаляет нагрузку на КЭ; отмена возвращает её на прежнее место.</summary>
public sealed class DeleteElementLoadCommand(FemElementLoad load) : IFemEditCommand
{
    int _index = -1;

    public void Do(FemSchemaEditSession session)
    {
        _index = session.ElementLoads.IndexOf(load);
        session.ElementLoads.Remove(load);
    }

    public void Undo(FemSchemaEditSession session)
    {
        if (_index >= 0 && _index <= session.ElementLoads.Count) session.ElementLoads.Insert(_index, load);
        else session.ElementLoads.Add(load);
    }
}

/// <summary>Одна ручная нагрузка на каждый выбранный узел. Импортные слагаемые сохраняются.</summary>
public sealed class SetMeshNodeLoadsCommand(int loadCaseId, IEnumerable<string> tags,
    double fx, double fy, double fz, double mx, double my, double mz) : IFemEditCommand
{
    readonly HashSet<string> _tags = tags.ToHashSet(StringComparer.Ordinal);
    List<FemMeshNodeLoad> _before = [];

    public void Do(FemSchemaEditSession session)
    {
        var loads = session.MeshNodeLoads;
        _before = [.. loads];
        loads.RemoveAll(l => l.LoadCaseId == loadCaseId && l.Origin == FemLoadOrigin.Manual && _tags.Contains(l.MeshNodeTag));
        foreach (var tag in _tags)
            loads.Add(new FemMeshNodeLoad
            {
                SchemaId = session.Schema.Id, LoadCaseId = loadCaseId, MeshNodeTag = tag,
                Fx = fx, Fy = fy, Fz = fz, Mx = mx, My = my, Mz = mz
            });
    }

    public void Undo(FemSchemaEditSession session)
    {
        session.MeshNodeLoads.Clear();
        session.MeshNodeLoads.AddRange(_before);
    }
}
