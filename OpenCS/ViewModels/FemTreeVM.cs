using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CScore.Fem;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Корневой узел «Расчётные схемы» в дереве МКЭ.</summary>
class FemSchemasGroupNode
{
    public ObservableCollection<FemSchemaTreeVM> Schemas { get; } = [];

    public FemSchemasGroupNode(ObservableCollection<FemSchema> source, DatabaseService db,
                               ObservableCollection<CScore.ForceSet> forceSets)
    {
        foreach (var s in source)
            Schemas.Add(new FemSchemaTreeVM(s, db, forceSets));

        source.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                Schemas.Clear();
                return;
            }
            if (e.NewItems != null)
                foreach (FemSchema s in e.NewItems)
                    Schemas.Add(new FemSchemaTreeVM(s, db, forceSets));
            if (e.OldItems != null)
                foreach (FemSchema s in e.OldItems)
                {
                    var vm = Schemas.FirstOrDefault(x => x.Schema == s);
                    if (vm != null) Schemas.Remove(vm);
                }
        };
    }

    public void ReloadMeshSnapshot(int schemaId)
        => Schemas.FirstOrDefault(schema => schema.Schema.Id == schemaId)?.ReloadMeshSnapshot();

    /// <summary>
    /// Перечитывает узел схемы целиком: имя, КонЭ и узлы, сетку, загружения. Нужен схемам, наполненным службой мимо
    /// редактора (мастер): узел дерева создаётся, когда схема ещё пуста.
    /// </summary>
    public void Refresh(FemSchema schema)
    {
        if (Schemas.FirstOrDefault(x => x.Schema.Id == schema.Id) is not { } vm) return;
        vm.RefreshTag();
        vm.ReloadTopology();
        vm.ReloadMeshSnapshot();
        vm.ReloadLoads();
    }

    /// <summary>Отмечает активное загружение схемы в дереве.</summary>
    public void SetActiveLoadCase(int schemaId, string? tag)
        => Schemas.FirstOrDefault(schema => schema.Schema.Id == schemaId)?.LoadCasesSubNode.SetActive(tag);

    /// <summary>Подписи схем, собранные из строк (ГУ, поля, загружения и комбинации), — на текущем языке.</summary>
    public void RefreshLanguage()
    {
        foreach (var s in Schemas) s.RefreshLanguage();
    }

    /// <summary>Перечитывает загружения и комбинации схемы.</summary>
    public void ReloadLoads(int schemaId)
        => Schemas.FirstOrDefault(schema => schema.Schema.Id == schemaId)?.ReloadLoads();

    /// <summary>Перечитывает элементы несовершенств схемы (после правки в диалоге; загружения — прежние).</summary>
    public void ReloadImperfections(int schemaId)
        => Schemas.FirstOrDefault(schema => schema.Schema.Id == schemaId)?.ReloadImperfections();

    /// <summary>Узловые и линейные связи схемы — по несохранённой сессии редактора.</summary>
    public void ReloadSupports(CScore.Fem.Editing.FemSchemaEditSession session)
        => Schemas.FirstOrDefault(schema => schema.Schema.Id == session.Schema.Id)?.ReloadSupports(session);
}

/// <summary>Подгруппа проверок по типу предельного состояния; подпись перечитывается при смене языка.</summary>
public class FemChecksSubGroupNode : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string                         GroupKey { get; }
    /// <summary>Ключ строки подписи.</summary>
    public string                         LabelKey { get; }
    public string                         Label    => Loc.S(LabelKey);
    public ObservableCollection<FemCheck> Checks   { get; } = [];

    public FemChecksSubGroupNode(string groupKey, string labelKey)
    {
        GroupKey = groupKey;
        LabelKey = labelKey;
    }

    /// <summary>Перечитывает подпись после смены языка.</summary>
    public void RefreshLabel() => PropertyChanged?.Invoke(this, new(nameof(Label)));
}

/// <summary>Корневой узел «МКЭ-проверки» — содержит 4 подгруппы (uls/sls/fire/other).</summary>
public class FemChecksRootNode
{
    public FemChecksSubGroupNode[] Groups { get; }

    readonly FemChecksSubGroupNode _uls, _sls, _fire, _other;

