using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CScore;
using CScore.Fem;
using CScore.Import;
using CScore.PlateRebar;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Что показывает мозаика.</summary>
public enum PlateRebarMosaicSourceKind
{
   None, Selected, Assigned, Difference, SelectedBars, AssignedBars, DifferenceBars, Forces, Utilization,
   /// <summary>Раскладка армирования OpenCS (фон + зоны конструктивных элементов).</summary>
   Layout,
   /// <summary>Раскладка OpenCS минус подобранная арматура.</summary>
   LayoutDifference,
   /// <summary>Коэффициент постели C1 упругого основания пластин (из ГУ КЭ схемы).</summary>
   Foundation,
   /// <summary>Жёсткости пружин узлов сетки, средние по узлам пластинчатого КЭ (переменное основание импорта).</summary>
   Springs,
   /// <summary>Результат расчёта постановки схемы (OpenSees, CSfea): перемещения на сетке схемы.</summary>
   Analysis,
   /// <summary>Ширина раскрытия трещин из пакета ПС2 слоистой пластины по набору усилий схемы.</summary>
   BatchCracks,
}

/// <summary>Пункт списка источников мозаики.</summary>
public sealed record PlateRebarMosaicSourceOption(PlateRebarMosaicSourceKind Kind, string Label);

/// <summary>Пункт второго списка мозаики: набор усилий (<see cref="ForceSet"/>) или проверка
/// (<see cref="PlateRebarMosaicVM.CheckInfo"/>).</summary>
public sealed record PlateRebarMosaicSubjectOption(object Subject, string Label);

/// <summary>Пункт списка компонент мозаики. <paramref name="Component"/> — <see cref="PlateRebarMosaicComponent"/>,
/// <see cref="BarRebarComponent"/>, <see cref="ShellForceComponent"/>, <see cref="BarForceComponent"/> или ключ
/// источника армирования проверки.</summary>
public sealed record PlateRebarMosaicComponentOption(object Component, string Label);

/// <summary>Пункт списка «какую строку КЭ показывать».</summary>
public sealed record PlateRebarMosaicAggregateOption(ForceRowAggregate Aggregate, string Label);

/// <summary>Строка легенды мозаики: цвет, диапазон и число КЭ.</summary>
public sealed record PlateRebarMosaicLegendItem(Brush Brush, string Label, int Count);

/// <summary>Подпись значения КЭ мозаики: текст, цвет, признак отказа, число (для отбора экстремумов), стержень ли.</summary>
public sealed record MosaicValueLabel(string Tag, string Text, Color Color, bool Failure, double Value, bool Bar);

/// <summary>Раскраска КЭ: цвет по тегу КЭ; КЭ без данных в словарь не попадают.</summary>
/// <param name="Bars">Раскрашены стержни (иначе — пластины).</param>
public sealed record PlateRebarMosaicColoring(IReadOnlyDictionary<string, Color> ColorByTag, bool Bars = false)
{
   /// <summary>Раскрашены и пластины, и стержни (<see cref="ColorByTag"/> — по тегам тех и других).</summary>
   public bool Both { get; init; }
}

/// <summary>
/// Настройки и легенда мозаики по КЭ (общие для 3D-вида схемы и редактора пластинчатого КонЭ):
/// армирование пластин (ASP и RBT ЛИРЫ, раскладка OpenCS) и стержней (ASP), импортированные усилия наборов схемы, коэффициент
/// использования из результата проверки по КЭ, коэффициент постели C1 пластин. Вид, компонента, пороги шкалы.
/// </summary>
public sealed class PlateRebarMosaicVM : ViewModelBase
{
   /// <summary>Цвет КЭ, где программа-источник не смогла подобрать арматуру либо проверка не прошла
   /// без конечного коэффициента.</summary>
   public static Color FailureColor => Colors.Black;
   /// <summary>Цвет КЭ, не проверенных проверкой (нет усилий, сечения, армирования).</summary>
   public static Color NotCheckedColor => Color.FromRgb(150, 120, 170);
   /// <summary>Цвет полосы «0».</summary>
   public static Color ZeroColor => Color.FromRgb(250, 250, 250);

   /// <summary>Пороги шкалы коэффициента использования по умолчанию.</summary>
   public static IReadOnlyList<double> UtilizationThresholds { get; } = [0.25, 0.5, 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 2.0];

   const int FailedWithoutUtilization = 1, NotChecked = 2, CrackWithoutRebar = 3, NotConverged = 4;

   /// <summary>Компоненты мозаики пакета ПС2: наибольшая acrc КЭ и Кисп = acrc/acrc,ult.</summary>
   const string BatchAcrcComponent = "batch_acrc", BatchUtilComponent = "batch_util";

   /// <summary>Компонента мозаики упругого основания (единственная).</summary>
   const string FoundationComponent = "C1";

   internal enum Palette { Rebar, Difference, Forces, Utilization }

   static readonly Color[] SequentialStops =
   [
      Color.FromRgb(49, 54, 149), Color.FromRgb(69, 117, 180), Color.FromRgb(116, 173, 209),
      Color.FromRgb(171, 217, 233), Color.FromRgb(254, 224, 144), Color.FromRgb(253, 174, 97),
      Color.FromRgb(244, 109, 67), Color.FromRgb(215, 48, 39), Color.FromRgb(165, 0, 38),
   ];
   static readonly Color[] DeficitStops = [Color.FromRgb(165, 0, 38), Color.FromRgb(252, 187, 161)];
   static readonly Color[] ReserveStops = [Color.FromRgb(199, 233, 192), Color.FromRgb(0, 109, 44)];
   static readonly Color[] NegativeForceStops = [Color.FromRgb(49, 54, 149), Color.FromRgb(171, 217, 233)];
   static readonly Color[] PositiveForceStops = [Color.FromRgb(254, 224, 144), Color.FromRgb(165, 0, 38)];
   static readonly Color[] PassedStops = [Color.FromRgb(26, 152, 80), Color.FromRgb(166, 217, 106), Color.FromRgb(254, 224, 139)];
   static readonly Color[] NotPassedStops = [Color.FromRgb(244, 109, 67), Color.FromRgb(128, 0, 38)];

   /// <summary>Проверка схемы с результатом по КЭ.</summary>
   /// <param name="Check">Проверка.</param>
   /// <param name="Label">Имя в списке.</param>
   /// <param name="LoadJson">Чтение <c>DataJson</c> результата (по требованию: он может быть большим).</param>
   /// <param name="LoadRows">Чтение строк результата с номерами КЭ (по требованию).</param>
   public sealed record CheckInfo(FemCheck Check, string Label, Func<string?> LoadJson,
      Func<IReadOnlyList<FemCheckRowResult>> LoadRows);

   /// <summary>Пакет ПС2 слоистой пластины по набору усилий схемы с результатом.</summary>
   /// <param name="LoadJson">Чтение <c>DataJson</c> последнего результата пакета.</param>
   public sealed record BatchInfo(CalcTask Task, string Label, int ResultId, Func<string?> LoadJson);

   /// <summary>Постановка расчёта схемы с результатом.</summary>
   public sealed record AnalysisInfo(FemAnalysis Analysis, string Label)
   {
      /// <summary>Ключ результата: новый расчёт постановки — новый результат.</summary>
      public string Key => $"{Analysis.Id}:{Analysis.ResultId}";
   }

   /// <summary>Значения мозаики на КЭ и то, как их красить.</summary>
   sealed record Field(
      Dictionary<string, PlateRebarValue> Values, bool Bars, bool Diverging, Palette Palette,
      IReadOnlyList<double>? DefaultThresholds = null)
   {
      /// <summary>Значения и пластин, и стержней.</summary>
      public bool Both { get; init; }
      /// <summary>Категории вместо шкалы: значение — номер категории (цвет и подпись); null — шкала.</summary>
      public IReadOnlyList<(Color Color, string Label)>? Categories { get; init; }
   }

   readonly Action<string>? _warn;
   IPlateRebarFieldSource? _selected, _assigned, _layout;
   IBarRebarFieldSource? _selectedBars, _assignedBars;
   string? _selectedFile, _assignedFile;
   IReadOnlyDictionary<string, double> _thicknessByTag = new Dictionary<string, double>();
   IReadOnlyDictionary<string, double> _foundationC1 = new Dictionary<string, double>();
   IReadOnlyDictionary<string, double[]> _springsByElem = new Dictionary<string, double[]>();
   IReadOnlyList<ForceSet> _forceSets = [];
   IReadOnlyList<CheckInfo> _checks = [];
   IReadOnlyList<AnalysisInfo> _analyses = [];
   IReadOnlyList<BatchInfo> _batches = [];
   (int ResultId, ShellSlsBatchCrackMap Map)? _batchMap;
   readonly Dictionary<string, FemResult.FemResultLayer?> _resultLayers = new(StringComparer.Ordinal);
   readonly Dictionary<int, IReadOnlyList<FemCheckElementResult>> _checkResults = [];
   readonly Dictionary<int, IReadOnlyList<FemCheckRowResult>> _checkRows = [];
   PlateRebarMosaicScale? _scale;
   Color[] _bandColors = [];
   readonly Dictionary<string, string> _thresholdsByKey = [];
   Field? _field;
   /// <summary>Теги стержней последней раскраски: у поля «и пластины, и стержни» значения в одном словаре.</summary>
   HashSet<string> _barTagSet = [];
   /// <summary>Значения стержней своим списком (эпюры выключены) и их шкала; null — стержни идут по основному полю.</summary>
   Dictionary<string, double>? _barLabelValues;
   PlateRebarMosaicScale? _barLabelScale;

   /// <summary>Настройки изменились — раскраску нужно пересчитать.</summary>
   public event EventHandler? Changed;

   /// <param name="warn">Куда сообщать об ошибках чтения файлов.</param>
   public PlateRebarMosaicVM(Action<string>? warn = null)
   {
      _warn = warn;
      AggregateOptions =
      [
         new(ForceRowAggregate.MaxAbs, Loc.S("MosaicAggregateMaxAbs")),
         new(ForceRowAggregate.Max, Loc.S("MosaicAggregateMax")),
         new(ForceRowAggregate.Min, Loc.S("MosaicAggregateMin")),
      ];
      _selectedAggregate = AggregateOptions[0];
   }

   /// <summary>Показывать только мозаики пластин (редактор пластинчатого элемента).</summary>
   public bool ShellOnly { get; init; }

   /// <summary>Теги КЭ, которыми ограничен вид; наборы усилий без строк по этим КЭ не предлагаются.
   /// Null — вся схема.</summary>
   public IReadOnlySet<string>? ScopeTags { get; set; }

   /// <summary>Отбор проверок для списка; null — все проверки схемы.</summary>
   public Func<FemCheck, bool>? CheckFilter { get; set; }

   public IReadOnlyList<PlateRebarMosaicSourceOption> SourceOptions { get; private set; } = [];
   public IReadOnlyList<PlateRebarMosaicSubjectOption> SubjectOptions { get; private set; } = [];
   public IReadOnlyList<PlateRebarMosaicComponentOption> ComponentOptions { get; private set; } = [];
   public IReadOnlyList<PlateRebarMosaicAggregateOption> AggregateOptions { get; }
   public IReadOnlyList<PlateRebarMosaicLegendItem> Legend { get; private set; } = [];

   /// <summary>Есть что показывать: файлы армирования, наборы усилий по КЭ или результаты проверок.</summary>
   public bool HasData => SourceOptions.Count > 1;

   PlateRebarMosaicSourceKind Kind => SelectedSource?.Kind ?? PlateRebarMosaicSourceKind.None;

   /// <summary>Нужен второй список — набор усилий или проверка.</summary>
   public bool HasSubject => Kind is PlateRebarMosaicSourceKind.Forces or PlateRebarMosaicSourceKind.Utilization
      or PlateRebarMosaicSourceKind.Analysis or PlateRebarMosaicSourceKind.BatchCracks;

   /// <summary>Нужен выбор строки КЭ (усилия: у КЭ в наборе может быть несколько строк).</summary>
   public bool HasAggregate => Kind == PlateRebarMosaicSourceKind.Forces;

   /// <summary>У мозаики есть значения по сечениям стержней — можно рисовать эпюры на схеме
   /// (усилия стержней, подобранная арматура стержней).</summary>
   public bool HasBarDiagrams => !ShellOnly && (SelectedComponent?.Component is BarForceComponent or BarRebarComponent
      || Kind == PlateRebarMosaicSourceKind.Utilization && SelectedSubject?.Subject is CheckInfo c && !FemCheckContext.IsPlate(c.Check)
      || ResultBarForce != null || ResultBarStiffness != null || ResultBarCrack != null);

   /// <summary>
   /// Направление ординат эпюры на стержне, если его задаёт мозаика (усилия результата расчёта — по местным осям
   /// расчёта; жёсткости и ширина раскрытия — вдоль местной Ez); null — по плоскости <see cref="BarProfiles"/> (местные
   /// оси ЛИРЫ).
   /// </summary>
   public System.Windows.Media.Media3D.Vector3D? BarDiagramAxis(string barTag) =>
      ActiveResult is not { } result ? null
      : ResultBarForce is { } c ? result.BarDiagramAxis(barTag, c)
      : ResultBarStiffness != null || ResultBarCrack != null ? result.BarDiagramAxis(barTag, FemForceComponent.N)
      : null;

