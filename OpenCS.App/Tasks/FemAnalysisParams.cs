using System.Text.Json;
using System.Text.Json.Serialization;
using CScore;

namespace OpenCS.Tasks;

/// <summary>Параметры запуска FEM-расчёта (линейного и нелинейного), хранимые в FemAnalysis.ParamsJson.
/// Поля CalcType/ConsiderConcreteTension/MaterialSource/MainMaterialModel/SteelModel/
/// SteelHardeningRatioOverride используются только при Kind="nonlinear" и специфичны для
/// конкретной постановки. Solver-механика (исполняемый файл, таймаут, сходимость, geomTransf,
/// точки интегрирования) — глобальная, см. <see cref="OpenCS.Utilites.CalcSettings"/> (вкладка
/// «OpenSees» в диалоге настроек), а не хранится в каждой постановке.</summary>
/// <summary>Одна стадия нагружения нелинейной постановки: имя + выражение выбора загружения
/// (сериализованный FemLoadExpression), резолвится независимо от остальных стадий.</summary>
/// <summary>DTO настроек управления траекторией одной стадии, на NodeId схемы. Один и тот
/// же тип используется и для прямого режима (FemAnalysisStage.PathControl), и для
/// continuation (FemAnalysisStage.ContinueWith) — единый контракт вместо плоского набора
/// ContinueWith*-полей.</summary>
public sealed class FemAnalysisPathControl
{
    public string Mode { get; set; } = "LoadControl"; // LoadControl|DisplacementControl|ArcLength
    public int? ControlNodeId { get; set; }
    public int? ControlDof { get; set; }
    public double? InitialIncrement { get; set; }
    public double? MinIncrement { get; set; }
    public double? MaxIncrement { get; set; }
    public double? TargetDisplacement { get; set; }
    public int? MaxSteps { get; set; }
    public double? ArcLengthS { get; set; }
    public double? ArcLengthAlpha { get; set; }
    public double? ArcLengthMinS { get; set; }
    public int? MonitorNodeId { get; set; }
    public int? MonitorDof { get; set; }
}

public sealed class FemAnalysisStage
{
    public string Tag { get; set; } = "";
    public string LoadExpressionJson { get; set; } = "{}";
    /// <summary>Шаг коэффициента нагрузки λ этой стадии. null — легаси-стадия, сохранённая до
    /// появления per-stage настройки; см. FemAnalysisParams.Parse (мигрирует из старого
    /// глобального поля LoadFactorStep).</summary>
    public double? LoadFactorStep { get; set; }
    /// <summary>Максимальный коэффициент нагрузки λ этой стадии. null — см. LoadFactorStep.</summary>
    public double? MaxLoadFactor { get; set; }
    /// <summary>Способ управления траекторией; null → LoadControl без continuation (legacy JSON).</summary>
    public FemAnalysisPathControl? PathControl { get; set; }
    /// <summary>Настройки продолжения; осмысленны только при PathControl?.Mode == "LoadControl"/null.</summary>
    public FemAnalysisPathControl? ContinueWith { get; set; }
}

/// <summary>
/// Параметры расчёта устойчивости для расчётных длин стали (спека 2026-10-18, срез 5): стадии постановки — сочетания,
/// <see cref="Modes"/> — число искомых форм каждой задачи. <see cref="Method"/> — назначение μ: «mode» — по формам,
/// «asce» — номограммы ASCE, «sp16» — табл. 31 СП 16 (для невертикальных стержней — ASCE); <see cref="Sway"/> — смещение
/// концов: «mode» — по общей форме, «stiffness» — по жёсткости окружения (порог <see cref="SwayStiffness"/>·12EI/l³),
/// «manual» — <see cref="SwayX"/>, <see cref="SwayY"/> по осям СП 16; G опорных узлов — по AISC. <see cref="Forces"/> —
/// продольные силы задачи: «envelope» — одна задача по огибающей сжатия стержней по всем сочетаниям, «governing» — задача
/// по определяющему сочетанию каждого элемента (с наибольшим его сжатием, п. 10.3.2 СП 16).
/// </summary>
public sealed class FemBucklingParams
{
    public const string ForcesEnvelope = "envelope", ForcesGoverning = "governing";

    public int Modes { get; set; } = 20;
    public string Forces { get; set; } = ForcesEnvelope;