    public FemChecksRootNode(ObservableCollection<FemCheck> source)
    {
        _uls   = new("uls",   "FemGroupUls");
        _sls   = new("sls",   "FemGroupSls");
        _fire  = new("fire",  "FemGroupFire");
        _other = new("other", "FemGroupOther");
        Groups = [_uls, _sls, _fire, _other];

        foreach (var c in source) Route(c);

        source.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                foreach (var g in Groups) g.Checks.Clear();
                return;
            }
            if (e.NewItems != null)
                foreach (FemCheck c in e.NewItems) Route(c);
            if (e.OldItems != null)
                foreach (FemCheck c in e.OldItems) Unroute(c);
        };
    }

    /// <summary>Подписи подгрупп — на текущем языке.</summary>
    public void RefreshLanguage()
    {
        foreach (var g in Groups) g.RefreshLabel();
    }

    void Route(FemCheck c) => SubGroupFor(Classify(c)).Checks.Add(c);

    void Unroute(FemCheck c)
    {
        foreach (var g in Groups) g.Checks.Remove(c);
    }

    FemChecksSubGroupNode SubGroupFor(string key) => key switch
    {
        "uls"  => _uls,
        "sls"  => _sls,
        "fire" => _fire,
        _      => _other
    };

    static string Classify(FemCheck c) => c.NormCode switch
    {
        "steel_check" or "rc_check" or "punching_check" or "rebar_design" => "uls",
        "rc_plate_check"             => ClassifyPlate(c),
        _                            => "other"
    };

    static string ClassifyPlate(FemCheck c)
    {
        var p = PlateCheckParams.Parse(c.ParamsJson);
        if (!string.IsNullOrEmpty(p.CheckGroup)) return p.CheckGroup;
        return p.Kind.EndsWith("_sls") ? "sls" : "uls";
    }
}

