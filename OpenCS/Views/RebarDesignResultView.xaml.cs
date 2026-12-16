using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CScore;
using CScore.Design;
using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.Views.Helpers;

namespace OpenCS.Views;

/// <summary>
/// Результат подбора продольной арматуры (<c>rebar_design</c> / <c>rebar_design_batch</c>):
/// статус, эскиз раскладки, зоны, проверка сочетаний и применение к параметрическому сечению.
/// </summary>
public partial class RebarDesignResultView : UserControl
{
    readonly AppViewModel _app;
    readonly CrossSection? _section;
    RebarDesignResultVM _vm;
    readonly CalcTask _task;
    readonly string? _source;

    /// <summary>Создаёт представление результата подбора по JSON обработчика задачи.</summary>
    /// <param name="result">Сохранённый результат расчёта.</param>
    /// <param name="app">Главная модель приложения (сечения, БД, уведомления).</param>
    /// <param name="task">Задача подбора — источник сечения и подписи.</param>
    public RebarDesignResultView(CalcResult result, AppViewModel app, CalcTask task)
    {
        InitializeComponent();
        _app = app;
        _task = task;
        _section = app.CrossSections.FirstOrDefault(section => section.Id == task.SectionId);
        _vm = new RebarDesignResultVM(result, _section is not null, task.Tag);
        _source = _vm.Source;
        Alternatives.ItemsSource = _vm.Choices;
        Alternatives.Visibility = _vm.Choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DataContext = _vm;
        if (_vm.Choices.Count > 0) Alternatives.SelectedIndex = 0;
        Sketch.SetData(ContoursOf(_section), _vm.SketchZones);
    }

    void SelectVariant(object sender, SelectionChangedEventArgs e)
    {
        if (Alternatives.SelectedItem is not RebarDesignResultVM vm) return;
        DataContext = _vm = vm;
        AppliedText.Visibility = Visibility.Collapsed;
        Sketch.SetData(ContoursOf(_section),vm.SketchZones);
    }

    // В узкой области результатов освобождаем всю ширину для таблиц.
    void LayoutDetails(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        bool stacked = e.NewSize.Width < 900;
        Grid.SetRow(PreviewBox, stacked ? 0 : 1);
        Grid.SetColumnSpan(PreviewBox, stacked ? 2 : 1);
        Grid.SetColumn(Tables, stacked || !_vm.HasZones ? 0 : 1);
        Grid.SetColumnSpan(Tables, stacked || !_vm.HasZones ? 2 : 1);
        PreviewBox.Margin = stacked ? new Thickness(0,0,0,6) : new Thickness(0,0,6,0);
    }

    /// <summary>Применяет подобранное армирование к сечению задачи и обновляет дерево проекта.</summary>
    void OnApply(object sender, RoutedEventArgs e)
    {
        if (_section is null || !_vm.CanApply) return;
        var db = ((IProjectContext)_app).Db;
        if (!RebarDesignApplyService.Current(db,_section,_task,_source))
        {
            _app.Notifier.Warning(Loc.S("RebarDesignStale"), Loc.S("RebarDesignResultTitle"));
            return;
        }
        bool copy = sender == CopyButton;
        if (!copy && !_app.Notifier.Confirm(string.Format(Loc.S("RebarDesignConfirmReplace"), _section.Tag),
                Loc.S("Confirmation"))) return;
        var service = new ParametricRcSectionProjectService(((IProjectContext)_app).Db);
        if (!RebarDesignApplyService.TryApply(_section, _vm.Result, service, out var error,
            copy ? string.Format(Loc.S("RebarDesignCopyName"),_section.Tag,db.CrossSections.Count+1) : null))
        {
            _app.Notifier.Warning(string.Format(Loc.S("RebarDesignResultApplyFailed"), error ?? ""),
                Loc.S("RebarDesignResultTitle"));
            return;
        }

        _app.RefreshSectionLiveCollections();
        _app.MarkDirty(SaveCategory.CrossSections);
        AppliedText.Visibility = Visibility.Visible;
        if (copy)
        {
            AppliedText.Text = db.CrossSections.Last().Tag;
            return;
        }
        CopyButton.IsEnabled = ApplyButton.IsEnabled = false;
        AppliedText.Text = Loc.S("RebarDesignResultApplied");
        _app.Notifier.Info(string.Format(Loc.S("RebarDesignResultAppliedFormat"), _section.Tag),
            Loc.S("RebarDesignResultTitle"));
    }

