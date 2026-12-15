using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CScore;
using CScore.Design;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Отбор строк результата подбора по КЭ: все, не прошедшие (и ошибки), неприменимые.</summary>
public enum RebarDesignFemFilter
{
    /// <summary>Все строки.</summary>
    All,
    /// <summary>Только не прошедшие и строки с ошибкой расчёта.</summary>
    Failed,
    /// <summary>Только неприменимые строки (нет усилий, не параметрическое сечение).</summary>
    NotApplicable,
}

/// <summary>
/// Результат проверки по КЭ «подбор продольной арматуры» (<c>rebar_design</c>, JSON
/// <c>RebarDesignFemCheckRunner</c>): строки по КЭ, сводка по сечениям с рекомендацией по огибающей
/// и применение рекомендации к параметрическим сечениям проекта.
/// </summary>
public sealed class RebarDesignFemResultVM : ViewModelBase
{
    static readonly Brush OkBrush = new SolidColorBrush(Color.FromArgb(70, 80, 180, 80));
    static readonly Brush PartialBrush = new SolidColorBrush(Color.FromArgb(70, 230, 170, 40));
    static readonly Brush FailBrush = new SolidColorBrush(Color.FromArgb(60, 192, 57, 43));
    static readonly Brush GrayBrush = new SolidColorBrush(Color.FromArgb(60, 140, 140, 140));

    readonly AppViewModel? _app;
    readonly List<RebarDesignFemElementRow> _allElements = [];
    readonly List<RebarDesignFemSectionRow> _allSections = [];
    RebarDesignFemFilter _filter = RebarDesignFemFilter.All;

    /// <summary>Строки по КЭ с учётом фильтра; порядок — не прошедшие, ошибки, прошедшие, неприменимые.</summary>
    public ObservableCollection<RebarDesignFemElementRow> Elements { get; } = [];
    /// <summary>Сводки по сечениям с учётом фильтра.</summary>
    public ObservableCollection<RebarDesignFemSectionRow> Sections { get; } = [];

    /// <summary>Итог проверки по КЭ и сечениям.</summary>
    public string SummaryText { get; } = "";
    /// <summary>Кисть итога: зелёная — всё проходит, жёлтая — есть неприменимые, красная — есть не прошедшие.</summary>
    public Brush SummaryBrush { get; } = GrayBrush;
    /// <summary>Замечания подготовки и расчёта.</summary>
    public string DetailsText { get; } = "";
    /// <summary>Есть ли замечания для показа.</summary>
    public Visibility DetailsVisibility => DetailsText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Есть ли сводки по сечениям (применять нечего, если нет).</summary>
    public Visibility ApplyAllVisibility => _allSections.Any(row => row.CanApply && !row.Applied)
        ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Применяет рекомендации всех сечений с подтверждением (кроме уже применённых).</summary>
    public ICommand ApplyAllCommand { get; }

    /// <summary>Показывать все строки.</summary>
    public bool ShowAll
    {
        get => _filter == RebarDesignFemFilter.All;
        set { if (value) SetFilter(RebarDesignFemFilter.All); }
    }

    /// <summary>Показывать только не прошедшие и строки с ошибкой.</summary>
    public bool ShowFailed
    {
        get => _filter == RebarDesignFemFilter.Failed;
        set { if (value) SetFilter(RebarDesignFemFilter.Failed); }
    }

    /// <summary>Показывать только неприменимые строки.</summary>
    public bool ShowNotApplicable
    {
        get => _filter == RebarDesignFemFilter.NotApplicable;
        set { if (value) SetFilter(RebarDesignFemFilter.NotApplicable); }
    }

    /// <summary>Разбирает JSON результата проверки; представление просмотра — без проекта.</summary>
    /// <param name="json">JSON <c>DataJson</c> результата проверки <c>rebar_design</c>.</param>
    public static RebarDesignFemResultVM Parse(string json) => new(json);