/// <summary>Обёртка над FemSchema для дерева МКЭ; экспонирует подузлы конструктивной модели и сетки.</summary>
class FemSchemaTreeVM : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    bool _isModified;

    /// <summary>У схемы открыт редактор с несохранёнными правками — в дереве «*» у имени.</summary>
    public bool IsModified
    {
        get => _isModified;
        private set
        {
            if (_isModified == value) return;
            _isModified = value;
            PropertyChanged?.Invoke(this, new(nameof(IsModified)));
        }
    }

    public FemSchema    Schema   { get; }
    public FemSubNode[] SubNodes { get; }

    /// <summary>Имя схемы для дерева (FemSchema не уведомляет об изменениях — после переименования <see cref="RefreshTag"/>).</summary>
    public string Tag => Schema.Tag;

    /// <summary>Перечитать имя схемы в дереве.</summary>
    public void RefreshTag() => PropertyChanged?.Invoke(this, new(nameof(Tag)));

    internal CoordinateGridsNode GridsSubNode { get; }
    internal FemNodesSubNode    NodesSubNode    { get; }
    internal FemElementsSubNode ElementsSubNode { get; }
    internal FemBoundarySubNode BoundarySubNode { get; }
    internal FemFieldsSubNode FieldsSubNode { get; }
    internal FemLoadCasesSubNode LoadCasesSubNode { get; }
    internal FemCombinationsSubNode CombinationsSubNode { get; }
    internal FemMeshSnapshotSubNode MeshSnapshotSubNode { get; }
    internal FemForcesSubNode   ForcesSubNode   { get; }
    internal FemAnalysesSubNode AnalysesSubNode { get; }
    internal FemMeshGroupsSubNode   MeshGroupsSubNode   { get; }
    internal FemMemberGroupsSubNode MemberGroupsSubNode { get; }

    readonly DatabaseService _db;

    /// <summary>КонЭ дерева по Id — для раскладки проверок, нацеленных на одиночный элемент.</summary>
    Dictionary<int, FemMemberTreeItem> _memberItems = [];

    /// <summary>Узлы КонЭ последнего чтения — для закреплений в «Граничных условиях».</summary>
    List<FemNode> _nodes = [];

    public FemSchemaTreeVM(FemSchema schema, DatabaseService db,
                           ObservableCollection<CScore.ForceSet> forceSets)
    {
        Schema = schema;
        _db    = db;

        GridsSubNode    = new CoordinateGridsNode(db, schema);
        NodesSubNode    = new FemNodesSubNode(this);
        ElementsSubNode = new FemElementsSubNode(this);
        BoundarySubNode = new FemBoundarySubNode(schema);
        FieldsSubNode = new FemFieldsSubNode(schema);
        LoadCasesSubNode = new FemLoadCasesSubNode(schema);
        CombinationsSubNode = new FemCombinationsSubNode(schema);
        MeshSnapshotSubNode = new FemMeshSnapshotSubNode(this);
        ForcesSubNode   = new FemForcesSubNode(schema, forceSets);
        AnalysesSubNode = new FemAnalysesSubNode(schema);
        MeshGroupsSubNode   = new FemMeshGroupsSubNode(schema);
        MemberGroupsSubNode = new FemMemberGroupsSubNode(schema);

        SubNodes =
        [
            GridsSubNode,
            NodesSubNode,
            ElementsSubNode,
            BoundarySubNode,
            BoundarySubNode.Releases,
            BoundarySubNode.RigidBodies,
            FieldsSubNode,
            LoadCasesSubNode,
            CombinationsSubNode,
            MeshSnapshotSubNode,
            MeshGroupsSubNode,
            MemberGroupsSubNode,
            ForcesSubNode,
            AnalysesSubNode,
        ];

        RefreshCounts();
        db.FemChecks.CollectionChanged += FemChecks_CollectionChanged;
    }

    void FemChecks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var item in _memberItems.Values) item.Checks.Clear();
            return;
        }
        // Из всех КонЭ, не по ElementId: при правке цели объект уже указывает на новый элемент, а лежит под прежним.
        if (e.OldItems != null)
            foreach (FemCheck c in e.OldItems)
                foreach (var item in _memberItems.Values) item.Checks.Remove(c);
        if (e.NewItems != null)
            foreach (FemCheck c in e.NewItems) RouteCheck(c);
    }

    void RouteCheck(FemCheck c)
    {
        if (c.TargetsElement && c.SchemaId == Schema.Id
            && _memberItems.TryGetValue(c.ElementId!.Value, out var item) && !item.Checks.Contains(c))
            item.Checks.Add(c);
    }

    /// <summary>Перечитывает КонЭ схемы в узлы «Стержни» и «Пластины» и раскладывает по ним их проверки.</summary>
    void ReloadMembers()
    {
        var members = _db.GetFemMembers(Schema.Id);
        var bars    = members.Where(m => m.ElemType == "beam").Select(m => new FemMemberTreeItem(m, Schema)).ToList();
        var shells  = members.Where(m => m.ElemType == "shell").Select(m => new FemMemberTreeItem(m, Schema)).ToList();
        ElementsSubNode.Bars.Members.Reset(bars);
        ElementsSubNode.Shells.Members.Reset(shells);
        _nodes = _db.GetFemNodes(Schema.Id);
        NodesSubNode.Nodes.Reset(_nodes.Select(n => new FemNodeTreeItem(n, this)));
        _memberItems = bars.Concat(shells).ToDictionary(i => i.Member.Id);
        foreach (var c in _db.FemChecks) RouteCheck(c);
    }

    void RefreshCounts()
    {
        var (nodes, bars, shells) = _db.GetFemTopologyCounts(Schema.Id);
        NodesSubNode.Count             = nodes;
        ElementsSubNode.BarCount       = bars;
        ElementsSubNode.ShellCount     = shells;
        ElementsSubNode.Bars.Count     = bars;
        ElementsSubNode.Shells.Count   = shells;
        ReloadMembers();
        RefreshMeshSnapshotCounts();
    }

    /// <summary>Перечитывает загружения и комбинации (после сохранения схемы и переноса нагрузок).</summary>
    public void ReloadLoads()
    {
        LoadCasesSubNode.Reload(_db);
        CombinationsSubNode.Reload(_db);
    }

    /// <summary>Перечитывает элементы несовершенств загружений.</summary>
    public void ReloadImperfections() => LoadCasesSubNode.ReloadImperfections(_db);

    /// <summary>
    /// После смены языка: ветки, подписи которых собираются из строк при чтении (граничные условия, поля из таблиц,
    /// загружения и комбинации), перечитываются; топология и КонЭ не трогаются.
    /// </summary>
    public void RefreshLanguage()
    {
        BoundarySubNode.Reload(_db, _nodes);
        FieldsSubNode.Reload(_db);
        ReloadLoads();
    }

    /// <summary>Какие узлы групп показывать у схемы без групп: «Группы КЭ» — при импортированной сетке,
    /// «Группы КонЭ» — если есть КонЭ или схема не чистый импорт сетки (КонЭ можно построить).</summary>
    void RefreshGroupNodes()
    {
        bool importedMesh = _db.HasFemImportedMesh(Schema.Id);
        MeshGroupsSubNode.CanHaveGroups   = importedMesh;
        MemberGroupsSubNode.CanHaveGroups = !importedMesh || ElementsSubNode.BarCount + ElementsSubNode.ShellCount > 0;
    }

    void RefreshMeshSnapshotCounts()
    {
        var (nodes, bars, shells) = _db.GetFemMeshSnapshotCounts(Schema.Id);
        MeshSnapshotSubNode.Nodes.Count             = nodes;
        MeshSnapshotSubNode.Elements.BarCount        = bars;
        MeshSnapshotSubNode.Elements.ShellCount      = shells;
        MeshSnapshotSubNode.Elements.Bars.Count      = bars;
        MeshSnapshotSubNode.Elements.Shells.Count    = shells;
        RefreshGroupNodes();
        BoundarySubNode.Reload(_db, _nodes);
        FieldsSubNode.Reload(_db);
        ReloadLoads();
    }

    /// <summary>Асинхронно загружает узлы схемы из БД.</summary>
    internal Task<List<FemNode>> LoadNodesAsync()
        => Task.Run(() => _db.GetFemNodes(Schema.Id));

    /// <summary>Асинхронно загружает стержневые конструктивные элементы схемы из БД.</summary>
    internal Task<List<FemMember>> LoadBarsAsync()
        => Task.Run(() => _db.GetFemMembers(Schema.Id)
            .Where(e => e.ElemType == "beam").ToList());

    /// <summary>Асинхронно загружает пластинчатые конструктивные элементы схемы из БД.</summary>
    internal Task<List<FemMember>> LoadShellsAsync()
        => Task.Run(() => _db.GetFemMembers(Schema.Id)
            .Where(e => e.ElemType == "shell").ToList());

    /// <summary>Асинхронно загружает узлы сохранённой расчётной сетки схемы из БД.</summary>
    internal Task<List<FemMeshNode>> LoadMeshNodesAsync()
        => Task.Run(() => _db.GetFemMeshNodes(Schema.Id));

    /// <summary>Асинхронно загружает узлы сетки вместе с их ГУ сеточного уровня (закрепления, пружины).</summary>
    internal Task<List<FemMeshNodeRow>> LoadMeshNodeRowsAsync()
        => Task.Run(() =>
        {
            var supports = _db.GetFemMeshNodeSupports(Schema.Id).ToLookup(s => s.NodeTag, StringComparer.Ordinal);
            // Пружины — действующие (с полями и правками); у узла — подписи полей, задавших жёсткости.
            var effective = _db.HasFemFieldLayers(Schema.Id) ? FemFieldService.Effective(_db, Schema.Id) : null;
            var springs = (effective?.Springs ?? _db.GetFemSprings(Schema.Id)).Where(s => s.TargetKind == FemSpringTargetKinds.MeshNode)
                .ToLookup(s => s.NodeTag, StringComparer.Ordinal);
            var sources = effective == null ? null : FieldSourceLabels(effective.Sources);
            var meshNodes = _db.GetFemMeshNodes(Schema.Id);
            var rows = meshNodes.Select(n =>
            {
                var row = new FemMeshNodeRow(n);
                if (supports.Contains(n.NodeTag) || springs.Contains(n.NodeTag))
                    row.Apply(supports[n.NodeTag], springs[n.NodeTag], sources?[n.NodeTag]);
                return row;
            }).ToList();

            // ГУ конструктивного уровня, которые узлы получат при расчёте: узлы КонЭ и линейные связи граней.
            var nodes = _db.GetFemNodes(Schema.Id).GroupBy(n => n.NodeTag).ToDictionary(g => g.Key, g => g.First().DofMask);
            var nodeSprings = new Dictionary<string, double[]>(StringComparer.Ordinal);
            foreach (var s in _db.GetFemSprings(Schema.Id).Where(s => s.TargetKind == FemSpringTargetKinds.Node))
            {
                if (!nodeSprings.TryGetValue(s.NodeTag, out var sum)) nodeSprings[s.NodeTag] = sum = new double[6];
                for (int i = 0; i < 6; i++) sum[i] += s.Stiffnesses[i];
            }
            var rowByTag = rows.GroupBy(r => r.NodeTag).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var row in rows)
                if (row.SourceNodeTag is { } tag && nodes.TryGetValue(tag, out int mask))
                    row.AddInherited(mask, nodeSprings.GetValueOrDefault(tag) ?? new double[6],
                        string.Format(Loc.S("FemMeshNodeInheritedNode"), tag));
            var lineSupports = _db.GetFemLineSupports(Schema.Id);
            if (lineSupports.Count > 0)
            {
                var edges = FemLineSupportGeometry.EdgesByMember(_db.GetFemMembers(Schema.Id), _db.GetPlanarRegions(Schema.Id));
                var nodal = FemLineSupportResolver.ToNodal(lineSupports, edges, meshNodes, _db.GetFemMeshElements(Schema.Id));
                foreach (var chain in nodal.Chains)
                {
                    int mask = chain.Support.Mask & FemBoundaryDofs.All;
                    if (chain.Support.FixEdgeRotation && FemLineSupportGeometry.EdgeRotationBit(chain.Edge) is { } bit) mask |= bit;
                    foreach (var node in chain.Nodes)
                        if (rowByTag.TryGetValue(node.NodeTag, out var row))
                            row.AddInherited(mask, chain.Support.Stiffnesses.Select(k => k * node.Tributary).ToArray(),
                                chain.Edge.Key.ToString());
                }
            }
            return rows;
        });

    /// <summary>Подписи источников жёсткостей узлов сетки: «поле «…»» или «вручную» (правка величины).</summary>
    ILookup<string, string> FieldSourceLabels(IReadOnlyDictionary<CScore.Fem.Fields.FemFieldValueKey, string> sources)
    {
        var names = _db.GetFemFields(Schema.Id).ToDictionary(f => f.Id, f => f.Name);
        return sources.Where(s => s.Key.Kind == CScore.Fem.Fields.FemFieldTargetKind.MeshNode)
            .ToLookup(s => s.Key.Tag, s => CScore.Fem.Fields.FemFieldOverlay.TryFieldId(s.Value, out int id)
                ? string.Format(Loc.S("FemFieldSourceField"), names.GetValueOrDefault(id, id.ToString()))
                : Loc.S("FemBoundaryOriginManual"), StringComparer.Ordinal);
    }

    /// <summary>
    /// Ручная правка ГУ узла сетки: записи узла заменяются ручными (импортные становятся ручными), результаты
    /// постановок схемы сбрасываются. Возвращает число сброшенных постановок.
    /// </summary>
    internal int SetMeshNodeBoundaries(IReadOnlyList<(FemMeshNodeRow Row, int Mask, IReadOnlyList<double> K)> edits)
    {
        _db.EditFemMeshNodeBoundaries(Schema.Id, edits.Select(e => (e.Row.NodeTag, e.Mask, e.K)).ToList());
        foreach (var edit in edits) edit.Row.SetManual(edit.Mask, edit.K);
        BoundarySubNode.Reload(_db, _nodes);
        int invalidated = 0;
        foreach (var analysis in Schema.Analyses.Where(a => a.ResultId != null))
        {
            analysis.InvalidateResult();
            _db.SaveFemAnalysis(analysis);
            invalidated++;
        }
        return invalidated;
    }

    /// <summary>Асинхронно загружает стержневые элементы сохранённой расчётной сетки схемы из БД.</summary>
    internal Task<List<FemElement>> LoadMeshBarsAsync()
        => Task.Run(() => _db.GetFemMeshElements(Schema.Id)
            .Where(e => e.ElemType == "beam").ToList());

    /// <summary>Асинхронно загружает пластинчатые элементы сохранённой расчётной сетки схемы из БД.</summary>
    internal Task<List<FemElement>> LoadMeshShellsAsync()
        => Task.Run(() => _db.GetFemMeshElements(Schema.Id)
            .Where(e => e.ElemType == "shell").ToList());

    /// <summary>Перечитывает счётчики после SaveFemTopology (или после отказа от правок редактора) — по базе, отметки «изменено» нет.</summary>
    public void ReloadTopology()
    {
        RefreshCounts();
        IsModified = false;
    }

    /// <summary>Перечитывает счётчики после сохранения mesh-снимка.</summary>
    public void ReloadMeshSnapshot() => RefreshMeshSnapshotCounts();

    /// <summary>Узловые и линейные связи, загружения, комбинации, счётчики узлов и КонЭ и отметка «изменено» — по сессии
    /// редактора (до сохранения схемы).</summary>
    public void ReloadSupports(CScore.Fem.Editing.FemSchemaEditSession session)
    {
        int bars = session.Members.Count(m => m.ElemType == "beam"), shells = session.Members.Count(m => m.ElemType == "shell");
        NodesSubNode.Count           = session.Nodes.Count;
        ElementsSubNode.BarCount     = bars;
        ElementsSubNode.ShellCount   = shells;
        ElementsSubNode.Bars.Count   = bars;
        ElementsSubNode.Shells.Count = shells;
        IsModified = session.IsDirty;
        BoundarySubNode.ReloadSupports(_db, session.Nodes, session.Members, session.LineSupports, session.NodeSprings);
        LoadCasesSubNode.Reset(session.LoadCases, _db.GetFemActiveLoadCaseTag(Schema.Id), _db.GetFemImperfections(Schema.Id));
        CombinationsSubNode.Reset(session.LoadDefinitions, session.LoadCases);
    }
}