    /// <summary>Контуры бетона сечения; без разрешённых материалов — любые контуры-оболочки.</summary>
    static IEnumerable<Contour> ContoursOf(CrossSection? section)
    {
        if (section is null) yield break;
        var hulls = section.Areas.Where(area => area.Hull is not null).ToList();
        var concrete = hulls.Where(area => area.Material?.Type == MatType.Concrete).ToList();
        foreach (var area in concrete.Count > 0 ? concrete : hulls)
        {
            if (area.Hull is { } hull) yield return hull;
            foreach (var hole in area.Contours.Where(c => c.Type == ContourType.Hole)) yield return hole;
        }
    }
}

/// <summary>Строка таблицы зон армирования.</summary>
public sealed class RebarDesignZoneRow
{
    /// <summary>Название грани (угол, верх, низ, лево, право).</summary>
    public string Face { get; init; } = "";
    /// <summary>Число стержней зоны, шт.</summary>
    public string Count { get; init; } = "";
    /// <summary>Диаметр стержней, мм.</summary>
    public string Diameter { get; init; } = "";
    /// <summary>Суммарная площадь зоны, см².</summary>
    public string Area { get; init; } = "";
    /// <summary>Минимальное расстояние в свету, мм.</summary>
    public string Spacing { get; init; } = "";
    /// <summary>Координата оси ряда относительно начала координат сечения, мм.</summary>
    public string RowGap { get; init; } = "";
    public string Coordinate { get; init; } = "";
}

/// <summary>Строка проверки одного сочетания усилий.</summary>
public sealed class RebarDesignCombinationRow
{
    /// <summary>Номер сочетания (с единицы).</summary>
    public bool Worst { get; init; }
    public string Num { get; init; } = "";
    /// <summary>Метка сочетания.</summary>
    public string Label { get; init; } = "";
    /// <summary>Продольная сила, кН.</summary>
    public string N { get; init; } = "";
    /// <summary>Момент Mx, кН·м.</summary>
    public string Mx { get; init; } = "";
    /// <summary>Момент My, кН·м.</summary>
    public string My { get; init; } = "";
    /// <summary>Проходит ли сочетание.</summary>
    public bool Passed { get; init; }
    /// <summary>Текст результата проверки.</summary>
    public string PassedText { get; init; } = "";
    /// <summary>Запас по прочности η.</summary>
    public string Utilization { get; init; } = "";
    /// <summary>Определяющий критерий.</summary>
    public string Governing { get; init; } = "";
}