    /// <summary>Огибающая сжатия (по умолчанию; неизвестное значение — тоже огибающая, в запас).</summary>
    [JsonIgnore]
    public bool Envelope => Forces != ForcesGoverning;
    public string Method { get; set; } = "mode";
    public string Sway { get; set; } = "mode";
    public bool SwayX { get; set; } = true;
    public bool SwayY { get; set; }
    public double SwayStiffness { get; set; } = 5;
    public double GFixed { get; set; } = 1;
    public double GPinned { get; set; } = 10;

    /// <summary>Параметры номограммного расчёта; null — μ по формам.</summary>
    public CSfea.CScoreBridge.Structural.RcNomogramOptions? Nomogram() => Method switch
    {
        "asce" or "sp16" => new(Method == "sp16" ? CSfea.CScoreBridge.Structural.RcLengthMethod.Sp16 : CSfea.CScoreBridge.Structural.RcLengthMethod.Asce,
            Sway switch
            {
                "stiffness" => CSfea.CScoreBridge.Structural.RcSwayRule.Stiffness,
                "manual" => CSfea.CScoreBridge.Structural.RcSwayRule.Manual,
                _ => CSfea.CScoreBridge.Structural.RcSwayRule.ByMode,
            }, GFixed, GPinned, SwayStiffness),
        _ => null,
    };
}

public sealed class FemAnalysisParams
{
    /// <summary>Тип расчёта для выбора диаграмм материалов fiber-сечений (нелинейный расчёт).</summary>
    public CalcType? CalcType { get; set; }
    /// <summary>Шаг коэффициента пропорциональной нагрузки λ.</summary>
    public double LoadFactorStep { get; set; } = 0.1;
    /// <summary>Максимальный коэффициент пропорциональной нагрузки λ.</summary>
    public double MaxLoadFactor { get; set; } = 10.0;
    /// <summary>Старое число шагов; читается только из legacy JSON и не записывается в новый JSON.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LoadSteps { get; set; }
    /// <summary>Учитывать ли работу бетона на растяжение в fiber-сечениях (на арматуру/сталь не
    /// влияет). При отключении огибающая растяжения бетона заменяется строго горизонтальным
    /// нулевым напряжением — сечение считается уже полностью растрескавшимся с самого начала.
    /// Приоритет отдан корректному распределению напряжений над устойчивостью солвера — см.
    /// <see cref="ElementFormulation"/> про dispBeamColumn как более устойчивый выбор именно для
    /// этого случая.</summary>
    public bool ConsiderConcreteTension { get; set; } = true;
    /// <summary>Учитывать ли физическую (материальную) нелинейность fiber-сечений. При отключении
    /// все материалы работают линейно-упруго (модуль E из характеристик материала, без
    /// трещинообразования/текучести) независимо от MaterialSource/MainMaterialModel/SteelModel —
    /// геометрическая нелинейность (geomTransf) при этом продолжает действовать как задано.
    /// Полезно, чтобы изолировать эффекты геометрической нелинейности (P-Δ/большие перемещения) от
    /// материальных при отладке/верификации расчёта.</summary>
    public bool ConsiderPhysicalNonlinearity { get; set; } = true;
    /// <summary>Источник диаграммы материала: "Translated" (перевод диаграммы CScore, по
    /// умолчанию) | "Native" (собственные параметрические материалы OpenSees).</summary>
    public string MaterialSource { get; set; } = "Translated";
    /// <summary>Нативная модель основной области при MaterialSource="Native":
    /// "Concrete0102" (Kent-Scott-Park), "Concrete04" (Popovics), "Steel01" или "Steel02".</summary>
    public string MainMaterialModel { get; set; } = "Concrete04";
    /// <summary>Модель стали/арматуры при MaterialSource="Native": "Steel01" | "Steel02".</summary>
    public string SteelModel { get; set; } = "Steel02";
    /// <summary>Переопределение отношения модуля упрочнения стали/арматуры к E0 при
    /// MaterialSource="Native". null — вычисляется автоматически из характеристик материала.</summary>
    public double? SteelHardeningRatioOverride { get; set; }
    /// <summary>Абсолютный модуль упрочнения арматуры после текучести в МПа для нелинейного
    /// OpenSees-расчёта. Ноль задаёт горизонтальный хвост диаграммы; null означает, что поле
    /// отсутствовало в legacy JSON и постановка ещё не пересохранялась с этой настройкой.</summary>
    public double? SteelHardeningModulusMpa { get; set; } = 0;
    /// <summary>Формулировка стержневого элемента: "forceBeamColumn" (по умолчанию, force-based) |
    /// "dispBeamColumn" (displacement-based, устойчивее к вырожденной матрице гибкости, когда все
    /// фибры сечения одновременно попадают на строго горизонтальный (нулевой) хвост диаграммы —
    /// характерно для кинематических нагрузок с полностью отключённым/оборванным растяжением
    /// бетона). Эмпирически подтверждено: на реальном кинематическом сценарии dispBeamColumn
    /// сошёлся дальше forceBeamColumn и без единой ошибки обращения матрицы.</summary>
    public string ElementFormulation { get; set; } = "forceBeamColumn";
    /// <summary>Стадии нагружения нелинейной постановки в порядке приложения. Используется только
    /// при Kind="nonlinear". Пусто для легаси-постановок, сохранённых до появления многостадийного
    /// нагружения — см. ResolveStages.</summary>
    public List<FemAnalysisStage> Stages { get; set; } = [];
    /// <summary>Параметры секущего расчёта CSfea (Kind = "csfea_secant"); null — по умолчанию.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FemCsfeaParams? Csfea { get; set; }
    /// <summary>
    /// Пакетный секущий расчёт CSfea: каждый элемент — отдельный расчёт одной стадией с нуля; null — обычный
    /// стадийный расчёт по <see cref="Stages"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FemCsfeaBatch? Batch { get; set; }
    /// <summary>Параметры постановки «Расчётные длины — CSfea» (Kind = "csfea_buckling"); null — по умолчанию.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FemBucklingParams? Buckling { get; set; }
    /// <summary>Параметры постановки «Предельное равновесие плит» (Kind = "csfea_limit_plate"); null — по умолчанию.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Services.Limit.FemPlateLimitParams? Limit { get; set; }
    /// <summary>Параметры предельного равновесия балок и рам.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Services.Limit.FemFrameLimitParams? FrameLimit { get; set; }

