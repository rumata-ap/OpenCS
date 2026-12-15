using System.Globalization;
using System.Text.Json;
using CScore;
using CScore.Design;
using CScore.Fem;
using CScore.ParametricRc;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>Худшее сочетание усилий строки подбора: индекс, метка и усилия.</summary>
public sealed record RebarDesignFemWorst(int Index, string Label, double N, double Mx, double My);

/// <summary>
/// Строка подбора продольной арматуры по КЭ: сечение КЭ, статус, запас и рекомендация по зонам.
/// </summary>
public sealed record RebarDesignFemElementResult
{
    /// <summary>Номер КЭ во внешней схеме; null — у КЭ нет числового номера.</summary>
    public int? ElementId { get; init; }
    /// <summary>Тег КЭ в схеме.</summary>
    public string? ElementTag { get; init; }
    /// <summary>Id расчётного сечения КЭ; null — сечение не найдено.</summary>
    public int? SectionId { get; init; }
    /// <summary>Обозначение расчётного сечения.</summary>
    public string? SectionTag { get; init; }
    /// <summary>"ok" | "not_passed" | "not_applicable" | "error".</summary>
    public string Status { get; init; } = "not_applicable";
    /// <summary>Причина статуса (для неприменимой строки и ошибки).</summary>
    public string? Reason { get; init; }
    /// <summary>Наибольший запас η по сочетаниям КЭ.</summary>
    public double Utilization { get; init; }
    /// <summary>Худшее сочетание КЭ; null — сочетаний не было или подбор неприменим.</summary>
    public RebarDesignFemWorst? Worst { get; init; }
    /// <summary>Рекомендованное армирование по зонам (JSON зон — как у задачи подбора).</summary>
    public List<object> Zones { get; init; } = [];
    /// <summary>Число сочетаний усилий КЭ.</summary>
    public int Combinations { get; init; }
    /// <summary>Сколько вариантов армирования проверено.</summary>
    public int VariantsChecked { get; init; }
    /// <summary>Суммарная площадь продольной арматуры, м².</summary>
    public double TotalAreaM2 { get; init; }
    /// <summary>Процент армирования, %.</summary>
    public double Percent { get; init; }
    /// <summary>Двухосная контурная раскладка (иначе — верх/низ).</summary>
    public bool ExplicitPositions { get; init; }
    public bool Optimal { get; init; }
    public bool BudgetExhausted { get; init; }
    public int Unresolved { get; init; }
    public bool IsBiaxial { get; init; }
}

/// <summary>
/// Сводка подбора по сечению: рекомендация по огибающей усилий всех КЭ с этим сечением.
/// </summary>
public sealed record RebarDesignFemSectionResult
{
    public string? Source { get; init; }
    public int[] ForceSetIds { get; init; } = [];
    public int[] ElementNumbers { get; init; } = [];
    /// <summary>Id расчётного сечения.</summary>
    public int SectionId { get; init; }
    /// <summary>Обозначение расчётного сечения.</summary>
    public string? SectionTag { get; init; }
    /// <summary>"ok" | "not_passed" | "not_applicable" | "error".</summary>
    public string Status { get; init; } = "not_applicable";
    /// <summary>Причина статуса.</summary>
    public string? Reason { get; init; }
    /// <summary>Число КЭ с этим сечением.</summary>
    public int ElementCount { get; init; }
    /// <summary>КЭ с наибольшим запасом по своим сочетаниям; null — применимых строк нет.</summary>
    public int? WorstElementId { get; init; }
    /// <summary>Наибольший запас η по огибающей.</summary>
    public double Utilization { get; init; }
    /// <summary>Худшее сочетание огибающей.</summary>
    public RebarDesignFemWorst? Worst { get; init; }
    /// <summary>Рекомендованное армирование по огибающей — зоны раскладки (JSON зон).</summary>
    public List<object> Recommended { get; init; } = [];
    /// <summary>Число сочетаний огибающей.</summary>
    public int Combinations { get; init; }
    /// <summary>Сколько вариантов армирования проверено.</summary>
    public int VariantsChecked { get; init; }
    /// <summary>Суммарная площадь продольной арматуры, м².</summary>
    public double TotalAreaM2 { get; init; }
    /// <summary>Процент армирования, %.</summary>
    public double Percent { get; init; }
    /// <summary>Защитный слой рекомендации, м.</summary>
    public double CoverM { get; init; }
    /// <summary>Двухосная контурная раскладка (иначе — верх/низ).</summary>
    public bool ExplicitPositions { get; init; }
    public bool Optimal { get; init; }
    public bool BudgetExhausted { get; init; }
    public int Unresolved { get; init; }
    public bool IsBiaxial { get; init; }
}