   // ------------------------------------------------------------ ширина раскрытия трещин стержней результата CSfea

   /// <summary>Выбранная ширина раскрытия стержней своим списком; null — не выбрана.</summary>
   public FemCsfeaBarCrack? ResultBarCrack =>
      !ShellOnly && Kind == PlateRebarMosaicSourceKind.Analysis && ActiveResult != null
      && _selectedBarComponent?.Component is FemCsfeaBarCrack c ? c : null;

   /// <summary>Ширина раскрытия стержней показанного фрагмента в точках i, ½, j, мм (подсказка, раскраска).</summary>
   readonly Dictionary<string, (double I, double M, double J)> _barCrackValues = new(StringComparer.Ordinal);

   /// <summary>Ширина раскрытия стержней досчитывается в фоне — пометка в легенде.</summary>
   bool _barComputing;

   // Пункты ширины раскрытия стержней в списке построены (показан шаг вида N или NL, не огибающая).
   bool _barCrackListed;

   // ------------------------------------------------------------ жёсткости КЭ результата CSfea

   FemCsfeaStiffnessMode _stiffnessMode = FemCsfeaStiffnessMode.Secant;

   /// <summary>Режим мозаик и эпюр жёсткостей: E₀ | E | E/E₀ (общий для пластин и стержней).</summary>
   public IReadOnlyList<FemCsfeaOption<FemCsfeaStiffnessMode>> StiffnessModeOptions { get; } =
   [
      new(FemCsfeaStiffnessMode.Initial, "E₀"), new(FemCsfeaStiffnessMode.Secant, "E"), new(FemCsfeaStiffnessMode.Ratio, "E/E₀"),
   ];

   public FemCsfeaOption<FemCsfeaStiffnessMode> SelectedStiffnessMode
   {
      get => StiffnessModeOptions.First(o => o.Value == _stiffnessMode);
      set
      {
         if (value == null || value.Value == _stiffnessMode) return;
         _stiffnessMode = value.Value;
         OnPropertyChanged();
         // Подписи пунктов — с единицей режима.
         RefreshComponents();
         OnPropertyChanged(nameof(ThresholdsText));
         RaiseChanged();
      }
   }

   /// <summary>Показана жёсткость (пластин основным списком или стержней своим) — виден выбор режима.</summary>
   public bool HasStiffnessMode => Kind == PlateRebarMosaicSourceKind.Analysis
      && (SelectedComponent?.Component is FemCsfeaStiffness || ResultBarStiffness != null);

   /// <summary>Выбранная жёсткость стержней результата (своим списком); null — не выбрана.</summary>
   public FemCsfeaStiffness? ResultBarStiffness =>
      !ShellOnly && Kind == PlateRebarMosaicSourceKind.Analysis && ActiveResult != null
      && _selectedBarComponent?.Component is FemCsfeaStiffness q ? q : null;

   /// <summary>
   /// Глобальная настройка расчёта: значение КЭ стержня в мозаике жёсткости — среднее по длине (true), иначе наименьшее;
   /// задаёт AppViewModel (<see cref="Utilites.CalcSettings.CsfeaBarStiffnessMean"/>).
   /// </summary>
   public static Func<bool> BarStiffnessMeanSetting { get; set; } = () => false;

   static bool BarStiffnessMean => BarStiffnessMeanSetting();

   // Пункты жёсткостей в списках построены (у показанного шага есть блок жёсткостей).
   bool _stiffnessListed;

   /// <summary>Жёсткости стержней показанного фрагмента в точках i, ½, j (подсказка наведения, раскраска).</summary>
   readonly Dictionary<string, (double I, double M, double J)> _barStiffnessValues = new(StringComparer.Ordinal);

   // ------------------------------------------------------------ усилия стержней результата — свой список

   /// <summary>Пункт «нет» списка усилий стержней результата.</summary>
   static readonly object NoBarForce = "—";

   /// <summary>Усилия стержней результата расчёта: «—» и N…Mz; пусто — у результата нет усилий стержней.</summary>
   public IReadOnlyList<PlateRebarMosaicComponentOption> BarComponentOptions { get; private set; } = [];

   /// <summary>Список усилий стержней виден: показан результат с усилиями стержней.</summary>
   public bool HasBarComponents => BarComponentOptions.Count > 0;