    /// <summary>Возвращает стадии постановки; если Stages пуст (легаси-постановка), синтезирует
    /// одну стадию из единственного LoadExpressionJson постановки (историческое поведение до
    /// появления многостадийного нагружения).</summary>
    public IReadOnlyList<FemAnalysisStage> ResolveStages(CScore.Fem.FemAnalysis analysis) =>
        Stages.Count > 0 ? Stages : [new FemAnalysisStage
        {
            Tag = analysis.Tag, LoadExpressionJson = analysis.LoadExpressionJson,
            LoadFactorStep = LoadFactorStep, MaxLoadFactor = MaxLoadFactor
        }];

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>
    /// Переводит Id загружений в стадиях и пакете CSfea (варианты и несовершенства) — перезапись схемы даёт загружениям
    /// новые Id. Роли и режимы слагаемых сохраняются. Возвращает, изменилось ли что-нибудь.
    /// </summary>
    public bool RemapLoadCases(Func<int, int> map)
    {
        bool changed = false;
        string Remap(string json)
        {
            var next = CScore.Fem.FemLoadExpression.Parse(json).RemapLoadCases(map).ToJson();
            if (next != CScore.Fem.FemLoadExpression.Parse(json).ToJson()) changed = true;
            return next;
        }
        foreach (var stage in Stages) stage.LoadExpressionJson = Remap(stage.LoadExpressionJson);
        if (FrameLimit?.PermanentLoadJson is { Length: > 0 } permanent)
            FrameLimit.PermanentLoadJson = Remap(permanent);
        if (Batch is { } batch)
        {
            foreach (var item in batch.Items) item.LoadExpressionJson = Remap(item.LoadExpressionJson);
            foreach (var imp in batch.Imperfections)
            {
                int id = map(imp.LoadCaseId);
                if (id != imp.LoadCaseId) { imp.LoadCaseId = id; changed = true; }
            }
        }
        return changed;
    }