/// <summary>Базовый класс подузла расчётной схемы.</summary>
public abstract class FemSubNode
{
    /// <summary>Показывать ли подузел в дереве.</summary>
    public virtual bool IsVisible => true;
}

/// <summary>Подузел сохранённой расчётной сетки с дочерними узлами её узлов и элементов.</summary>
public class FemMeshSnapshotSubNode : FemSubNode
{
    public FemMeshNodesSubNode Nodes { get; }
    public FemMeshElementsSubNode Elements { get; }
    public FemSubNode[] Children { get; }

    internal FemSchemaTreeVM Owner { get; }
    internal FemMeshSnapshotSubNode(FemSchemaTreeVM owner)
    {
        Owner = owner;
        Nodes = new FemMeshNodesSubNode(owner);
        Elements = new FemMeshElementsSubNode(owner);
        Children = [Nodes, Elements];
    }
}

/// <summary>Подузел узлов сохранённой расчётной сетки.</summary>
public class FemMeshNodesSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    int _count;
    public int Count { get => _count; internal set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }
    internal FemSchemaTreeVM Owner { get; }
    internal FemMeshNodesSubNode(FemSchemaTreeVM owner) => Owner = owner;
}

/// <summary>Подузел конечных элементов сохранённой расчётной сетки — содержит два дочерних узла: Стержни и Пластины.</summary>
public class FemMeshElementsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public FemMeshBarsSubNode   Bars     { get; }
    public FemMeshShellsSubNode Shells   { get; }
    public FemSubNode[]         Children { get; }

    internal FemSchemaTreeVM Owner { get; }

    int _barCount, _shellCount;
    public int BarCount   { get => _barCount;   internal set { _barCount   = value; PropertyChanged?.Invoke(this, new(nameof(BarCount)));   } }
    public int ShellCount { get => _shellCount; internal set { _shellCount = value; PropertyChanged?.Invoke(this, new(nameof(ShellCount))); } }

    internal FemMeshElementsSubNode(FemSchemaTreeVM owner)
    {
        Owner    = owner;
        Bars     = new FemMeshBarsSubNode(owner);
        Shells   = new FemMeshShellsSubNode(owner);
        Children = [Bars, Shells];
    }
}