    /// <summary>JSON результата — сводка подбора арматуры по КЭ (поле <c>normCode</c> = <c>rebar_design</c>).</summary>
    /// <param name="json">JSON <c>DataJson</c> результата проверки.</param>
    public static bool IsRebarDesignJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("normCode", out var code)
                && code.ValueKind == JsonValueKind.String
                && code.GetString() == FemCheckAuthoring.RebarDesign;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Разбирает JSON результата проверки и заполняет строки.</summary>
    /// <param name="dataJson">JSON <c>DataJson</c> результата проверки <c>rebar_design</c>.</param>
    /// <param name="app">Проект для применения рекомендации; null — только просмотр.</param>
    public RebarDesignFemResultVM(string dataJson, AppViewModel? app = null)
    {
        _app = app;
        ApplyAllCommand = new RelayCommand(_ => ApplyAll());

        int failed = 0, notApplicable = 0, errors = 0, withRecommendation = 0;
        var details = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;

            // Проверка не выполнялась (исключение исполнителя): показываем причину, а не пустые таблицы.
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
            {
                SummaryText = string.Format(Loc.S("FemCheckResultError"), err.GetString());
                SummaryBrush = FailBrush;
                return;
            }

            foreach (var element in ItemsOf(root, "elements"))
            {
                var row = ReadElement(element);
                _allElements.Add(row);
                if (row.Status == "not_passed") failed++;
                else if (row.Status == "error") errors++;
                else if (row.Status == "not_applicable") notApplicable++;
            }
            _allElements.Sort(CompareElements);

            foreach (var section in ItemsOf(root, "sections"))
            {
                var row = ReadSection(section);
                _allSections.Add(row);
                if (row.CanApply) withRecommendation++;
            }
            _allSections.Sort(CompareSections);

            details.AddRange(ItemsOf(root, "warnings")
                .Select(warning => "⚠ " + Text(warning.ToString())));
        }
        catch (JsonException)
        {
            SummaryText = Loc.S("FemCheckResultReadError");
            SummaryBrush = GrayBrush;
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        SummaryText = string.Format(culture, Loc.S("RebarDesignFemResultSummaryFormat"),
            _allElements.Count.ToString(culture), failed.ToString(culture), errors.ToString(culture),
            notApplicable.ToString(culture), _allSections.Count.ToString(culture),
            withRecommendation.ToString(culture));
        SummaryBrush = failed > 0 || errors > 0 ? FailBrush
            : notApplicable > 0 ? PartialBrush
            : OkBrush;
        DetailsText = string.Join("\n", details);
        RefreshRows();
    }

    /// <summary>
    /// Применяет рекомендацию строки к сечению проекта, обновляет деревья сечений и помечает проект изменённым.
    /// </summary>
    /// <param name="row">Строка сводки по сечению.</param>
    /// <returns>true — армирование применено (или уже было применено); false — причина показана пользователю.</returns>
    public bool ApplySection(RebarDesignFemSectionRow row)
    {
        if (_app is null || !row.CanApply) return false;
        if (row.Applied) return true;
        if (!_app.Notifier.Confirm(string.Format(Loc.S("RebarDesignConfirmReplace"), row.SectionText),
                Loc.S("Confirmation"))) return false;
        if (!TryApply(row, out var section)) return false;
        RefreshAfterApply();
        _app.Notifier.Info(string.Format(Loc.S("RebarDesignResultAppliedFormat"), section!.Tag),
            Loc.S("RebarDesignResultTitle"));
        return true;
    }