    /// <summary>
    /// Постановка «по загружениям» (каждая стадия — одно загружение) уже считает все прежние загружения схемы
    /// <paramref name="previous"/> — значит, задумана «по всем»: новые загружения <paramref name="added"/> дописываются
    /// стадиями λ = 1. Выбор, из которого пользователь что-то исключил, не трогается. Возвращает, дописано ли что-нибудь.
    /// </summary>
    public bool AppendNewLoadCases(IReadOnlyCollection<int> previous, IReadOnlyList<(int Id, string Tag)> added)
    {
        if (previous.Count == 0 || added.Count == 0 || Stages.Count == 0 || Batch != null) return false;
        var single = new HashSet<int>();
        foreach (var s in Stages)
            if (CScore.Fem.FemLoadExpression.Parse(s.LoadExpressionJson) is { Mode: CScore.Fem.FemLoadExpressionMode.Single, LoadCaseIds: [var id] })
                single.Add(id);
        if (!previous.All(single.Contains)) return false;
        bool changed = false;
        foreach (var (id, tag) in added)
        {
            if (!single.Add(id)) continue;
            Stages.Add(new FemAnalysisStage
            {
                Tag = tag,
                LoadExpressionJson = new CScore.Fem.FemLoadExpression { Mode = CScore.Fem.FemLoadExpressionMode.Single, LoadCaseIds = [id] }.ToJson(),
                LoadFactorStep = 1.0, MaxLoadFactor = 1.0,
            });
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Переносит Id узлов КонЭ пути OpenSees (управление и мониторинг стадий и их продолжений) после записи схемы, которая
    /// выдаёт узлам новые Id. Узел без пары (удалён) остаётся со старым Id — проверка постановки назовёт его.
    /// </summary>
    public bool RemapNodes(IReadOnlyDictionary<int, int> newIdByOld)
    {
        bool changed = false;
        int? Map(int? id)
        {
            if (id is not { } old || !newIdByOld.TryGetValue(old, out int next) || next == old) return id;
            changed = true;
            return next;
        }
        foreach (var stage in Stages)
            foreach (var pc in new[] { stage.PathControl, stage.ContinueWith })
                if (pc != null)
                {
                    pc.ControlNodeId = Map(pc.ControlNodeId);
                    pc.MonitorNodeId = Map(pc.MonitorNodeId);
                }
        return changed;
    }

    /// <summary>Id загружений, на которые постановка ссылается явно: формула, стадии, пакет (варианты и несовершенства).</summary>
    public static HashSet<int> ReferencedLoadCases(CScore.Fem.FemAnalysis analysis)
    {
        var ids = new HashSet<int>();
        void Add(string? json)
        {
            var e = CScore.Fem.FemLoadExpression.Parse(json);
            ids.UnionWith(e.LoadCaseIds);
            ids.UnionWith(e.Terms.Select(t => t.LoadCaseId));
        }
        Add(analysis.LoadExpressionJson);
        var p = Parse(analysis.ParamsJson);
        foreach (var stage in p.Stages) Add(stage.LoadExpressionJson);
        if (p.Batch is { } batch)
        {
            foreach (var item in batch.Items) Add(item.LoadExpressionJson);
            ids.UnionWith(batch.Imperfections.Select(i => i.LoadCaseId));
        }
        return ids;
    }

    /// <summary>
    /// Пакет в обеих постановках и отличается только списком вариантов — результат не сбрасывается: посчитанные
    /// варианты остаются, новые досчитываются, убранные удаляются при следующем запуске.
    /// </summary>
    public static bool BatchItemsOnlyChanged(string? oldJson, string? newJson)
    {
        var a = Parse(oldJson);
        var b = Parse(newJson);
        if (a.Batch is not { } batchA || b.Batch is not { } batchB || !batchA.SameSettings(batchB)) return false;
        // Сравниваются копии из разбора — их можно не восстанавливать.
        foreach (var batch in new[] { batchA, batchB })
        {
            batch.Items = [];
            batch.Imperfections = [];
            batch.LongTermPairs = [];
            batch.LongTermDeflection = true;
        }
        return a.ToJson() == b.ToJson();
    }

    public static FemAnalysisParams Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        var result = JsonSerializer.Deserialize<FemAnalysisParams>(json) ?? new();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty(nameof(SteelHardeningModulusMpa), out _))
            result.SteelHardeningModulusMpa = null;
        if (!doc.RootElement.TryGetProperty("MainMaterialModel", out _) &&
            doc.RootElement.TryGetProperty("ConcreteModel", out var legacyConcreteModel) &&
            legacyConcreteModel.ValueKind == JsonValueKind.String)
        {
            result.MainMaterialModel = legacyConcreteModel.GetString() ?? result.MainMaterialModel;
        }
        if (!doc.RootElement.TryGetProperty("LoadFactorStep", out _) && result.LoadSteps is > 0)
            result.LoadFactorStep = 1.0 / result.LoadSteps.Value;
        result.LoadSteps = null;
        foreach (var stage in result.Stages)
        {
            stage.LoadFactorStep ??= result.LoadFactorStep;
            stage.MaxLoadFactor ??= result.MaxLoadFactor;
        }
        return result;
    }
}

/// <summary>Охват теории второго порядка секущего расчёта CSfea (<see cref="FemCsfeaParams.SecondOrderScope"/>).</summary>
public static class FemCsfeaSecondOrderScope
{
    /// <summary>Полный: K_σ всех КЭ (P-Δ и P-δ).</summary>
    public const string Full = "Full";
    /// <summary>
    /// Только P-δ (спека второго порядка фрагмента, срез 1а): K_σ вертикальных КЭ по перемещениям без жёсткого сдвига
    /// участков между уровнями (перекрытия, торцы), горизонтальные КЭ без K_σ.
    /// </summary>
    public const string LocalOnly = "LocalOnly";
}