/// <summary>Сводка проверки <c>rebar_design</c> по КЭ (<see cref="CalcResult.DataJson"/>).</summary>
public sealed record RebarDesignFemCheckData
{
    /// <summary>Код проверки.</summary>
    public string NormCode { get; init; } = FemCheckAuthoring.RebarDesign;
    /// <summary>Id МКЭ-схемы проверки.</summary>
    public int SchemaId { get; init; }
    /// <summary>Строки по КЭ в порядке номеров.</summary>
    public List<RebarDesignFemElementResult> Elements { get; init; } = [];
    /// <summary>Сводки по сечениям в порядке id.</summary>
    public List<RebarDesignFemSectionResult> Sections { get; init; } = [];
    /// <summary>Замечания подготовки и расчёта.</summary>
    public List<string> Warnings { get; init; } = [];
}

/// <summary>
/// Проверка подбора продольной арматуры по МКЭ-схеме (<c>rebar_design</c>): у каждого стержневого КЭ цели
/// армирование подбирается по его сочетаниям усилий, затем по сечению — по огибающей усилий всех его КЭ.
/// Читает БД — вызывать в потоке, где можно читать БД.
/// </summary>
public static class RebarDesignFemCheckRunner
{
    /// <summary>
    /// Выполняет проверку: строки по КЭ и сводку по сечениям. Строка КЭ, которой не хватает усилий или
    /// параметрического сечения, входит в результат как «неприменима» и проверку не прерывает.
    /// </summary>
    /// <param name="db">Проект: настройки расчёта и параметрические источники сечений.</param>
    /// <param name="check">Проверка: параметры подбора и переопределение типа расчёта.</param>
    /// <param name="scope">Состав цели проверки — её стержневые КЭ.</param>
    /// <param name="forceSets">Наборы усилий, выбранные для проверки.</param>
    /// <param name="inputs">Сечения КЭ и длины для учёта продольного изгиба.</param>
    /// <param name="ct">Отмена расчёта.</param>
    public static CalcResult Run(DatabaseService db, FemCheck check, FemCheckScope scope,
        IReadOnlyList<ForceSet> forceSets, FemPerElementInputs inputs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(forceSets);
        ArgumentNullException.ThrowIfNull(inputs);

        string created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var settings = db.LoadCalcSettings();
        var parameters = RebarDesignParams.Parse(check.ParamsJson);
        var service = new ParametricRcSectionProjectService(db);
        var calcType = FemCheckRunner.ExtractCalcType(forceSets.FirstOrDefault()?.Tag ?? "", check.CalcTypeOverride);

        var warnings = new List<string>(inputs.Warnings);
        if (forceSets.Count == 0)
            warnings.Add("Нет наборов усилий для проверки.");

        var elements = scope.Elements
            .Where(e => !string.Equals(e.Element.ElemType, "shell", StringComparison.Ordinal))
            .OrderBy(e => e.ElemNum ?? int.MaxValue)
            .ThenBy(e => e.Element.ElemTag, StringComparer.Ordinal)
            .ToList();
        if (elements.Count == 0)
            warnings.Add("В составе цели нет стержневых КЭ — подбор не выполнен.");

        // Строки без номера КЭ относятся ко всем КЭ цели — читаются один раз; строки КЭ — по номеру,
        // не загружая набор целиком (у РСУ бывают миллионы строк).
        var withoutElement = forceSets.SelectMany(set => set.BarRowsOfElements(null, null)).ToList();
        var definitions = new Dictionary<int, ParametricRcSectionDefinition>();
        var resolved = new HashSet<int>();     // диаграммы сечений строятся один раз
        var groups = new Dictionary<int, SectionGroup>();
        var rows = new List<RebarDesignFemElementResult>(elements.Count);
        int withoutLoads = 0;

        foreach (var element in elements)
        {
            ct.ThrowIfCancellationRequested();
            var section = inputs.BarSectionById(element.Element.CrossSectionId ?? 0) ?? inputs.TargetBarSection;
            if (section is null)
            {
                rows.Add(NotApplicable(element, null, "Нет расчётного сечения для КЭ."));
                continue;
            }

            var loads = LoadsOf(forceSets, withoutElement, element.ElemNum);
            if (loads.Count == 0)
            {
                withoutLoads++;
                rows.Add(NotApplicable(element, section, "Нет усилий для КЭ в выбранных наборах."));
                continue;
            }

            ParametricRcSectionDefinition? definition = null;
            if (section.Id > 0 && definitions.TryGetValue(section.Id, out var cached))
                definition = cached;
            else if (service.TryGetDefinition(section, out var loaded))
            {
                definition = loaded;
                if (section.Id > 0) definitions[section.Id] = loaded;
            }
            if (definition is null)
            {
                rows.Add(NotApplicable(element, section, "Сечение не является параметрическим."));
                continue;
            }

            RebarDesignResult result;
            try
            {
                // Диаграммы нужны и раскладке, и решателю: строятся по настройкам проекта, один раз на сечение.
                if (section.Id <= 0 || resolved.Add(section.Id))
                    section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin, pool: db.Diagrams,
                        rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);
                result = Solve(section, definition, parameters, settings, calcType, loads,
                    inputs.BarBracedLength?.Invoke(element), ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                rows.Add(Error(element, section, ex.Message, loads.Count));
                continue;
            }

            var row = Row(element, section, result, loads.Count);
            rows.Add(row);

            if (section.Id > 0)
            {
                if (!groups.TryGetValue(section.Id, out var group))
                    groups[section.Id] = group = new SectionGroup(section, definition);
                group.Elements.Add(element);
                group.Rows.Add(row);
                foreach (var load in loads) group.AddLoad(load);
            }
        }

        if (withoutLoads > 0)
            warnings.Add($"У {withoutLoads} КЭ нет строк усилий в выбранных наборах — строки неприменимы.");

        var sections = new List<RebarDesignFemSectionResult>(groups.Count);
        foreach (var group in groups.Values.OrderBy(g => g.Section.Id))
        {
            ct.ThrowIfCancellationRequested();
            sections.Add(Section(group, parameters, settings, calcType, inputs, ct, warnings) with
            {
                Source = RebarDesignApplyService.FemSource(group.Section,group.Loads.OrderBy(l => l.SourceElementNum)),
                ForceSetIds = forceSets.Select(f => f.Id).ToArray(),
                ElementNumbers = group.Elements.Where(e => e.ElemNum.HasValue).Select(e => e.ElemNum!.Value).Distinct().ToArray()
            });
        }

        var applicable = rows.Where(r => r.Status != "not_applicable").ToList();
        string status = applicable.Count == 0 ? "not_applicable"
            : applicable.All(r => r.Status == "ok") && sections.All(r => r.Status == "ok") ? "ok"
            : "not_passed";

        var data = new RebarDesignFemCheckData
        {
            SchemaId = check.SchemaId, Elements = rows, Sections = sections,
            Warnings = warnings.Distinct(StringComparer.Ordinal).ToList(),
        };
        return new CalcResult
        {
            TaskId = 0, TaskKind = check.NormCode, TaskTag = check.DisplayTag, Created = created,
            Status = status, DataJson = JsonSerializer.Serialize(data, RebarDesignHandler.JsonOptions),
        };
    }