/// <summary>Подузел «Стержни» сохранённой расчётной сетки — листовой, данные в DataGrid загружаются асинхронно.</summary>
public class FemMeshBarsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    int _count;
    public int Count { get => _count; internal set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }
    internal FemSchemaTreeVM Owner { get; }
    internal FemMeshBarsSubNode(FemSchemaTreeVM owner) => Owner = owner;
}

/// <summary>Подузел «Пластины» сохранённой расчётной сетки — листовой, данные в DataGrid загружаются асинхронно.</summary>
public class FemMeshShellsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    int _count;
    public int Count { get => _count; internal set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }
    internal FemSchemaTreeVM Owner { get; }
    internal FemMeshShellsSubNode(FemSchemaTreeVM owner) => Owner = owner;
}

/// <summary>Подузел «Узлы» — узлы конструктивной модели; таблица в DataGrid загружается асинхронно.</summary>
public class FemNodesSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    int _count;
    public int Count { get => _count; internal set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }
    public FemTreeItems<FemNodeTreeItem> Nodes { get; } = [];
    internal FemSchemaTreeVM Owner { get; }
    internal FemNodesSubNode(FemSchemaTreeVM owner) => Owner = owner;
}

/// <summary>Подузел «Конечные элементы» — содержит два дочерних узла: Стержни и Пластины.</summary>
public class FemElementsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public FemBarsSubNode   Bars     { get; }
    public FemShellsSubNode Shells   { get; }
    public FemSubNode[]     Children { get; }

    internal FemSchemaTreeVM Owner { get; }

    // Счётчики дублируются здесь, чтобы показывать в заголовке без раскрытия
    int _barCount, _shellCount;
    public int BarCount   { get => _barCount;   internal set { _barCount   = value; PropertyChanged?.Invoke(this, new(nameof(BarCount)));   } }
    public int ShellCount { get => _shellCount; internal set { _shellCount = value; PropertyChanged?.Invoke(this, new(nameof(ShellCount))); } }

    internal FemElementsSubNode(FemSchemaTreeVM owner)
    {
        Owner    = owner;
        Bars     = new FemBarsSubNode(owner);
        Shells   = new FemShellsSubNode(owner);
        Children = [Bars, Shells];
    }
}