/// <summary>Какие шаги секущего расчёта CSfea записывают полные поля (сводка шагов пишется всегда).</summary>
public static class FemCsfeaRecording
{
    /// <summary>Только конечный результат.</summary>
    public const string Final = "Final";
    /// <summary>Выбранные шаги (<see cref="FemCsfeaParams.RecordSteps"/>) и, по флажку, концы стадий.</summary>
    public const string Selected = "Selected";
    /// <summary>Все шаги подряд.</summary>
    public const string All = "All";
}

/// <summary>
/// Параметры секущего расчёта CSfea в <see cref="FemAnalysisParams.Csfea"/>: физика сечений, итерации Пикара, запись
/// результатов, контрольный узел. Значения по умолчанию — умолчания ядра (<c>RcSecantOptions</c>,
/// <c>SecantPicardOptions</c>). Вид расчёта — общий <see cref="FemAnalysisParams.CalcType"/>, стадии —
/// <see cref="FemAnalysisParams.Stages"/> (path control не используется).
/// </summary>
public sealed class FemCsfeaParams
{
    /// <summary>Источник армирования пластин (<see cref="CScore.Fem.FemCheckRebarSource"/>), как в проверке по КЭ.</summary>
    public string PlateRebarSource { get; set; } = CScore.Fem.FemCheckRebarSource.Section;
    /// <summary>Работа бетона на растяжение до трещины: null — как в сечении (пластины), стержни — да.</summary>
    public bool? TensionConcrete { get; set; }
    /// <summary>ψs арматуры у трещин (п. 8.2.32 СП 63).</summary>
    public bool Psi { get; set; } = true;
    /// <summary>Правило выключения растянутого бетона пластин трещиной.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CSfea.CScoreBridge.Structural.PlateCrackRule PlateCrackRule { get; set; } = CSfea.CScoreBridge.Structural.PlateCrackRule.Layer;
    /// <summary>Сдвиговые деформации стержней по хомутам (КЭ Тимошенко).</summary>
    public bool BeamShear { get; set; } = true;
    /// <summary>
    /// Понижающие коэффициенты жёсткости импорта из ЛИРЫ (PLKE, WLKE, EIy/EIz бруса) к начальной упругой жёсткости
    /// бетона. Действуют только в линейном расчёте и в секущем без физической нелинейности (только геомнелин).
    /// </summary>
    public bool ImportedStiffnessFactors { get; set; } = true;
    /// <summary>
    /// Линейный расчёт (инженерная нелинейность, спека 2026-10-17): жёсткости КЭ из записанного конечного состояния
    /// секущего расчёта схемы; null — начальные упругие.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FemCsfeaStiffnessSource? StiffnessSource { get; set; }
    /// <summary>ν бетона до трещины; null — как в сечении.</summary>
    public double? PoissonUncracked { get; set; }
    /// <summary>
    /// Физическая нелинейность сечений; false — сечения упругие (бетон брутто, как в линейном расчёте), расчёт шагами
    /// только с геометрической нелинейностью (<see cref="GeomNonlinear"/>).
    /// </summary>
    public bool PhysicalNonlinearity { get; set; } = true;
    /// <summary>
    /// Геометрическая нелинейность: теория второго порядка (расчёт по деформированной схеме) или, при
    /// <see cref="GeomLargeDisplacements"/>, коротационная формулировка.
    /// </summary>
    public bool GeomNonlinear { get; set; }
    /// <summary>
    /// При <see cref="GeomNonlinear"/>: P-Δ стен и пластин и в своей плоскости (стена или пилон, сжатые и изогнутые в
    /// своей плоскости); false — только из плоскости.
    /// </summary>
    public bool ShellInPlanePDelta { get; set; } = true;
    /// <summary>
    /// При <see cref="GeomNonlinear"/>: большие перемещения — оболочки и стержни CR, равновесие Ньютоном на каждой
    /// итерации (дольше); false — теория второго порядка: матрица начальных напряжений в секущей матрице системы.
    /// </summary>
    public bool GeomLargeDisplacements { get; set; }
    /// <summary>
    /// Охват теории второго порядка (<see cref="FemCsfeaSecondOrderScope"/>): полный или «только P-δ» — K_σ вертикальных
    /// КЭ без сдвига участков между перекрытиями, горизонтальные без K_σ (фрагмент на масках линейного родителя).
    /// </summary>
    public string SecondOrderScope { get; set; } = FemCsfeaSecondOrderScope.Full;
    /// <summary>
    /// Фрагмент: считать результат вторым порядком (η в проверке по КЭ не применяется) и при масках из источника первого
    /// порядка — по выбору пользователя (спека второго порядка фрагмента, срез 3, решение 08.11); false — консервативно.
    /// </summary>
    public bool FragmentSecondOrderOnFirstOrderMasks { get; set; }
    /// <summary>
    /// Линейный расчёт на жёсткостях секущего источника (<see cref="StiffnessSource"/>) с геометрической нелинейностью:
    /// все загружения решаются на K_s + K_σ по перемещениям определяющего состояния источника (P-Δ определяющего
    /// нагружения); у источника без геометрической нелинейности не действует.
    /// </summary>
    public bool SourcePDelta { get; set; }