/// <summary>Разбор JSON результата подбора и отображаемые строки представления.</summary>
public sealed class RebarDesignResultVM : ViewModelBase
{
    const double Cm2 = 1e4;
    readonly Brush OkBrush = new SolidColorBrush(Color.FromArgb(70, 80, 180, 80));
    readonly Brush WarnBrush = new SolidColorBrush(Color.FromArgb(70, 220, 170, 40));
    readonly Brush FailBrush = new SolidColorBrush(Color.FromArgb(60, 192, 57, 43));
    readonly Brush GrayBrush = new SolidColorBrush(Color.FromArgb(60, 140, 140, 140));

    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Заголовок результата (обозначение задачи).</summary>
    public string Title { get; }
    /// <summary>Режим раскладки: одноосный (верх/низ) или двухосный контурный.</summary>
    public string ModeText { get; }
    /// <summary>Текст статуса подбора.</summary>
    public string StatusText { get; }
    /// <summary>Кисть статуса.</summary>
    public Brush StatusBrush { get; }
    /// <summary>Причина статуса (для неуспешных результатов).</summary>
    public string Reason { get; }
    /// <summary>Есть ли причина для показа.</summary>
    public bool HasReason => !string.IsNullOrWhiteSpace(Reason);
    /// <summary>Площадь, процент армирования, Кисп и время поиска.</summary>
    public string SummaryText { get; }
    /// <summary>Номер и название определяющего сочетания.</summary>
    public string WorstCombinationText { get; }
    /// <summary>Зоны армирования.</summary>
    public ObservableCollection<RebarDesignZoneRow> Zones { get; } = [];
    /// <summary>Есть ли зоны.</summary>
    public bool HasZones => Zones.Count > 0;
    /// <summary>Проверенные сочетания.</summary>
    public ObservableCollection<RebarDesignCombinationRow> Combinations { get; } = [];
    /// <summary>Есть ли сочетания для таблицы.</summary>
    public bool HasCombinations => Combinations.Count > 0;
    /// <summary>Открыть таблицу сразу, если есть непрошедшие сочетания.</summary>
    public bool HasFailures => Combinations.Any(row => !row.Passed);
    /// <summary>Показать пояснение для неудачного варианта.</summary>
    public bool ReviewOnly => HasZones && Result.Status == RebarDesignStatus.NotPassed;
    /// <summary>Можно ли применить рекомендацию к сечению.</summary>
    public bool CanApply { get; }
    /// <summary>Зоны для эскиза.</summary>
    public IReadOnlyList<RebarDesignSketchZone> SketchZones { get; }
    /// <summary>Результат подбора для применения к сечению.</summary>
    public RebarDesignResult Result { get; }
    public string? Source { get; }
    public string SearchText { get; private set; } = "";
    public string Bars => string.Join(" · ", Result.Zones.Select(z => $"{z.Count}Ø{z.DiameterMm}"));
    public double Area => Result.TotalAreaM2 * Cm2;
    public double Mass => Result.TotalAreaM2 * 7850;
    public double Delta { get; }
    public string Worst => Combinations.FirstOrDefault(c => c.Worst) is { } c ? $"{c.Num} {c.Label}" : "";
    public string Criterion => Combinations.FirstOrDefault(c => c.Worst)?.Governing ?? "";
    public List<RebarDesignResultVM> Choices { get; } = [];

    /// <summary>Разбирает JSON обработчика и заполняет строки представления.</summary>
    /// <param name="calcResult">Сохранённый результат расчёта.</param>
    /// <param name="sectionAvailable">Найдено ли сечение задачи в проекте.</param>
    /// <param name="fallbackTitle">Подпись задачи, если в результате её нет.</param>
    public RebarDesignResultVM(CalcResult calcResult, bool sectionAvailable, string? fallbackTitle)
        : this(Read(calcResult.DataJson), sectionAvailable,
            string.IsNullOrWhiteSpace(calcResult.TaskTag) ? fallbackTitle ?? "" : calcResult.TaskTag) { }

    static RebarDesignDataDto Read(string json)
    {
        try { return JsonSerializer.Deserialize<RebarDesignDataDto>(json,JsonOptions) ?? new(); }
        catch (JsonException ex) { return new() { Error = ex.Message }; }
    }