/// <summary>Подузел «Стержни» — стержневые КонЭ схемы; таблица в DataGrid загружается асинхронно.</summary>
public class FemBarsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    int _count;
    public int Count { get => _count; internal set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }
    public FemMemberTreeItems Members { get; } = [];
    internal FemSchemaTreeVM Owner { get; }
    internal FemBarsSubNode(FemSchemaTreeVM owner) => Owner = owner;
}

/// <summary>Подузел «Пластины» — пластинчатые КонЭ схемы; таблица в DataGrid загружается асинхронно.</summary>
public class FemShellsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    int _count;
    public int Count { get => _count; internal set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }
    public FemMemberTreeItems Members { get; } = [];
    internal FemSchemaTreeVM Owner { get; }
    public FemSchema Schema => Owner.Schema;
    internal FemShellsSubNode(FemSchemaTreeVM owner) => Owner = owner;
}

/// <summary>Конструктивный элемент в дереве схемы: сам элемент и проверки, нацеленные на него
/// (<see cref="FemCheck.ElementId"/>).</summary>
public class FemMemberTreeItem : System.ComponentModel.INotifyPropertyChanged
{
    bool _isMultiSelected;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public FemMember Member { get; }

    /// <summary>Отмечен Ctrl+щелчком для действий над несколькими КонЭ (меню дерева); подсвечивается.</summary>
    public bool IsMultiSelected
    {
        get => _isMultiSelected;
        set
        {
            if (_isMultiSelected == value) return;
            _isMultiSelected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsMultiSelected)));
        }
    }
    public FemSchema Schema { get; }
    public ObservableCollection<FemCheck> Checks { get; } = [];

    public bool IsShell => Member.ElemType == "shell";

    /// <summary>Код типа для подписи: у пластин — плита/стена; у стержней не показывается.</summary>
    public string? TypeCode => IsShell ? Member.Kind ?? FemMemberTypes.Shell : null;

    internal FemMemberTreeItem(FemMember member, FemSchema schema)
    {
        Member = member;
        Schema = schema;
    }
}