    /// <summary>Наибольшее число итераций Пикара на шаге.</summary>
    public int MaxIterations { get; set; } = 50;
    /// <summary>Допуск ‖Δu‖/‖u‖.</summary>
    public double TolDisplacement { get; set; } = 1e-4;
    /// <summary>Допуск изменения секущих жёсткостей (мера по работе).</summary>
    public double TolStiffness { get; set; } = 1e-3;
    /// <summary>Дроблений шага пополам при несходимости.</summary>
    public int MaxBisections { get; set; } = 4;
    /// <summary>Начальный коэффициент релаксации жёсткостей.</summary>
    public double Omega0 { get; set; } = 0.7;

    /// <summary>Запись полей шагов: <see cref="FemCsfeaRecording"/>.</summary>
    public string ResultRecording { get; set; } = FemCsfeaRecording.Final;
    /// <summary>Сквозные номера шагов для <see cref="FemCsfeaRecording.Selected"/>: «5, 10, 15».</summary>
    public string RecordSteps { get; set; } = "";
    /// <summary>При <see cref="FemCsfeaRecording.Selected"/> — записывать и концы стадий.</summary>
    public bool RecordStageEnds { get; set; } = true;
    /// <summary>
    /// Писать в поля деформации сечений (ε₀, κy, κz стержней; εx … κxy пластин) — для окна «НДС сечения»; жёсткости
    /// пишутся всегда.
    /// </summary>
    public bool RecordSectionStrains { get; set; }

    /// <summary>Контрольный узел графика «λ — перемещение»: тег узла сетки; пусто — не задан.</summary>
    public string ControlNodeTag { get; set; } = "";
    /// <summary>DOF контрольного узла: 0–2 — ux, uy, uz; 3–5 — повороты.</summary>
    public int ControlDof { get; set; } = 2;

    /// <summary>
    /// Номера шагов из <see cref="RecordSteps"/> (разделители — запятая, точка с запятой, пробел), по возрастанию без
    /// повторов; null и текст ошибки — если есть не целое положительное число.
    /// </summary>
    public static IReadOnlyList<int>? ParseRecordSteps(string? text, out string? error)
    {
        error = null;
        var result = new SortedSet<int>();
        foreach (var part in (text ?? "").Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                    out int n) || n < 1)
            {
                error = $"Номер шага «{part}» — не целое положительное число.";
                return null;
            }
            result.Add(n);
        }
        return result.ToList();
    }
}

/// <summary>
/// Источник жёсткостей КЭ линейного расчёта CSfea (<see cref="FemCsfeaParams.StiffnessSource"/>): секущая постановка
/// схемы и её запись конечного состояния — постановки, варианта пакета или длительной части варианта. Отпечаток
/// (<see cref="ResultCreated"/>, <see cref="RecordCrc"/>) — запись, выбранная пользователем: пересчитанный источник
/// отличается и временем, и записью.
/// </summary>
public sealed class FemCsfeaStiffnessSource
{
    /// <summary>Секущая постановка схемы.</summary>
    public int AnalysisId { get; set; }
    /// <summary>Индекс варианта пакета (<c>FemCsfeaBatchSummary.Index</c>); null — конечное состояние постановки.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BatchIndex { get; set; }
    /// <summary>Длительная часть варианта <see cref="BatchIndex"/> (<c>FemCsfeaBatchLongKind</c>); null — сам вариант.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LongKind { get; set; }
    /// <summary>Время расчёта результата источника (<c>CalcResult.Created</c>).</summary>
    public string ResultCreated { get; set; } = "";
    /// <summary>CRC-32 сжатой записи полей конечного состояния.</summary>
    public uint RecordCrc { get; set; }