    RebarDesignResultVM(RebarDesignDataDto data, bool sectionAvailable, string title)
    {
        var ci = CultureInfo.CurrentCulture;
        Title = title;
        Source = data.Source;
        Delta = data.DeltaPercent;
        if (data.Visited > 0)
        {
            SearchText = (data.Status == "ok" ? Loc.S(data.Optimal ? "RebarDesignOptimal" : "RebarDesignBest") + " " : "")
                + string.Format(Loc.S("RebarDesignStats"),data.VariantsChecked,data.Unresolved)
                + " " + string.Format(Loc.S("RebarDesignRejectCounts"),data.GeometryRejected,data.BoundRejected)
                + (data.BudgetExhausted && data.Status == "ok" ? " " + Loc.S("RebarDesignBudgetHit") : "");
        }
        foreach (var alternative in data.Alternatives)
        {
            alternative.VariantsChecked = data.VariantsChecked;
            alternative.ElapsedMs = data.ElapsedMs;
            alternative.Source = data.Source;
            alternative.Visited = data.Visited;
            alternative.GeometryRejected = data.GeometryRejected;
            alternative.BoundRejected = data.BoundRejected;
            alternative.Unresolved = data.Unresolved;
            alternative.BudgetExhausted = data.BudgetExhausted;
            alternative.Optimal = Choices.Count == 0 && data.Optimal;
            var choice = new RebarDesignResultVM(alternative,
                sectionAvailable && data.Status == "ok",Title);
            if (Choices.Count != 0) choice.SearchText = string.Format(Loc.S("RebarDesignStats"),data.VariantsChecked,data.Unresolved);
            Choices.Add(choice);
        }
        var status = ParseStatus(data.Status);
        var zones = new List<RebarDesignZoneResult>();
        foreach (var zone in data.Zones)
        {
            if (ParseKind(zone.Kind) is not { } kind) continue;
            zones.Add(new RebarDesignZoneResult(kind, zone.Count, zone.DiameterMm, zone.AreaM2,
                [.. zone.Positions.Select(point => (point.X, point.Y))],
                zone.CenterCoordinateM, zone.ClearSpacingM) { Row = zone.Row, RowGapM = zone.RowGapM });
        }

        var combinations = new List<RebarDesignCombinationResult>();
        foreach (var combination in (data.Combinations.Count > 0 ? data.Combinations : data.Rows)
                     .OrderBy(combination => combination.Index))
        {
            combinations.Add(new RebarDesignCombinationResult(combination.Index, combination.Label ?? "",
                combination.N, combination.Mx, combination.My, combination.Passed, combination.Utilization,
                ParseGoverning(combination.Governing)));
            Combinations.Add(new RebarDesignCombinationRow
            {
                Worst = combination.Index == data.WorstCombinationIndex,
                Num = (combination.Index + 1).ToString(ci),
                Label = combination.Label ?? "",
                N = combination.N.ToString("F2", ci),
                Mx = combination.Mx.ToString("F2", ci),
                My = combination.My.ToString("F2", ci),
                Passed = combination.Passed,
                PassedText = Loc.S(combination.Passed ? "RebarDesignResultYes" : "RebarDesignResultNo"),
                Utilization = UtilizationText(combination.Utilization, ci),
                Governing = GoverningText(combination.Governing),
            });
        }

        Result = new RebarDesignResult
        {
            Status = status, ExplicitPositions = data.ExplicitPositions, Optimal = data.Optimal,
            Unresolved = data.Unresolved, BudgetExhausted = data.BudgetExhausted,
            Reason = string.IsNullOrWhiteSpace(data.Reason) ? data.Error : data.Reason,
            Zones = zones,
            TotalAreaM2 = data.TotalAreaM2,
            Percent = data.Percent,
            Utilization = data.Utilization,
            WorstCombinationIndex = data.WorstCombinationIndex,
            Combinations = combinations,
            VariantsChecked = data.VariantsChecked,
            Elapsed = TimeSpan.FromMilliseconds(data.ElapsedMs),
            IsBiaxial = data.IsBiaxial,
            CoverM = data.CoverM,
        };

        Reason = Result.Reason ?? "";
        ModeText = zones.Count == 0 ? "" : Loc.S(zones.Count == 1 && zones[0].Kind == RebarDesignZoneKind.Corner
            ? "RebarDesignPolar" : zones.Any(z => z.Kind == RebarDesignZoneKind.Corner)
            ? "RebarDesignModeBiaxial" : "RebarDesignModeUniaxial");
        StatusText = Loc.S(status switch
        {
            RebarDesignStatus.Ok => "RebarDesignStatusOk",
            RebarDesignStatus.NotPassed => "RebarDesignStatusNotPassed",
            RebarDesignStatus.NotApplicable => "RebarDesignStatusNotApplicable",
            _ => "RebarDesignStatusError",
        });
        StatusBrush = status switch
        {
            RebarDesignStatus.Ok => OkBrush,
            RebarDesignStatus.NotPassed => WarnBrush,
            RebarDesignStatus.NotApplicable => GrayBrush,
            _ => FailBrush,
        };

        string worst = Loc.S("RebarDesignResultNoWorst");
        if (Result.WorstCombinationIndex is { } worstIndex)
        {
            string label = combinations.FirstOrDefault(combination => combination.Index == worstIndex)?.Label ?? "";
            worst = (worstIndex + 1).ToString(ci)
                + (string.IsNullOrWhiteSpace(label) ? "" : $" — {label}");
        }

        WorstCombinationText = string.Format(ci, Loc.S("RebarDesignGoverningSummary"), worst);
        SummaryText = zones.Count == 0 ? "" : string.Format(ci, Loc.S("RebarDesignResultSummaryFormat"),
            (Result.TotalAreaM2 * Cm2).ToString("F2", ci),
            Result.Percent.ToString("F2", ci),
            Result.IsBiaxial && Result.CoverM > 0 ? string.Format(ci, Loc.S("RebarDesignAxisDistance"), Result.CoverM * 1000.0) : "",
            UtilizationText(Result.Utilization, ci),
            Result.VariantsChecked.ToString(ci),
            Result.Elapsed.TotalMilliseconds.ToString("F0", ci));

        foreach (var zone in zones)
        {
            Zones.Add(new RebarDesignZoneRow
            {
                Face = zone.Kind == RebarDesignZoneKind.Corner && zone.CenterCoordinateM.HasValue
                    ? Loc.S("RebarDesignPolar") : FaceText(zone.Kind) + (zone.Row > 1 ? $" · {zone.Row}" : ""),
                RowGap = zone.RowGapM is double gap ? (gap*1000).ToString("0.#",ci) : "",
                Coordinate = zone.CenterCoordinateM is { } center
                    ? $"{(zone.Kind == RebarDesignZoneKind.Corner ? "R" : zone.Kind is RebarDesignZoneKind.EdgeLeft or RebarDesignZoneKind.EdgeRight ? "X" : "Y")} = {center * 1000:0.##}"
                    : Loc.S("RebarDesignValueNone"),
                Count = zone.Count.ToString(ci),
                Diameter = zone.DiameterMm.ToString(ci),
                Area = (zone.AreaM2 * Cm2).ToString("F2", ci),
                Spacing = zone.ClearSpacingM is { } spacing
                    ? (spacing * 1000.0).ToString("F0", ci)
                    : Loc.S("RebarDesignValueNone"),
            });
        }

        SketchZones = [.. zones.Select(zone => new RebarDesignSketchZone(
            $"{zone.Count}⌀{zone.DiameterMm}", zone.DiameterMm / 1000.0, zone.Positions))];

        CanApply = sectionAvailable && HasZones && status == RebarDesignStatus.Ok && !HasFailures;
    }