/// <summary>Узел конструктивной модели в дереве схемы.</summary>
public class FemNodeTreeItem
{
    public FemNode Node { get; }
    internal FemSchemaTreeVM Owner { get; }
    public FemSchema Schema => Owner.Schema;

    /// <summary>Закрепления для подписи: «заделка», «шарнир» или перечень (Tx Tz Ry); пусто — свободен.</summary>
    public string Supports => SupportsText(Node.DofMask);

    internal FemNodeTreeItem(FemNode node, FemSchemaTreeVM owner)
    {
        Node  = node;
        Owner = owner;
    }

    static readonly string[] DofNames = ["X", "Y", "Z", "UX", "UY", "UZ"];

    public static string SupportsText(int mask) => mask switch
    {
        0  => "",
        63 => Loc.S("FemNodeSupportFixed"),
        7  => Loc.S("FemNodeSupportPinned"),
        _  => string.Join(" ", DofNames.Where((_, i) => (mask & (1 << i)) != 0)),
    };

    /// <summary>КонЭ, которым принадлежит узел (по тегу узла в <see cref="FemMember.NodeIdsJson"/>).</summary>
    public IReadOnlyList<FemMemberTreeItem> AdjacentMembers()
    {
        if (!int.TryParse(Node.NodeTag, out int tag)) return [];
        return Owner.ElementsSubNode.Bars.Members.Concat(Owner.ElementsSubNode.Shells.Members)
            .Where(i => NodeTags(i.Member).Contains(tag))
            .ToList();
    }

    static int[] NodeTags(FemMember member)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<int[]>(member.NodeIdsJson) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }
}