    /// <summary>Та же запись источника (постановка, вариант, длительная часть) без учёта отпечатка.</summary>
    public bool SameRecord(FemCsfeaStiffnessSource? other) => other != null && AnalysisId == other.AnalysisId
        && BatchIndex == other.BatchIndex && LongKind == other.LongKind;
}

/// <summary>Что хранит пакетный расчёт CSfea (<see cref="FemCsfeaBatch.Recording"/>).</summary>
public static class FemCsfeaBatchRecording
{
    /// <summary>Поля конечного состояния каждого варианта.</summary>
    public const string Fields = "Fields";
    /// <summary>Только огибающие групп и сводка — копятся во время расчёта, полей вариантов нет.</summary>
    public const string Envelopes = "Envelopes";
}

/// <summary>Вид элемента пакета.</summary>
public static class FemCsfeaBatchItemKind
{
    public const string Combination = "combination";
    public const string LoadCase = "load_case";
}

/// <summary>Элемент пакета: комбинация или загружение схемы.</summary>
public sealed class FemCsfeaBatchItem
{
    public string Tag { get; set; } = "";
    public string LoadExpressionJson { get; set; } = "{}";
    /// <summary><see cref="FemCsfeaBatchItemKind"/>.</summary>
    public string Kind { get; set; } = FemCsfeaBatchItemKind.Combination;
    /// <summary>Тип для групп огибающих и бейджа: C/CL/N/NL/A у комбинации, G/L/Q/A у загружения.</summary>
    public string Type { get; set; } = "";
}

/// <summary>Загружение-несовершенство пакета (<see cref="FemCsfeaBatch.Imperfections"/>); «±» — варианты с +1 и −1.</summary>
public sealed class FemCsfeaBatchImperfection
{
    public int LoadCaseId { get; set; }
    public bool BothSigns { get; set; }
}

/// <summary>
/// Пакетный секущий расчёт CSfea (спека 2026-10-17): по каждому элементу — расчёт одной стадией «0 → предел λ» с общим
/// шагом; подготовка модели — одна на пакет.
/// </summary>
public sealed class FemCsfeaBatch
{
    public List<FemCsfeaBatchItem> Items { get; set; } = [];
    public double LoadFactorStep { get; set; } = 0.1;
    public double MaxLoadFactor { get; set; } = 1.0;
    /// <summary>Остановить пакет на первом варианте, не дошедшем до предела λ.</summary>
    public bool StopAtLimit { get; set; }
    /// <summary><see cref="FemCsfeaBatchRecording"/>.</summary>
    public string Recording { get; set; } = FemCsfeaBatchRecording.Fields;
    /// <summary>
    /// Типы комбинаций с длительными частями (спека 2026-10-17 «длительные пары», п. 2.3): "N" → NL, "C" → CL; пусто —
    /// без длительных частей. Пары не хранятся в <see cref="Items"/> — выводятся при расчёте по текущим загружениям.
    /// </summary>
    public List<string> LongTermPairs { get; set; } = [];
    /// <summary>У вариантов N с длительной частью — ещё прогон на диаграммах NL для полного прогиба (п. 8.2.24 СП 63).</summary>
    public bool LongTermDeflection { get; set; } = true;

    /// <summary>Длительные части комбинаций типа <paramref name="type"/> (N или C) считаются.</summary>
    public bool HasLongTermPairs(string type) => LongTermPairs.Contains(type);

    /// <summary>Прогон длительной части на диаграммах NL считается.</summary>
    [JsonIgnore]
    public bool HasLongTermDeflection => LongTermDeflection && HasLongTermPairs(CScore.Fem.Combinations.FemCombinationTypes.N);

    /// <summary>
    /// Загружения-несовершенства пакета (спека несовершенств 5.3): каждый элемент считается с каждым из них (с флажком
    /// «±» — дважды, с коэффициентами +1 и −1); пусто — варианты = элементы.
    /// </summary>
    public List<FemCsfeaBatchImperfection> Imperfections { get; set; } = [];