    /// <summary>Код статуса JSON → перечисление; неизвестное — ошибка.</summary>
    static RebarDesignStatus ParseStatus(string? status) => status switch
    {
        "ok" => RebarDesignStatus.Ok,
        "not_passed" => RebarDesignStatus.NotPassed,
        "not_applicable" => RebarDesignStatus.NotApplicable,
        _ => RebarDesignStatus.Error,
    };

    /// <summary>Код зоны JSON (camelCase) → перечисление; неизвестное — null.</summary>
    static RebarDesignZoneKind? ParseKind(string? kind) => kind switch
    {
        "corner" => RebarDesignZoneKind.Corner,
        "edgeTop" => RebarDesignZoneKind.EdgeTop,
        "edgeBottom" => RebarDesignZoneKind.EdgeBottom,
        "edgeLeft" => RebarDesignZoneKind.EdgeLeft,
        "edgeRight" => RebarDesignZoneKind.EdgeRight,
        _ => null,
    };

    /// <summary>Код критерия JSON → перечисление; неизвестное — <see cref="RebarDesignGoverning.None"/>.</summary>
    static RebarDesignGoverning ParseGoverning(string? governing) => governing switch
    {
        "concrete" => RebarDesignGoverning.Concrete,
        "rebar" => RebarDesignGoverning.Rebar,
        "stability" => RebarDesignGoverning.Stability,
        _ => RebarDesignGoverning.None,
    };

    /// <summary>Название грани зоны.</summary>
    static string FaceText(RebarDesignZoneKind kind) => Loc.S(kind switch
    {
        RebarDesignZoneKind.Corner => "RebarDesignZoneCorner",
        RebarDesignZoneKind.EdgeTop => "RebarDesignZoneEdgeTop",
        RebarDesignZoneKind.EdgeBottom => "RebarDesignZoneEdgeBottom",
        RebarDesignZoneKind.EdgeLeft => "RebarDesignZoneEdgeLeft",
        _ => "RebarDesignZoneEdgeRight",
    });