    /// <summary>Применяет рекомендации всех сечений после подтверждения; уже применённые пропускаются.</summary>
    void ApplyAll()
    {
        if (_app is null) return;
        var rows = _allSections.Where(row => row.CanApply && !row.Applied).ToList();
        if (rows.Count == 0)
        {
            _app.Notifier.Info(Loc.S("RebarDesignFemResultApplyAllNothing"), Loc.S("RebarDesignResultTitle"));
            return;
        }
        if (!_app.Notifier.Confirm(string.Format(Loc.S("RebarDesignFemResultApplyAllConfirm"), rows.Count),
                Loc.S("Confirmation")))
            return;

        int applied = 0, failed = 0;
        foreach (var row in rows)
        {
            if (TryApply(row, out _)) applied++;
            else failed++;
        }
        if (applied > 0) RefreshAfterApply();
        _app.Notifier.Info(string.Format(Loc.S("RebarDesignFemResultApplyAllDone"), applied, failed),
            Loc.S("RebarDesignResultTitle"));
    }

    /// <summary>
    /// Применяет рекомендацию строки к параметрическому сечению; сообщает причину отказа.
    /// Сечение не найдено или не параметрическое — false.
    /// </summary>
    bool TryApply(RebarDesignFemSectionRow row, out CrossSection? section)
    {
        // Сечение ищется в проекте по id: сводка могла остаться от прежней версии проекта.
        section = _app!.CrossSections.FirstOrDefault(item => item.Id == row.SectionId);
        if (section is null)
        {
            _app.Notifier.Warning(string.Format(Loc.S("RebarDesignFemResultSectionMissing"), row.SectionId),
                Loc.S("RebarDesignResultTitle"));
            return false;
        }

        var db = ((IProjectContext)_app).Db;
        var sets = row.ForceSetIds.Select(id => db.ForceSets.FirstOrDefault(f => f.Id == id)).OfType<ForceSet>().ToArray();
        var loads = new List<LoadItem>();
        foreach (int number in row.ElementNumbers)
            foreach (var set in sets) loads.AddRange(set.BarRowsOfElements(number,number));
        foreach (var set in sets) loads.AddRange(set.BarRowsOfElements(null,null));
        if (sets.Length != row.ForceSetIds.Length || RebarDesignApplyService.FemSource(section,loads.OrderBy(l => l.SourceElementNum)) != row.Source)
        {
            _app.Notifier.Warning(Loc.S("RebarDesignStale"), Loc.S("RebarDesignResultTitle"));
            return false;
        }
        var result = new RebarDesignResult
        {
            Status = RebarDesignFemStatus.Parse(row.Status),
            Reason = row.Reason.Length > 0 ? row.Reason : null,
            Zones = row.Zones,
            TotalAreaM2 = row.TotalAreaM2,
            Percent = row.Percent,
            Utilization = row.Utilization,
            VariantsChecked = row.VariantsChecked,
            IsBiaxial = row.IsBiaxial,
            CoverM = row.CoverM, ExplicitPositions = row.ExplicitPositions,
        };
        var service = new ParametricRcSectionProjectService(((IProjectContext)_app).Db);
        if (!RebarDesignApplyService.TryApply(section, result, service, out var error))
        {
            _app.Notifier.Warning(string.Format(Loc.S("RebarDesignResultApplyFailed"), error ?? ""),
                Loc.S("RebarDesignResultTitle"));
            return false;
        }
        row.Applied = true;
        return true;
    }

    /// <summary>Обновляет дерево сечений и помечает сечения изменёнными для сохранения проекта.</summary>
    void RefreshAfterApply()
    {
        OnPropertyChanged(nameof(ApplyAllVisibility));
        _app!.RefreshSectionLiveCollections();
        _app.MarkDirty(SaveCategory.CrossSections);
    }