    /// <summary>Сочетания усилий КЭ: строки его номера и строки без номера КЭ.</summary>
    static List<LoadItem> LoadsOf(IReadOnlyList<ForceSet> forceSets, IReadOnlyList<LoadItem> withoutElement, int? elementNum)
    {
        var loads = new List<LoadItem>();
        if (elementNum is int num)
            foreach (var set in forceSets)
                loads.AddRange(set.BarRowsOfElements(num, num));
        loads.AddRange(withoutElement);
        return loads;
    }

    /// <summary>
    /// Решение подбора по сечению и сочетаниям: раскладка строится под двухосный случай, если среди
    /// сочетаний есть My; длина элемента для η — по сетке схемы, если LengthM не задан вручную.
    /// </summary>
    static RebarDesignResult Solve(CrossSection section, ParametricRcSectionDefinition definition,
        RebarDesignParams parameters, CalcSettings settings, CalcType calcType,
        IReadOnlyList<LoadItem> loads, double? lengthM, CancellationToken ct)
    {
        bool biaxial = loads.Any(load => Math.Abs(load.My) > 1e-9);
        var options = RebarDesignHandler.BuildOptions(parameters, settings, calcType, loads);
        if (parameters.Eta is { Enabled: true, HasManualLength: false } eta && lengthM is double length)
            options = options with { L0xM = length * eta.MuX, L0yM = length * eta.MuY };
        if (!RebarDesignLayoutFactory.TryCreate(section, definition, options, biaxial, out var model, out var error))
            return RebarDesignResult.NotApplicable(error ?? "Раскладка армирования для сечения не построена.");
        return new RebarDesignSolver().Solve(model!, options, loads, ct);
    }