/// <summary>Список КонЭ узла дерева; перечитывается целиком одним уведомлением Reset.</summary>
public class FemMemberTreeItems : FemTreeItems<FemMemberTreeItem>;

/// <summary>Элементы узла дерева; перечитываются целиком одним уведомлением Reset.</summary>
public class FemTreeItems<T> : ObservableCollection<T>
{
    internal void Reset(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>Подузел групп схемы одного вида (<see cref="FemMemberGroup.Kind"/>) — фильтр над
/// <see cref="FemSchema.MemberGroups"/>. Вид группы после создания не меняется, поэтому достаточно
/// следить за составом коллекции.</summary>
public abstract class FemGroupsSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public FemSchema                            Schema { get; }
    public string                               Kind   { get; }
    public ObservableCollection<FemMemberGroup> Groups { get; } = [];
    public int Count => Groups.Count;

    bool _canHaveGroups = true;
    /// <summary>Схема может иметь группы этого вида; пустой узел без этой возможности скрыт.</summary>
    internal bool CanHaveGroups
    {
        get => _canHaveGroups;
        set { if (_canHaveGroups == value) return; _canHaveGroups = value; Notify(nameof(IsVisible)); }
    }

    public override bool IsVisible => Groups.Count > 0 || _canHaveGroups;

    protected FemGroupsSubNode(FemSchema schema, string kind)
    {
        Schema = schema;
        Kind   = kind;
        Rebuild();
        schema.MemberGroups.CollectionChanged += (_, e) =>
        {
            if (e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Move)
                Rebuild();
            else
            {
                if (e.OldItems != null)
                    foreach (FemMemberGroup g in e.OldItems) Groups.Remove(g);
                if (e.NewItems != null)
                    foreach (FemMemberGroup g in e.NewItems)
                        if (g.Kind == Kind) Groups.Add(g);
            }
            Notify(nameof(Count));
            Notify(nameof(IsVisible));
        };
    }

    void Rebuild()
    {
        Groups.Clear();
        foreach (var g in Schema.MemberGroups)
            if (g.Kind == Kind) Groups.Add(g);
    }

    void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>Подузел «Группы КЭ» — состав групп задан номерами КЭ сетки (группы ЛИРЫ, SCAD).</summary>
public class FemMeshGroupsSubNode(FemSchema schema) : FemGroupsSubNode(schema, FemMemberGroup.KindMesh);

/// <summary>Подузел «Группы КонЭ» — состав групп задан конструктивными элементами.</summary>
public class FemMemberGroupsSubNode(FemSchema schema) : FemGroupsSubNode(schema, FemMemberGroup.KindMembers);

/// <summary>Подузел «Расчёты схемы» — постановки расчёта схемы (OpenSees и CSfea).</summary>
public class FemAnalysesSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public FemSchema Schema { get; }
    public ObservableCollection<FemAnalysis> Analyses { get; }
    int _count;
    public int Count { get => _count; private set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }

    public FemAnalysesSubNode(FemSchema schema)
    {
        Schema = schema;
        Analyses = schema.Analyses;
        Count = Analyses.Count;
        Analyses.CollectionChanged += (_, __) => Count = Analyses.Count;
    }
}

/// <summary>Подузел «Усилия схемы» — наборы усилий, источник которых данная схема.</summary>
public class FemForcesSubNode : FemSubNode, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<CScore.ForceSet> ForceSets { get; } = [];

    int _count;
    public int Count { get => _count; private set { _count = value; PropertyChanged?.Invoke(this, new(nameof(Count))); } }

    public CScore.Fem.FemSchema Schema { get; }

    public FemForcesSubNode(CScore.Fem.FemSchema schema, ObservableCollection<CScore.ForceSet> allForceSets)
    {
        Schema = schema;
        int schemaId = schema.Id;

        foreach (var fs in allForceSets.Where(f => f.SourceSchemaId == schemaId))
            ForceSets.Add(fs);
        Count = ForceSets.Count;

        allForceSets.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                ForceSets.Clear();
                Count = 0;
                return;
            }
            if (e.NewItems != null)
                foreach (CScore.ForceSet fs in e.NewItems)
                    if (fs.SourceSchemaId == schemaId) { ForceSets.Add(fs); Count = ForceSets.Count; }
            if (e.OldItems != null)
                foreach (CScore.ForceSet fs in e.OldItems)
                    if (ForceSets.Remove(fs)) Count = ForceSets.Count;
        };
    }
}