   PlateRebarMosaicComponentOption? _selectedBarComponent;
   /// <summary>
   /// Усилие стержней результата: эпюры на стержнях поверх величины основного списка (она красит пластины);
   /// «—» — эпюр нет.
   /// </summary>
   public PlateRebarMosaicComponentOption? SelectedBarComponent
   {
      get => _selectedBarComponent;
      set
      {
         if (Equals(_selectedBarComponent, value)) return;
         _selectedBarComponent = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(HasBarDiagrams));
         OnPropertyChanged(nameof(HasStiffnessMode));
         RaiseChanged();
      }
   }

   /// <summary>Выбранное усилие стержней результата; null — не выбрано или показан не результат.</summary>
   public FemForceComponent? ResultBarForce =>
      !ShellOnly && Kind == PlateRebarMosaicSourceKind.Analysis && ActiveResult != null
      && _selectedBarComponent?.Component is FemForceComponent c ? c : null;

   void RefreshBarComponents()
   {
      object? previous = _selectedBarComponent?.Component;
      bool stiffness = ActiveResult is { HasStiffness: true };
      _barCrackListed = ActiveResult is { HasBarCrackWidths: true };
      BarComponentOptions = !ShellOnly && Kind == PlateRebarMosaicSourceKind.Analysis && ActiveResult is { HasBarForces: true }
         ? [new(NoBarForce, Loc.S("MosaicResultNoBarForce")),
            .. Enum.GetValues<FemForceComponent>().Select(c => new PlateRebarMosaicComponentOption(c,
               string.Format(Loc.S("MosaicResultBarForce"), c, FemResult.FemResultLayer.Unit(c), Loc.S($"MosaicResultBarForceMeaning{c}")))),
            .. (stiffness ? FemCsfeaStiffnessValues.BarQuantities : []).Select(q => new PlateRebarMosaicComponentOption(q,
               FemResult.FemResultLayer.StiffnessLabel(q, _stiffnessMode))),
            .. (_barCrackListed ? Enum.GetValues<FemCsfeaBarCrack>() : []).Select(c => new PlateRebarMosaicComponentOption(c,
               FemResult.FemResultLayer.BarCrackLabel(c == FemCsfeaBarCrack.Short)))]
         : [];
      previous ??= DefaultBarBending();
      _selectedBarComponent = BarComponentOptions.FirstOrDefault(o => Equals(o.Component, previous)) ?? BarComponentOptions.FirstOrDefault();
      OnPropertyChanged(nameof(BarComponentOptions));
      OnPropertyChanged(nameof(HasBarComponents));
      OnPropertyChanged(nameof(SelectedBarComponent));
      OnPropertyChanged(nameof(HasBarDiagrams));
      OnPropertyChanged(nameof(HasStiffnessMode));
   }

   /// <summary>
   /// Усилие стержней при первом показе результата схемы только из стержней (балка, рама): изгибающий момент той
   /// плоскости, где он больше по модулю, — чтобы эпюра была видна сразу. У схемы с пластинами — без эпюр (null).
   /// </summary>
   object? DefaultBarBending()
   {
      if (ActiveResult is not { HasBarForces: true } layer || layer.Mesh.Shells.Count > 0) return null;
      double Peak(FemForceComponent c) => layer.Mesh.Bars
         .Select(b => layer.BarEndValues(b.Tag, c) is { } e ? Math.Max(Math.Abs(e.I), Math.Abs(e.J)) : 0)
         .DefaultIfEmpty(0).Max();
      return Peak(FemForceComponent.Mz) >= Peak(FemForceComponent.My) ? FemForceComponent.Mz : FemForceComponent.My;
   }

   /// <summary>Концевые значения выбранного усилия по стержням показанного фрагмента (подсказка наведения).</summary>
   readonly Dictionary<string, (double I, double J)> _barForceValues = new(StringComparer.Ordinal);

   /// <summary>Легенда стержней, окрашенных усилием своего списка (эпюры выключены); пусто — не окрашены.</summary>
   public IReadOnlyList<PlateRebarMosaicLegendItem> BarLegend { get; private set; } = [];
   public string BarLegendTitle { get; private set; } = "";
   public bool HasBarLegend => BarLegend.Count > 0;

   void SetBarLegend(IReadOnlyList<PlateRebarMosaicLegendItem> legend, string title)
   {
      BarLegend = legend;
      BarLegendTitle = title;
      OnPropertyChanged(nameof(BarLegend));
      OnPropertyChanged(nameof(BarLegendTitle));
      OnPropertyChanged(nameof(HasBarLegend));
   }

   /// <summary>
   /// Усилие стержней своим списком при выключенных эпюрах — мозаикой стержней по своей шкале (наибольший по модулю
   /// конец КЭ) и своей легендой; пластины остаются окрашены величиной основного списка.
   /// </summary>
   PlateRebarMosaicColoring WithResultBarColors(PlateRebarMosaicColoring coloring)
   {
      if (!ShowBarDiagrams && ResultBarStiffness != null && _barStiffnessValues.Count > 0) return WithBarStiffnessColors(coloring);
      if (!ShowBarDiagrams && ResultBarCrack != null && _barCrackValues.Count > 0)
         return WithBarPointColors(coloring, _barCrackValues.ToDictionary(kv => kv.Key,
               kv => Math.Max(kv.Value.I, Math.Max(kv.Value.M, kv.Value.J)), StringComparer.Ordinal),
            string.Format(Loc.S(ActiveResult is { BarCrackByStrains: true } ? "MosaicResultBarCrackLegendTitle"
               : "MosaicResultBarCrackSimplifiedLegendTitle"), _selectedBarComponent!.Label));
      if (ShowBarDiagrams || ResultBarForce == null || _barForceValues.Count == 0)
      {
         SetBarLegend([], "");
         return coloring;
      }
      var values = _barForceValues.ToDictionary(kv => kv.Key,
         kv => Math.Abs(kv.Value.J) > Math.Abs(kv.Value.I) ? kv.Value.J : kv.Value.I, StringComparer.Ordinal);
      double min = values.Values.Min(), max = values.Values.Max();
      var scale = PlateRebarMosaicScale.Auto(values.Values.ToList(), diverging: true);
      (_barLabelValues, _barLabelScale) = (values, scale);
      var colors = BandColors(scale, Palette.Forces);
      var counts = new int[scale.Bands.Count];
      var byTag = new Dictionary<string, Color>(coloring.ColorByTag, StringComparer.Ordinal);
      foreach (var (tag, v) in values)
      {
         int b = scale.BandOf(v);
         counts[b]++;
         byTag[tag] = colors[b];
      }
      var legend = new List<PlateRebarMosaicLegendItem>();
      for (int i = scale.Bands.Count - 1; i >= 0; i--)
         legend.Add(new(Freeze(colors[i]), BandLabel(scale.Bands[i], min, max), counts[i]));
      SetBarLegend(legend, string.Format(Loc.S("MosaicResultBarLegendTitle"), _selectedBarComponent!.Label));
      return new PlateRebarMosaicColoring(byTag, coloring.Bars) { Both = true };
   }

   /// <summary>
   /// Жёсткость стержней своим списком при выключенных эпюрах — мозаикой стержней: значение КЭ — наименьшее по точкам или
   /// среднее по длине (<see cref="BarStiffnessMean"/>), шкала последовательная, своя легенда.
   /// </summary>
   PlateRebarMosaicColoring WithBarStiffnessColors(PlateRebarMosaicColoring coloring)
   {
      bool mean = BarStiffnessMean;
      var values = _barStiffnessValues.ToDictionary(kv => kv.Key, kv => FemCsfeaStiffnessValues.Aggregate(kv.Value, mean),
         StringComparer.Ordinal);
      return WithBarPointColors(coloring, values, string.Format(Loc.S("MosaicResultBarStiffnessLegendTitle"), _selectedBarComponent!.Label,
         Loc.S(mean ? "MosaicBarStiffnessMean" : "MosaicBarStiffnessMin")));
   }

   /// <summary>Мозаика стержней по значению КЭ своего списка: шкала последовательная, своя легенда.</summary>
   PlateRebarMosaicColoring WithBarPointColors(PlateRebarMosaicColoring coloring, Dictionary<string, double> values, string title)
   {
      double min = values.Values.Min(), max = values.Values.Max();
      var scale = PlateRebarMosaicScale.Auto(values.Values.ToList(), diverging: false);
      (_barLabelValues, _barLabelScale) = (values, scale);
      var colors = BandColors(scale, Palette.Rebar);
      var counts = new int[scale.Bands.Count];
      var byTag = new Dictionary<string, Color>(coloring.ColorByTag, StringComparer.Ordinal);
      foreach (var (tag, v) in values)
      {
         int b = scale.BandOf(v);
         counts[b]++;
         byTag[tag] = colors[b];
      }
      var legend = new List<PlateRebarMosaicLegendItem>();
      for (int i = scale.Bands.Count - 1; i >= 0; i--)
         legend.Add(new(Freeze(colors[i]), BandLabel(scale.Bands[i], min, max), counts[i]));
      SetBarLegend(legend, title);
      return new PlateRebarMosaicColoring(byTag, coloring.Bars) { Both = true };
   }

   /// <summary>Значения выбранного усилия стержней: концы КЭ и итог строки шага.</summary>
   void UpdateResultBarForces(FemResult.FemResultLayer result, IEnumerable<string> barTags)
   {
      _barForceValues.Clear();
      _barStiffnessValues.Clear();
      _barCrackValues.Clear();
      result.BarCrackShown = ResultBarCrack != null;
      _barComputing = false;
      if (ResultBarStiffness is { } q)
      {
         foreach (string tag in barTags)
            if (result.BarStiffness(tag, q, _stiffnessMode) is { } v) _barStiffnessValues[tag] = v;
         result.UpdateBarPointSummary(_selectedBarComponent!.Label, _barStiffnessValues);
         return;
      }
      if (ResultBarCrack is { } crack)
      {
         // Считается в фоне вместе с пластинами (шаг и доля длительной части); по готовности — Changed слоя.
         _barComputing = !result.PrepareBarCracks();
         if (!_barComputing)
            foreach (string tag in barTags)
               if (result.BarCrack(tag, crack == FemCsfeaBarCrack.Short) is { } v) _barCrackValues[tag] = v;
         result.UpdateBarPointSummary(_selectedBarComponent!.Label, _barCrackValues);
         return;
      }
      if (ResultBarForce is not { } force) { result.ClearBarSummary(); return; }
      foreach (string tag in barTags)
         if (result.BarEndValues(tag, force) is { } e) _barForceValues[tag] = e;
      result.UpdateBarSummary(_selectedBarComponent!.Label, _barForceValues, force);
   }

   bool _showBarDiagrams = true;
   /// <summary>Рисовать эпюры на стержнях схемы.</summary>
   public bool ShowBarDiagrams
   {
      get => _showBarDiagrams;
      set
      {
         if (_showBarDiagrams == value) return;
         _showBarDiagrams = value;
         OnPropertyChanged();
         RaiseChanged();
      }
   }

   double _barDiagramScale = 1;
   /// <summary>Множитель масштаба эпюр на стержнях (к автомасштабу по видимому фрагменту).</summary>
   public double BarDiagramScale
   {
      get => _barDiagramScale;
      set
      {
         if (!FemScaleInput.IsValid(value) || value == _barDiagramScale) return;
         _barDiagramScale = value;
         OnPropertyChanged();
         RaiseChanged();
      }
   }

   System.Windows.Input.ICommand? _resetBarDiagramScaleCommand;
   /// <summary>Множитель эпюр — 1 (автомасштаб).</summary>
   public System.Windows.Input.ICommand ResetBarDiagramScaleCommand =>
      _resetBarDiagramScaleCommand ??= new RelayCommand(_ => BarDiagramScale = 1);

   bool _showBarDiagramLabels = true;
   /// <summary>Подписывать экстремумы эпюр на стержнях.</summary>
   public bool ShowBarDiagramLabels
   {
      get => _showBarDiagramLabels;
      set
      {
         if (_showBarDiagramLabels == value) return;
         _showBarDiagramLabels = value;
         OnPropertyChanged();
         RaiseChanged();
      }
   }

   /// <summary>Подпись значения эпюры: три значащие цифры, не меньше двух знаков после запятой у малых.</summary>
   public static string FormatDiagramValue(double v)
   {
      double a = Math.Abs(v);
      string format = a >= 100 ? "0" : a >= 10 ? "0.#" : a >= 0.01 || a == 0 ? "0.##" : "0.###E+0";
      return v.ToString(format, CultureInfo.CurrentCulture);
   }

   /// <summary>
   /// Ветвь min эпюр усилия стержней огибающей результата (ветвь max — <see cref="BarProfiles"/>); null — показана не
   /// огибающая или эпюры выключены.
   /// </summary>
   public Dictionary<string, IReadOnlyList<(double T, double V)>>? BarEnvelopeMinProfiles(IEnumerable<string> barTags)
   {
      if (!ShowBarDiagrams || !HasBarDiagrams || ResultBarForce is not { } barForce || ActiveResult is not { IsEnvelope: true } layer)
         return null;
      var result = new Dictionary<string, IReadOnlyList<(double T, double V)>>(StringComparer.Ordinal);
      foreach (string tag in barTags)
         if (layer.BarEndEnvelope(tag, barForce) is { } env)
            result[tag] = [(0, env.I.Min), (1, env.J.Min)];
      return result;
   }

   /// <summary>
   /// Значения текущей мозаики по сечениям стержней: точки (доля длины КЭ от начального узла, значение)
   /// по тегу КЭ. Null — эпюры выключены или у мозаики нет значений по сечениям.
   /// </summary>
   /// <param name="plane">Плоскость ординат: у изгиба и поперечной силы — плоскость их действия.</param>
   public Dictionary<string, IReadOnlyList<(double T, double V)>>? BarProfiles(IEnumerable<string> barTags, out BarDiagramPlane plane)
   {
      plane = BarDiagramPlane.Z1;
      if (!ShowBarDiagrams || !HasBarDiagrams) return null;
      var result = new Dictionary<string, IReadOnlyList<(double T, double V)>>(StringComparer.Ordinal);
      if (ResultBarStiffness is { } stiffness && ActiveResult is { } shown)
      {
         // Жёсткости — в трёх точках Лобатто КЭ, ломаная между ними.
         foreach (string tag in barTags)
            if (shown.BarStiffness(tag, stiffness, _stiffnessMode) is { } v) result[tag] = [(0, v.I), (0.5, v.M), (1, v.J)];
         return result;
      }
      if (ResultBarCrack != null)
      {
         // Ширина раскрытия — в точках i, ½, j (посчитана при построении мозаики), ломаная между ними.
         foreach (string tag in barTags)
            if (_barCrackValues.TryGetValue(tag, out var v)) result[tag] = [(0, v.I), (0.5, v.M), (1, v.J)];
         return result;
      }
      if (ResultBarForce is { } barForce && ActiveResult is { } layer)
      {
         // Концевые силы КЭ — линейная эпюра между концами (нагрузка по КЭ в эпюре не видна, как в окне результата).
         // Огибающая — ветвь max (ветвь min — BarEnvelopeMinProfiles).
         foreach (string tag in barTags)
         {
            (double I, double J)? ends = layer.IsEnvelope
               ? layer.BarEndEnvelope(tag, barForce) is { } env ? (env.I.Max, env.J.Max) : null
               : layer.BarEndValues(tag, barForce);
            if (ends is { } e) result[tag] = [(0, e.I), (1, e.J)];
         }
         return result;
      }
      switch (SelectedComponent!.Component)
      {
         case BarForceComponent force when SelectedSubject?.Subject is ForceSet set:
            // My и Vx действуют в плоскости X1Y1 стержня (Mz и Qy ЛИРЫ), остальное — в X1Z1.
            if (force is BarForceComponent.My or BarForceComponent.Vx) plane = BarDiagramPlane.Y1;
            var byNum = BarDiagram.ForceProfiles(set, force, SelectedAggregate.Aggregate);
            foreach (string tag in barTags)
               if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                   && byNum.TryGetValue(n, out var profile))
                  result[tag] = profile;
            break;

         case BarRebarComponent rebar when BarRebarSource() is { } source:
            foreach (string tag in barTags)
               if (BarDiagram.RebarProfile(source.GetSections(tag, rebar)) is { Count: > 0 } profile)
                  result[tag] = profile;
            break;

         case string rebarSource when Kind == PlateRebarMosaicSourceKind.Utilization
                                      && SelectedSubject?.Subject is CheckInfo check:
            var util = BarDiagram.UtilizationProfiles(CheckRows(check), rebarSource);
            foreach (string tag in barTags)
               if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                   && util.TryGetValue(n, out var profile))
                  result[tag] = profile;
            break;
      }
      return result;
   }

   PlateRebarMosaicSourceOption? _selectedSource;
   public PlateRebarMosaicSourceOption? SelectedSource
   {
      get => _selectedSource;
      set
      {
         if (Equals(_selectedSource, value)) return;
         _selectedSource = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(IsFoundationShown));
         RefreshSubjects();
         RaiseChanged();
      }
   }

   PlateRebarMosaicSubjectOption? _selectedSubject;
   /// <summary>Набор усилий или проверка.</summary>
   public PlateRebarMosaicSubjectOption? SelectedSubject
   {
      get => _selectedSubject;
      set
      {
         if (Equals(_selectedSubject, value)) return;
         _selectedSubject = value;
         OnPropertyChanged();
         RefreshComponents();
         RaiseChanged();
      }
   }

   PlateRebarMosaicComponentOption? _selectedComponent;
   public PlateRebarMosaicComponentOption? SelectedComponent
   {
      get => _selectedComponent;
      set
      {
         if (Equals(_selectedComponent, value)) return;
         _selectedComponent = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(IsActive));
         OnPropertyChanged(nameof(HasBarDiagrams));
         OnPropertyChanged(nameof(HasStiffnessMode));
         OnPropertyChanged(nameof(ThresholdsText));
         RaiseChanged();
      }
   }

   PlateRebarMosaicAggregateOption _selectedAggregate;
   public PlateRebarMosaicAggregateOption SelectedAggregate
   {
      get => _selectedAggregate;
      set
      {
         if (value == null || Equals(_selectedAggregate, value)) return;
         _selectedAggregate = value;
         OnPropertyChanged();
         RaiseChanged();
      }
   }

   /// <summary>Пороги шкалы через «;»; пусто — автошкала. Свои для армирования, разности,
   /// каждой компоненты усилий и коэффициента использования.</summary>
   public string ThresholdsText
   {
      get => _thresholdsByKey.GetValueOrDefault(ThresholdsKey(), "");
      set
      {
         value ??= "";
         if (ThresholdsText == value) return;
         _thresholdsByKey[ThresholdsKey()] = value;
         OnPropertyChanged();
         RaiseChanged();
      }
   }

   string ThresholdsKey() => Kind switch
   {
      PlateRebarMosaicSourceKind.Forces => "F:" + SelectedComponent?.Component,
      PlateRebarMosaicSourceKind.SelectedBars or PlateRebarMosaicSourceKind.AssignedBars =>
         "B:" + SelectedComponent?.Component,
      PlateRebarMosaicSourceKind.DifferenceBars => "BD:" + SelectedComponent?.Component,
      PlateRebarMosaicSourceKind.Utilization => "U",
      // Кисп пакета — общая шкала с Кисп проверок; acrc — своя, по пределу пакета.
      PlateRebarMosaicSourceKind.BatchCracks => Equals(SelectedComponent?.Component, BatchUtilComponent) ? "U" : "BC",
      PlateRebarMosaicSourceKind.Difference => "D",
      PlateRebarMosaicSourceKind.LayoutDifference => "LD",
      PlateRebarMosaicSourceKind.Foundation => "C1",
      PlateRebarMosaicSourceKind.Springs => "K:" + SelectedComponent?.Component,
      // Mx, My есть и у пластин, и у стержней — ключ с типом величины.
      PlateRebarMosaicSourceKind.Analysis => $"A:{SelectedComponent?.Component.GetType().Name}.{SelectedComponent?.Component}"
                                             + (SelectedComponent?.Component is FemCsfeaStiffness ? "." + _stiffnessMode : ""),
      _ => "R",
   };

   string _legendTitle = "";
   public string LegendTitle { get => _legendTitle; private set { _legendTitle = value; OnPropertyChanged(); } }

   string _hoverText = "";
   /// <summary>Значение КЭ под курсором («КЭ 4333: 363»); пусто — курсор не над КЭ.</summary>
   public string HoverText { get => _hoverText; private set { if (_hoverText == value) return; _hoverText = value; OnPropertyChanged(); } }

   /// <summary>Мозаика включена и есть что показывать.</summary>
   public bool IsActive => Kind != PlateRebarMosaicSourceKind.None && SelectedComponent != null;

   /// <summary>Величина задана на КЭ и узлах сетки (C1, пружины), а не на КонЭ: у родной схемы красится сетка.</summary>
   public bool IsMeshLevelKind => Kind is PlateRebarMosaicSourceKind.Foundation or PlateRebarMosaicSourceKind.Springs;

   /// <summary>Показан Кисп проверки по КЭ: проверка и источник армирования (ключ в результате); null — нет.</summary>
   public (FemCheck Check, string Source)? ShownCheck =>
      Kind == PlateRebarMosaicSourceKind.Utilization && SelectedSubject?.Subject is CheckInfo c
      && SelectedComponent?.Component is string source && c.Check.ResultId != null
         ? (c.Check, source) : null;

   /// <summary>Данные мозаики схемы: файлы армирования и толщины КЭ (можно готовить в фоновом потоке),
   /// наборы усилий и проверки (только в UI-потоке — <see cref="WithProject"/>).</summary>
   public sealed record Data(
      IPlateRebarFieldSource? Selected, string? SelectedFile,
      IPlateRebarFieldSource? Assigned, string? AssignedFile,
      IReadOnlyList<(string File, string Error)> Errors,
      string Key = "")
   {
      /// <summary>Подобранное армирование стержней (ASP); null — файла нет или в нём нет стержней.</summary>
      public IBarRebarFieldSource? SelectedBars { get; init; }
      /// <summary>Заданное армирование стержней (ТЗА из RBT); null — файла нет либо стержням не назначены
      /// разобранные брусовые ТЗА.</summary>
      public IBarRebarFieldSource? AssignedBars { get; init; }
      /// <summary>Раскладка армирования OpenCS на КЭ плоских конструктивных элементов; null — таких КЭ нет.</summary>
      public IPlateRebarFieldSource? Layout { get; init; }
      /// <summary>КЭ сетки схемы (для наложения раскладки OpenCS).</summary>
      public IReadOnlyList<FemElement> MeshElements { get; init; } = [];
      /// <summary>Толщина пластинчатого КЭ по тегу, м (из схемы, иначе из подбора ASP).</summary>
      public IReadOnlyDictionary<string, double> ThicknessByTag { get; init; } = new Dictionary<string, double>();
      /// <summary>Коэффициент постели C1 пластинчатого КЭ по тегу, кН/м³ (только КЭ на основании).</summary>
      public IReadOnlyDictionary<string, double> FoundationC1 { get; init; } = new Dictionary<string, double>();
      /// <summary>Жёсткости пружин X…UZ пластинчатого КЭ по тегу — средние по его узлам с пружиной этого направления,
      /// кН/м и кН·м/рад (только КЭ с пружинами).</summary>
      public IReadOnlyDictionary<string, double[]> SpringsByElement { get; init; } = new Dictionary<string, double[]>();
      /// <summary>Наборы усилий схемы со строками по КЭ.</summary>
      public IReadOnlyList<ForceSet> ForceSets { get; init; } = [];
      /// <summary>Проверки схемы, у которых есть результат.</summary>
      public IReadOnlyList<CheckInfo> Checks { get; init; } = [];
      /// <summary>Постановки расчёта схемы, у которых есть результат.</summary>
      public IReadOnlyList<AnalysisInfo> Analyses { get; init; } = [];
      /// <summary>Пакеты ПС2 слоистой пластины по наборам усилий схемы, у которых есть результат.</summary>
      public IReadOnlyList<BatchInfo> Batches { get; init; } = [];

      /// <summary>Дополнить наборами усилий и проверками схемы. Только в UI-потоке: читает коллекции проекта.</summary>
      public Data WithProject(DatabaseService db, int schemaId)
      {
         var sets = db.ForceSets
            .Where(fs => fs.SourceSchemaId == schemaId
                         && (ElementForceField.HasShellRows(fs) || ElementForceField.HasBarRows(fs)))
            .OrderBy(fs => fs.Tag, StringComparer.CurrentCulture)
            .ToList();

         IReadOnlyList<FemMember>? members = null;
         var (layout, layoutKey) = ReadLayout(db, schemaId, members ??= db.GetFemMembers(schemaId));

         var checks = new List<CheckInfo>();
         var withResult = db.FemChecks.Where(c => c.SchemaId == schemaId && c.ResultId != null).ToList();
         if (withResult.Count > 0)
         {
            var groups = db.FemSchemas.FirstOrDefault(s => s.Id == schemaId)?.MemberGroups;
            foreach (var c in withResult)
            {
               string? target = c.TargetsElement
                  ? (members ??= db.GetFemMembers(schemaId)).FirstOrDefault(m => m.Id == c.ElementId)?.ElemTag
                  : groups?.FirstOrDefault(g => g.Id == c.MemberId)?.Tag;
               int id = c.Id;
               checks.Add(new CheckInfo(c, target == null ? c.DisplayTag : $"{target} — {c.DisplayTag}",
                  () => db.GetCalcResultByFemCheck(id)?.DataJson, () => db.GetFemCheckRowResults(id)));
            }
         }

         var schema = db.FemSchemas.FirstOrDefault(s => s.Id == schemaId);
         var analyses = (schema is { Analyses.Count: > 0 } ? schema.Analyses.ToList() : db.GetFemAnalyses(schemaId))
            .Where(a => a.ResultId is > 0 && a.Kind is not (Services.Limit.FemPlateLimitRunner.AnalysisKind or Services.Limit.FemFrameLimitRunner.AnalysisKind))
            .Select(a => new AnalysisInfo(a, $"{a.Tag} — {AnalysisKindLabel(a.Kind)}"))
            .ToList();

         var setIds = db.ForceSets.Where(fs => fs.SourceSchemaId == schemaId).Select(fs => fs.Id).ToHashSet();
         var batches = new List<BatchInfo>();
         foreach (var t in db.CalcTasks.Where(t => t.Kind == "shell_layered_sls_batch" && setIds.Contains(t.ForceSetId)))
            if (db.CalcResults.LastOrDefault(r => r.TaskId == t.Id) is { } last)
            {
               int resultId = last.Id;
               batches.Add(new BatchInfo(t, t.Tag, resultId, () => db.CalcResults.FirstOrDefault(r => r.Id == resultId)?.DataJson));
            }

         string key = Key
            + "|" + string.Join(',', sets.Select(s => $"{s.Id}:{s.RowCount}"))
            + "|" + string.Join(',', checks.Select(c => $"{c.Check.Id}:{c.Check.ResultId}"))
            + "|" + string.Join(',', analyses.Select(a => a.Key))
            + "|" + string.Join(',', batches.Select(b => $"{b.Task.Id}:{b.ResultId}"))
            + "|" + layoutKey;
         return this with { ForceSets = sets, Checks = checks, Analyses = analyses, Batches = batches, Layout = layout, Key = key };
      }

      /// <summary>Раскладка OpenCS схемы и её отпечаток (зоны регионов, слои и толщины сечений элементов).</summary>
      (IPlateRebarFieldSource? Source, string Key) ReadLayout(DatabaseService db, int schemaId, IReadOnlyList<FemMember> members)
      {
         var planar = members.Where(m => m.ElemType == "shell" && m.PlanarRegionId != null).ToList();
         if (planar.Count == 0) return (null, "");

         var regions = db.GetPlanarRegions(schemaId);
         var sections = new Dictionary<int, PlateSection>();
         foreach (var s in db.PlateSections) sections.TryAdd(s.Id, s);
         var resolver = new PlateLayoutResolver(members, regions, sections.GetValueOrDefault, MeshElements, db.GetFemMeshNodes(schemaId));
         if (!resolver.HasElements) return (null, "");

         var key = new System.Text.StringBuilder();
         foreach (var r in regions)
            key.Append(r.Id).Append(':').Append(System.Text.Json.JsonSerializer.Serialize(r.RebarZones)).Append(';');
         foreach (var m in planar)
         {
            key.Append(m.ElemTag).Append(':').Append(m.PlateSectionId);
            if (m.PlateSectionId is int id && sections.TryGetValue(id, out var section))
               key.Append(':').Append(section.H.ToString("R", CultureInfo.InvariantCulture))
                  .Append(':').Append(PlateRebarLayoutFingerprint.Compute(section.RebarLayers));
            key.Append(';');
         }
         string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.ToString())));
         return (new PlateLayoutRebarSource(resolver), hash);
      }
   }

   /// <summary>Прочитать файлы армирования схемы (ASP/RBT ЛИРЫ), ТЗА и толщины КЭ. Без обращения к UI.</summary>
   /// <param name="meshElements">КЭ сетки схемы, если уже прочитаны (на сетках в сотни тысяч КЭ повторное
   /// чтение заметно); null — прочитать.</param>
   public static Data Read(DatabaseService db, int schemaId, IReadOnlyList<FemElement>? meshElements = null)
   {
      IPlateRebarFieldSource? selected = null, assigned = null;
      IBarRebarFieldSource? selectedBars = null, assignedBars = null;
      string? selectedFile = null, assignedFile = null;
      var errors = new List<(string, string)>();
      var key = new System.Text.StringBuilder();
      // C1 и пружины — с учётом полей из таблиц и ручных правок; без них — из переданных КЭ и пружин БД, без
      // повторного чтения сетки. Геометрия — из переданных КЭ.
      var effective = db.HasFemFieldLayers(schemaId) ? FemFieldService.Effective(db, schemaId) : null;
      var elements = meshElements ?? effective?.Elements ?? db.GetFemMeshElements(schemaId);
      var effectiveC1 = new Dictionary<string, double>(StringComparer.Ordinal);
      foreach (var e in effective?.Elements ?? elements)
         if (e.FoundationC1 is double v && v > 0) effectiveC1[e.ElemTag.Trim()] = v;
      var shells = elements.Where(e => e.ElemType == "shell").ToList();
      // Номера ТЗА КЭ обновляются отдельной командой — файл при этом тот же.
      var typeHash = new HashCode();
      foreach (var e in elements)
      {
         typeHash.Add(e.ElemTag); typeHash.Add(e.ReinforcementTypeIds); typeHash.Add(e.LocalAxisAngleDeg);
         typeHash.Add(effectiveC1.GetValueOrDefault(e.ElemTag.Trim()));
      }
      key.Append(typeHash.ToHashCode()).Append('|');
      var thickness = new Dictionary<string, double>(StringComparer.Ordinal);
      var foundation = new Dictionary<string, double>(StringComparer.Ordinal);
      foreach (var e in shells)
      {
         if (e.ThicknessM is double h && h > 0) thickness[e.ElemTag.Trim()] = h;
         if (effectiveC1.TryGetValue(e.ElemTag.Trim(), out double c1)) foundation[e.ElemTag.Trim()] = c1 / 1000;   // Н/м³ → кН/м³
      }

      var springsByElem = SpringsByElement(effective?.Springs ?? db.GetFemSprings(schemaId), shells, key);

      // Подбор SCAD (выгрузка плагина) — у схем SCAD вместо ASP; толщин в нём нет — только свои толщины КЭ.
      if (db.GetFemSchemaSourceType(schemaId) == "scad")
      {
         ScadSelectedRebarFile? selectedScad = null;
         if (db.GetFemSchemaSourceFile(schemaId, FemSchemaSourceFileKind.ScadSelectedRebar) is { } scad)
         {
            key.Append(scad.FileName).Append(':').Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(scad.Data))).Append('|');
            try
            {
               var file = selectedScad = ScadRebarExportReader.Read(scad.Data);
               selected = new ScadSelectedPlateRebarSource(file);
               if (file.Bars.Count > 0) selectedBars = new ScadSelectedBarRebarSource(file);
               selectedFile = scad.FileName;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
               errors.Add((scad.FileName, ex.Message));
            }
         }

         // Заданное армирование SCAD — вложение схемы, прочитанное из .SPR (не файл).
         if (db.GetFemSchemaSourceFile(schemaId, FemSchemaSourceFileKind.ScadAssignedRebar) is { } scadAssigned)
         {
            key.Append("scad-assigned:").Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(scadAssigned.Data)));
            string label = Loc.S("ScadAssignedRebarLabel");
            try
            {
               var file = ScadAssignedRebarFile.FromJson(System.Text.Encoding.UTF8.GetString(scadAssigned.Data));
               if (file.Plates.Count > 0) assigned = new ScadAssignedPlateRebarSource(file);
               if (file.Rods.Count > 0) assignedBars = new ScadAssignedBarRebarSource(file, ScadAssignedBarRebarSource.SectionCounts(selectedScad));
               if (!file.IsEmpty) assignedFile = label;
            }
            catch (InvalidDataException ex)
            {
               errors.Add((label, ex.Message));
            }
         }
      }
      else if (db.GetFemSchemaSelectedReinforcementFile(schemaId) is { } asp)
      {
         key.Append(asp.FileName).Append(':').Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(asp.Data))).Append('|');
         try
         {
            var file = LiraAspReader.Read(asp.Data);
            selected = new LiraAspPlateRebarSource(file);
            if (file.Bars.Count > 0) selectedBars = new LiraAspBarRebarSource(file);
            selectedFile = asp.FileName;
            foreach (var (num, plate) in file.Plates)
               if (plate.ThicknessM > 0)
                  thickness.TryAdd(num.ToString(CultureInfo.InvariantCulture), plate.ThicknessM);
         }
         catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
         {
            errors.Add((asp.FileName, ex.Message));
         }
      }

      if (db.GetFemSchemaReinforcementFile(schemaId) is { } rbt)
      {
         key.Append(rbt.FileName).Append(':').Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rbt.Data)));
         try
         {
            var file = LiraRbtReader.Read(rbt.Data);
            var typeIds = shells.Select(e => new KeyValuePair<string, string?>(e.ElemTag, e.ReinforcementTypeIds));
            assigned = new LiraRbtPlateRebarSource(file, typeIds);
            var barSource = new LiraRbtBarRebarSource(file, elements
               .Where(e => e.ElemType == "beam")
               .Select(e => new KeyValuePair<string, string?>(e.ElemTag, e.ReinforcementTypeIds)));
            if (barSource.HasBars) assignedBars = barSource;
            assignedFile = rbt.FileName;
         }
         catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
         {
            errors.Add((rbt.FileName, ex.Message));
         }
      }
      return new Data(selected, selectedFile, assigned, assignedFile, errors, key.ToString())
      {
         SelectedBars = selectedBars, AssignedBars = assignedBars, ThicknessByTag = thickness, MeshElements = elements,
         FoundationC1 = foundation, SpringsByElement = springsByElem,
      };
   }

   /// <summary>Жёсткости пружин узлов сетки, средние по узлам каждого пластинчатого КЭ (по каждому направлению — среди
   /// узлов, где эта жёсткость задана), кН/м и кН·м/рад.</summary>
   static Dictionary<string, double[]> SpringsByElement(IEnumerable<FemSpring> springs, IEnumerable<FemElement> shells,
      System.Text.StringBuilder key)
   {
      var byNode = new Dictionary<string, double[]>(StringComparer.Ordinal);
      var hash = new HashCode();
      foreach (var s in springs.Where(s => s.TargetKind == FemSpringTargetKinds.MeshNode && s.ActiveMask != 0))
      {
         byNode[s.NodeTag.Trim()] = s.Stiffnesses.Select(k => k / 1e3).ToArray();
         hash.Add(s.NodeTag); hash.Add(s.Kx); hash.Add(s.Ky); hash.Add(s.Kz); hash.Add(s.Kux); hash.Add(s.Kuy); hash.Add(s.Kuz);
      }
      key.Append(hash.ToHashCode()).Append('|');
      var result = new Dictionary<string, double[]>(StringComparer.Ordinal);
      if (byNode.Count == 0) return result;
      foreach (var e in shells)
      {
         int[] ids;
         try { ids = System.Text.Json.JsonSerializer.Deserialize<int[]>(e.NodeIdsJson) ?? []; }
         catch (System.Text.Json.JsonException) { continue; }
         var sum = new double[6];
         var count = new int[6];
         foreach (int id in ids)
         {
            if (!byNode.TryGetValue(id.ToString(CultureInfo.InvariantCulture), out var k)) continue;
            for (int i = 0; i < 6; i++)
               if (k[i] != 0) { sum[i] += k[i]; count[i]++; }
         }
         if (count.All(c => c == 0)) continue;
         result[e.ElemTag.Trim()] = Enumerable.Range(0, 6).Select(i => count[i] > 0 ? sum[i] / count[i] : 0).ToArray();
      }
      return result;
   }

   /// <summary>Прочитать все данные мозаики схемы. Только в UI-потоке.</summary>
   public static Data ReadAll(DatabaseService db, int schemaId) => Read(db, schemaId).WithProject(db, schemaId);

   /// <summary>Прочитать и сразу применить (в UI-потоке).</summary>
   public void Load(DatabaseService db, int schemaId) => Apply(ReadAll(db, schemaId));

   string? _dataKey;

   /// <summary>Откуда перечитывать данные (задаёт владелец); null — перечитывание не поддерживается.</summary>
   public Func<Data>? Reader { get; set; }

   /// <summary>Перечитать данные, если они изменились с прошлого чтения (файлы дозагружены из меню схемы,
   /// импортированы усилия, выполнена проверка).</summary>
   public void Reload()
   {
      if (Reader == null) return;
      var data = Reader();
      if (data.Key == _dataKey) return;
      Apply(data);
   }

   /// <summary>
   /// Применить прочитанные данные. Выбор вида, набора и компоненты сохраняется, если он
   /// по-прежнему доступен.
   /// </summary>
   public void Apply(Data data)
   {
      _dataKey = data.Key;
      _selected = data.Selected; _selectedFile = data.SelectedFile;
      _assigned = data.Assigned; _assignedFile = data.AssignedFile;
      _layout = data.Layout;
      _selectedBars = data.SelectedBars;
      _assignedBars = data.AssignedBars;
      _thicknessByTag = data.ThicknessByTag;
      _foundationC1 = data.FoundationC1;
      _springsByElem = data.SpringsByElement;
      _checkResults.Clear();
      _checkRows.Clear();
      foreach (var (file, error) in data.Errors)
         _warn?.Invoke(string.Format(Loc.S("PlateRebarMosaicReadError"), file, error));

      HashSet<int>? scope = ScopeTags?.Select(t => int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1).ToHashSet();
      _forceSets = data.ForceSets
         .Where(fs => !ShellOnly || ElementForceField.HasShellRows(fs))
         .Where(fs => scope == null
                      || fs.ElementStats(shell: true).ByElement.Keys.Any(scope.Contains)
                      || (!ShellOnly && fs.ElementStats(shell: false).ByElement.Keys.Any(scope.Contains)))
         .ToList();
      _checks = data.Checks
         .Where(c => !ShellOnly || FemCheckContext.IsPlate(c.Check))
         .Where(c => CheckFilter == null || CheckFilter(c.Check))
         .ToList();
      _analyses = ResultLoader != null && !ShellOnly && ScopeTags == null ? data.Analyses : [];
      _batches = data.Batches;
      _batchMap = null;
      // Слои прежних результатов (постановку пересчитали или удалили) больше не нужны.
      foreach (string stale in _resultLayers.Keys.Where(k => _analyses.All(a => a.Key != k)).ToList())
         _resultLayers.Remove(stale);

      var kind = Kind;
      var options = new List<PlateRebarMosaicSourceOption>
      {
         new(PlateRebarMosaicSourceKind.None, Loc.S("PlateRebarMosaicSourceNone")),
      };
      if (_selected != null) options.Add(new(PlateRebarMosaicSourceKind.Selected, Loc.S("PlateRebarMosaicSourceSelected")));
      if (_assigned != null) options.Add(new(PlateRebarMosaicSourceKind.Assigned, Loc.S("PlateRebarMosaicSourceAssigned")));
      if (_selected != null && _assigned != null)
         options.Add(new(PlateRebarMosaicSourceKind.Difference, Loc.S("PlateRebarMosaicSourceDifference")));
      if (_layout != null) options.Add(new(PlateRebarMosaicSourceKind.Layout, Loc.S("PlateRebarMosaicSourceLayout")));
      if (_layout != null && _selected != null)
         options.Add(new(PlateRebarMosaicSourceKind.LayoutDifference, Loc.S("PlateRebarMosaicSourceLayoutDifference")));
      if (!ShellOnly)
      {
         if (_selectedBars != null) options.Add(new(PlateRebarMosaicSourceKind.SelectedBars, Loc.S("MosaicSourceSelectedBars")));
         if (_assignedBars != null) options.Add(new(PlateRebarMosaicSourceKind.AssignedBars, Loc.S("MosaicSourceAssignedBars")));
         if (_selectedBars != null && _assignedBars != null)
            options.Add(new(PlateRebarMosaicSourceKind.DifferenceBars, Loc.S("MosaicSourceDifferenceBars")));
      }
      if (_forceSets.Count > 0) options.Add(new(PlateRebarMosaicSourceKind.Forces, Loc.S("MosaicSourceForces")));
      if (_checks.Count > 0) options.Add(new(PlateRebarMosaicSourceKind.Utilization, Loc.S("MosaicSourceUtilization")));
      if (_foundationC1.Count > 0) options.Add(new(PlateRebarMosaicSourceKind.Foundation, Loc.S("MosaicSourceFoundation")));
      if (_springsByElem.Count > 0) options.Add(new(PlateRebarMosaicSourceKind.Springs, Loc.S("MosaicSourceSprings")));
      if (_analyses.Count > 0) options.Add(new(PlateRebarMosaicSourceKind.Analysis, Loc.S("MosaicSourceAnalysis")));
      if (_batches.Count > 0) options.Add(new(PlateRebarMosaicSourceKind.BatchCracks, Loc.S("MosaicSourceBatchCracks")));
      SourceOptions = options;
      OnPropertyChanged(nameof(SourceOptions));
      OnPropertyChanged(nameof(HasData));

      if (_pendingSource is { } pending && options.Any(o => o.Kind == pending))
      {
         kind = pending;
         _pendingSource = null;
      }
      _selectedSource = options.FirstOrDefault(o => o.Kind == kind) ?? options[0];
      OnPropertyChanged(nameof(SelectedSource));
      OnPropertyChanged(nameof(HasFoundation));
      OnPropertyChanged(nameof(IsFoundationShown));
      RefreshSubjects();
      RaiseChanged();
      SelectPendingAnalysis();
   }

   PlateRebarMosaicSourceKind? _pendingSource;

   /// <summary>
   /// Показать мозаику вида <paramref name="kind"/> (из дерева схемы: «Показать на схеме» у упругого основания и
   /// пружин). Если данные вида ещё не прочитаны — выбор применится после чтения.
   /// </summary>
   public void ShowSource(PlateRebarMosaicSourceKind kind)
   {
      if (SourceOptions.FirstOrDefault(o => o.Kind == kind) is { } option)
      {
         _pendingSource = null;
         SelectedSource = option;
      }
      else
         _pendingSource = kind;
   }

   /// <summary>У схемы есть КЭ на упругом основании — показывается кнопка мозаики C1.</summary>
   public bool HasFoundation => _foundationC1.Count > 0;

   /// <summary>Кнопка «Мозаика C1» на панели 3D: включает мозаику C1, выключение — мозаика «нет».</summary>
   public bool IsFoundationShown
   {
      get => Kind == PlateRebarMosaicSourceKind.Foundation;
      set
      {
         if (value == IsFoundationShown) return;
         if (value) ShowSource(PlateRebarMosaicSourceKind.Foundation);
         else SelectedSource = SourceOptions.FirstOrDefault(o => o.Kind == PlateRebarMosaicSourceKind.None);
      }
   }

   IPlateRebarFieldSource? RebarSource() => Kind switch
   {
      PlateRebarMosaicSourceKind.Selected => _selected,
      PlateRebarMosaicSourceKind.Assigned => _assigned,
      PlateRebarMosaicSourceKind.Difference when _selected != null && _assigned != null =>
         new PlateRebarDifferenceSource(_assigned, _selected),
      PlateRebarMosaicSourceKind.Layout => _layout,
      PlateRebarMosaicSourceKind.LayoutDifference when _selected != null && _layout != null =>
         new PlateRebarDifferenceSource(_layout, _selected),
      _ => null,
   };

   IBarRebarFieldSource? BarRebarSource() => Kind switch
   {
      PlateRebarMosaicSourceKind.SelectedBars => _selectedBars,
      PlateRebarMosaicSourceKind.AssignedBars => _assignedBars,
      PlateRebarMosaicSourceKind.DifferenceBars when _selectedBars != null && _assignedBars != null =>
         new BarRebarDifferenceSource(_assignedBars, _selectedBars),
      _ => null,
   };

   void RefreshSubjects()
   {
      object? previous = SelectedSubject?.Subject;
      SubjectOptions = Kind switch
      {
         PlateRebarMosaicSourceKind.Forces =>
            _forceSets.Select(fs => new PlateRebarMosaicSubjectOption(fs, fs.Tag)).ToList(),
         PlateRebarMosaicSourceKind.Utilization =>
            _checks.Select(c => new PlateRebarMosaicSubjectOption(c, c.Label)).ToList(),
         PlateRebarMosaicSourceKind.Analysis =>
            _analyses.Select(a => new PlateRebarMosaicSubjectOption(a, a.Label)).ToList(),
         PlateRebarMosaicSourceKind.BatchCracks =>
            _batches.Select(b => new PlateRebarMosaicSubjectOption(b, b.Label)).ToList(),
         _ => [],
      };
      OnPropertyChanged(nameof(SubjectOptions));
      OnPropertyChanged(nameof(HasSubject));
      OnPropertyChanged(nameof(HasAggregate));
      _selectedSubject = SubjectOptions.FirstOrDefault(o => SameSubject(o.Subject, previous)) ?? SubjectOptions.FirstOrDefault();
      OnPropertyChanged(nameof(SelectedSubject));
      RefreshComponents();
   }

   // После перечитывания объекты наборов те же, а записи о проверках создаются заново.
   static bool SameSubject(object a, object? b) => (a, b) switch
   {
      (CheckInfo x, CheckInfo y) => x.Check.Id == y.Check.Id,
      (AnalysisInfo x, AnalysisInfo y) => x.Analysis.Id == y.Analysis.Id,
      _ => ReferenceEquals(a, b),
   };

   void RefreshComponents()
   {
      object? previous = SelectedComponent?.Component ?? _componentWhilePreparing;
      // Выбрали другое, не дождавшись: подготовка доработает в фоне, огибающая запомнится в наборе.
      if (_preparingSet != null && !(Kind == PlateRebarMosaicSourceKind.Forces && SelectedSubject?.Subject == _preparingSet))
         _preparingSet = null;
      UpdateActiveResult();
      RefreshBarComponents();
      ComponentOptions = BuildComponentOptions();
      // Пока набор готовится, компонент нет — после подготовки вернуть ту, что была выбрана.
      _componentWhilePreparing = _preparingSet != null ? previous : null;
      OnPropertyChanged(nameof(ComponentOptions));
      _selectedComponent = ComponentOptions.FirstOrDefault(o => Equals(o.Component, previous)) ?? DefaultComponent();
      OnPropertyChanged(nameof(SelectedComponent));
      OnPropertyChanged(nameof(IsActive));
      OnPropertyChanged(nameof(HasBarDiagrams));
      OnPropertyChanged(nameof(ThresholdsText));
   }

   /// <summary>Компонента по умолчанию: у результата схемы из одних пластин — прогиб uz (ux плиты в плане почти
   /// ноль), иначе первая в списке.</summary>
   PlateRebarMosaicComponentOption? DefaultComponent()
   {
      if (Kind == PlateRebarMosaicSourceKind.Analysis && ActiveResult is { IsBuckling: false } r
          && r.Mesh.Bars.Count == 0 && r.Mesh.Shells.Count > 0
          && ComponentOptions.FirstOrDefault(o => Equals(o.Component, FemResult.FemResultComponent.Uz)) is { } uz)
         return uz;
      return ComponentOptions.FirstOrDefault();
   }

   List<PlateRebarMosaicComponentOption> BuildComponentOptions()
   {
      switch (Kind)
      {
         case PlateRebarMosaicSourceKind.Forces when SelectedSubject?.Subject is ForceSet set:
            if (!PrepareEnvelope(set)) return [];
            if (ElementForceField.HasShellRows(set))
            {
               bool stresses = ElementForceField.HasStresses(set);
               return Enum.GetValues<ShellForceComponent>()
                  .Where(c => stresses || c < ShellForceComponent.SigmaX)
                  .Select(c => new PlateRebarMosaicComponentOption(c, Loc.S("MosaicShellForce" + c)))
                  .ToList();
            }
            return Enum.GetValues<BarForceComponent>()
               .Select(c => new PlateRebarMosaicComponentOption(c, Loc.S("MosaicBarForce" + c)))
               .ToList();

         case PlateRebarMosaicSourceKind.Utilization when SelectedSubject?.Subject is CheckInfo check:
            return CheckResults(check).Select(r => r.RebarSource).Distinct()
               .Select(key => new PlateRebarMosaicComponentOption(key,
                  key == "" ? Loc.S("MosaicUtilization") : FemCheckContext.SourceName(key)))
               .ToList();

         case PlateRebarMosaicSourceKind.BatchCracks:
            return
            [
               new PlateRebarMosaicComponentOption(BatchAcrcComponent, Loc.S("MosaicBatchAcrc")),
               new PlateRebarMosaicComponentOption(BatchUtilComponent, Loc.S("MosaicUtilization")),
            ];

         case PlateRebarMosaicSourceKind.Foundation:
            return [new PlateRebarMosaicComponentOption(FoundationComponent, Loc.S("MosaicFoundationC1"))];

         case PlateRebarMosaicSourceKind.Springs:
         {
            string[] names = ["Kx", "Ky", "Kz", "Kux", "Kuy", "Kuz"];
            return Enumerable.Range(0, 6).Where(i => _springsByElem.Values.Any(k => k[i] != 0))
               .OrderBy(i => i == 2 ? 0 : 1).ThenBy(i => i)
               .Select(i => new PlateRebarMosaicComponentOption(i, string.Format(Loc.S("MosaicSpringComponent"), names[i],
                  Loc.S(i < 3 ? "FemBoundaryUnitK" : "FemBoundaryUnitKr"))))
               .ToList();
         }

         // Расчётные длины: величины на стержнях; форма (безразмерная) — деформированной схемой, не мозаикой.
         case PlateRebarMosaicSourceKind.Analysis when ActiveResult is { IsBuckling: true }:
            return Enum.GetValues<FemResult.FemBucklingQuantity>()
               .Select(q => new PlateRebarMosaicComponentOption(q, FemResult.FemResultLayer.BucklingLabel(q)))
               .ToList();

         case PlateRebarMosaicSourceKind.Analysis when ActiveResult is { } result:
         {
            var options = Enum.GetValues<FemResult.FemResultComponent>()
               .Select(c => new PlateRebarMosaicComponentOption(c, $"{FemResult.FemResultLayer.ComponentLabel(c)}, {Loc.S("UnitMm")}"))
               .ToList();
            // Усилия стержней — своим списком (BarComponentOptions): эпюры поверх величины пластин.
            options.AddRange(result.ShellFields.Select(f =>
               new PlateRebarMosaicComponentOption(f.Value, string.Format(Loc.S("MosaicResultShellField"), f.Label))));
            _stiffnessListed = result.HasStiffness;
            if (result.HasStiffness && result.ShellFields.Count > 0)
               options.AddRange(FemCsfeaStiffnessValues.ShellQuantities.Select(q => new PlateRebarMosaicComponentOption(q,
                  string.Format(Loc.S("MosaicResultStiffness"), FemResult.FemResultLayer.StiffnessLabel(q, _stiffnessMode)))));
            return options;
         }

         case PlateRebarMosaicSourceKind.SelectedBars or PlateRebarMosaicSourceKind.AssignedBars
            or PlateRebarMosaicSourceKind.DifferenceBars when BarRebarSource() is { } bars:
            return Enum.GetValues<BarRebarComponent>()
               .Where(bars.Supports)
               .Select(c => new PlateRebarMosaicComponentOption(c,
                  RebarComponentLabels.Bar(c, RebarComponentLabels.IsScad(_selectedBars ?? _assignedBars))))
               .ToList();

         default:
            return RebarSource() is { } source
               ? Enum.GetValues<PlateRebarMosaicComponent>()
                  .Where(source.Supports)
                  .Select(c => new PlateRebarMosaicComponentOption(c,
                     RebarComponentLabels.Plate(c, RebarComponentLabels.IsScad(_selected ?? _assigned))))
                  .ToList()
               : [];
      }
   }

   ForceSet? _preparingSet;
   readonly Dictionary<ForceSet, Task> _envelopeTasks = [];
   object? _componentWhilePreparing;

   /// <summary>
   /// Огибающая набора для мозаики готова (true) или запущена её подготовка в фоне (false): на РСУ в
   /// миллионы строк первый расчёт идёт секунды — интерфейс не замирает, а показывает сообщение в строке
   /// состояния главного окна; по готовности список компонент и раскраска обновляются сами.
   /// </summary>
   bool PrepareEnvelope(ForceSet set)
   {
      bool shell = ElementForceField.HasShellRows(set);
      if (set.EnvelopeReady(shell)) return true;
      // Без контекста синхронизации (тесты) вернуть результат в этот поток некуда — считаем сразу.
      if (SynchronizationContext.Current == null) { set.Envelope(shell); return true; }
      if (_preparingSet == set) return false;

      _preparingSet = set;
      if (!_envelopeTasks.TryGetValue(set, out var task) || task.IsCompleted)
      {
         _envelopeTasks[set] = task = Task.Run(() => set.Envelope(shell));
         // Строка состояния — на время самой подготовки, а не выбора набора; занятую другой операцией не трогаем.
         var app = Application.Current?.MainWindow?.DataContext as AppViewModel;
         bool status = app is { IsBusy: false };
         if (status) app!.BeginBusy(string.Format(Loc.S("MosaicForcesPreparing"), set.Tag, set.RowCount));
         task.ContinueWith(_ =>
         {
            _envelopeTasks.Remove(set);
            if (status) app!.EndBusy();
         }, TaskScheduler.FromCurrentSynchronizationContext());
      }
      task.ContinueWith(t =>
      {
         if (_preparingSet != set) return;   // за время подготовки выбрали другое
         _preparingSet = null;
         if (t.Exception is { } ex)
            _warn?.Invoke(string.Format(Loc.S("MosaicForcesPrepareError"), set.Tag, ex.GetBaseException().Message));
         RefreshComponents();
         RaiseChanged();
      }, TaskScheduler.FromCurrentSynchronizationContext());
      return false;
   }

   IReadOnlyList<FemCheckRowResult> CheckRows(CheckInfo check)
   {
      if (!_checkRows.TryGetValue(check.Check.Id, out var rows))
         _checkRows[check.Check.Id] = rows = check.LoadRows();
      return rows;
   }

   /// <summary>
   /// Цвет значения по шкале текущей мозаики — для окраски ступеней эпюры коэффициента использования
   /// на стержнях; null — мозаика не коэффициента использования или шкала не построена.
   /// </summary>
   public Color? UtilizationColor(double value) =>
      Kind == PlateRebarMosaicSourceKind.Utilization && _scale is { } scale && _bandColors.Length == scale.Bands.Count
         ? _bandColors[scale.BandOf(value)] : null;

   IReadOnlyList<FemCheckElementResult> CheckResults(CheckInfo check)
   {
      if (!_checkResults.TryGetValue(check.Check.Id, out var rows))
         _checkResults[check.Check.Id] = rows = FemCheckElementResults.Parse(check.LoadJson());
      return rows;
   }

   void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

   // ------------------------------------------------------------ результат расчёта

   /// <summary>
   /// Загрузка показа результата постановки (задаёт 3D-вид всей схемы); null — источник «Расчёт» не предлагается.
   /// Null из загрузчика — результат не прочитан.
   /// </summary>
   public Func<FemAnalysis, FemResult.FemResultLayer?>? ResultLoader { get; set; }

   FemResult.FemResultLayer? _activeResult;
   /// <summary>Показанный результат расчёта: источник «Расчёт» с выбранной постановкой; иначе null.</summary>
   public FemResult.FemResultLayer? ActiveResult
   {
      get => _activeResult;
      private set
      {
         if (ReferenceEquals(_activeResult, value)) return;
         _activeResult = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(IsResultActive));
      }
   }

   public bool IsResultActive => _activeResult != null;

   int? _pendingAnalysisId, _pendingStepIndex;
   FemCsfeaCaseKey? _pendingCaseKey;

   /// <summary>
   /// Показать результат постановки (вход из дерева «Показать результат», возврат из окна таблиц — на его шаге).
   /// Если данные вида ещё не прочитаны — выбор применится после чтения; результат, появившийся после открытия вида,
   /// дочитывается. Без шага — шаг, который слой выбирает сам.
   /// </summary>
   public void ShowAnalysis(int analysisId, int? stepIndex = null, FemCsfeaCaseKey? caseKey = null)
   {
      _pendingAnalysisId = analysisId;
      _pendingStepIndex = stepIndex;
      _pendingCaseKey = caseKey;
      if (_dataKey != null) Reload();
      SelectPendingAnalysis();
   }

   void SelectPendingAnalysis()
   {
      if (_pendingAnalysisId is not int id || _analyses.FirstOrDefault(a => a.Analysis.Id == id) is not { } info) return;
      _pendingAnalysisId = null;
      SelectedSource = SourceOptions.First(o => o.Kind == PlateRebarMosaicSourceKind.Analysis);
      SelectedSubject = SubjectOptions.First(o => o.Subject is AnalysisInfo a && a.Analysis.Id == info.Analysis.Id);
      if (_pendingStepIndex is int step && ActiveResult is { } layer)
         layer.SelectedStepIndex = Math.Clamp(step, 0, layer.MaxStepIndex);
      // Комбинация линейного расчёта CSfea (суперпозиция) — поверх шага.
      if (_pendingCaseKey is { } key && ActiveResult is { } shown) shown.ShownKey = key;
      _pendingStepIndex = null;
      _pendingCaseKey = null;
   }
   void UpdateActiveResult()
   {
      if (Kind != PlateRebarMosaicSourceKind.Analysis || SelectedSubject?.Subject is not AnalysisInfo info || ResultLoader == null)
      {
         ActiveResult = null;
         return;
      }
      if (!_resultLayers.TryGetValue(info.Key, out var layer))
      {
         try { layer = ResultLoader(info.Analysis); }
         catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or IOException)
         {
            _warn?.Invoke(string.Format(Loc.S("MosaicAnalysisReadError"), info.Label, ex.Message));
            layer = null;
         }
         _resultLayers[info.Key] = layer;
         if (layer != null)
            layer.Changed += () =>
            {
               if (!ReferenceEquals(ActiveResult, layer)) return;
               // Огибающая ↔ шаг или вариант: пункты жёсткостей и ширины раскрытия стержней появляются и пропадают.
               if (layer.HasStiffness != _stiffnessListed || layer.HasBarCrackWidths != _barCrackListed) RefreshComponents();
               OnPropertyChanged(nameof(LegendTitle));
               RaiseChanged();
            };
      }
      ActiveResult = layer;
   }

   /// <summary>Значения поля результата ещё считаются (ширина раскрытия в фоне) — пометка в легенде.</summary>
   bool _resultComputing;

   static bool IsCrackWidth(FemCsfeaShellField field) =>
      field is >= FemCsfeaShellField.AcrcLongBottom and <= FemCsfeaShellField.AcrcShortTop;

   /// <summary>Итог min/max по значениям КЭ показанного фрагмента (у огибающей — по ветвям поля).</summary>
   void UpdateResultSummary(FemResult.FemResultLayer result, Dictionary<string, PlateRebarValue> values, FemCsfeaShellField field) =>
      result.UpdateElementSummary(SelectedComponent!.Label,
         values.Where(kv => kv.Value.Value != null).Select(kv => new KeyValuePair<string, double>(kv.Key, kv.Value.Value!.Value)), field);

   static string AnalysisKindLabel(string kind) => kind switch
   {
      Services.FemCsfeaRunner.AnalysisKind => Loc.S("FemAnalysisKindCsfea"),
      Services.FemCsfeaRunner.LinearAnalysisKind => Loc.S("FemAnalysisKindCsfeaLinear"),
      Services.FemBucklingRunner.AnalysisKind => Loc.S("FemAnalysisKindCsfeaBuckling"),
      "nonlinear" => Loc.S("FemAnalysisKindNonlinearOpenSees"),
      _ => Loc.S("FemAnalysisKindLinearOpenSees"),
   };

   /// <summary>Значения текущей мозаики на КЭ; null — мозаика выключена.</summary>
   Field? BuildField(IEnumerable<string> shellTags, IEnumerable<string> barTags)
   {
      // Мозаику ширины раскрытия (штрихи трещин, доля длительной части) отмечает только её ветка ниже.
      if (ActiveResult is { } shown) { shown.ShownCrackField = null; shown.BarCrackShown = false; }
      if (SelectedComponent is not { } comp) return null;
      _resultComputing = false;
      _barComputing = false;
      switch (Kind)
      {
         case PlateRebarMosaicSourceKind.Forces when SelectedSubject?.Subject is ForceSet set:
         {
            bool bars = comp.Component is BarForceComponent;
            Dictionary<int, double> byNum = comp.Component switch
            {
               ShellForceComponent c => ElementForceField.Shell(set, c, SelectedAggregate.Aggregate,
                  num => _thicknessByTag.TryGetValue(num.ToString(CultureInfo.InvariantCulture), out double h) ? h : null),
               BarForceComponent c => ElementForceField.Bar(set, c, SelectedAggregate.Aggregate),
               _ => [],
            };
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in bars ? barTags : shellTags)
               values[tag] = int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                             && byNum.TryGetValue(n, out double v)
                  ? PlateRebarValue.Of(v) : PlateRebarValue.Missing;
            return new Field(values, bars, Diverging: true, Palette.Forces);
         }

         case PlateRebarMosaicSourceKind.BatchCracks when SelectedSubject?.Subject is BatchInfo batch:
         {
            if (_batchMap is not { } cached || cached.ResultId != batch.ResultId)
               _batchMap = cached = (batch.ResultId, ShellSlsBatchCrackMap.Build(batch.LoadJson() ?? "{}"));
            var map = cached.Map;
            bool util = Equals(comp.Component, BatchUtilComponent);
            var byElem = util ? map.UtilByElement : map.AcrcByElement;
            var notConverged = map.NotConvergedElements.ToHashSet();
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in shellTags)
            {
               if (!int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) continue;
               values[tag] = byElem.TryGetValue(n, out double v) ? PlateRebarValue.Of(v)
                  : notConverged.Contains(n) ? PlateRebarValue.Failure(NotConverged) : PlateRebarValue.Missing;
            }
            return util
               ? new Field(values, Bars: false, Diverging: false, Palette.Utilization, UtilizationThresholds)
               : new Field(values, Bars: false, Diverging: false, Palette.Rebar, BatchAcrcThresholds(map.AcrcLimMm));
         }

         case PlateRebarMosaicSourceKind.Utilization when SelectedSubject?.Subject is CheckInfo check:
         {
            bool bars = !FemCheckContext.IsPlate(check.Check);
            var byTag = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (var r in CheckResults(check))
            {
               if (!Equals(r.RebarSource, comp.Component)) continue;
               byTag[r.ElemTag] = r.UtilMax is double u && r.IsChecked ? PlateRebarValue.Of(u)
                  : r.Status == "failed" ? PlateRebarValue.Failure(FailedWithoutUtilization)
                  : PlateRebarValue.Failure(NotChecked);
            }
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in bars ? barTags : shellTags)
               values[tag] = byTag.GetValueOrDefault(tag);
            return new Field(values, bars, Diverging: false, Palette.Utilization, UtilizationThresholds);
         }

         case PlateRebarMosaicSourceKind.Analysis when ActiveResult is { } result && comp.Component is FemResult.FemResultComponent rc:
         {
            UpdateResultBarForces(result, barTags);
            // Перемещения есть и у пластин, и у стержней: красятся те и другие (значение КЭ — среднее его узлов);
            // при эпюрах усилий стержни не красятся — на них эпюра.
            bool both = ResultBarForce == null;
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in both ? shellTags.Concat(barTags) : shellTags)
               values[tag] = result.Value(tag, rc) is double v ? PlateRebarValue.Of(v) : PlateRebarValue.Missing;
            // Экстремум — по всем показанным КЭ (фрагмент вида), и при эпюрах: у рамы без пластин иначе пусто.
            result.UpdateSummary(rc, shellTags.Concat(barTags));
            bool signed = rc != FemResult.FemResultComponent.U;
            return new Field(values, Bars: false, signed, signed ? Palette.Forces : Palette.Rebar) { Both = both };
         }

         case PlateRebarMosaicSourceKind.Analysis when ActiveResult is { } result && comp.Component is FemResult.FemBucklingQuantity bq:
         {
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in barTags)
               values[tag] = result.BucklingValue(tag, bq) is double v ? PlateRebarValue.Of(v) : PlateRebarValue.Missing;
            if (bq is FemResult.FemBucklingQuantity.SourceX or FemResult.FemBucklingQuantity.SourceY)
            {
               result.ClearSummary();
               return new Field(values, Bars: true, Diverging: false, Palette.Rebar)
               {
                  Categories = FemResult.FemResultLayer.BucklingSources.Select(s => (s.Color, Loc.S(s.Key))).ToList(),
               };
            }
            result.UpdateElementSummary(comp.Label,
               values.Where(kv => kv.Value.Value != null).Select(kv => new KeyValuePair<string, double>(kv.Key, kv.Value.Value!.Value)));
            return new Field(values, Bars: true, Diverging: false, Palette.Rebar);
         }

         case PlateRebarMosaicSourceKind.Analysis when ActiveResult is { } result && comp.Component is FemCsfeaShellField sf:
         {
            UpdateResultBarForces(result, barTags);
            result.ShownCrackField = IsCrackWidth(sf) ? sf : null;
            _resultComputing = !result.PrepareShellField(sf);
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in shellTags)
               values[tag] = _resultComputing || result.ShellValue(tag, sf) is not double v ? PlateRebarValue.Missing
                  // a_crc = ∞ (трещина у грани без арматуры) — особая категория вне шкалы.
                  : double.IsPositiveInfinity(v) ? PlateRebarValue.Failure(CrackWithoutRebar) : PlateRebarValue.Of(v);
            if (sf == FemCsfeaShellField.State)
            {
               result.ClearSummary();
               return new Field(values, Bars: false, Diverging: false, Palette.Rebar)
               {
                  Categories = FemCsfeaResultVM.StateStyles.Select(s => (s.Color, Loc.S(s.Key))).ToList(),
               };
            }
            UpdateResultSummary(result, values, sf);
            bool forces = sf is >= FemCsfeaShellField.Nx and <= FemCsfeaShellField.Qy or FemCsfeaShellField.FoundationPressure;
            bool ratio = sf is FemCsfeaShellField.SigmaRatio or FemCsfeaShellField.EpsRatio;
            return new Field(values, Bars: false, forces, forces ? Palette.Forces : ratio ? Palette.Utilization : Palette.Rebar,
               ratio ? UtilizationThresholds : null);
         }

         case PlateRebarMosaicSourceKind.Analysis when ActiveResult is { } result && comp.Component is FemCsfeaStiffness q:
         {
            UpdateResultBarForces(result, barTags);
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in shellTags)
               values[tag] = result.ShellStiffness(tag, q, _stiffnessMode) is double v ? PlateRebarValue.Of(v) : PlateRebarValue.Missing;
            result.UpdateElementSummary(comp.Label,
               values.Where(kv => kv.Value.Value != null).Select(kv => new KeyValuePair<string, double>(kv.Key, kv.Value.Value!.Value)));
            return new Field(values, Bars: false, Diverging: false, Palette.Rebar);
         }

         case PlateRebarMosaicSourceKind.Foundation:
         {
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in shellTags)
               values[tag] = _foundationC1.TryGetValue(tag, out double c1) ? PlateRebarValue.Of(c1) : PlateRebarValue.Missing;
            return new Field(values, Bars: false, Diverging: false, Palette.Rebar);
         }

         case PlateRebarMosaicSourceKind.Springs when comp.Component is int dof:
         {
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in shellTags)
               values[tag] = _springsByElem.TryGetValue(tag, out var k) && k[dof] != 0
                  ? PlateRebarValue.Of(k[dof]) : PlateRebarValue.Missing;
            return new Field(values, Bars: false, Diverging: false, Palette.Rebar);
         }

         case PlateRebarMosaicSourceKind.SelectedBars or PlateRebarMosaicSourceKind.AssignedBars
            or PlateRebarMosaicSourceKind.DifferenceBars
            when BarRebarSource() is { } barSource && comp.Component is BarRebarComponent c:
         {
            var values = new Dictionary<string, PlateRebarValue>(StringComparer.Ordinal);
            foreach (string tag in barTags)
               values[tag] = barSource.Get(tag, c);
            bool barDifference = Kind == PlateRebarMosaicSourceKind.DifferenceBars;
            return new Field(values, Bars: true, barDifference, barDifference ? Palette.Difference : Palette.Rebar);
         }

         default:
            if (RebarSource() is not { } source || comp.Component is not PlateRebarMosaicComponent rebar) return null;
            bool difference = Kind is PlateRebarMosaicSourceKind.Difference or PlateRebarMosaicSourceKind.LayoutDifference;
            return new Field(PlateRebarMosaic.Evaluate(source, rebar, shellTags), Bars: false, difference,
               difference ? Palette.Difference : Palette.Rebar);
      }
   }

   /// <summary>
   /// Раскрасить КЭ по текущим настройкам и обновить легенду (шкала — по этим КЭ).
   /// Null — мозаика выключена.
   /// </summary>
   /// <param name="shellTags">Теги пластинчатых КЭ вида.</param>
   /// <param name="barTags">Теги стержневых КЭ вида; null — стержни не показываются.</param>
   public PlateRebarMosaicColoring? Compute(IEnumerable<string> shellTags, IEnumerable<string>? barTags = null)
   {
      _barTagSet = new HashSet<string>(barTags ?? [], StringComparer.Ordinal);
      _field = BuildField(shellTags, _barTagSet);
      _barLabelValues = null;
      _barLabelScale = null;
      HoverText = "";
      if (_field is not { } field)
      {
         SetBarLegend([], "");
         Legend = [];
         LegendTitle = "";
         OnPropertyChanged(nameof(Legend));
         return null;
      }
      if (field.Categories is { } categories) return ComputeCategories(field, categories);

      var numbers = field.Values.Values.Where(v => v.Value != null).Select(v => v.Value!.Value).ToList();
      double min = numbers.Count > 0 ? numbers.Min() : 0, max = numbers.Count > 0 ? numbers.Max() : 0;
      var manual = ParseThresholds(ThresholdsText);
      // Пороги по умолчанию выше наибольшего значения отбрасываются (пустые верхние полосы); до 1,0 — остаются все.
      var scale = manual.Count > 0 ? PlateRebarMosaicScale.Manual(manual, field.Diverging)
         : field.DefaultThresholds != null
            ? PlateRebarMosaicScale.Manual(field.DefaultThresholds.Where(t => t <= 1 || t < max), field.Diverging)
         : PlateRebarMosaicScale.Auto(numbers, field.Diverging);
      var colors = BandColors(scale, field.Palette);
      _scale = scale;
      _bandColors = colors;

      var counts = new int[scale.Bands.Count];
      // Особые состояния (отказ подбора, не проверено) — по подписи: у ASP кодов отказа много, категория одна.
      var special = new Dictionary<string, (Color Color, int Count)>();
      int missing = 0;
      var byTag = new Dictionary<string, Color>(StringComparer.Ordinal);
      foreach (var (tag, v) in field.Values)
      {
         if (v.FailureCode is int code)
         {
            var (color, label) = FailureStyle(field.Palette, code);
            byTag[tag] = color;
            special[label] = (color, special.GetValueOrDefault(label).Count + 1);
         }
         else if (v.Value is { } x) { int b = scale.BandOf(x); counts[b]++; byTag[tag] = colors[b]; }
         else missing++;
      }

      var legend = new List<PlateRebarMosaicLegendItem>();
      for (int i = scale.Bands.Count - 1; i >= 0; i--)
         legend.Add(new(Freeze(colors[i]), BandLabel(scale.Bands[i], min, max), counts[i]));
      foreach (var (label, (color, count)) in special)
         legend.Add(new(Freeze(color), label, count));
      if (missing > 0) legend.Add(new(Freeze(Fem3DVM.ShellBgColor), Loc.S("PlateRebarMosaicNoData"), missing));
      Legend = legend;
      OnPropertyChanged(nameof(Legend));

      LegendTitle = Title();
      return WithResultBarColors(new PlateRebarMosaicColoring(byTag, field.Bars) { Both = field.Both });
   }

   /// <summary>Раскраска по категориям (состояние пластин результата): легенда — категории по убыванию номера.</summary>
   PlateRebarMosaicColoring ComputeCategories(Field field, IReadOnlyList<(Color Color, string Label)> categories)
   {
      _scale = null;
      _bandColors = [];
      var counts = new int[categories.Count];
      int missing = 0;
      var byTag = new Dictionary<string, Color>(StringComparer.Ordinal);
      foreach (var (tag, v) in field.Values)
      {
         if (v.Value is double x && (int)x is int k && k >= 0 && k < categories.Count) { counts[k]++; byTag[tag] = categories[k].Color; }
         else missing++;
      }
      var legend = new List<PlateRebarMosaicLegendItem>();
      for (int k = categories.Count - 1; k >= 0; k--)
         legend.Add(new(Freeze(categories[k].Color), categories[k].Label, counts[k]));
      if (missing > 0) legend.Add(new(Freeze(Fem3DVM.ShellBgColor), Loc.S("PlateRebarMosaicNoData"), missing));
      Legend = legend;
      OnPropertyChanged(nameof(Legend));
      LegendTitle = Title();
      return WithResultBarColors(new PlateRebarMosaicColoring(byTag, field.Bars) { Both = field.Both });
   }

   string Title()
   {
      string comp = SelectedComponent!.Label;
      switch (Kind)
      {
         case PlateRebarMosaicSourceKind.Forces:
            return $"{comp}\n{SelectedSubject?.Label}\n{SelectedAggregate.Label}";
         case PlateRebarMosaicSourceKind.Utilization:
            return $"{Loc.S("MosaicUtilization")}\n{SelectedSubject?.Label}"
                   + (Equals(SelectedComponent.Component, "") ? "" : $"\n{comp}");
         case PlateRebarMosaicSourceKind.SelectedBars:
            return $"{comp}\n{SelectedSource!.Label}\n{_selectedFile}";
         case PlateRebarMosaicSourceKind.AssignedBars:
            return $"{comp}\n{SelectedSource!.Label}\n{_assignedFile}";
         case PlateRebarMosaicSourceKind.DifferenceBars:
            return $"{comp}\n{SelectedSource!.Label}\n{_assignedFile} − {_selectedFile}";
         case PlateRebarMosaicSourceKind.Foundation:
            return $"{comp}\n{SelectedSource!.Label}";
         case PlateRebarMosaicSourceKind.Springs:
            return $"{comp}\n{SelectedSource!.Label}\n{Loc.S("MosaicSpringsNote")}";
         case PlateRebarMosaicSourceKind.BatchCracks:
            return $"{comp}\n{SelectedSubject?.Label}"
                   + (_batchMap?.Map.AcrcLimMm is { } lim
                      ? "\n" + string.Format(CultureInfo.CurrentCulture, Loc.S("MosaicBatchAcrcLimit"), lim) : "");
         case PlateRebarMosaicSourceKind.Analysis:
            return $"{comp}\n{SelectedSubject?.Label}\n{ActiveResult?.StepLabel}"
                   + (_resultComputing || _barComputing ? "\n" + Loc.S("FemCsfeaCrackComputing") : "");
         default:
            string unit = Equals(SelectedComponent.Component, PlateRebarMosaicComponent.Transverse) ? "" : Loc.S("PlateRebarMosaicUnit");
            string file = Kind switch
            {
               PlateRebarMosaicSourceKind.Selected => _selectedFile ?? "",
               PlateRebarMosaicSourceKind.Assigned => _assignedFile ?? "",
               PlateRebarMosaicSourceKind.Layout => Loc.S("PlateRebarMosaicLayoutFile"),
               PlateRebarMosaicSourceKind.LayoutDifference => $"{Loc.S("PlateRebarMosaicLayoutFile")} − {_selectedFile}",
               _ => $"{_assignedFile} − {_selectedFile}",
            };
            return $"{comp}{unit}\n{SelectedSource!.Label}\n{file}";
      }
   }

   /// <summary>Шкала acrc, мм: доли предела пакета (граница 1,0 — сам предел); без предела — шкала по умолчанию.</summary>
   static IReadOnlyList<double>? BatchAcrcThresholds(double? limMm)
      => limMm is > 1e-12
         ? [0.25 * limMm.Value, 0.5 * limMm.Value, 0.75 * limMm.Value, 0.9 * limMm.Value, limMm.Value, 1.25 * limMm.Value, 1.5 * limMm.Value]
         : null;

   static (Color Color, string Label) FailureStyle(Palette palette, int code) => palette switch
   {
      _ when code == CrackWithoutRebar => (FailureColor, Loc.S("MosaicCrackWithoutRebar")),
      _ when code == NotConverged => (NotCheckedColor, Loc.S("MosaicNotConverged")),
      Palette.Utilization when code == NotChecked => (NotCheckedColor, Loc.S("MosaicNotChecked")),
      Palette.Utilization => (FailureColor, Loc.S("MosaicFailedNoUtilization")),
      _ => (FailureColor, Loc.S("PlateRebarMosaicFailure")),
   };

   /// <summary>Показать значение КЭ под курсором; null — курсор не над КЭ.</summary>
   public void SetHover(string? elemTag)
   {
      if (elemTag == null || _field == null) { HoverText = ""; return; }
      if (ResultBarForce != null && _barForceValues.TryGetValue(elemTag, out var ends))
      {
         HoverText = $"{Loc.S("MosaicElement")} {elemTag}: {_selectedBarComponent!.Label} "
            + string.Format(Loc.S("FemResultCardEnds"), ends.I.ToString("0.###", CultureInfo.CurrentCulture),
               ends.J.ToString("0.###", CultureInfo.CurrentCulture));
         return;
      }
      if (ResultBarStiffness != null && _barStiffnessValues.TryGetValue(elemTag, out var k3)
          || ResultBarCrack != null && _barCrackValues.TryGetValue(elemTag, out k3))
      {
         string N(double x) => x.ToString("0.###", CultureInfo.CurrentCulture);
         HoverText = $"{Loc.S("MosaicElement")} {elemTag}: {_selectedBarComponent!.Label} {N(k3.I)} · {N(k3.M)} · {N(k3.J)}";
         return;
      }
      string text;
      if (!_field.Values.TryGetValue(elemTag, out var v) || v.IsMissing) text = Loc.S("PlateRebarMosaicNoData");
      else if (v.FailureCode is int code) text = FailureStyle(_field.Palette, code).Label;
      else if (_field.Categories is { } categories && (int)v.Value!.Value is int k && k >= 0 && k < categories.Count)
         text = categories[k].Label;
      else text = v.Value!.Value.ToString("0.###", CultureInfo.CurrentCulture);
      HoverText = $"{Loc.S("MosaicElement")} {elemTag}: {text}" + UtilizationBySections(elemTag);
   }

   /// <summary>Цвет числа подписи значения (на светлой подложке).</summary>
   public static Color LabelTextColor => Color.FromRgb(30, 30, 30);
   /// <summary>Цвет знака отказа «✕» в подписи значения.</summary>
   public static Color LabelFailureColor => Color.FromRgb(200, 0, 0);
   /// <summary>Шкала текущей мозаики знакопеременная — при отборе подписей выделять и минимум.</summary>
   public bool LabelsDiverging => _scale?.IsDiverging == true;

   /// <summary>Формат числа подписи: точность — десятая доля шага порогов шкалы (0…4 знака после запятой; шаг 0,25 →
   /// 2 знака, 5 → 1, 2000 → целые).</summary>
   internal static string LabelFormat(PlateRebarMosaicScale? scale)
   {
      var t = scale?.Thresholds ?? [];
      double step = t.Count == 1 ? Math.Abs(t[0]) : double.PositiveInfinity;
      for (int i = 1; i < t.Count; i++) step = Math.Min(step, t[i] - t[i - 1]);
      int d = double.IsFinite(step) && step > 0 ? Math.Clamp((int)Math.Ceiling(1 - Math.Log10(step) - 1e-9), 0, 4) : 2;
      return d == 0 ? "0" : "0." + new string('#', d);
   }

   /// <summary>Текст числа подписи; малое отрицательное, округлённое до нуля, — «0», а не «-0».</summary>
   internal static string LabelText(double value, string format, IFormatProvider culture)
   {
      string s = value.ToString(format, culture);
      return value < 0 && double.TryParse(s, NumberStyles.Float, culture, out double r) && r == 0 ? s.TrimStart('-') : s;
   }

   /// <summary>
   /// Подписи значений КЭ последней раскраски (<see cref="Compute"/>): число с точностью по шкале, отказ «✕»,
   /// «не проверено» и «не сошлось» — «?», категории — их подписью; КЭ без данных — без подписи. Стержни, окрашенные
   /// своим списком (усилия, жёсткость, трещины при выключенных эпюрах), — по этому списку.
   /// </summary>
   public IReadOnlyList<MosaicValueLabel> ValueLabels()
   {
      if (_field is not { } field) return [];
      var result = new List<MosaicValueLabel>(field.Values.Count);
      string format = LabelFormat(_scale);
      foreach (var (tag, v) in field.Values)
      {
         bool bar = field.Bars || field.Both && _barTagSet.Contains(tag);
         if (bar && _barLabelValues != null || v.IsMissing) continue;
         if (v.FailureCode is int code)
         {
            bool notChecked = FailureStyle(field.Palette, code).Color == NotCheckedColor;
            result.Add(new(tag, notChecked ? "?" : "✕", notChecked ? NotCheckedColor : LabelFailureColor, true, 0, bar));
         }
         else if (field.Categories is { } categories)
         {
            int k = (int)v.Value!.Value;
            if (k >= 0 && k < categories.Count) result.Add(new(tag, categories[k].Label, LabelTextColor, false, k, bar));
         }
         else result.Add(new(tag, LabelText(v.Value!.Value, format, CultureInfo.CurrentCulture), LabelTextColor, false, v.Value.Value, bar));
      }
      if (_barLabelValues != null)
      {
         string barFormat = LabelFormat(_barLabelScale);
         foreach (var (tag, x) in _barLabelValues)
            result.Add(new(tag, LabelText(x, barFormat, CultureInfo.CurrentCulture), LabelTextColor, false, x, true));
      }
      return result;
   }

   /// <summary>Кисп стержня по его сечениям — строками подсказки; пусто — мозаика не Кисп стержней или сечение одно.</summary>
   string UtilizationBySections(string elemTag)
   {
      if (_field is not { Bars: true } || Kind != PlateRebarMosaicSourceKind.Utilization
          || SelectedSubject?.Subject is not CheckInfo check || SelectedComponent?.Component is not string source
          || !int.TryParse(elemTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
         return "";
      // Правило значения сечения — общее с эпюрой (BarDiagram.UtilizationSections): отказ без коэффициента
      // в любой строке сечения — «не проходит», а не наибольший Кисп остальных строк.
      var sections = BarDiagram.UtilizationSections(
         CheckRows(check).Where(r => r.ElemNum == num && r.RebarSource == source));
      if (sections.Count < 2 || sections.Any(s => s.Num == null)) return "";
      var sb = new System.Text.StringBuilder();
      foreach (var (sectionNum, _, _, value, failed) in sections)
      {
         string text = failed ? Loc.S("MosaicFailedNoUtilization")
            : value is double v ? v.ToString("0.###", CultureInfo.CurrentCulture) : Loc.S("MosaicNotChecked");
         sb.Append('\n').Append(string.Format(Loc.S("MosaicHoverSection"), sectionNum, text));
      }
      return sb.ToString();
   }

   internal static SolidColorBrush Freeze(Color c)
   {
      var b = new SolidColorBrush(c);
      b.Freeze();
      return b;
   }

   /// <summary>Пороги из строки «3,93; 5,65 7,85»: разделители «;» и пробел, запятая — десятичная.</summary>
   public static List<double> ParseThresholds(string? text)
   {
      var result = new List<double>();
      if (string.IsNullOrWhiteSpace(text)) return result;
      foreach (string token in text.Split([';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
         if (double.TryParse(token.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            result.Add(v);
      return result;
   }

   internal static Color[] BandColors(PlateRebarMosaicScale scale, Palette palette)
   {
      var bands = scale.Bands;
      var colors = new Color[bands.Count];
      if (palette == Palette.Utilization)
      {
         // Порог 1,0 делит шкалу на «проходит» и «не проходит»; полоса, накрывающая 1, — уже «не проходит».
         int passed = bands.Count(b => !b.IsZero && b.Upper <= 1 + 1e-9), failed = bands.Count - 1 - passed;
         int pi = 0, fi = 0;
         for (int i = 0; i < bands.Count; i++)
            colors[i] = bands[i].IsZero ? ZeroColor
               : bands[i].Upper <= 1 + 1e-9 ? Interpolate(PassedStops, passed <= 1 ? 0 : pi++ / (double)(passed - 1))
               : Interpolate(NotPassedStops, failed <= 1 ? 0 : fi++ / (double)(failed - 1));
         return colors;
      }
      if (!scale.IsDiverging)
      {
         colors[0] = ZeroColor;
         for (int i = 1; i < bands.Count; i++)
            colors[i] = Interpolate(SequentialStops, bands.Count <= 2 ? 1 : (i - 1) / (double)(bands.Count - 2));
         return colors;
      }
      var (negStops, posStops) = palette == Palette.Forces
         ? (NegativeForceStops, PositiveForceStops)
         : (DeficitStops, ReserveStops);
      int neg = bands.Count(b => b.IsNegative), pos = bands.Count(b => b.IsPositive);
      int ni = 0, pj = 0;
      for (int i = 0; i < bands.Count; i++)
      {
         if (bands[i].IsNegative) colors[i] = Interpolate(negStops, neg <= 1 ? 0 : ni++ / (double)(neg - 1));
         else if (bands[i].IsPositive) colors[i] = Interpolate(posStops, pos <= 1 ? 1 : pj++ / (double)(pos - 1));
         else colors[i] = ZeroColor;
      }
      return colors;
   }

   static Color Interpolate(Color[] stops, double t)
   {
      t = Math.Clamp(t, 0, 1) * (stops.Length - 1);
      int i = Math.Min((int)t, stops.Length - 2);
      double f = t - i;
      byte L(byte a, byte b) => (byte)Math.Round(a + (b - a) * f);
      return Color.FromRgb(L(stops[i].R, stops[i + 1].R), L(stops[i].G, stops[i + 1].G), L(stops[i].B, stops[i + 1].B));
   }

   internal static string BandLabel(PlateRebarMosaicBand band, double min, double max)
   {
      static string F(double v) => v.ToString("0.##", CultureInfo.CurrentCulture);
      if (band.IsZero) return "0";
      if (double.IsNegativeInfinity(band.Lower)) return $"{F(Math.Min(min, band.Upper))} … {F(band.Upper)}";
      if (double.IsPositiveInfinity(band.Upper)) return $"{F(band.Lower)} … {F(Math.Max(max, band.Lower))}";
      return $"{F(band.Lower)} … {F(band.Upper)}";
   }
}