    /// <summary>Строка КЭ по решению подбора.</summary>
    static RebarDesignFemElementResult Row(FemCheckScopeElement element, CrossSection section,
        RebarDesignResult result, int loadCount) => new()
    {
        ElementId = element.ElemNum, ElementTag = element.Element.ElemTag,
        SectionId = section.Id > 0 ? section.Id : null, SectionTag = section.Tag,
        Status = RebarDesignHandler.StatusText(result.Status), Reason = RebarDesignHandler.ReasonText(result.Reason),
        Utilization = Utilization(result.Utilization), Worst = WorstOf(result),
        Zones = result.Zones.Select(RebarDesignHandler.ZoneJson).ToList(),
        Combinations = loadCount, VariantsChecked = result.VariantsChecked,
        TotalAreaM2 = Math.Round(result.TotalAreaM2, 8), Percent = Math.Round(result.Percent, 6),
        IsBiaxial = result.IsBiaxial, ExplicitPositions = result.ExplicitPositions,
        Optimal = result.Optimal, BudgetExhausted = result.BudgetExhausted, Unresolved = result.Unresolved,
    };

    /// <summary>Неприменимая строка КЭ с причиной.</summary>
    static RebarDesignFemElementResult NotApplicable(FemCheckScopeElement element, CrossSection? section,
        string reason) => new()
    {
        ElementId = element.ElemNum, ElementTag = element.Element.ElemTag,
        SectionId = section?.Id is > 0 ? section.Id : null, SectionTag = section?.Tag,
        Status = "not_applicable", Reason = reason,
    };

    /// <summary>Строка КЭ, расчёт которой завершился ошибкой.</summary>
    static RebarDesignFemElementResult Error(FemCheckScopeElement element, CrossSection section,
        string reason, int loadCount) => new()
    {
        ElementId = element.ElemNum, ElementTag = element.Element.ElemTag,
        SectionId = section.Id > 0 ? section.Id : null, SectionTag = section.Tag,
        Status = "error", Reason = reason, Combinations = loadCount,
    };