    /// <summary>
    /// Варианты пакета: элементы × несовершенства × знаки (<see cref="Imperfections"/>), тег «{элемент} · {несовершенство}±»,
    /// выражение — слагаемые элемента и несовершенство с коэффициентом ±1 (как постоянное — в длительной части целиком).
    /// Элемент, в выражении которого уже есть несовершенство, не перемножается. Без <paramref name="loadCases"/> или без
    /// несовершенств — сами элементы. Варианты различаются выражением — по нему досчёт находит посчитанные.
    /// </summary>
    public List<FemCsfeaBatchItem> Variants(IReadOnlyList<CScore.Fem.FemLoadCase>? loadCases)
    {
        if (Imperfections.Count == 0 || loadCases == null) return Items.ToList();
        var byId = loadCases.ToDictionary(c => c.Id);
        var imperfections = Imperfections
            .Where(i => byId.TryGetValue(i.LoadCaseId, out var lc) && CScore.Fem.FemSp20Types.IsImperfection(lc))
            .GroupBy(i => i.LoadCaseId).Select(g => g.First()).ToList();
        if (imperfections.Count == 0) return Items.ToList();
        var result = new List<FemCsfeaBatchItem>(Items.Count * imperfections.Count * 2);
        foreach (var item in Items)
        {
            var expression = CScore.Fem.FemLoadExpression.Parse(item.LoadExpressionJson);
            var terms = CScore.Fem.Combinations.FemLongTermPair.TotalTerms(expression, loadCases).ToList();
            if (terms.Any(t => t.Coefficient != 0 && byId.TryGetValue(t.LoadCaseId, out var lc) && CScore.Fem.FemSp20Types.IsImperfection(lc)))
            {
                result.Add(item);
                continue;
            }
            foreach (var imp in imperfections)
                foreach (double sign in imp.BothSigns ? new[] { 1.0, -1.0 } : [1.0])
                {
                    string suffix = imp.BothSigns ? sign > 0 ? "+" : "−" : "";
                    result.Add(new FemCsfeaBatchItem
                    {
                        Tag = $"{item.Tag} · {byId[imp.LoadCaseId].Tag}{suffix}", Kind = item.Kind, Type = item.Type,
                        LoadExpressionJson = new CScore.Fem.FemLoadExpression
                        {
                            Mode = expression.Mode == CScore.Fem.FemLoadExpressionMode.Sp20
                                ? CScore.Fem.FemLoadExpressionMode.Sp20 : CScore.Fem.FemLoadExpressionMode.Sum,
                            Terms = [.. terms, new CScore.Fem.FemLoadTerm { LoadCaseId = imp.LoadCaseId, Coefficient = sign }],
                            CombinationType = expression.CombinationType,
                        }.ToJson(),
                    });
                }
        }
        return result;
    }

    /// <summary>Стадии для адаптера: по стадии на вариант (<see cref="Variants"/>) с общими шагом и пределом λ.</summary>
    public IReadOnlyList<FemAnalysisStage> ToStages(IReadOnlyList<CScore.Fem.FemLoadCase>? loadCases = null) =>
        Variants(loadCases).Select(i => new FemAnalysisStage
    {
        Tag = i.Tag, LoadExpressionJson = i.LoadExpressionJson, LoadFactorStep = LoadFactorStep, MaxLoadFactor = MaxLoadFactor,
    }).ToList();

    /// <summary>
    /// Те же параметры, кроме списка элементов и длительных частей (правка только их не сбрасывает результат:
    /// недостающее досчитывается, лишнее удаляется).
    /// </summary>
    public bool SameSettings(FemCsfeaBatch? other) => other != null && LoadFactorStep == other.LoadFactorStep
        && MaxLoadFactor == other.MaxLoadFactor && StopAtLimit == other.StopAtLimit && Recording == other.Recording;
}

/// <summary>Имена строк постановки для показа результата.</summary>
public static class FemAnalysisCaseNames
{
    /// <summary>
    /// Имена загружений линейной постановки по строкам: тег определения нагрузки или загружения схемы с тем же
    /// выражением, иначе тег строки. Строки линейной постановки — независимые загружения, а не стадии: старые
    /// постановки хранят в теге «Стадия N».
    /// </summary>
    public static List<string> Resolve(CScore.Fem.FemSchema schema, CScore.Fem.FemAnalysis analysis)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var d in schema.LoadDefinitions) labels.TryAdd(d.GetExpression().ToJson(), d.Tag);
        foreach (var c in schema.LoadCases)
            labels.TryAdd(new CScore.Fem.FemLoadExpression { Mode = CScore.Fem.FemLoadExpressionMode.Single, LoadCaseIds = [c.Id] }.ToJson(), c.Tag);
        return FemAnalysisParams.Parse(analysis.ParamsJson).ResolveStages(analysis)
            .Select(s => labels.TryGetValue(CScore.Fem.FemLoadExpression.Parse(s.LoadExpressionJson).ToJson(), out var label) ? label : s.Tag)
            .ToList();
    }
}