    void SetFilter(RebarDesignFemFilter filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        OnPropertyChanged(nameof(ShowAll));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(ShowNotApplicable));
        RefreshRows();
    }

    /// <summary>Пересобирает показываемые строки по текущему отбору, сохраняя порядок разбора.</summary>
    void RefreshRows()
    {
        Elements.Clear();
        foreach (var row in _allElements.Where(row => Passes(row.Status))) Elements.Add(row);
        Sections.Clear();
        foreach (var row in _allSections.Where(row => Passes(row.Status))) Sections.Add(row);
    }

    bool Passes(string status) => _filter switch
    {
        RebarDesignFemFilter.Failed => status is "not_passed" or "error",
        RebarDesignFemFilter.NotApplicable => status == "not_applicable",
        _ => true,
    };

    /// <summary>Порядок строк КЭ: не прошедшие, ошибки, прошедшие, неприменимые; внутри группы — по убыванию запаса.</summary>
    static int CompareElements(RebarDesignFemElementRow x, RebarDesignFemElementRow y)
    {
        int order = Rank(x.Status).CompareTo(Rank(y.Status));
        return order != 0 ? order : y.Utilization.CompareTo(x.Utilization);
    }

    /// <summary>Порядок сводок по сечениям — как у строк КЭ.</summary>
    static int CompareSections(RebarDesignFemSectionRow x, RebarDesignFemSectionRow y)
    {
        int order = Rank(x.Status).CompareTo(Rank(y.Status));
        return order != 0 ? order : y.Utilization.CompareTo(x.Utilization);
    }

    static int Rank(string status) => status switch
    {
        "not_passed" => 0,
        "error" => 1,
        "ok" => 2,
        _ => 3,
    };

    /// <summary>Строка КЭ результата подбора.</summary>
    static RebarDesignFemElementRow ReadElement(JsonElement element) => new()
    {
        ElementId = NullableInt(element, "elementId"),
        ElementTag = Str(element, "elementTag"),
        SectionId = NullableInt(element, "sectionId"),
        SectionTag = Str(element, "sectionTag"),
        Status = Str(element, "status"),
        Reason = Str(element, "reason"),
        Utilization = Num(element, "utilization"),
        WorstText = WorstTextOf(element),
    };

    /// <summary>Сводка по сечению: рекомендация по огибающей и параметры её применения.</summary>
    RebarDesignFemSectionRow ReadSection(JsonElement section)
    {
        var (zones, biaxial, coverM) = RecommendedOf(section);
        return new RebarDesignFemSectionRow(row => ApplySection(row))
        {
            Source = Str(section,"source"),
            ForceSetIds = section.TryGetProperty("forceSetIds",out var sets) ? sets.Deserialize<int[]>() ?? [] : [],
            ElementNumbers = section.TryGetProperty("elementNumbers",out var numbers) ? numbers.Deserialize<int[]>() ?? [] : [],
            SectionId = Int(section, "sectionId"),
            SectionTag = Str(section, "sectionTag"),
            WorstElementId = NullableInt(section, "worstElementId"),
            Status = Str(section, "status"),
            Reason = Str(section, "reason"),
            Utilization = Num(section, "utilization"),
            Zones = zones,
            // Сводка несёт режим и защитный слой и рядом с рекомендацией, и внутри неё.
            IsBiaxial = biaxial ?? Bool(section, "isBiaxial"),
            ExplicitPositions = Bool(section, "explicitPositions"), CoverM = coverM ?? Num(section, "coverM"),
            TotalAreaM2 = Num(section, "totalAreaM2"),
            Percent = Num(section, "percent"),
            VariantsChecked = Int(section, "variantsChecked"),
        };
    }

    /// <summary>
    /// Рекомендация сводки: массив зон (контракт исполнителя проверки) либо объект с зонами,
    /// режимом и защитным слоем. Возвращает зоны, режим и защитный слой, если они заданы.
    /// </summary>
    static (List<RebarDesignZoneResult> Zones, bool? IsBiaxial, double? CoverM) RecommendedOf(JsonElement section)
    {
        if (!section.TryGetProperty("recommended", out var recommended)) return ([], null, null);
        if (recommended.ValueKind == JsonValueKind.Object)
            return (ZonesOf(recommended, "zones"), NullableBool(recommended, "isBiaxial"),
                NullableNum(recommended, "coverM"));
        return (ZonesOf(section, "recommended"), null, null);
    }

    /// <summary>Зоны раскладки по массиву JSON; зоны неизвестного вида пропускаются.</summary>
    static List<RebarDesignZoneResult> ZonesOf(JsonElement parent, string name)
    {
        var zones = new List<RebarDesignZoneResult>();
        if (!parent.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return zones;
        foreach (var zone in array.EnumerateArray())
        {
            if (RebarDesignFemStatus.ParseKind(Str(zone, "kind")) is not { } kind) continue;
            var positions = new List<(double X, double Y)>();
            if (zone.TryGetProperty("positions", out var points) && points.ValueKind == JsonValueKind.Array)
                foreach (var point in points.EnumerateArray())
                    positions.Add((Num(point, "x"), Num(point, "y")));
            zones.Add(new RebarDesignZoneResult(kind, Int(zone, "count"), Int(zone, "diameterMm"),
                Num(zone, "areaM2"), positions,
                NullableNum(zone, "centerCoordinateM"), NullableNum(zone, "clearSpacingM")) { Row = Math.Max(1,Int(zone,"row")), RowGapM = NullableNum(zone,"rowGapM") });
        }
        zones.Sort((x, y) => RebarDesignFemStatus.ZoneOrder(x.Kind).CompareTo(RebarDesignFemStatus.ZoneOrder(y.Kind)));
        return zones;
    }

    /// <summary>Худшее сочетание строки: «№2 Сочетание 3: N = …, Mx = …, My = …»; пусто — сочетаний нет.</summary>
    static string WorstTextOf(JsonElement parent)
    {
        if (!parent.TryGetProperty("worst", out var worst) || worst.ValueKind != JsonValueKind.Object)
            return "";
        var culture = CultureInfo.CurrentCulture;
        string label = Str(worst, "label");
        return string.Format(culture, Loc.S("RebarDesignFemResultWorstFormat"),
            (Int(worst, "index") + 1).ToString(culture),
            label.Length > 0 ? label : Loc.S("RebarDesignValueNone"),
            Num(worst, "n").ToString("F2", culture),
            Num(worst, "mx").ToString("F2", culture),
            Num(worst, "my").ToString("F2", culture));
    }

    static IEnumerable<JsonElement> ItemsOf(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : [];

    static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    static string Text(string? value) => value ?? "";

    static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32() : 0;

    static int? NullableInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32() : null;

    static double Num(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble() : 0.0;

    static double? NullableNum(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble() : null;

    static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    static bool? NullableBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;
}

/// <summary>Названия зон и статусов подбора, общие для строк результата проверки по КЭ.</summary>
static class RebarDesignFemStatus
{
    /// <summary>Краткая отметка статуса для таблицы: ✓ — проходит, ✗ — не проходит, ! — ошибка, — — неприменимо.</summary>
    public static string Text(string status) => status switch
    {
        "ok" => "✓",
        "not_passed" => "✗",
        "error" => "!",
        _ => "—",
    };

    /// <summary>Состояние строки для раскраски: ok / failed / not_applicable.</summary>
    public static string State(string status) => status switch
    {
        "ok" => "ok",
        "not_applicable" => "not_applicable",
        _ => "failed",
    };

    /// <summary>Код статуса JSON → перечисление результата подбора; неизвестное — ошибка.</summary>
    public static RebarDesignStatus Parse(string status) => status switch
    {
        "ok" => RebarDesignStatus.Ok,
        "not_passed" => RebarDesignStatus.NotPassed,
        "not_applicable" => RebarDesignStatus.NotApplicable,
        _ => RebarDesignStatus.Error,
    };

    /// <summary>Код зоны JSON (camelCase) → перечисление; неизвестное — null.</summary>
    public static RebarDesignZoneKind? ParseKind(string kind) => kind switch
    {
        "corner" => RebarDesignZoneKind.Corner,
        "edgeTop" => RebarDesignZoneKind.EdgeTop,
        "edgeBottom" => RebarDesignZoneKind.EdgeBottom,
        "edgeLeft" => RebarDesignZoneKind.EdgeLeft,
        "edgeRight" => RebarDesignZoneKind.EdgeRight,
        _ => null,
    };

    /// <summary>Порядок зон в рекомендации: углы, низ, верх, лево, право.</summary>
    public static int ZoneOrder(RebarDesignZoneKind kind) => kind switch
    {
        RebarDesignZoneKind.Corner => 0,
        RebarDesignZoneKind.EdgeBottom => 1,
        RebarDesignZoneKind.EdgeTop => 2,
        RebarDesignZoneKind.EdgeLeft => 3,
        _ => 4,
    };

    /// <summary>Короткое название грани: «углы», «низ», «верх», «лево», «право».</summary>
    public static string ZoneName(RebarDesignZoneKind kind) => Loc.S(kind switch
    {
        RebarDesignZoneKind.Corner => "RebarDesignFemZoneCorner",
        RebarDesignZoneKind.EdgeBottom => "RebarDesignFemZoneBottom",
        RebarDesignZoneKind.EdgeTop => "RebarDesignFemZoneTop",
        RebarDesignZoneKind.EdgeLeft => "RebarDesignFemZoneLeft",
        _ => "RebarDesignFemZoneRight",
    });

    /// <summary>Запас η; бесконечный или сверхбольшой — «∞».</summary>
    public static string Utilization(double utilization) =>
        double.IsFinite(utilization) && utilization < 1e9
            ? utilization.ToString("F3", CultureInfo.CurrentCulture)
            : "∞";
}

/// <summary>Строка таблицы «По КЭ»: сечение, худшее сочетание, запас и причина неприменимости.</summary>
public sealed class RebarDesignFemElementRow
{
    /// <summary>Номер КЭ во внешней схеме; null — у КЭ нет числового номера.</summary>
    public int? ElementId { get; init; }
    /// <summary>Тег КЭ в схеме.</summary>
    public string ElementTag { get; init; } = "";
    /// <summary>Id расчётного сечения КЭ; null — сечение не найдено.</summary>
    public int? SectionId { get; init; }
    /// <summary>Обозначение расчётного сечения.</summary>
    public string SectionTag { get; init; } = "";
    /// <summary>Код статуса: ok, not_passed, not_applicable, error.</summary>
    public string Status { get; init; } = "";
    /// <summary>Причина статуса (для неприменимой строки и ошибки).</summary>
    public string Reason { get; init; } = "";
    /// <summary>Наибольший запас η по сочетаниям КЭ.</summary>
    public double Utilization { get; init; }
    /// <summary>Худшее сочетание КЭ; пусто — сочетаний не было.</summary>
    public string WorstText { get; init; } = "";

    /// <summary>Подпись КЭ: номер и тег.</summary>
    public string ElementText => ElementId is int id
        ? ElementTag.Length > 0 ? $"{id} · {ElementTag}" : id.ToString(CultureInfo.CurrentCulture)
        : ElementTag;
    /// <summary>Подпись сечения: тег либо «—».</summary>
    public string SectionText => SectionTag.Length > 0 ? SectionTag : Loc.S("RebarDesignValueNone");
    /// <summary>Краткая отметка статуса.</summary>
    public string StatusText => RebarDesignFemStatus.Text(Status);
    /// <summary>Состояние строки для раскраски.</summary>
    public string State => RebarDesignFemStatus.State(Status);
    /// <summary>Запас η текстом.</summary>
    public string UtilizationText => RebarDesignFemStatus.Utilization(Utilization);
}

/// <summary>
/// Строка таблицы «По сечениям»: рекомендация по огибающей усилий всех КЭ сечения
/// и кнопка применения к параметрическому сечению проекта.
/// </summary>
public sealed class RebarDesignFemSectionRow : ViewModelBase
{
    bool _applied;

    /// <summary>Создаёт строку; <paramref name="apply"/> — применение рекомендации к сечению (из модели).</summary>
    public RebarDesignFemSectionRow(Action<RebarDesignFemSectionRow>? apply = null)
    {
        ApplyCommand = new RelayCommand(_ => apply?.Invoke(this));
    }

    /// <summary>Id расчётного сечения.</summary>
    public string? Source { get; init; }
    public int[] ForceSetIds { get; init; } = [];
    public int[] ElementNumbers { get; init; } = [];
    public int SectionId { get; init; }
    /// <summary>Обозначение расчётного сечения.</summary>
    public string SectionTag { get; init; } = "";
    /// <summary>КЭ с наибольшим запасом по своим сочетаниям; null — применимых строк нет.</summary>
    public int? WorstElementId { get; init; }
    /// <summary>Код статуса: ok, not_passed, not_applicable, error.</summary>
    public string Status { get; init; } = "";
    /// <summary>Причина статуса.</summary>
    public string Reason { get; init; } = "";
    /// <summary>Наибольший запас η по огибающей.</summary>
    public double Utilization { get; init; }
    /// <summary>Рекомендованные зоны раскладки.</summary>
    public IReadOnlyList<RebarDesignZoneResult> Zones { get; init; } = [];
    /// <summary>Двухосная контурная раскладка рекомендации.</summary>
    public bool IsBiaxial { get; init; }
    /// <summary>Защитный слой рекомендации, м.</summary>
    public double CoverM { get; init; }
    public bool ExplicitPositions { get; init; }
    /// <summary>Суммарная площадь продольной арматуры, м².</summary>
    public double TotalAreaM2 { get; init; }
    /// <summary>Процент армирования, %.</summary>
    public double Percent { get; init; }
    /// <summary>Сколько вариантов армирования проверено.</summary>
    public int VariantsChecked { get; init; }

    /// <summary>Применяет рекомендацию строки к сечению проекта.</summary>
    public ICommand ApplyCommand { get; }

    /// <summary>Армирование уже применено к сечению этой сессией.</summary>
    public bool Applied
    {
        get => _applied;
        set
        {
            if (_applied == value) return;
            _applied = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ApplyVisibility));
            OnPropertyChanged(nameof(AppliedVisibility));
        }
    }

    /// <summary>Рекомендацию можно применить: есть зоны и подбор не ошибка.</summary>
    public bool CanApply => Zones.Count > 0 && Status == "ok";
    /// <summary>Кнопка «Применить» видна.</summary>
    public Visibility ApplyVisibility => CanApply && !Applied ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Отметка «применено» видна.</summary>
    public Visibility AppliedVisibility => Applied ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Подпись сечения: тег либо «—».</summary>
    public string SectionText => SectionTag.Length > 0 ? SectionTag : Loc.S("RebarDesignValueNone");
    /// <summary>Худший КЭ сечения текстом.</summary>
    public string WorstElementText => WorstElementId?.ToString(CultureInfo.CurrentCulture)
        ?? Loc.S("RebarDesignValueNone");
    /// <summary>Краткая отметка статуса.</summary>
    public string StatusText => RebarDesignFemStatus.Text(Status);
    /// <summary>Состояние строки для раскраски.</summary>
    public string State => RebarDesignFemStatus.State(Status);
    /// <summary>Запас η текстом.</summary>
    public string UtilizationText => RebarDesignFemStatus.Utilization(Utilization);

    /// <summary>Рекомендуемое армирование текстом: «низ 3⌀20, верх 2⌀12».</summary>
    public string RecommendedText => Zones.Count == 0
        ? Loc.S("RebarDesignValueNone")
        : string.Join(", ", Zones.Select(zone => string.Format(CultureInfo.CurrentCulture,
            Loc.S("RebarDesignFemZoneFormat"), RebarDesignFemStatus.ZoneName(zone.Kind),
            zone.Count.ToString(CultureInfo.CurrentCulture), zone.DiameterMm.ToString(CultureInfo.CurrentCulture))));
}