    /// <summary>Название определяющего критерия.</summary>
    static string GoverningText(string? governing) => Loc.S(governing switch
    {
        "concrete" => "RebarDesignGoverningConcrete",
        "rebar" => "RebarDesignGoverningRebar",
        "stability" => "RebarDesignGoverningStability",
        _ => "RebarDesignGoverningNone",
    });

    /// <summary>Запас η; бесконечный или сверхбольшой — «∞».</summary>
    static string UtilizationText(double utilization, CultureInfo culture) =>
        double.IsFinite(utilization) && utilization < 1e9 ? utilization.ToString("F3", culture) : "∞";
}

/// <summary>DTO результата подбора: camelCase JSON обработчиков <c>rebar_design</c>.</summary>
sealed class RebarDesignDataDto
{
    public List<RebarDesignDataDto> Alternatives { get; init; } = [];
    public string? Source { get; set; }
    public bool ExplicitPositions { get; init; }
    public bool Optimal { get; set; }
    public bool BudgetExhausted { get; set; }
    public int Unresolved { get; set; }
    public long Visited { get; set; }
    public long GeometryRejected { get; set; }
    public long BoundRejected { get; set; }
    public double DeltaPercent { get; init; }
    [JsonPropertyName("status")] public string? Status { get; init; }
    [JsonPropertyName("reason")] public string? Reason { get; init; }
    [JsonPropertyName("error")] public string? Error { get; init; }
    [JsonPropertyName("zones")] public List<RebarDesignZoneDto> Zones { get; init; } = [];
    [JsonPropertyName("totalAreaM2")] public double TotalAreaM2 { get; init; }
    [JsonPropertyName("percent")] public double Percent { get; init; }
    [JsonPropertyName("utilization")] public double Utilization { get; init; }
    [JsonPropertyName("worstCombinationIndex")] public int? WorstCombinationIndex { get; init; }
    [JsonPropertyName("combinations")] public List<RebarDesignCombinationDto> Combinations { get; init; } = [];
    [JsonPropertyName("rows")] public List<RebarDesignCombinationDto> Rows { get; init; } = [];
    [JsonPropertyName("variantsChecked")] public int VariantsChecked { get; set; }
    [JsonPropertyName("elapsedMs")] public double ElapsedMs { get; set; }
    [JsonPropertyName("isBiaxial")] public bool IsBiaxial { get; init; }
    [JsonPropertyName("coverM")] public double CoverM { get; init; }
}

/// <summary>DTO зоны раскладки.</summary>
sealed class RebarDesignZoneDto
{
    public int Row { get; init; } = 1;
    public double? RowGapM { get; init; }
    [JsonPropertyName("kind")] public string? Kind { get; init; }
    [JsonPropertyName("count")] public int Count { get; init; }
    [JsonPropertyName("diameterMm")] public int DiameterMm { get; init; }
    [JsonPropertyName("areaM2")] public double AreaM2 { get; init; }
    [JsonPropertyName("positions")] public List<RebarDesignPointDto> Positions { get; init; } = [];
    [JsonPropertyName("centerCoordinateM")] public double? CenterCoordinateM { get; init; }
    [JsonPropertyName("clearSpacingM")] public double? ClearSpacingM { get; init; }
}

/// <summary>DTO координаты центра стержня.</summary>
sealed class RebarDesignPointDto
{
    [JsonPropertyName("x")] public double X { get; init; }
    [JsonPropertyName("y")] public double Y { get; init; }
}

/// <summary>DTO проверки одного сочетания (единый контракт <c>combinations</c> и <c>rows</c>).</summary>
sealed class RebarDesignCombinationDto
{
    [JsonPropertyName("index")] public int Index { get; init; }
    [JsonPropertyName("label")] public string? Label { get; init; }
    [JsonPropertyName("n")] public double N { get; init; }
    [JsonPropertyName("mx")] public double Mx { get; init; }
    [JsonPropertyName("my")] public double My { get; init; }
    [JsonPropertyName("passed")] public bool Passed { get; init; }
    [JsonPropertyName("utilization")] public double Utilization { get; init; }
    [JsonPropertyName("governing")] public string? Governing { get; init; }
}