    /// <summary>
    /// Сводка по сечению: армирование подбирается по огибающей усилий всех его КЭ; худший КЭ — по запасу
    /// его собственной строки, длина для η — наибольшая среди КЭ сечения (в запас).
    /// </summary>
    static RebarDesignFemSectionResult Section(SectionGroup group, RebarDesignParams parameters,
        CalcSettings settings, CalcType calcType, FemPerElementInputs inputs,
        CancellationToken ct, List<string> warnings)
    {
        var worstElement = group.Rows
            .Where(r => r.Status is "ok" or "not_passed")
            .MaxBy(r => r.Utilization);
        double? length = null;
        if (parameters.Eta is { Enabled: true, HasManualLength: false })
            foreach (var element in group.Elements)
                if (inputs.BarBracedLength?.Invoke(element) is double l && l > (length ?? 0))
                    length = l;

        try
        {
            // Диаграммы сечение уже получило при расчёте своих КЭ — раскладка и решатель их только читают.
            var result = Solve(group.Section, group.Definition, parameters, settings, calcType, group.Loads, length, ct);
            return new RebarDesignFemSectionResult
            {
                SectionId = group.Section.Id, SectionTag = group.Section.Tag,
                Status = RebarDesignHandler.StatusText(result.Status), Reason = RebarDesignHandler.ReasonText(result.Reason),
                ElementCount = group.Elements.Count, WorstElementId = worstElement?.ElementId,
                Utilization = Utilization(result.Utilization), Worst = WorstOf(result),
                Recommended = result.Zones.Select(RebarDesignHandler.ZoneJson).ToList(),
                Combinations = group.Loads.Count, VariantsChecked = result.VariantsChecked,
                TotalAreaM2 = Math.Round(result.TotalAreaM2, 8), Percent = Math.Round(result.Percent, 6),
                CoverM = Math.Round(result.CoverM, 6), IsBiaxial = result.IsBiaxial, ExplicitPositions = result.ExplicitPositions,
        Optimal = result.Optimal, BudgetExhausted = result.BudgetExhausted, Unresolved = result.Unresolved,
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            warnings.Add($"Сечение «{group.Section.Tag}»: {ex.Message}");
            return new RebarDesignFemSectionResult
            {
                SectionId = group.Section.Id, SectionTag = group.Section.Tag,
                Status = "error", Reason = ex.Message, ElementCount = group.Elements.Count,
                WorstElementId = worstElement?.ElementId, Combinations = group.Loads.Count,
            };
        }
    }

    /// <summary>Худшее сочетание решения подбора.</summary>
    static RebarDesignFemWorst? WorstOf(RebarDesignResult result)
    {
        if (result.WorstCombinationIndex is not int index) return null;
        var combination = result.Combinations.FirstOrDefault(c => c.Index == index);
        return combination is null ? null : new RebarDesignFemWorst(combination.Index, combination.Label,
            Math.Round(combination.N, 6), Math.Round(combination.Mx, 6), Math.Round(combination.My, 6));
    }

    /// <summary>Запас для JSON: нечисловой (бесконечный) — как у решателя, наибольший.</summary>
    static double Utilization(double value) => double.IsFinite(value) ? Math.Round(value, 6) : double.MaxValue;

    /// <summary>Сечение сводки: параметрический источник и КЭ с ним.</summary>
    sealed class SectionGroup(CrossSection section, ParametricRcSectionDefinition definition)
    {
        readonly HashSet<LoadItem> _seen = new(ReferenceEqualityComparer.Instance);

        public CrossSection Section { get; } = section;
        public ParametricRcSectionDefinition Definition { get; } = definition;
        public List<FemCheckScopeElement> Elements { get; } = [];
        public List<RebarDesignFemElementResult> Rows { get; } = [];
        public List<LoadItem> Loads { get; } = [];

        /// <summary>Добавляет сочетание один раз (строки без номера КЭ повторяются у разных КЭ).</summary>
        public void AddLoad(LoadItem load)
        {
            if (_seen.Add(load)) Loads.Add(load);
        }
    }
}
