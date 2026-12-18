using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using CScore;
using CScore.Design;
using CScore.Fire.Entities;
using CScore.History;
using CScore.Sp63.Normal;
using CScore.Sp63.CrackWidth;
using CScore.Sp63.Deflection;
using CSfea.Torsion;
using OpenCS.LimitSurface;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

public partial class CalcTaskPropsDialog : Window
{
   public CalcTaskPropsDialog(AppViewModel app, CalcTask? existing = null, string? groupKey = null)
   {
      InitializeComponent();
      // SizeToContent="Height" сам по себе не ограничен экраном: наборы параметров
      // кручения, η и пластин выше рабочей области ноутбука. Ограничиваем высоту здесь,
      // а не в XAML, — у разных машин разное разрешение.
      MaxHeight = SystemParameters.WorkArea.Height * 0.9;
      DataContext = new CalcTaskPropsDlgVM(app, existing, this, groupKey);
   }

   public CalcTask? Result => (DataContext as CalcTaskPropsDlgVM)?.Result;

   bool _syncingJointCombo;

   /// <summary>
   /// Выбор узла продавливания: применяется после закрытия выпадающего списка (вопрос — модальный); если VM выбор не приняла
   /// («Нет»), список возвращается к её значению. SetCurrentValue не снимает привязку OneWay.
   /// </summary>
   void JointCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
   {
      if (_syncingJointCombo || DataContext is not CalcTaskPropsDlgVM vm
          || JointCombo.SelectedItem is not JointChoice choice || choice == vm.SelectedPunchingJoint) return;
      Dispatcher.BeginInvoke(() =>
      {
         if (choice != vm.SelectedPunchingJoint) vm.SelectedPunchingJoint = choice;
         if (Equals(JointCombo.SelectedItem, vm.SelectedPunchingJoint)) return;
         _syncingJointCombo = true;
         try { JointCombo.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, vm.SelectedPunchingJoint); }
         finally { _syncingJointCombo = false; }
      }, System.Windows.Threading.DispatcherPriority.ContextIdle);
   }

   /// <summary>Пока фокус в поиске вида, Enter не подтверждает окно: OK перестаёт быть кнопкой по умолчанию.</summary>
   void KindFilterBox_GotKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) => OkButton.IsDefault = false;
   void KindFilterBox_LostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) => OkButton.IsDefault = true;

   /// <summary>Enter или ↓ в поиске вида задачи раскрывают отфильтрованный список.</summary>
   void KindFilterBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
   {
      if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Down)) return;
      KindCombo.Focus();
      KindCombo.IsDropDownOpen = true;
      e.Handled = true;
   }
}

public class CalcTaskKindItem
{
   public string Id       { get; init; } = "";
   public string Label    { get; init; } = "";
   public string GroupKey { get; init; } = "other";
   public string Group    { get; init; } = "";
}

public class CalcTaskSolverItem
{
   public string Id { get; init; } = "";
   public string Label { get; init; } = "";
}

public class CalcTaskPropsDlgVM : ViewModelBase
{
   readonly AppViewModel _app;
   readonly Window _window;

   public CalcTask? Result { get; private set; }

    readonly List<CrossSection> _allSections;
    string tag = "";
    CalcTaskKindItem? selectedKind;
    CalcTaskSolverItem? selectedSolver;
    CrossSection? selectedSection;
    ForceSet? selectedForceSet;
    LoadItem? selectedForceItem;
    FireSectionDef? selectedFireSection;
    string _fireThermalStatusText = "";
    bool _fireThermalStatusIsProblem;
    FireSnapshotOption? _selectedFireSnapshot;
    FireRCheckParams _fireParams = new();
    string fireNormalizedLimit = "120";
    bool fireTensionAtHeatedFace = true;
    CalcType selectedCalcType = CalcType.C;
    string manualN = "0";
    string manualMx = "0";
    string manualMy = "0";
   // Упрощённая проверка нормального сечения по СП 63
   string sp63NormalShapeKind = "rectangular";
   string sp63NormalSpanLength = "";
   string sp63NormalAxis = "Mx";
   string sp63NormalStructuralScheme = "statically_indeterminate";
   string sp63NormalElementKind = "unspecified";
   string sp63NormalElementType = "reinforced";
   bool sp63NormalCracksNotAllowed;
   string sp63NormalExposureCondition = "unspecified";
   bool sp63NormalIsPrecast;
   string sp63NormalElementLength = "6";
   string sp63NormalEffectiveLengthL0 = "6";
   string sp63NormalStabilityMode = "member";
   string sp63NormalPsi = "0";
   string sp63NormalSlendernessThreshold = "14";
   bool sp63NormalUseManualForces;
   string sp63NormalManualN = "0";
   string sp63NormalManualMx = "0";
   string sp63NormalManualMy = "0";
   // Упрощённая проверка ширины раскрытия трещин по СП 63
   string sp63CrackWidthShapeKind = "rectangular";
   string sp63CrackWidthAxis = "Mx";
   string sp63CrackWidthPhi1 = "1";
   string sp63CrackWidthPhi2 = "0.5";
   string sp63CrackWidthAcrcLimMm = "0.3";
   string sp63CrackWidthMode = "long_and_short";
   string sp63CrackWidthLongTermShare = "1";
   string sp63CrackWidthAcrcLimShortMm = "0.4";
   string sp63CrackWidthHumidity = "40_75";
   string sp63CrackWidthWplMethod = "gamma";
   bool sp63CrackWidthUseManualForces;
   string sp63CrackWidthManualN = "0";
   string sp63CrackWidthManualMx = "0";
   string sp63CrackWidthManualMy = "0";
   string sp63DeflectionShapeKind = "rectangular";
   string sp63DeflectionAxis = "Mx";
   string sp63DeflectionScheme = "simply_supported_uniform";
   string sp63DeflectionForcesMode = "total_only";
   string sp63DeflectionSpan = "6";
   string sp63DeflectionLimit = "20";
   string sp63DeflectionShare = "1";
   string sp63DeflectionHumidity = "40_75";
   string sp63DeflectionWplMethod = "gamma";
   bool sp63DeflectionUseManualForces;
   string sp63DeflectionN = "0", sp63DeflectionMx = "0", sp63DeflectionMy = "0";
   string sp63DeflectionNLong = "0", sp63DeflectionMxLong = "0", sp63DeflectionMyLong = "0";
    string openSeesSpatialAngleStep = "45";
    string openSeesSpatialAdditionalSlices = "2";
     string openSeesCurvatureStep = "0.0005";
     string openSeesMaxSteps = "200";
    string openSeesSpatialTimeoutSeconds = "300";
    string openSeesSpatialExecutablePath = "";
    // Eta (п. 8.1.15 СП63.13330)
    bool etaEnabled, etaIterative;
    string etaL = "6.0", etaMuX = "1.0", etaMuY = "1.0", etaPsiX = "1.0", etaPsiY = "1.0";
    string etaSlendernessThreshold = "14";
    // Shell simpl
    PlateSection? selectedShellSimplSection;
    ForceSet? selectedShellForceSet;
    ShellLoadItem? selectedShellForceItem;
    bool autoStressToForce = true;
    string shellSimplNx = "0", shellSimplNy = "0", shellSimplNxy = "0";
    string shellSimplMx = "0", shellSimplMy = "0", shellSimplMxy = "0";
    string shellSimplQx = "0", shellSimplQy = "0";
    string shellSimplStepDeg = "10";
    string shellSimplAcrcLim = "0.3";
    string shellSimplPhi1 = "1.0";
    string shellSimplPhi2 = "0.5";
   // 0 — НДМ полосы (новые задачи), 1 — формулы СП 63 (сохранённые без поля strip_model).
   int shellSimplStripModelIndex = 0;
   // 0 — по фасеткам (по умолчанию), 1 — через ограничения r(θ)/As_n(θ).
   int shellSimplCapriCheckModeIndex = 0;
    // Crack width
    string crackWidthAcrcUltLong = "0.3";
    string crackWidthAcrcUltShort = "0.4";
    string crackWidthPhi2 = "0.5";
    string crackWidthForcesMode = "total_only";
    string crackWidthLongShare = "0.7";
    bool crackWidthLongPartUseNL;
   string crackWidthManualNLong = "0";
   string crackWidthManualMxLong = "0";
   string crackWidthManualMyLong = "0";
   ForceSet? crackWidthLongForceSet;
   LoadItem? crackWidthLongForceItem;
   string _crackWidthLongForceItemFilter = "";
   string totalCurvatureForcesMode = "total_only";
   string momentCurvatureNMode = "constant";
   bool momentCurvatureUsePsi = true;
   string momentCurvatureAuxPointsText = "10";
   string momentCurvatureStepMode = "curvature";
   string totalCurvatureLongShare = "0.7";
   string totalCurvatureManualMxLong = "0";
   string totalCurvatureManualMyLong = "0";
   // Steel check
   bool steelUseManualForces;
   string steelManualVx = "0", steelManualVy = "0", steelManualT = "0";
    string torsionElementSize = "0.05", torsionMk = "";
    string torsionVx = "", torsionVy = "";
    string torsionN = "", torsionMx = "", torsionMy = "";
    string torsionAutoH0 = "0.05";
    string torsionAutoRuns = "3";
    double _lastTorsionLmin = double.NaN;
    bool _torsionH0UserOverride;
    int _torsionTriangulationIndex;
    int _torsionFemOrderIndex;
    bool torsionAutoConverge;
   string shearForceSource = "constant";
   string shearApplicabilityMode = "standard_auto";
   string shearManualN = "0", shearManualMx = "0", shearManualMy = "0", shearManualT = "0";
   string shearManualVy = "0", shearManualVx = "0";
   string shearOverrideVyB = "", shearOverrideVxB = "";
   string _forceItemFilter = "", _shellForceItemFilter = "", _kindFilter = "";
   CancellationTokenSource? _torsionPreviewDebounceCts;

   public string Tag { get => tag; set { tag = value; OnPropertyChanged(); } }

   public string ManualN  { get => manualN;  set { manualN  = value; OnPropertyChanged(); } }
   public string ManualMx { get => manualMx; set { manualMx = value; OnPropertyChanged(); } }
   public string ManualMy { get => manualMy; set { manualMy = value; OnPropertyChanged(); } }

   /// <summary>Задача упрощённой проверки нормального сечения по СП 63.</summary>
   public bool IsSp63Normal => Kind == "sp63_normal";

   /// <summary>Показывать параметры упрощённой проверки нормального сечения.</summary>
   public bool ShowSp63NormalFields => IsSp63Normal;

   /// <summary>Идентификатор формы: rectangular, tee, circular или annular.</summary>
   public string Sp63NormalShapeKind
   {
      get => sp63NormalShapeKind;
      set
      {
         sp63NormalShapeKind = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowSp63NormalSpanLength));
         OnPropertyChanged(nameof(ShowSp63NormalAxis));
      }
   }

   /// <summary>Пролёт элемента l для учёта свесов полки тавра, м.</summary>
   public string Sp63NormalSpanLength
   {
      get => sp63NormalSpanLength;
      set { sp63NormalSpanLength = value; OnPropertyChanged(); }
   }

   /// <summary>Показывать поле пролёта для таврового/двутаврового сечения.</summary>
   public bool ShowSp63NormalSpanLength => IsSp63Normal && Sp63NormalShapeKind == "tee";

   /// <summary>Показывать выбор оси: для круглых форм используется результирующий момент.</summary>
   public bool ShowSp63NormalAxis => IsSp63Normal &&
      Sp63NormalShapeKind is not ("circular" or "annular");

   /// <summary>Плоскость одноосной проверки: Mx или My.</summary>
   public string Sp63NormalAxis
   {
      get => sp63NormalAxis;
      set { sp63NormalAxis = value; OnPropertyChanged(); }
   }

   /// <summary>Вид конструкции: reinforced (раздел 8) или concrete (бетонный, раздел 7).</summary>
   public string Sp63NormalElementType
   {
      get => sp63NormalElementType;
      set
      {
         sp63NormalElementType = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowSp63NormalCracksNotAllowed));
      }
   }

   /// <summary>Бетонный элемент, в котором трещины не допускаются (п. 7.1.9, условие (7.4)).</summary>
   public bool Sp63NormalCracksNotAllowed
   {
      get => sp63NormalCracksNotAllowed;
      set { sp63NormalCracksNotAllowed = value; OnPropertyChanged(); }
   }

   /// <summary>Флаг «трещины не допускаются» имеет смысл только для бетонного элемента.</summary>
   public bool ShowSp63NormalCracksNotAllowed =>
      string.Equals(Sp63NormalElementType, "concrete", StringComparison.OrdinalIgnoreCase);

   /// <summary>Тип элемента для пп. 10.3.5 и 10.3.8 (расстояния между стержнями).</summary>
   public string Sp63NormalElementKind
   {
      get => sp63NormalElementKind;
      set { sp63NormalElementKind = value; OnPropertyChanged(); }
   }

   /// <summary>Условия эксплуатации по таблице 10.1 (защитный слой, п. 10.3.2).</summary>
   public string Sp63NormalExposureCondition
   {
      get => sp63NormalExposureCondition;
      set { sp63NormalExposureCondition = value; OnPropertyChanged(); }
   }

   /// <summary>Сборный элемент: защитный слой по таблице 10.1 уменьшается на 5 мм.</summary>
   public bool Sp63NormalIsPrecast
   {
      get => sp63NormalIsPrecast;
      set { sp63NormalIsPrecast = value; OnPropertyChanged(); }
   }

   /// <summary>Схема элемента для выбора сочетания эксцентриситетов.</summary>
   public string Sp63NormalStructuralScheme
   {
      get => sp63NormalStructuralScheme;
      set { sp63NormalStructuralScheme = value; OnPropertyChanged(); }
   }

   /// <summary>Длина элемента или расстояние между закреплениями, м.</summary>
   public string Sp63NormalElementLength
   {
      get => sp63NormalElementLength;
      set { sp63NormalElementLength = value; OnPropertyChanged(); }
   }

   /// <summary>Расчётная длина элемента l0, м.</summary>
   public string Sp63NormalEffectiveLengthL0
   {
      get => sp63NormalEffectiveLengthL0;
      set { sp63NormalEffectiveLengthL0 = value; OnPropertyChanged(); }
   }

   /// <summary>Режим проверки устойчивости.</summary>
   public string Sp63NormalStabilityMode
   {
      get => sp63NormalStabilityMode;
      set
      {
         sp63NormalStabilityMode = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(Sp63NormalMemberMode));
      }
   }

   /// <summary>Выполнять проверку как элемента с учётом η.</summary>
   public bool Sp63NormalMemberMode => Sp63NormalStabilityMode == "member";

   /// <summary>Относительная длительная составляющая момента ψ.</summary>
   public string Sp63NormalPsi
   {
      get => sp63NormalPsi;
      set { sp63NormalPsi = value; OnPropertyChanged(); }
   }

   /// <summary>Порог гибкости l0/i (п. 8.1.2).</summary>
   public string Sp63NormalSlendernessThreshold
   {
      get => sp63NormalSlendernessThreshold;
      set { sp63NormalSlendernessThreshold = value; OnPropertyChanged(); }
   }

   /// <summary>Использовать ручные N, Mx и My вместо строки набора.</summary>
   public bool Sp63NormalUseManualForces
   {
      get => sp63NormalUseManualForces;
      set
      {
         if (value && !sp63NormalUseManualForces && SelectedForceItem is { } item)
         {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Sp63NormalManualN = item.N.ToString("G6", inv);
            Sp63NormalManualMx = item.Mx.ToString("G6", inv);
            Sp63NormalManualMy = item.My.ToString("G6", inv);
         }
         sp63NormalUseManualForces = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowSp63NormalForceSet));
         OnPropertyChanged(nameof(ShowSp63NormalManualForces));
         OnPropertyChanged(nameof(ShowStandardForce));
         OnPropertyChanged(nameof(ShowForceItem));
      }
   }

   /// <summary>Показывать выбор строки набора усилий для нормальной проверки.</summary>
   public bool ShowSp63NormalForceSet => IsSp63Normal && !Sp63NormalUseManualForces;

   /// <summary>Показывать ручные усилия нормальной проверки.</summary>
   public bool ShowSp63NormalManualForces => IsSp63Normal && Sp63NormalUseManualForces;

   /// <summary>Ручная продольная сила, кН.</summary>
   public string Sp63NormalManualN
   {
      get => sp63NormalManualN;
      set { sp63NormalManualN = value; OnPropertyChanged(); }
   }

   /// <summary>Ручной момент Mx, кН·м.</summary>
   public string Sp63NormalManualMx
   {
      get => sp63NormalManualMx;
      set { sp63NormalManualMx = value; OnPropertyChanged(); }
   }

   /// <summary>Ручной момент My, кН·м.</summary>
   public string Sp63NormalManualMy
   {
      get => sp63NormalManualMy;
      set { sp63NormalManualMy = value; OnPropertyChanged(); }
   }

   /// <summary>Задача упрощённой проверки ширины раскрытия трещин по СП 63.</summary>
   public bool IsSp63CrackWidth => Kind == "sp63_crack_width";

   /// <summary>Отдельная формульная задача прогиба по СП 63.</summary>
   public bool IsSp63Deflection => Kind == "sp63_deflection";
   /// <summary>Показывать параметры формульного прогиба.</summary>
   public bool ShowSp63DeflectionFields => IsSp63Deflection;
   /// <summary>Ось изгиба.</summary>
   public string Sp63DeflectionAxis { get => sp63DeflectionAxis; set { sp63DeflectionAxis = value; OnPropertyChanged(); } }

   /// <summary>Идентификатор формы сечения: rectangular или tee (тавр/двутавр).</summary>
   public string Sp63DeflectionShapeKind
   {
      get => sp63DeflectionShapeKind;
      set { sp63DeflectionShapeKind = value; OnPropertyChanged(); }
   }
   /// <summary>Идентификатор схемы.</summary>
   public string Sp63DeflectionScheme
   {
      get => sp63DeflectionScheme;
      set { sp63DeflectionScheme = value; OnPropertyChanged(); OnPropertyChanged(nameof(Sp63DeflectionCoefficient)); }
   }
   /// <summary>Коэффициент S выбранной схемы.</summary>
   public string Sp63DeflectionCoefficient =>
      CScore.Sp63.Deflection.Sp63DeflectionScheme.TryParse(Sp63DeflectionScheme, out var scheme)
         ? CScore.Sp63.Deflection.Sp63DeflectionScheme.Coefficient(scheme).ToString("G6", System.Globalization.CultureInfo.InvariantCulture)
         : "";
   /// <summary>Режим получения длительной нагрузки.</summary>
   public string Sp63DeflectionForcesMode
   {
      get => sp63DeflectionForcesMode;
      set { sp63DeflectionForcesMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowSp63DeflectionShare)); OnPropertyChanged(nameof(ShowSp63DeflectionManualLong)); }
   }
   public string Sp63DeflectionSpan { get => sp63DeflectionSpan; set { sp63DeflectionSpan = value; OnPropertyChanged(); } }
   public string Sp63DeflectionLimit { get => sp63DeflectionLimit; set { sp63DeflectionLimit = value; OnPropertyChanged(); } }
   public string Sp63DeflectionShare { get => sp63DeflectionShare; set { sp63DeflectionShare = value; OnPropertyChanged(); } }
   public string Sp63DeflectionHumidity { get => sp63DeflectionHumidity; set { sp63DeflectionHumidity = value; OnPropertyChanged(); } }
   /// <summary>Способ определения Wpl задачи прогиба: gamma (8.122) или stress_diagram (п. 8.2.10).</summary>
   public string Sp63DeflectionWplMethod { get => sp63DeflectionWplMethod; set { sp63DeflectionWplMethod = value; OnPropertyChanged(); } }
   public bool Sp63DeflectionUseManualForces
   {
      get => sp63DeflectionUseManualForces;
      set
      {
         if (value && !sp63DeflectionUseManualForces && SelectedForceItem is { } item)
         {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Sp63DeflectionN = item.N.ToString("G6", inv);
            Sp63DeflectionMx = item.Mx.ToString("G6", inv);
            Sp63DeflectionMy = item.My.ToString("G6", inv);
         }
         sp63DeflectionUseManualForces = value;
         OnPropertyChanged(); OnPropertyChanged(nameof(ShowSp63DeflectionManualForces));
         OnPropertyChanged(nameof(ShowSp63DeflectionForceSet)); OnPropertyChanged(nameof(ShowForceItem));
         OnPropertyChanged(nameof(ShowStandardForce));
      }
   }
   public bool ShowSp63DeflectionForceSet => IsSp63Deflection && !Sp63DeflectionUseManualForces;
   public bool ShowSp63DeflectionManualForces => IsSp63Deflection && Sp63DeflectionUseManualForces;
   public bool ShowSp63DeflectionShare => IsSp63Deflection && Sp63DeflectionForcesMode == "share";
   public bool ShowSp63DeflectionManualLong => IsSp63Deflection && Sp63DeflectionForcesMode == "manual";
   public string Sp63DeflectionN { get => sp63DeflectionN; set { sp63DeflectionN = value; OnPropertyChanged(); } }
   public string Sp63DeflectionMx { get => sp63DeflectionMx; set { sp63DeflectionMx = value; OnPropertyChanged(); } }
   public string Sp63DeflectionMy { get => sp63DeflectionMy; set { sp63DeflectionMy = value; OnPropertyChanged(); } }
   public string Sp63DeflectionNLong { get => sp63DeflectionNLong; set { sp63DeflectionNLong = value; OnPropertyChanged(); } }
   public string Sp63DeflectionMxLong { get => sp63DeflectionMxLong; set { sp63DeflectionMxLong = value; OnPropertyChanged(); } }
   public string Sp63DeflectionMyLong { get => sp63DeflectionMyLong; set { sp63DeflectionMyLong = value; OnPropertyChanged(); } }

   /// <summary>Показывать параметры упрощённой проверки ширины раскрытия трещин.</summary>
   public bool ShowSp63CrackWidthFields => IsSp63CrackWidth;

   /// <summary>Идентификатор формы сечения: rectangular или tee (тавр/двутавр).</summary>
   public string Sp63CrackWidthShapeKind
   {
      get => sp63CrackWidthShapeKind;
      set { sp63CrackWidthShapeKind = value; OnPropertyChanged(); }
   }

   /// <summary>Плоскость одноосной проверки: Mx или My.</summary>
   public string Sp63CrackWidthAxis
   {
      get => sp63CrackWidthAxis;
      set { sp63CrackWidthAxis = value; OnPropertyChanged(); }
   }

   /// <summary>Режим проверки: long_and_short (п. 8.2.7) или single_term (одна составляющая с φ1).</summary>
   public string Sp63CrackWidthMode
   {
      get => sp63CrackWidthMode;
      set
      {
         sp63CrackWidthMode = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowSp63CrackWidthSingleTerm));
         OnPropertyChanged(nameof(ShowSp63CrackWidthLongAndShort));
      }
   }

   /// <summary>Показывать поля одиночного режима (φ1).</summary>
   public bool ShowSp63CrackWidthSingleTerm => sp63CrackWidthMode != "long_and_short";

   /// <summary>Показывать поля полного режима п. 8.2.7 (ψ, предел непродолжительного раскрытия).</summary>
   public bool ShowSp63CrackWidthLongAndShort => sp63CrackWidthMode == "long_and_short";

   /// <summary>Доля длительных нагрузок ψ = Ml/M.</summary>
   public string Sp63CrackWidthLongTermShare
   {
      get => sp63CrackWidthLongTermShare;
      set { sp63CrackWidthLongTermShare = value; OnPropertyChanged(); }
   }

   /// <summary>Предельная ширина непродолжительного раскрытия трещин, мм.</summary>
   public string Sp63CrackWidthAcrcLimShortMm
   {
      get => sp63CrackWidthAcrcLimShortMm;
      set { sp63CrackWidthAcrcLimShortMm = value; OnPropertyChanged(); }
   }

   /// <summary>Влажность среды для кривизны: above_75, 40_75 или below_40 (таблицы 6.10, 6.12).</summary>
   public string Sp63CrackWidthHumidity
   {
      get => sp63CrackWidthHumidity;
      set { sp63CrackWidthHumidity = value; OnPropertyChanged(); }
   }

   /// <summary>Способ определения Wpl задачи ширины трещин: gamma (8.122) или stress_diagram (п. 8.2.10).</summary>
   public string Sp63CrackWidthWplMethod
   {
      get => sp63CrackWidthWplMethod;
      set { sp63CrackWidthWplMethod = value; OnPropertyChanged(); }
   }

   /// <summary>Коэффициент длительности действия нагрузки φ1 (п. 8.2.10).</summary>
   public string Sp63CrackWidthPhi1
   {
      get => sp63CrackWidthPhi1;
      set { sp63CrackWidthPhi1 = value; OnPropertyChanged(); }
   }

   /// <summary>Коэффициент профиля арматуры φ2 (п. 8.2.10).</summary>
   public string Sp63CrackWidthPhi2
   {
      get => sp63CrackWidthPhi2;
      set { sp63CrackWidthPhi2 = value; OnPropertyChanged(); }
   }

   /// <summary>Предельно допустимая ширина раскрытия трещин, мм.</summary>
   public string Sp63CrackWidthAcrcLimMm
   {
      get => sp63CrackWidthAcrcLimMm;
      set { sp63CrackWidthAcrcLimMm = value; OnPropertyChanged(); }
   }

   /// <summary>Использовать ручные N, Mx и My вместо строки набора.</summary>
   public bool Sp63CrackWidthUseManualForces
   {
      get => sp63CrackWidthUseManualForces;
      set
      {
         if (value && !sp63CrackWidthUseManualForces && SelectedForceItem is { } item)
         {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Sp63CrackWidthManualN = item.N.ToString("G6", inv);
            Sp63CrackWidthManualMx = item.Mx.ToString("G6", inv);
            Sp63CrackWidthManualMy = item.My.ToString("G6", inv);
         }
         sp63CrackWidthUseManualForces = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowSp63CrackWidthForceSet));
         OnPropertyChanged(nameof(ShowSp63CrackWidthManualForces));
         OnPropertyChanged(nameof(ShowStandardForce));
         OnPropertyChanged(nameof(ShowForceItem));
      }
   }

   /// <summary>Показывать выбор строки набора усилий для проверки трещиностойкости.</summary>
   public bool ShowSp63CrackWidthForceSet => IsSp63CrackWidth && !Sp63CrackWidthUseManualForces;

   /// <summary>Показывать ручные усилия проверки трещиностойкости.</summary>
   public bool ShowSp63CrackWidthManualForces => IsSp63CrackWidth && Sp63CrackWidthUseManualForces;

   /// <summary>Ручная продольная сила, кН.</summary>
   public string Sp63CrackWidthManualN
   {
      get => sp63CrackWidthManualN;
      set { sp63CrackWidthManualN = value; OnPropertyChanged(); }
   }

   /// <summary>Ручной момент Mx, кН·м.</summary>
   public string Sp63CrackWidthManualMx
   {
      get => sp63CrackWidthManualMx;
      set { sp63CrackWidthManualMx = value; OnPropertyChanged(); }
   }

   /// <summary>Ручной момент My, кН·м.</summary>
   public string Sp63CrackWidthManualMy
   {
      get => sp63CrackWidthManualMy;
      set { sp63CrackWidthManualMy = value; OnPropertyChanged(); }
   }

   public bool IsStrainState => Kind == "strain_state";

   /// <summary>
   /// Виды задач, поддерживающие блок η (п. 8.1.15): состояние деформаций
   /// (N фиксирован по определению) и поиск предельного момента при
   /// фиксированном N (limit_moment) — в обоих случаях N не меняется в ходе
   /// решения, что позволяет пересчитывать η без риска потери устойчивости
   /// поиска. limit_force/limit_axial (N — искомая величина) пока не
   /// поддерживаются — см. RodEtaWiring/LimitForceSolver.MomentFactor.
   /// </summary>
   public bool SupportsEta => Kind is "strain_state" or "strain_state_batch"
      or "limit_moment" or "limit_moment_batch"
      or "crack_width" or "crack_width_batch";

   public bool EtaEnabled
   {
      get => etaEnabled;
      set
      {
         etaEnabled = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowEtaFields));
         OnPropertyChanged(nameof(ShowEtaFormulaFields));
         OnPropertyChanged(nameof(ShowEtaPsiFields));
         OnPropertyChanged(nameof(ShowEtaAutoPsiHint));
      }
   }

   public bool EtaIterative
   {
      get => etaIterative;
      set
      {
         etaIterative = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowEtaFormulaFields));
         OnPropertyChanged(nameof(ShowEtaPsiFields));
      }
   }

   public string EtaL    { get => etaL;    set { etaL    = value; OnPropertyChanged(); } }
   public string EtaMuX  { get => etaMuX;  set { etaMuX  = value; OnPropertyChanged(); } }
   public string EtaMuY  { get => etaMuY;  set { etaMuY  = value; OnPropertyChanged(); } }
   public string EtaPsiX { get => etaPsiX; set { etaPsiX = value; OnPropertyChanged(); } }
   public string EtaPsiY { get => etaPsiY; set { etaPsiY = value; OnPropertyChanged(); } }
   public string EtaSlendernessThreshold
   {
      get => etaSlendernessThreshold;
      set
      {
         etaSlendernessThreshold = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(IsEtaThresholdCustom));
      }
   }

   /// <summary>
   /// true — порог гибкости задан вручную и отличается от нормативного 14 (единицы l0/i).
   /// Показывает предупреждение: значение трактуется как l0/i, поэтому в проектах,
   /// сохранённых до перевода условия п. 8.1.2 на l0/i, его нужно проверить.
   /// </summary>
   public bool IsEtaThresholdCustom =>
      double.TryParse(etaSlendernessThreshold, System.Globalization.NumberStyles.Float,
         System.Globalization.CultureInfo.InvariantCulture, out var threshold)
      && Math.Abs(threshold - CScore.Sp63.EccentricityAmplifier.SlendernessThreshold) > 1e-9;

   /// <summary>Показывать блок η целиком — для strain_state и strain_state_batch при включённой галке.</summary>
   public bool ShowEtaFields => SupportsEta && EtaEnabled;

   /// <summary>Поля ψ (доля длительности момента) — только для буквального (формульного) режима.</summary>
   public bool ShowEtaFormulaFields => ShowEtaFields && !EtaIterative;

   /// <summary>ψx/ψy вручную — не для трещин (там авто из M_long/M_total).</summary>
   public bool ShowEtaPsiFields => ShowEtaFormulaFields && !IsCrackWidthAny;

   /// <summary>Подсказка про авто-ψ для задач ширины трещин.</summary>
   public bool ShowEtaAutoPsiHint => SupportsEta && IsCrackWidthAny;

   public bool IsLimitSingle  => IsLimitSingleKind(Kind);
   public bool ShowManualForces => Kind == "strain_state" || IsLimitSingle || (IsSteelCheck && SteelUseManualForces)
      || IsCracking || IsCrackWidth || IsTotalCurvature || IsMomentCurvatureBiaxial;

   static bool IsLimitSingleKind(string kind)
      => kind is "limit_force" or "limit_moment" or "limit_axial";

   static bool Pass(string filter, string? label) =>
      string.IsNullOrEmpty(filter) ||
      (label ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);

     public CalcTaskKindItem? SelectedKind
     {
        get => selectedKind;
        set
        {
           selectedKind = value;
           if (value != null)
              Kind = value.Id;
           OnPropertyChanged();
           OnPropertyChanged(nameof(IsFireKind));
           OnPropertyChanged(nameof(ShowRegularSection));
           OnPropertyChanged(nameof(IsFireBatchKind));
           OnPropertyChanged(nameof(IsFireNoForceKind));
           OnPropertyChanged(nameof(ShowFireCurvatureFields));
           OnPropertyChanged(nameof(ShowFireSnapshot));
           OnPropertyChanged(nameof(IsStrainBatch));
           OnPropertyChanged(nameof(IsLimitBatch));
           OnPropertyChanged(nameof(IsLimitSingle));
           OnPropertyChanged(nameof(IsSp63Normal));
           OnPropertyChanged(nameof(ShowSp63NormalFields));
           OnPropertyChanged(nameof(ShowSp63NormalSpanLength));
           OnPropertyChanged(nameof(ShowSp63NormalAxis));
           OnPropertyChanged(nameof(ShowSp63NormalForceSet));
           OnPropertyChanged(nameof(ShowSp63NormalManualForces));
           OnPropertyChanged(nameof(IsSp63CrackWidth));
           OnPropertyChanged(nameof(ShowSp63CrackWidthFields));
           OnPropertyChanged(nameof(IsSp63Deflection));
           OnPropertyChanged(nameof(ShowSp63DeflectionFields));
           OnPropertyChanged(nameof(ShowSp63DeflectionForceSet));
           OnPropertyChanged(nameof(ShowSp63DeflectionManualForces));
           OnPropertyChanged(nameof(ShowSp63DeflectionShare));
           OnPropertyChanged(nameof(ShowSp63DeflectionManualLong));
           OnPropertyChanged(nameof(ShowSp63CrackWidthForceSet));
           OnPropertyChanged(nameof(ShowSp63CrackWidthManualForces));
           OnPropertyChanged(nameof(ShowForceItem));
           OnPropertyChanged(nameof(ShowManualForces));
           OnPropertyChanged(nameof(ShowShearManualForces));
           OnPropertyChanged(nameof(ShowSolverMethod));
           OnPropertyChanged(nameof(IsLoadHistory));
           OnPropertyChanged(nameof(IsShellSimpl));
           OnPropertyChanged(nameof(IsShellSimplCapri));
           OnPropertyChanged(nameof(IsShellSimplSls));
           OnPropertyChanged(nameof(IsShellSimplBatch));
           OnPropertyChanged(nameof(IsShellSimplDesign));
           OnPropertyChanged(nameof(ShowShellSimplStripModel));
           OnPropertyChanged(nameof(ShowShellSimplCapriCheckMode));
           OnPropertyChanged(nameof(ShowShellSimplShear));
           OnPropertyChanged(nameof(ShowCapraShearOption));
           OnPropertyChanged(nameof(ShearInputsEnabled));
           OnPropertyChanged(nameof(IsShellStrain));
           OnPropertyChanged(nameof(IsShellStrainBatch));
           OnPropertyChanged(nameof(IsShellLayered));
           OnPropertyChanged(nameof(IsShellLayeredBatch));
           OnPropertyChanged(nameof(IsShellLayeredUls));
           OnPropertyChanged(nameof(IsShellLayeredSls));
           OnPropertyChanged(nameof(IsShellLayeredUlsBatch));
           OnPropertyChanged(nameof(IsShellLayeredSlsBatch));
           OnPropertyChanged(nameof(ShowSlsCrackParams));
           OnPropertyChanged(nameof(IsPlatePanel));
           OnPropertyChanged(nameof(IsPlateBatch));
           OnPropertyChanged(nameof(FilteredCalcTypes));
           OnPropertyChanged(nameof(ShowStandardForce));
         OnPropertyChanged(nameof(IsPrestressLoss));
         OnPropertyChanged(nameof(IsPunching)); OnPropertyChanged(nameof(ShowPunchingJoint)); OnPropertyChanged(nameof(ShowPunchingJointMissing));
         OnPropertyChanged(nameof(ShowRegularSection));
         OnPropertyChanged(nameof(IsSteelCheck));
         OnPropertyChanged(nameof(IsSteelBatch));
         OnPropertyChanged(nameof(ShowSteelManualToggle));
         OnPropertyChanged(nameof(ShowSteelManualForces));
         OnPropertyChanged(nameof(IsCracking));
         OnPropertyChanged(nameof(IsCrackingBatch));
         OnPropertyChanged(nameof(IsCrackWidth));
         OnPropertyChanged(nameof(IsCrackWidthBatch));
         OnPropertyChanged(nameof(IsCrackWidthAny));
         OnPropertyChanged(nameof(IsAcrcSurface));
         OnPropertyChanged(nameof(ShowCrackWidthParams));
         OnPropertyChanged(nameof(IsTotalCurvature));
         OnPropertyChanged(nameof(IsTotalCurvatureBatch));
         OnPropertyChanged(nameof(IsTotalCurvatureAny));
         OnPropertyChanged(nameof(IsMomentCurvatureBiaxial));
           OnPropertyChanged(nameof(IsOpenSeesSpatialInteraction));
           OnPropertyChanged(nameof(IsLimitSurface));
           OnPropertyChanged(nameof(OpenSeesForceSetNPreview));
           OnPropertyChanged(nameof(OpenSeesSpatialPointCount));
            OnPropertyChanged(nameof(IsOpenSeesSpatialInteraction));
            OnPropertyChanged(nameof(IsLimitSurface));
         OnPropertyChanged(nameof(CrackWidthForcesModeItems));
         if (CrackWidthForcesModeItems.TrueForAll(i => i.Id != CrackWidthForcesMode))
            CrackWidthForcesMode = "total_only";
         OnPropertyChanged(nameof(ShowCrackWidthShare));
         OnPropertyChanged(nameof(ShowCrackWidthManual));
         OnPropertyChanged(nameof(ShowCrackWidthForceItemLong));
         OnPropertyChanged(nameof(ShowCrackWidthTwoSets));
         OnPropertyChanged(nameof(TotalCurvatureForcesModeItems));
         if (TotalCurvatureForcesModeItems.TrueForAll(i => i.Id != TotalCurvatureForcesMode))
            TotalCurvatureForcesMode = "total_only";
         OnPropertyChanged(nameof(ShowTotalCurvatureShare));
         OnPropertyChanged(nameof(ShowTotalCurvatureManual));
         OnPropertyChanged(nameof(IsTorsion));
         OnPropertyChanged(nameof(IsTorsionFem));
         OnPropertyChanged(nameof(IsShearInclined));
         OnPropertyChanged(nameof(IsShearInclinedBatch));
         OnPropertyChanged(nameof(ShowManualForces));
         OnPropertyChanged(nameof(IsStrainState));
         OnPropertyChanged(nameof(SupportsEta));
         OnPropertyChanged(nameof(ShowEtaFields));
         OnPropertyChanged(nameof(ShowEtaFormulaFields));
         OnPropertyChanged(nameof(ShowEtaPsiFields));
         OnPropertyChanged(nameof(ShowEtaAutoPsiHint));
         NotifyTorsionForceProps();
         RefreshTorsionMeshPreview();
         RefreshTorsionLmin();
         OnPropertyChanged(nameof(ShowTorsionAutoParams));
         OnPropertyChanged(nameof(ShowTorsionElementSize));
         OnPropertyChanged(nameof(ShowTorsionAutoRunsWarn));
         if (!FilteredCalcTypes.Contains(SelectedCalcType))
             SelectedCalcType = FilteredCalcTypes[0];
         RebarDesign.AllowManualForces = Kind != "rebar_design_batch";
         OnPropertyChanged(nameof(IsRebarDesign));
         OnPropertyChanged(nameof(IsRebarDesignBatch));
         OnPropertyChanged(nameof(ShowRebarDesignFields));
     }
 }

    public string Kind
     {
        get => selectedKind?.Id ?? "strain_state";
        set
        {
            selectedKind = AvailableKinds.FirstOrDefault(k => k.Id == value) ?? AvailableKinds[0];
            if (ShowManualForces && SelectedForceItem != null)
            {
               var fi = SelectedForceItem;
               var inv = System.Globalization.CultureInfo.InvariantCulture;
               ManualN  = fi.N.ToString("G6", inv);
               ManualMx = fi.Mx.ToString("G6", inv);
               ManualMy = fi.My.ToString("G6", inv);
               SelectedForceItem = null;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedKind));
           OnPropertyChanged(nameof(IsFireKind));
           OnPropertyChanged(nameof(ShowRegularSection));
           OnPropertyChanged(nameof(IsFireBatchKind));
           OnPropertyChanged(nameof(IsFireNoForceKind));
           OnPropertyChanged(nameof(ShowFireCurvatureFields));
           OnPropertyChanged(nameof(ShowFireSnapshot));
           OnPropertyChanged(nameof(IsStrainBatch));
           OnPropertyChanged(nameof(IsLimitBatch));
           OnPropertyChanged(nameof(IsLimitSingle));
           OnPropertyChanged(nameof(IsSp63Normal));
           OnPropertyChanged(nameof(ShowSp63NormalFields));
           OnPropertyChanged(nameof(ShowSp63NormalSpanLength));
           OnPropertyChanged(nameof(ShowSp63NormalAxis));
           OnPropertyChanged(nameof(ShowSp63NormalForceSet));
           OnPropertyChanged(nameof(ShowSp63NormalManualForces));
           OnPropertyChanged(nameof(IsSp63CrackWidth));
           OnPropertyChanged(nameof(ShowSp63CrackWidthFields));
           OnPropertyChanged(nameof(ShowSp63CrackWidthForceSet));
           OnPropertyChanged(nameof(ShowSp63CrackWidthManualForces));
           OnPropertyChanged(nameof(ShowForceItem));
           OnPropertyChanged(nameof(ShowStandardForce));
           OnPropertyChanged(nameof(ShowManualForces));
           OnPropertyChanged(nameof(ShowShearManualForces));
           OnPropertyChanged(nameof(ShowSolverMethod));
           OnPropertyChanged(nameof(IsLoadHistory));
            OnPropertyChanged(nameof(IsShellSimpl));
            OnPropertyChanged(nameof(IsShellSimplCapri));
            OnPropertyChanged(nameof(IsShellSimplSls));
           OnPropertyChanged(nameof(IsShellSimplBatch));
           OnPropertyChanged(nameof(IsShellSimplDesign));
           OnPropertyChanged(nameof(ShowShellSimplStripModel));
           OnPropertyChanged(nameof(ShowShellSimplCapriCheckMode));
           OnPropertyChanged(nameof(ShowShellSimplShear));
           OnPropertyChanged(nameof(ShowCapraShearOption));
           OnPropertyChanged(nameof(ShearInputsEnabled));
           OnPropertyChanged(nameof(IsShellStrain));
           OnPropertyChanged(nameof(IsShellStrainBatch));
           OnPropertyChanged(nameof(IsShellLayered));
           OnPropertyChanged(nameof(IsShellLayeredBatch));
           OnPropertyChanged(nameof(IsShellLayeredUls));
           OnPropertyChanged(nameof(IsShellLayeredSls));
           OnPropertyChanged(nameof(IsShellLayeredUlsBatch));
           OnPropertyChanged(nameof(IsShellLayeredSlsBatch));
           OnPropertyChanged(nameof(ShowSlsCrackParams));
           OnPropertyChanged(nameof(IsPlatePanel));
           OnPropertyChanged(nameof(IsPlateBatch));
           OnPropertyChanged(nameof(FilteredCalcTypes));
           OnPropertyChanged(nameof(ShowStandardForce));
            OnPropertyChanged(nameof(IsPrestressLoss));
            OnPropertyChanged(nameof(IsPunching)); OnPropertyChanged(nameof(ShowPunchingJoint)); OnPropertyChanged(nameof(ShowPunchingJointMissing));
            OnPropertyChanged(nameof(ShowRegularSection));
            OnPropertyChanged(nameof(IsSteelCheck));
            OnPropertyChanged(nameof(IsSteelBatch));
            OnPropertyChanged(nameof(ShowSteelManualToggle));
            OnPropertyChanged(nameof(ShowSteelManualForces));
            OnPropertyChanged(nameof(IsCracking));
            OnPropertyChanged(nameof(IsCrackingBatch));
            OnPropertyChanged(nameof(IsCrackWidth));
            OnPropertyChanged(nameof(IsCrackWidthBatch));
            OnPropertyChanged(nameof(IsCrackWidthAny));
            OnPropertyChanged(nameof(IsAcrcSurface));
            OnPropertyChanged(nameof(ShowCrackWidthParams));
            OnPropertyChanged(nameof(IsTotalCurvature));
            OnPropertyChanged(nameof(IsTotalCurvatureBatch));
            OnPropertyChanged(nameof(IsTotalCurvatureAny));
         OnPropertyChanged(nameof(IsMomentCurvatureBiaxial));
            OnPropertyChanged(nameof(IsOpenSeesSpatialInteraction));
            OnPropertyChanged(nameof(IsLimitSurface));
            OnPropertyChanged(nameof(OpenSeesForceSetNPreview));
            OnPropertyChanged(nameof(OpenSeesSpatialPointCount));
            OnPropertyChanged(nameof(CrackWidthForcesModeItems));
            if (CrackWidthForcesModeItems.TrueForAll(i => i.Id != CrackWidthForcesMode))
               CrackWidthForcesMode = "total_only";
            OnPropertyChanged(nameof(ShowCrackWidthShare));
            OnPropertyChanged(nameof(ShowCrackWidthManual));
            OnPropertyChanged(nameof(ShowCrackWidthForceItemLong));
            OnPropertyChanged(nameof(ShowCrackWidthTwoSets));
            OnPropertyChanged(nameof(TotalCurvatureForcesModeItems));
            if (TotalCurvatureForcesModeItems.TrueForAll(i => i.Id != TotalCurvatureForcesMode))
               TotalCurvatureForcesMode = "total_only";
            OnPropertyChanged(nameof(ShowTotalCurvatureShare));
            OnPropertyChanged(nameof(ShowTotalCurvatureManual));
            OnPropertyChanged(nameof(IsTorsion));
            OnPropertyChanged(nameof(IsTorsionFem));
            OnPropertyChanged(nameof(ShowManualForces));
            OnPropertyChanged(nameof(IsStrainState));
            OnPropertyChanged(nameof(ShowEtaFields));
            OnPropertyChanged(nameof(ShowEtaFormulaFields));
            OnPropertyChanged(nameof(ShowEtaPsiFields));
            OnPropertyChanged(nameof(ShowEtaAutoPsiHint));
            NotifyTorsionForceProps();
            if (!FilteredCalcTypes.Contains(SelectedCalcType))
                SelectedCalcType = FilteredCalcTypes[0];
            RebarDesign.AllowManualForces = Kind != "rebar_design_batch";
            OnPropertyChanged(nameof(IsRebarDesign));
            OnPropertyChanged(nameof(IsRebarDesignBatch));
            OnPropertyChanged(nameof(ShowRebarDesignFields));
            FilterSections();
            RefreshTorsionMeshPreview();
            RefreshTorsionLmin();
            OnPropertyChanged(nameof(ShowTorsionAutoParams));
            OnPropertyChanged(nameof(ShowTorsionElementSize));
            OnPropertyChanged(nameof(ShowTorsionAutoRunsWarn));
        }
     }

    public bool IsFireKind         => FireTaskParamsBuilder.IsFireKind(Kind);
    /// <summary>Обычное сечение выбирают вручную только вне огневых и плитных задач.</summary>
    public bool ShowRegularSection => !IsFireKind && !IsPlatePanel && !IsPunching;

   /// <summary>Продавливание: без сечения, параметры — в отдельном окне.</summary>
   public bool IsPunching => Kind is "punching" or "punching_batch";

   /// <summary>Продавливание по набору усилий: набор обязателен, строка не выбирается.</summary>
   public bool IsPunchingBatch => Kind == "punching_batch";

   /// <summary>Параметры продавливания редактируемой задачи — сохраняются при смене имени и типа расчёта.</summary>
   string _punchingParamsJson = "{}";

   /// <summary>Узлы продавливания проекта (выбор узла задачи).</summary>
   List<PunchingJoint> _punchingJoints = [];
   JointChoice? _selectedPunchingJoint;

   /// <summary>«Свои параметры» и узлы проекта — как в окне параметров продавливания.</summary>
   public IReadOnlyList<JointChoice> PunchingJointChoices { get; private set; } = [];

   /// <summary>Строка выбора узла: у продавливания, когда в проекте есть узлы.</summary>
   public bool ShowPunchingJoint => IsPunching && PunchingJointChoices.Count > 1;

   /// <summary>Задача ссылается на удалённый узел: в расчёте — встроенные параметры.</summary>
   public bool PunchingJointMissing { get; private set; }

   /// <summary>Предупреждение об удалённом узле — только у продавливания.</summary>
   public bool ShowPunchingJointMissing => IsPunching && PunchingJointMissing;

   void BuildPunchingJointChoices()
   {
      _punchingJoints = [.. _app.db.GetPunchingJoints()];
      var grids = _app.db.GetCoordinateGrids(null).ToDictionary(g => g.Id);
      string Title(PunchingJoint j) => PunchingJointLabel.Display(j, j.GridId is { } g ? grids.GetValueOrDefault(g) : null);
      PunchingJointChoices = [new(null, Loc.S("PunchingOwnParams", "Свои параметры")), .. _punchingJoints.Select(j => new JointChoice(j.Id, Title(j)))];
      _selectedPunchingJoint = PunchingJointChoices[0];
      if (PunchingTaskParams.Parse(_punchingParamsJson).JointId is { } jid)
      {
         if (PunchingJointChoices.FirstOrDefault(c => c.Id == jid) is { } choice) _selectedPunchingJoint = choice;
         else PunchingJointMissing = true;
      }
   }

   /// <summary>Параметры ещё не заданы (новая задача): переход на узел без вопроса.</summary>
   bool PunchingParamsEmpty => string.IsNullOrWhiteSpace(_punchingParamsJson) || _punchingParamsJson.Trim() == "{}";

   /// <summary>
   /// Узел задачи. Переход со «Своих параметров» на узел — после вопроса (если параметры уже заданы): встроенные разделы
   /// заменяются разделами узла; обратно — без вопроса: разделы узла становятся встроенными. Как в окне продавливания.
   /// </summary>
   public JointChoice? SelectedPunchingJoint
   {
      get => _selectedPunchingJoint;
      set
      {
         if (value is null || value == _selectedPunchingJoint) return;
         var p = PunchingTaskParams.Parse(_punchingParamsJson);
         if (value.Id is { } id)
         {
            var joint = _punchingJoints.First(j => j.Id == id);
            if (_selectedPunchingJoint?.Id is null && !PunchingParamsEmpty
                && !_app.Notifier.Confirm(string.Format(Loc.S("PunchingUseJointConfirm", "Встроенные параметры будут заменены данными узла «{0}». Продолжить?"), value.Title), Loc.S("Warning")))
               return;
            // Новая задача — только ссылка: остальное окно продавливания заполнит из узла, как при создании задачи из узла.
            _punchingParamsJson = (PunchingParamsEmpty ? new PunchingTaskParams { JointId = id } : joint.Geometry.ApplyTo(p) with { JointId = id }).ToJson();
         }
         else
         {
            var current = _punchingJoints.FirstOrDefault(j => j.Id == _selectedPunchingJoint?.Id);
            _punchingParamsJson = (p.Resolve(current) with { JointId = null }).ToJson();
         }
         _selectedPunchingJoint = value;
         PunchingJointMissing = false;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowPunchingJointMissing));
      }
   }
    public bool IsFireBatchKind    => Kind == "fire_r_check_batch";
   public bool IsFireNoForceKind  => Kind == "fire_thermal_curvature";
   /// <summary>Показывать параметры задачи температурной кривизны.</summary>
   public bool ShowFireCurvatureFields => Kind == "fire_thermal_curvature";
   /// <summary>Показывать выбор момента времени для огневой задачи.</summary>
   public bool ShowFireSnapshot => IsFireKind && Kind != "fire_r_time";
   public bool IsStrainBatch => Kind == "strain_state_batch" || Kind == "strength_ndm_batch";
   public bool IsLimitBatch  => Kind is "limit_force_batch" or "limit_moment_batch" or "limit_axial_batch";
   /// <summary>Одиночные и пакетные limit_*; поверхность — отдельный вид без выбора решателя.</summary>
   public bool IsLimitKind   => Kind.StartsWith("limit_", StringComparison.Ordinal) && Kind != "limit_surface";
   public bool IsShellSimpl      => Kind.StartsWith("shell_simpl_", StringComparison.Ordinal);
   public bool IsShellSimplCapri => Kind is "shell_simpl_capri_sls" or "shell_simpl_capri_uls"
        or "shell_simpl_capri_sls_batch" or "shell_simpl_capri_uls_batch" || IsShellSimplDesign;
   /// <summary>Подбор сеток Капри-Мори: модель полосы — только НДМ, площади сечения не используются.</summary>
   public bool IsShellSimplDesign => Kind is "shell_simpl_capri_design_uls" or "shell_simpl_capri_design_uls_batch"
        or "shell_simpl_capri_design_sls" or "shell_simpl_capri_design_sls_batch";
   public bool ShowShellSimplStripModel => IsShellSimpl && !IsShellSimplDesign;
   /// <summary>Проверка Капри-Мори: выбор «по фасеткам / через ограничения».</summary>
   public bool ShowShellSimplCapriCheckMode => IsShellSimplCapri && !IsShellSimplDesign;
   /// <summary>Поля Qx/Qy: поперечная сила проверяется в задачах ПС1 (проверка и подбор).</summary>
   public bool ShowCapraShearOption => IsShellSimplCapri && !IsShellSimplSls;
   public bool ShearInputsEnabled => !ShowCapraShearOption || IncludeCapraShear;
   bool includeCapraShear = true;
   public bool IncludeCapraShear
   {
       get => includeCapraShear;
       set
       {
           includeCapraShear = value;
           OnPropertyChanged();
           OnPropertyChanged(nameof(ShearInputsEnabled));
       }
   }
   public bool ShowShellSimplShear => IsShellSimpl && !IsShellSimplSls;
   public bool IsShellSimplSls   => Kind is "shell_simpl_wa_sls" or "shell_simpl_capri_sls"
        or "shell_simpl_wa_sls_batch" or "shell_simpl_capri_sls_batch"
        or "shell_simpl_capri_design_sls" or "shell_simpl_capri_design_sls_batch";
   public bool IsShellSimplBatch => IsShellSimpl && Kind.EndsWith("_batch", StringComparison.Ordinal);
   public bool IsShellStrain      => Kind is "shell_strain_state" or "shell_strain_state_batch";
   public bool IsShellStrainBatch => Kind == "shell_strain_state_batch";
   public bool IsShellLayeredUls      => Kind is "shell_layered_uls" or "shell_layered_uls_batch";
   public bool IsShellLayeredSls      => Kind is "shell_layered_sls" or "shell_layered_sls_batch";
   public bool IsShellLayered         => IsShellLayeredUls || IsShellLayeredSls;
   public bool IsShellLayeredUlsBatch => Kind == "shell_layered_uls_batch";
   public bool IsShellLayeredSlsBatch => Kind == "shell_layered_sls_batch";
   public bool IsShellLayeredBatch    => IsShellLayeredUlsBatch || IsShellLayeredSlsBatch;
   public bool ShowSlsCrackParams  => IsShellSimplSls || IsShellLayeredSls;
   /// <summary>Панель пластины (выбор PlateSection + усилия) — для simpl, strain и layered.</summary>
   public bool IsPlatePanel => IsShellSimpl || IsShellStrain || IsShellLayered;
   /// <summary>Пакетный режим плитной задачи (simpl, strain или layered).</summary>
   public bool IsPlateBatch => IsShellSimplBatch || IsShellStrainBatch || IsShellLayeredBatch;
   public bool IsPrestressLoss => Kind == "prestress_loss";
   /// <summary>История нагружения стадийного сечения.</summary>
   public bool IsLoadHistory => Kind == "load_history";
   /// <summary>Параметры истории нагружения (этапы, разрушение, роли).</summary>
   public LoadHistoryParamsVM LoadHistory { get; }

    /// <summary>Подбор продольной арматуры по НДМ (одиночная или пакетная задача).</summary>
    public bool IsRebarDesign => Kind is "rebar_design" or "rebar_design_batch";

    /// <summary>Пакетный подбор: усилия берутся из набора целиком, ручные усилия неприменимы.</summary>
    public bool IsRebarDesignBatch => Kind == "rebar_design_batch";

    /// <summary>Показывать панель параметров подбора продольной арматуры.</summary>
    public bool ShowRebarDesignFields => IsRebarDesign;

    /// <summary>Параметры подбора продольной арматуры (сортамент, ограничения, η, ручные усилия).</summary>
    public RebarDesignParamsVM RebarDesign { get; } = new();
    public bool IsSteelCheck => Kind is "steel_check" or
        "steel_central_compression" or "steel_central_tension" or
        "steel_bending" or "steel_compression_bending" or
        "steel_tension_bending" or "steel_shear" or
        "steel_constructive" or "steel_check_batch";
   /// <summary>Пакет проверок СП 16 по всем строкам набора: без выбора строки и без ручных усилий.</summary>
   public bool IsSteelBatch => Kind == "steel_check_batch";
   /// <summary>Флажок «ручные усилия» — только у одиночных стальных задач.</summary>
   public bool ShowSteelManualToggle => IsSteelCheck && !IsSteelBatch;
   public bool IsTorsion => Kind is "torsion_bem" or "torsion_fem";

   /// <summary>Задача расчёта наклонных сечений по СП 63 (одиночная или пакетная).</summary>
   public bool IsShearInclined => Kind is "shear_inclined" or "shear_inclined_batch";

   /// <summary>Пакетный расчёт наклонных сечений по набору усилий.</summary>
   public bool IsShearInclinedBatch => Kind == "shear_inclined_batch";

   /// <summary>Источник усилий: "constant" | "uniform_load" | "fem_profile".</summary>
   public string ShearForceSource
   {
      get => shearForceSource;
      set
      {
         shearForceSource = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowShearDistributedLoad));
         OnPropertyChanged(nameof(ShowShearFemStep));
         OnPropertyChanged(nameof(ShowShearManualForces));
      }
   }

   /// <summary>Равномерная нагрузка q относится только к источнику «равномерная нагрузка».</summary>
   public bool ShowShearDistributedLoad => ShearForceSource == "uniform_load";

   /// <summary>Шаг нелинейного расчёта относится только к источнику «профиль из FEM».</summary>
   public bool ShowShearFemStep => ShearForceSource == "fem_profile";

   /// <summary>
   /// Ручной ввод усилий: при источнике «профиль из FEM» эпюра берётся из результатов
   /// расчёта схемы, поэтому введённые значения не участвовали бы в расчёте.
   /// </summary>
   public bool ShowShearManualForces => IsShearInclined && !IsShearInclinedBatch
      && ShearForceSource != "fem_profile";

   /// <summary>Продольная сила N расчётного сечения, кН.</summary>
   public string ShearManualN { get => shearManualN; set { shearManualN = value; OnPropertyChanged(); } }
   /// <summary>Изгибающий момент Mx расчётного сечения, кН·м.</summary>
   public string ShearManualMx { get => shearManualMx; set { shearManualMx = value; OnPropertyChanged(); } }
   /// <summary>Изгибающий момент My расчётного сечения, кН·м.</summary>
   public string ShearManualMy { get => shearManualMy; set { shearManualMy = value; OnPropertyChanged(); } }
   /// <summary>Поперечная сила Vy расчётного сечения, кН.</summary>
   public string ShearManualVy { get => shearManualVy; set { shearManualVy = value; OnPropertyChanged(); } }
   /// <summary>Поперечная сила Vx расчётного сечения, кН.</summary>
   public string ShearManualVx { get => shearManualVx; set { shearManualVx = value; OnPropertyChanged(); } }
   /// <summary>Крутящий момент T расчётного сечения, кН·м.</summary>
   public string ShearManualT { get => shearManualT; set { shearManualT = value; OnPropertyChanged(); } }
   /// <summary>Режим области применимости нормативной проверки.</summary>
   public string ShearApplicabilityMode
   {
      get => shearApplicabilityMode;
      set
      {
         shearApplicabilityMode = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowShearEquivalentDetails));
         OnPropertyChanged(nameof(ShowShearManualWidth));
      }
   }
   /// <summary>Показывать подтверждение и пояснение эквивалентного сечения.</summary>
   public bool ShowShearEquivalentDetails => ShearApplicabilityMode == "standard_equivalent";
   /// <summary>Показывать ручную ширину только вне автоматического нормативного режима.</summary>
   public bool ShowShearManualWidth => ShearApplicabilityMode != "standard_auto";
   /// <summary>Подтверждение принятого эквивалентного сечения.</summary>
   public bool ShearEquivalentConfirmed { get; set; }
   /// <summary>Пояснение к эквивалентному сечению.</summary>
   public string ShearEquivalentNote { get; set; } = "";
   /// <summary>Ручная расчётная ширина для плоскости Vy, м.</summary>
   public string ShearOverrideVyB { get => shearOverrideVyB; set { shearOverrideVyB = value; OnPropertyChanged(); } }
   /// <summary>Ручная расчётная ширина для плоскости Vx, м.</summary>
   public string ShearOverrideVxB { get => shearOverrideVxB; set { shearOverrideVxB = value; OnPropertyChanged(); } }
   /// <summary>Тип элемента для режима φn.</summary>
   public string ShearElementKind { get; set; } = "bending_unstressed";
   /// <summary>Равномерная нагрузка q, кН/м.</summary>
   public string ShearDistributedLoad { get; set; } = "0";
   /// <summary>Расстояние до опоры, м.</summary>
   public string ShearDistanceToSupport { get; set; } = "0";
   /// <summary>Направление к опоре.</summary>
   public string ShearSupportDirection { get; set; } = "auto";
   /// <summary>Начало участка является опорой.</summary>
   public bool ShearSupportAtStart { get; set; } = true;
   /// <summary>Конец участка является опорой.</summary>
   public bool ShearSupportAtEnd { get; set; } = true;
   // Шаг стоянок, шаг проекции C, длина приопорной зоны момента и коэффициент k
   // задаются в глобальных настройках расчёта (CalcSettings), а не в постановке задачи.
   /// <summary>Индекс шага нелинейного расчёта FEM; пусто — последний сошедшийся.</summary>
   public string ShearFemStepIndex { get; set; } = "";
   /// <summary>Рассчитываемые плоскости.</summary>
   public string ShearPlanes { get; set; } = "both";
   /// <summary>Выполнять проверки по 8.1.35.</summary>
   public bool ShearCheckMoment { get; set; } = true;
   /// <summary>Координаты обрывов арматуры, разделённые пробелами.</summary>
   public string ShearBarCutoffsText { get; set; } = "";
   /// <summary>Подтверждение требований 10.3; без него хомуты не учитываются.</summary>
   public bool ShearConstructiveConfirmed { get; set; }
   /// <summary>Параметры открытой задачи — источник унаследованных шагов перебора и k.</summary>
   ShearInclinedParams? _shearLegacySteps;
   public bool IsTorsionFem => Kind == "torsion_fem";
   public TorsionMeshPreviewVM TorsionMeshPreview { get; } = new();
   public bool IsCracking      => Kind == "cracking";
   public bool IsCrackingBatch => Kind == "cracking_batch";
   public bool IsCrackWidth      => Kind == "crack_width";
   public bool IsCrackWidthBatch => Kind == "crack_width_batch";
   public bool IsCrackWidthAny   => IsCrackWidth || IsCrackWidthBatch;
   public bool IsTotalCurvature      => Kind == "total_curvature";
   public bool IsTotalCurvatureBatch => Kind == "total_curvature_batch";
   public bool IsTotalCurvatureAny   => IsTotalCurvature || IsTotalCurvatureBatch;
   public bool IsMomentCurvatureBiaxial => Kind == "moment_curvature_biaxial";
   public bool IsOpenSeesSpatialInteraction => Kind == "opensees_section_interaction_n_mx_my";
   /// <summary>Поверхность усилий (ПС1, ПС2 образование трещин или ширина раскрытия) — общий блок параметров.</summary>
   public bool IsLimitSurface => Kind is "limit_surface" or "crack_surface" or "acrc_surface";
   /// <summary>Поверхность ПС2 (образование трещин или ширина раскрытия): только характеристики 2-й группы.</summary>
   public bool IsCrackSurface => Kind is "crack_surface" or "acrc_surface";
   /// <summary>Поверхность ширины раскрытия: параметры crack_width с долей длительной нагрузки k, без выбора режима усилий.</summary>
   public bool IsAcrcSurface => Kind == "acrc_surface";
   /// <summary>Блок параметров ширины раскрытия (crack_width, пакет, поверхность acrc_surface).</summary>
   public bool ShowCrackWidthParams => IsCrackWidthAny || IsAcrcSurface;

   bool limitSurfaceUseForceSet = true;
   /// <summary>Наносить на поверхность точки выбранного набора усилий.</summary>
   public bool LimitSurfaceUseForceSet
   {
      get => limitSurfaceUseForceSet;
      set { limitSurfaceUseForceSet = value; OnPropertyChanged(); }
   }

   /// <summary>Точность построения поверхности: «normal» | «high».</summary>
   public string LimitSurfaceAccuracy { get; set; } = "normal";

   public IReadOnlyList<CalcTaskSolverItem> LimitSurfaceAccuracyItems { get; } =
   [
      new() { Id = "normal", Label = Loc.S("LimitSurfaceAccuracyNormal") },
      new() { Id = "high",   Label = Loc.S("LimitSurfaceAccuracyHigh") },
   ];
   public bool ShowForceItem => !IsStrainBatch && !IsLimitBatch && !IsFireBatchKind && !IsFireNoForceKind && !IsPlatePanel && !IsPrestressLoss && !IsLoadHistory
      && !IsOpenSeesSpatialInteraction && !IsLimitSurface
      && !IsCrackingBatch && !IsCrackWidthBatch && !IsTotalCurvatureBatch
      && !IsShearInclinedBatch && !IsSteelBatch && !IsPunchingBatch
      // Подбор арматуры: усилия берутся из набора целиком, строка набора исполнителем не используется.
      && !IsRebarDesign
      && (!IsSp63Normal || !Sp63NormalUseManualForces)
      && (!IsSp63CrackWidth || !Sp63CrackWidthUseManualForces)
      && (!IsSp63Deflection || !Sp63DeflectionUseManualForces)
      && (!IsSteelCheck || !SteelUseManualForces);
   public bool ShowSolverMethod => IsLimitKind;

   /// <summary>Показывать стандартный одиночный выбор набора усилий (скрыт для пластин и потерь).</summary>
   public bool ShowStandardForce => !IsPlatePanel && !IsPrestressLoss && !IsLoadHistory
      && !IsOpenSeesSpatialInteraction && !IsLimitSurface && !IsFireNoForceKind
      // Ручные усилия подбора арматуры заменяют набор усилий.
      && (!IsRebarDesign || !RebarDesign.ManualForcesActive)
      && (!IsSp63Normal || !Sp63NormalUseManualForces)
      && (!IsSp63CrackWidth || !Sp63CrackWidthUseManualForces)
      && (!IsSp63Deflection || !Sp63DeflectionUseManualForces)
      && (!IsSteelCheck || !SteelUseManualForces);

   void FilterSections()
   {
      Sections.Clear();
      IEnumerable<CrossSection> filtered;
      if (IsSteelCheck)
         filtered = _allSections.Where(s => s.Areas.Any(a =>
            a.Material?.Type is MatType.Steel or MatType.Custom));
      else if (IsLoadHistory)
         filtered = _allSections.Where(s => s is StagedSection);
      else
         filtered = _allSections.Where(s => s is not StagedSection);

      foreach (var s in filtered)
         Sections.Add(s);

      if (SelectedSection != null && !Sections.Contains(SelectedSection))
         SelectedSection = Sections.FirstOrDefault();
      OnPropertyChanged(nameof(ShowNoSteelSectionsHint));
   }

   /// <summary>Стальная проверка выбрана, а стальных сечений в проекте нет — пустой список сечений надо объяснить.</summary>
   public bool ShowNoSteelSectionsHint => IsSteelCheck && Sections.Count == 0;

   public CalcTaskSolverItem? SelectedSolver
   {
      get => selectedSolver;
      set { selectedSolver = value; OnPropertyChanged(); }
   }

   public string SolverId
   {
      get => selectedSolver?.Id ?? "bisection";
      set
      {
         selectedSolver = SolverMethods.FirstOrDefault(s => s.Id == value) ?? SolverMethods[0];
         OnPropertyChanged();
         OnPropertyChanged(nameof(SelectedSolver));
      }
   }

   public CrossSection? SelectedSection
   {
      get => selectedSection;
      set
      {
         selectedSection = value;
         OnPropertyChanged();
         RefreshTorsionMeshPreview();
         RefreshTorsionLmin();
         LoadHistory.SetSection(value as StagedSection);
      }
   }

    public FireSectionDef? SelectedFireSection
    {
        get => selectedFireSection;
        set
        {
           selectedFireSection = value;
           if (value != null)
              SelectedSection = _allSections.FirstOrDefault(s => s.Id == value.SectionId);
           OnPropertyChanged();
           ReloadFireThermalState();
        }
    }

   /// <summary>Нормируемый предел огнестойкости для задачи температурной кривизны, мин.</summary>
   public string FireNormalizedLimit
   {
      get => fireNormalizedLimit;
      set { fireNormalizedLimit = value; OnPropertyChanged(); }
   }

   /// <summary>Признак расположения растянутой арматуры у нагреваемой грани.</summary>
   public bool FireTensionAtHeatedFace
   {
      get => fireTensionAtHeatedFace;
      set { fireTensionAtHeatedFace = value; OnPropertyChanged(); }
   }

   /// <summary>Состояние теплового расчёта выбранного огневого сечения.</summary>
   public string FireThermalStatusText
   {
      get => _fireThermalStatusText;
      private set { _fireThermalStatusText = value; OnPropertyChanged(); }
   }

   /// <summary>Тепловой расчёт отсутствует или устарел — задача завершится ошибкой.</summary>
   public bool FireThermalStatusIsProblem
   {
      get => _fireThermalStatusIsProblem;
      private set { _fireThermalStatusIsProblem = value; OnPropertyChanged(); }
   }

   /// <summary>Моменты времени теплового расчёта выбранного огневого сечения.</summary>
   public ObservableCollection<FireSnapshotOption> FireSnapshots { get; } = [];

   /// <summary>Выбранный момент температурного поля.</summary>
   public FireSnapshotOption? SelectedFireSnapshot
   {
      get => _selectedFireSnapshot;
      set
      {
         _selectedFireSnapshot = value;
         _fireParams.SnapshotTimeMin = value?.TimeMin;
         OnPropertyChanged();
      }
   }

   /// <summary>Вариант момента температурного поля; <paramref name="TimeMin"/> = null — конец расчёта.</summary>
   public sealed record FireSnapshotOption(double? TimeMin, string Text);

   /// <summary>Перечитать состояние теплового расчёта и список моментов времени.</summary>
   void ReloadFireThermalState()
   {
      var inv = System.Globalization.CultureInfo.InvariantCulture;
      var info = SelectedFireSection is null ? null : _app.db.GetFireThermalResultInfo(SelectedFireSection.Id);
      if (SelectedFireSection is null)
      {
         FireThermalStatusText = "";
         FireThermalStatusIsProblem = false;
      }
      else if (info is null)
      {
         FireThermalStatusText = Loc.S("CalcTaskFireThermalNone");
         FireThermalStatusIsProblem = true;
      }
      else
      {
         string? stale = null;
         var linked = _allSections.FirstOrDefault(s => s.Id == SelectedFireSection.SectionId);
         if (linked is not null)
         {
            try { stale = FireThermalReference.StaleReason(_app.db, SelectedFireSection, linked, info); }
            catch (Exception) { stale = null; }
         }
         string durationText = info.DurationMin?.ToString("F0", inv) ?? "—";
         FireThermalStatusText = stale is null
            ? string.Format(Loc.S("CalcTaskFireThermalCurrent"), info.Created, durationText)
            : string.Format(Loc.S("CalcTaskFireThermalStale"), info.Created, durationText, stale);
         FireThermalStatusIsProblem = stale is not null;
      }

      FireSnapshots.Clear();
      string endText = info?.DurationMin is double end
         ? string.Format(Loc.S("CalcTaskFireSnapshotEndAt"), end.ToString("F0", inv))
         : Loc.S("CalcTaskFireSnapshotEnd");
      FireSnapshots.Add(new FireSnapshotOption(null, endText));

      if (info?.SnapshotCount is int count and > 1 && info.DurationMin is double duration)
      {
         for (int i = 0; i < count - 1; i++)
         {
            double minutes = duration * i / (count - 1);
            FireSnapshots.Add(new FireSnapshotOption(minutes, minutes.ToString("F1", inv)));
         }
      }

      FireSnapshotOption? selected = null;
      if (_fireParams.SnapshotTimeMin is double saved)
      {
         selected = FireSnapshots.FirstOrDefault(o => o.TimeMin is double t && Math.Abs(t - saved) < 1e-6);
         if (selected is null)
         {
            // Сохранённый момент не совпадает со снимками текущего расчёта — оставляем
            // его как есть: при счёте возьмётся ближайший снимок или будет ошибка.
            selected = new FireSnapshotOption(saved, saved.ToString("F1", inv));
            FireSnapshots.Add(selected);
         }
      }
      SelectedFireSnapshot = selected ?? FireSnapshots[0];
   }

   public ObservableCollection<PlateSection> ShellSimplSections { get; }
   public PlateSection? SelectedShellSimplSection
   {
       get => selectedShellSimplSection;
       set { selectedShellSimplSection = value; OnPropertyChanged(); }
   }

   public ForceSet? SelectedShellForceSet
   {
       get => selectedShellForceSet;
       set
       {
           selectedShellForceSet = value;
           ShellForceItems.Clear();
           if (value != null)
               foreach (var item in value.ShellItems) ShellForceItems.Add(item);
           ShellForceItemFilter = "";
           SelectedShellForceItem = ShellForceItems.FirstOrDefault();
           OnPropertyChanged();
       }
   }
   public ShellLoadItem? SelectedShellForceItem
   {
       get => selectedShellForceItem;
       set
       {
           selectedShellForceItem = value;
           ApplyShellForceItemPrefill();
           OnPropertyChanged();
       }
   }

   public bool AutoStressToForce
   {
      get => autoStressToForce;
      set { autoStressToForce = value; OnPropertyChanged(); ApplyShellForceItemPrefill(); }
   }

   /// <summary>
   /// Заполняет ShellSimplNx/Ny/Nxy/Mx/My/Mxy из текущего SelectedShellForceItem. Nx/Ny/Nxy —
   /// через ResolveN(h) при включённом AutoStressToForce и известной толщине сечения, иначе —
   /// хранимые Nx/Ny/Nxy как есть. Вызывается и при смене строки набора, и при переключении
   /// чекбокса — без этого снятие галки оставляло бы в полях устаревшее σ·h до следующего
   /// пере-выбора строки.
   /// </summary>
   bool _suppressShellPrefill;

   void ApplyShellForceItemPrefill()
   {
       if (_suppressShellPrefill || selectedShellForceItem is not { } value) return;

       var inv = System.Globalization.CultureInfo.InvariantCulture;
       double h = SelectedShellSimplSection?.H ?? 0;
       var (nx, ny, nxy) = AutoStressToForce && h > 0
           ? value.ResolveN(h)
           : (value.Nx, value.Ny, value.Nxy);
       ShellSimplNx  = nx.ToString("G6", inv);
       ShellSimplNy  = ny.ToString("G6", inv);
       ShellSimplNxy = nxy.ToString("G6", inv);
       ShellSimplMx  = value.Mx.ToString("G6", inv);
       ShellSimplMy  = value.My.ToString("G6", inv);
       ShellSimplMxy = value.Mxy.ToString("G6", inv);
       ShellSimplQx  = value.Qx.ToString("G6", inv);
       ShellSimplQy  = value.Qy.ToString("G6", inv);
   }

   public ObservableCollection<ShellLoadItem> ShellForceItems { get; } = [];
   public ListCollectionView ShellForceItemsView { get; private set; } = null!;
   public string ShellForceItemFilter
   {
      get => _shellForceItemFilter;
      set { _shellForceItemFilter = value; OnPropertyChanged(); ShellForceItemsView?.Refresh(); }
   }
   public ObservableCollection<ForceSet> ShellForceSets { get; }

   public string ShellSimplNx  { get => shellSimplNx;  set { shellSimplNx  = value; OnPropertyChanged(); } }
   public string ShellSimplNy  { get => shellSimplNy;  set { shellSimplNy  = value; OnPropertyChanged(); } }
   public string ShellSimplNxy { get => shellSimplNxy; set { shellSimplNxy = value; OnPropertyChanged(); } }
   public string ShellSimplMx  { get => shellSimplMx;  set { shellSimplMx  = value; OnPropertyChanged(); } }
   public string ShellSimplMy  { get => shellSimplMy;  set { shellSimplMy  = value; OnPropertyChanged(); } }
   public string ShellSimplMxy { get => shellSimplMxy; set { shellSimplMxy = value; OnPropertyChanged(); } }
   public string ShellSimplQx  { get => shellSimplQx;  set { shellSimplQx  = value; OnPropertyChanged(); } }
   public string ShellSimplQy  { get => shellSimplQy;  set { shellSimplQy  = value; OnPropertyChanged(); } }
   public string ShellSimplStepDeg  { get => shellSimplStepDeg;  set { shellSimplStepDeg  = value; OnPropertyChanged(); } }
   public string ShellSimplAcrcLim  { get => shellSimplAcrcLim;  set { shellSimplAcrcLim  = value; OnPropertyChanged(); } }
   public string ShellSimplPhi1     { get => shellSimplPhi1;     set { shellSimplPhi1     = value; OnPropertyChanged(); } }
   public string ShellSimplPhi2     { get => shellSimplPhi2;     set { shellSimplPhi2     = value; OnPropertyChanged(); } }
   public int ShellSimplStripModelIndex { get => shellSimplStripModelIndex; set { shellSimplStripModelIndex = value; OnPropertyChanged(); } }
   string ShellSimplStripModelKey => ShellSimplStripModelIndex == 1 && !IsShellSimplDesign ? "formulas" : "ndm";
   public int ShellSimplCapriCheckModeIndex { get => shellSimplCapriCheckModeIndex; set { shellSimplCapriCheckModeIndex = value; OnPropertyChanged(); } }
   string ShellSimplCapriCheckModeKey => ShellSimplCapriCheckModeIndex == 1 && ShowShellSimplCapriCheckMode ? "constraints" : "";

   public string CrackWidthAcrcUltLong  { get => crackWidthAcrcUltLong;  set { crackWidthAcrcUltLong  = value; OnPropertyChanged(); } }
   public string CrackWidthAcrcUltShort { get => crackWidthAcrcUltShort; set { crackWidthAcrcUltShort = value; OnPropertyChanged(); } }
   public string CrackWidthPhi2         { get => crackWidthPhi2;         set { crackWidthPhi2         = value; OnPropertyChanged(); } }
   public string CrackWidthLongShare    { get => crackWidthLongShare;    set { crackWidthLongShare    = value; OnPropertyChanged(); } }
   public bool   CrackWidthLongPartUseNL { get => crackWidthLongPartUseNL; set { crackWidthLongPartUseNL = value; OnPropertyChanged(); } }
   public string CrackWidthManualNLong  { get => crackWidthManualNLong;  set { crackWidthManualNLong  = value; OnPropertyChanged(); } }
   public string CrackWidthManualMxLong { get => crackWidthManualMxLong; set { crackWidthManualMxLong = value; OnPropertyChanged(); } }
   public string CrackWidthManualMyLong { get => crackWidthManualMyLong; set { crackWidthManualMyLong = value; OnPropertyChanged(); } }

   public string CrackWidthForcesMode
   {
      get => crackWidthForcesMode;
      set
      {
         crackWidthForcesMode = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowCrackWidthShare));
         OnPropertyChanged(nameof(ShowCrackWidthManual));
         OnPropertyChanged(nameof(ShowCrackWidthForceItemLong));
         OnPropertyChanged(nameof(ShowCrackWidthTwoSets));
      }
   }

   /// <summary>Варианты профиля продольной арматуры (п. 8.2.15) для выбора φ2.</summary>
   public List<CalcTaskSolverItem> CrackWidthPhi2Items { get; } =
   [
      new() { Id = "0.5", Label = Loc.S("CrackWidth_Phi2_Ribbed") },
      new() { Id = "0.8", Label = Loc.S("CrackWidth_Phi2_Smooth") },
   ];

   /// <summary>Режимы длительной нагрузки (Id в ParamsJson, Label через локализацию).</summary>
   public List<CalcTaskSolverItem> CrackWidthForcesModeItems => IsCrackWidthBatch
      ? [
           new() { Id = "total_only", Label = Loc.S("CrackWidth_Mode_total_only") },
           new() { Id = "share",      Label = Loc.S("CrackWidth_Mode_share") },
           new() { Id = "two_sets",   Label = Loc.S("CrackWidth_Mode_two_sets") },
        ]
      : [
           new() { Id = "total_only",       Label = Loc.S("CrackWidth_Mode_total_only") },
           new() { Id = "share",            Label = Loc.S("CrackWidth_Mode_share") },
           new() { Id = "manual",           Label = Loc.S("CrackWidth_Mode_manual") },
           new() { Id = "force_item_long",  Label = Loc.S("CrackWidth_Mode_force_item_long") },
        ];

   public bool ShowCrackWidthShare         => IsAcrcSurface || CrackWidthForcesMode == "share";
   public bool ShowCrackWidthManual        => IsCrackWidth && CrackWidthForcesMode == "manual";
   public bool ShowCrackWidthForceItemLong => IsCrackWidth && CrackWidthForcesMode == "force_item_long";
   public bool ShowCrackWidthTwoSets       => IsCrackWidthBatch && CrackWidthForcesMode == "two_sets";

   public string TotalCurvatureForcesMode
   {
      get => totalCurvatureForcesMode;
      set
      {
         totalCurvatureForcesMode = value;
         OnPropertyChanged();
         OnPropertyChanged(nameof(ShowTotalCurvatureShare));
         OnPropertyChanged(nameof(ShowTotalCurvatureManual));
      }
   }

   public string TotalCurvatureLongShare
   {
      get => totalCurvatureLongShare;
      set { totalCurvatureLongShare = value; OnPropertyChanged(); }
   }

   public string TotalCurvatureManualMxLong
   {
      get => totalCurvatureManualMxLong;
      set { totalCurvatureManualMxLong = value; OnPropertyChanged(); }
   }

   public string TotalCurvatureManualMyLong
   {
      get => totalCurvatureManualMyLong;
      set { totalCurvatureManualMyLong = value; OnPropertyChanged(); }
   }

   public List<CalcTaskSolverItem> TotalCurvatureForcesModeItems => IsTotalCurvatureBatch
      ? [
           new() { Id = "total_only", Label = Loc.S("TotalCurvature_Mode_total_only") },
           new() { Id = "share",      Label = Loc.S("TotalCurvature_Mode_share") },
        ]
      : [
           new() { Id = "total_only", Label = Loc.S("TotalCurvature_Mode_total_only") },
           new() { Id = "share",      Label = Loc.S("TotalCurvature_Mode_share") },
           new() { Id = "manual",     Label = Loc.S("TotalCurvature_Mode_manual") },
        ];

   public bool ShowTotalCurvatureShare  => TotalCurvatureForcesMode == "share";
   public bool ShowTotalCurvatureManual => IsTotalCurvature && TotalCurvatureForcesMode == "manual";

   public string MomentCurvatureNMode
   {
      get => momentCurvatureNMode;
      set { momentCurvatureNMode = value; OnPropertyChanged(); }
   }

   public bool MomentCurvatureUsePsi
   {
      get => momentCurvatureUsePsi;
      set { momentCurvatureUsePsi = value; OnPropertyChanged(); }
   }

   public List<CalcTaskSolverItem> MomentCurvatureNModeItems { get; } =
   [
      new() { Id = "constant",     Label = Loc.S("MomentCurvature_NMode_constant") },
      new() { Id = "proportional", Label = Loc.S("MomentCurvature_NMode_proportional") },
   ];

   public string MomentCurvatureAuxPointsText
   {
      get => momentCurvatureAuxPointsText;
      set { momentCurvatureAuxPointsText = value; OnPropertyChanged(); }
   }
   /// <summary>Разобранное значение для сохранения — невалидный/пустой ввод → 10 (дефолт солвера).</summary>
   public int MomentCurvatureAuxPointsValue =>
      int.TryParse(MomentCurvatureAuxPointsText, out int v) && v >= 0 ? v : 10;
   public string MomentCurvatureStepMode
   {
      get => momentCurvatureStepMode;
      set { momentCurvatureStepMode = value; OnPropertyChanged(); }
   }
   public List<CalcTaskSolverItem> MomentCurvatureStepModeItems { get; } =
   [
      new() { Id = "curvature", Label = Loc.S("MomentCurvature_StepMode_curvature") },
      new() { Id = "moment",    Label = Loc.S("MomentCurvature_StepMode_moment") },
   ];

   // Переиспользует существующую публичную коллекцию ForceSets (тот же список,
   // что и у стандартного picker'а) — отдельная коллекция не нужна.
   public ForceSet? SelectedCrackWidthLongForceSet
   {
      get => crackWidthLongForceSet;
      set
      {
         crackWidthLongForceSet = value;
         CrackWidthLongForceItems.Clear();
         if (value != null)
            foreach (var it in value.Items) CrackWidthLongForceItems.Add(it);
         SelectedCrackWidthLongForceItem = CrackWidthLongForceItems.FirstOrDefault();
         OnPropertyChanged();
      }
   }

   public ObservableCollection<LoadItem> CrackWidthLongForceItems { get; } = [];
   public ListCollectionView CrackWidthLongForceItemsView { get; private set; } = null!;
   public string CrackWidthLongForceItemFilter
   {
      get => _crackWidthLongForceItemFilter;
      set { _crackWidthLongForceItemFilter = value; OnPropertyChanged(); CrackWidthLongForceItemsView?.Refresh(); }
   }
   public LoadItem? SelectedCrackWidthLongForceItem
   {
      get => crackWidthLongForceItem;
      set { crackWidthLongForceItem = value; OnPropertyChanged(); }
   }

   public ForceSet? SelectedForceSet
   {
      get => selectedForceSet;
      set
      {
         selectedForceSet = value;
         ForceItems.Clear();
         if (value != null)
            foreach (var item in value.Items) ForceItems.Add(item);
         ForceItemFilter = "";
         SelectedForceItem = ForceItems.FirstOrDefault();
         OnPropertyChanged();
         OnPropertyChanged(nameof(OpenSeesForceSetNPreview));
         OnPropertyChanged(nameof(OpenSeesSpatialPointCount));
         NotifyTorsionForceProps();
      }
   }

   public string OpenSeesAngleStepDegrees
   {
      get => openSeesSpatialAngleStep;
      set { openSeesSpatialAngleStep = value; OnPropertyChanged(); OnPropertyChanged(nameof(OpenSeesSpatialPointCount)); }
   }

   public string OpenSeesAdditionalAxialSlices
   {
      get => openSeesSpatialAdditionalSlices;
      set { openSeesSpatialAdditionalSlices = value; OnPropertyChanged(); OnPropertyChanged(nameof(OpenSeesSpatialPointCount)); }
   }

    public string OpenSeesCurvatureStep
   {
      get => openSeesCurvatureStep;
      set { openSeesCurvatureStep = value; OnPropertyChanged(); }
   }

    public string OpenSeesMaxSteps
   {
      get => openSeesMaxSteps;
      set { openSeesMaxSteps = value; OnPropertyChanged(); }
   }

   public string OpenSeesTimeoutSeconds
   {
      get => openSeesSpatialTimeoutSeconds;
      set { openSeesSpatialTimeoutSeconds = value; OnPropertyChanged(); }
   }

   public string OpenSeesExecutablePath
   {
      get => openSeesSpatialExecutablePath;
      set { openSeesSpatialExecutablePath = value; OnPropertyChanged(); }
   }

   public string OpenSeesForceSetNPreview
   {
      get
      {
         if (SelectedForceSet == null)
            return Loc.S("OpenSeesSpatialNoN");

         try
         {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return string.Join(", ", OpenSeesSpatialInteractionParams
               .ExtractAxialForcesKn(SelectedForceSet)
               .Select(value => value.ToString("G6", inv)));
         }
         catch (ArgumentException)
         {
            return Loc.S("OpenSeesSpatialNoN");
         }
      }
   }

   public int OpenSeesSpatialPointCount
   {
      get
      {
         if (SelectedForceSet == null ||
             !double.TryParse((OpenSeesAngleStepDegrees ?? "").Trim().Replace(',', '.'),
                 System.Globalization.NumberStyles.Float,
                 System.Globalization.CultureInfo.InvariantCulture,
                 out double step) ||
             !double.IsFinite(step) || step <= 0)
            return 0;

         double angleCount = 360.0 / step;
         double rounded = Math.Round(angleCount);
         if (rounded < 1 || Math.Abs(angleCount - rounded) > 1e-9 * Math.Max(1, Math.Abs(angleCount)))
            return 0;

         try
         {
            if (!int.TryParse((OpenSeesAdditionalAxialSlices ?? "").Trim(), out int additional) || additional < 0)
               return 0;

            return checked((additional + 2) * (int)rounded);
         }
         catch (ArgumentException)
         {
            return 0;
         }
      }
   }

   void NotifyTorsionForceProps()
   {
      if (!IsTorsion) return;
      OnPropertyChanged(nameof(TorsionMkFromSetText));
      OnPropertyChanged(nameof(HasTorsionMkFromSet));
      OnPropertyChanged(nameof(ShowTorsionManualMk));
      OnPropertyChanged(nameof(TorsionVxFromSetText));
      OnPropertyChanged(nameof(HasTorsionVxFromSet));
      OnPropertyChanged(nameof(ShowTorsionManualVx));
      OnPropertyChanged(nameof(TorsionVyFromSetText));
      OnPropertyChanged(nameof(HasTorsionVyFromSet));
      OnPropertyChanged(nameof(ShowTorsionManualVy));
      OnPropertyChanged(nameof(TorsionNFromSetText));
      OnPropertyChanged(nameof(HasTorsionNFromSet));
      OnPropertyChanged(nameof(ShowTorsionManualN));
      OnPropertyChanged(nameof(TorsionMxFromSetText));
      OnPropertyChanged(nameof(HasTorsionMxFromSet));
      OnPropertyChanged(nameof(ShowTorsionManualMx));
      OnPropertyChanged(nameof(TorsionMyFromSetText));
      OnPropertyChanged(nameof(HasTorsionMyFromSet));
      OnPropertyChanged(nameof(ShowTorsionManualMy));
   }

   public LoadItem? SelectedForceItem
   {
      get => selectedForceItem;
      set
      {
         if (value != null && ShowShearManualForces)
         {
            // Строка набора заполняет поля усилий; выбор сбрасывается, чтобы задача
            // сохранилась с ручными усилиями и правки не были перекрыты набором.
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            ShearManualN  = value.N .ToString("G6", inv);
            ShearManualMx = value.Mx.ToString("G6", inv);
            ShearManualMy = value.My.ToString("G6", inv);
            ShearManualVy = value.Vy.ToString("G6", inv);
            ShearManualVx = value.Vx.ToString("G6", inv);
            selectedForceItem = null;
         }
         else if (value != null && ShowManualForces)
         {
            // Выбранная строка используется только для заполнения полей; выбор сразу сбрасывается
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            ManualN  = value.N .ToString("G6", inv);
            ManualMx = value.Mx.ToString("G6", inv);
            ManualMy = value.My.ToString("G6", inv);
            selectedForceItem = null;
         }
         else
         {
            selectedForceItem = value;
         }
         OnPropertyChanged();
         NotifyTorsionForceProps();
      }
   }

   public CalcType SelectedCalcType
   {
      get => selectedCalcType;
      set { selectedCalcType = value; OnPropertyChanged(); }
   }

    // Steel check parameters
    /// <summary>Редактор параметров СП 16.</summary>
    public SteelDesignParamsEditorVM SteelEditor { get; } = new();

    /// <summary>Стальная задача: ручные усилия вместо строки набора (при включении — начальные значения из строки).</summary>
    public bool SteelUseManualForces
    {
       get => steelUseManualForces;
       set
       {
          if (value && !steelUseManualForces && SelectedForceItem is { } item)
          {
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             ManualN = item.N.ToString("G6", inv);
             ManualMx = item.Mx.ToString("G6", inv);
             ManualMy = item.My.ToString("G6", inv);
             SteelManualVx = item.Vx.ToString("G6", inv);
             SteelManualVy = item.Vy.ToString("G6", inv);
             SteelManualT = item.T.ToString("G6", inv);
          }
          steelUseManualForces = value;
          OnPropertyChanged();
          OnPropertyChanged(nameof(ShowManualForces));
          OnPropertyChanged(nameof(ShowSteelManualForces));
          OnPropertyChanged(nameof(ShowStandardForce));
          OnPropertyChanged(nameof(ShowForceItem));
       }
    }

    /// <summary>Показывать ручные поперечные силы и крутящий момент стальной задачи.</summary>
    public bool ShowSteelManualForces => IsSteelCheck && !IsSteelBatch && SteelUseManualForces;
    /// <summary>Ручная поперечная сила Vx (сопутствует My), кН.</summary>
    public string SteelManualVx { get => steelManualVx; set { steelManualVx = value; OnPropertyChanged(); } }
    /// <summary>Ручная поперечная сила Vy (сопутствует Mx), кН.</summary>
    public string SteelManualVy { get => steelManualVy; set { steelManualVy = value; OnPropertyChanged(); } }
    /// <summary>Ручной крутящий момент, кН·м (не проверяется — примечание в результате).</summary>
    public string SteelManualT { get => steelManualT; set { steelManualT = value; OnPropertyChanged(); } }

   public string TorsionElementSize
   {
      get => torsionElementSize;
      set { torsionElementSize = value; OnPropertyChanged(); RefreshTorsionMeshPreview(); }
   }
    public string TorsionMk { get => torsionMk; set { torsionMk = value; OnPropertyChanged(); } }
    public string TorsionVx { get => torsionVx; set { torsionVx = value; OnPropertyChanged(); } }
    public string TorsionVy { get => torsionVy; set { torsionVy = value; OnPropertyChanged(); } }
    public string TorsionN { get => torsionN; set { torsionN = value; OnPropertyChanged(); } }
    public string TorsionMx { get => torsionMx; set { torsionMx = value; OnPropertyChanged(); } }
    public string TorsionMy { get => torsionMy; set { torsionMy = value; OnPropertyChanged(); } }

    public string TorsionAutoH0
    {
       get => torsionAutoH0;
       set
       {
          if (torsionAutoH0 == value) return;
          torsionAutoH0 = value;
          _torsionH0UserOverride = true;
          OnPropertyChanged();
       }
    }

    public string TorsionAutoRuns
    {
       get => torsionAutoRuns;
       set
       {
          torsionAutoRuns = value;
          OnPropertyChanged();
          OnPropertyChanged(nameof(ShowTorsionAutoRunsWarn));
       }
    }

    public string TorsionLminText { get; private set; } = "—";

    public bool ShowTorsionAutoParams => IsTorsion && TorsionAutoConverge;

    public bool ShowTorsionAutoRunsWarn =>
       ShowTorsionAutoParams
       && int.TryParse((TorsionAutoRuns ?? "").Trim(), out var n)
       && n >= 5;

    public int TorsionTriangulationIndex
    {
       get => _torsionTriangulationIndex;
       set { _torsionTriangulationIndex = value; OnPropertyChanged(); RefreshTorsionMeshPreview(); }
    }

    public int TorsionFemOrderIndex
    {
       get => _torsionFemOrderIndex;
       set { _torsionFemOrderIndex = value; OnPropertyChanged(); }
    }

    public bool TorsionAutoConverge
    {
       get => torsionAutoConverge;
       set
       {
          torsionAutoConverge = value;
          OnPropertyChanged();
          OnPropertyChanged(nameof(ShowTorsionElementSize));
          OnPropertyChanged(nameof(ShowTorsionAutoParams));
          OnPropertyChanged(nameof(ShowTorsionAutoRunsWarn));
          RefreshTorsionMeshPreview();
       }
    }

    /// <summary>Поле "размер элемента" скрывается, когда включена автосходимость.</summary>
    public bool ShowTorsionElementSize => IsTorsion && !TorsionAutoConverge;

   /// <summary>T (кручение) из выбранной строки набора усилий, кН·м.</summary>
   public string TorsionMkFromSetText
   {
      get
      {
         if (selectedForceItem == null) return "—";
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         return Math.Abs(selectedForceItem.T).ToString("G6", inv);
      }
   }

   public bool HasTorsionMkFromSet => IsTorsion && selectedForceItem != null;
   public bool ShowTorsionManualMk => IsTorsion && selectedForceItem == null;

   /// <summary>Vx из выбранной строки набора усилий, кН (только МКЭ — используется для τ от Vx/Vy).</summary>
   public string TorsionVxFromSetText
   {
      get
      {
         if (selectedForceItem == null) return "—";
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         return selectedForceItem.Vx.ToString("G6", inv);
      }
   }
   public bool HasTorsionVxFromSet => IsTorsionFem && selectedForceItem != null;
   public bool ShowTorsionManualVx => IsTorsionFem && selectedForceItem == null;

   /// <summary>Vy из выбранной строки набора усилий, кН (только МКЭ — используется для τ от Vx/Vy).</summary>
   public string TorsionVyFromSetText
   {
      get
      {
         if (selectedForceItem == null) return "—";
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         return selectedForceItem.Vy.ToString("G6", inv);
      }
   }
   public bool HasTorsionVyFromSet => IsTorsionFem && selectedForceItem != null;
   public bool ShowTorsionManualVy => IsTorsionFem && selectedForceItem == null;

   /// <summary>N из выбранной строки набора усилий, кН (только МКЭ — используется для комбинированных напряжений).</summary>
   public string TorsionNFromSetText
   {
      get
      {
         if (selectedForceItem == null) return "—";
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         return selectedForceItem.N.ToString("G6", inv);
      }
   }
   public bool HasTorsionNFromSet => IsTorsionFem && selectedForceItem != null;
   public bool ShowTorsionManualN => IsTorsionFem && selectedForceItem == null;

   /// <summary>Mx из выбранной строки набора усилий, кН·м (только МКЭ — используется для комбинированных напряжений).</summary>
   public string TorsionMxFromSetText
   {
      get
      {
         if (selectedForceItem == null) return "—";
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         return selectedForceItem.Mx.ToString("G6", inv);
      }
   }
   public bool HasTorsionMxFromSet => IsTorsionFem && selectedForceItem != null;
   public bool ShowTorsionManualMx => IsTorsionFem && selectedForceItem == null;

   /// <summary>My из выбранной строки набора усилий, кН·м (только МКЭ — используется для комбинированных напряжений).</summary>
   public string TorsionMyFromSetText
   {
      get
      {
         if (selectedForceItem == null) return "—";
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         return selectedForceItem.My.ToString("G6", inv);
      }
   }
   public bool HasTorsionMyFromSet => IsTorsionFem && selectedForceItem != null;
   public bool ShowTorsionManualMy => IsTorsionFem && selectedForceItem == null;

   public List<CalcTaskKindItem> AvailableKinds { get; } =
   [
      // НДС
      new() { Id = "strain_state",             Label = Loc.S("CalcTaskKind_strain_state"),             GroupKey = "nds",   Group = Loc.S("CalcTaskGroupNds") },
      new() { Id = "strain_state_batch",       Label = Loc.S("CalcTaskKind_strain_state_batch"),       GroupKey = "nds",   Group = Loc.S("CalcTaskGroupNds") },
      new() { Id = "load_history",             Label = Loc.S("CalcTaskKind_load_history"),             GroupKey = "nds",   Group = Loc.S("CalcTaskGroupNds") },
      new() { Id = "shell_strain_state",       Label = Loc.S("CalcTaskKind_shell_strain_state"),       GroupKey = "nds",   Group = Loc.S("CalcTaskGroupNds") },
      new() { Id = "shell_strain_state_batch", Label = Loc.S("CalcTaskKind_shell_strain_state_batch"), GroupKey = "nds",   Group = Loc.S("CalcTaskGroupNds") },
      // 1-я ГПС
      new() { Id = "limit_force",              Label = Loc.S("CalcTaskKind_limit_force"),              GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "limit_force_batch",        Label = Loc.S("CalcTaskKind_limit_force_batch"),        GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "limit_moment",             Label = Loc.S("CalcTaskKind_limit_moment"),             GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "limit_moment_batch",       Label = Loc.S("CalcTaskKind_limit_moment_batch"),       GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "limit_axial",              Label = Loc.S("CalcTaskKind_limit_axial"),              GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "limit_axial_batch",        Label = Loc.S("CalcTaskKind_limit_axial_batch"),        GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "limit_surface",            Label = Loc.S("CalcTaskKind_limit_surface"),            GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "strength_ndm_batch",       Label = Loc.S("CalcTaskKind_strength_ndm_batch"),       GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "rebar_design",             Label = Loc.S("CalcTaskKind_rebar_design"),             GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "rebar_design_batch",       Label = Loc.S("CalcTaskKind_rebar_design_batch"),       GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_simpl_wa_uls",       Label = Loc.S("CalcTaskKind_shell_simpl_wa_uls"),       GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_simpl_wa_uls_batch", Label = Loc.S("CalcTaskKind_shell_simpl_wa_uls_batch"), GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_simpl_capri_uls",    Label = Loc.S("CalcTaskKind_shell_simpl_capri_uls"),    GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_simpl_capri_uls_batch", Label = Loc.S("CalcTaskKind_shell_simpl_capri_uls_batch"), GroupKey = "uls", Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_simpl_capri_design_uls", Label = Loc.S("CalcTaskKind_shell_simpl_capri_design_uls"), GroupKey = "uls", Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_simpl_capri_design_uls_batch", Label = Loc.S("CalcTaskKind_shell_simpl_capri_design_uls_batch"), GroupKey = "uls", Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_layered_uls",       Label = Loc.S("CalcTaskKind_shell_layered_uls"),       GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_layered_uls_batch", Label = Loc.S("CalcTaskKind_shell_layered_uls_batch"), GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shell_layered_sls",       Label = Loc.S("CalcTaskKind_shell_layered_sls"),       GroupKey = "sls",   Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "shell_layered_sls_batch", Label = Loc.S("CalcTaskKind_shell_layered_sls_batch"), GroupKey = "sls",   Group = Loc.S("CalcTaskGroupSls") },
       new() { Id = "steel_check",              Label = Loc.S("CalcTaskKind_steel_check"),              GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_central_compression",Label = Loc.S("CalcTaskKind_steel_central_compression"),GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_central_tension",    Label = Loc.S("CalcTaskKind_steel_central_tension"),    GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_bending",            Label = Loc.S("CalcTaskKind_steel_bending"),            GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_compression_bending",Label = Loc.S("CalcTaskKind_steel_compression_bending"),GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_tension_bending",    Label = Loc.S("CalcTaskKind_steel_tension_bending"),    GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_shear",              Label = Loc.S("CalcTaskKind_steel_shear"),              GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
       new() { Id = "steel_constructive",       Label = Loc.S("CalcTaskKind_steel_constructive"),       GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
       new() { Id = "steel_check_batch",        Label = Loc.S("CalcTaskKind_steel_check_batch"),        GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shear_inclined",           Label = Loc.S("CalcTaskKind_shear_inclined"),           GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "shear_inclined_batch",     Label = Loc.S("CalcTaskKind_shear_inclined_batch"),     GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "sp63_normal",              Label = Loc.S("CalcTaskKind_sp63_normal"),              GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "punching",                 Label = Loc.S("CalcTaskKind_punching"),                 GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      new() { Id = "punching_batch",           Label = Loc.S("CalcTaskKind_punching_batch"),           GroupKey = "uls",   Group = Loc.S("CalcTaskGroupUls") },
      // Прочее
      new() { Id = "moment_curvature_biaxial", Label = Loc.S("CalcTaskKind_moment_curvature_biaxial"), GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
      new() { Id = "torsion_bem",              Label = Loc.S("CalcTaskKind_torsion_bem"),              GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
      new() { Id = "torsion_fem",              Label = Loc.S("CalcTaskKind_torsion_fem"),              GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
      // 2-я ГПС
      new() { Id = "shell_simpl_wa_sls",       Label = Loc.S("CalcTaskKind_shell_simpl_wa_sls"),       GroupKey = "sls",   Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "shell_simpl_wa_sls_batch", Label = Loc.S("CalcTaskKind_shell_simpl_wa_sls_batch"), GroupKey = "sls",   Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "shell_simpl_capri_sls",    Label = Loc.S("CalcTaskKind_shell_simpl_capri_sls"),    GroupKey = "sls",   Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "shell_simpl_capri_sls_batch", Label = Loc.S("CalcTaskKind_shell_simpl_capri_sls_batch"), GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "shell_simpl_capri_design_sls", Label = Loc.S("CalcTaskKind_shell_simpl_capri_design_sls"), GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "shell_simpl_capri_design_sls_batch", Label = Loc.S("CalcTaskKind_shell_simpl_capri_design_sls_batch"), GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "cracking",           Label = Loc.S("CalcTaskKind_cracking"),           GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "cracking_batch",     Label = Loc.S("CalcTaskKind_cracking_batch"),     GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "crack_surface",      Label = Loc.S("CalcTaskKind_crack_surface"),      GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "crack_width",        Label = Loc.S("CalcTaskKind_crack_width"),        GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "crack_width_batch",  Label = Loc.S("CalcTaskKind_crack_width_batch"),  GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "acrc_surface",       Label = Loc.S("CalcTaskKind_acrc_surface"),       GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "sp63_crack_width",   Label = Loc.S("CalcTaskKind_sp63_crack_width"),   GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "sp63_deflection",    Label = Loc.S("CalcTaskKind_sp63_deflection"),    GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "total_curvature",       Label = Loc.S("CalcTaskKind_total_curvature"),       GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      new() { Id = "total_curvature_batch", Label = Loc.S("CalcTaskKind_total_curvature_batch"), GroupKey = "sls", Group = Loc.S("CalcTaskGroupSls") },
      // Огнестойкость
      new() { Id = "fire_r_check",             Label = Loc.S("CalcTaskKind_fire_r_check"),             GroupKey = "fire",  Group = Loc.S("CalcTaskGroupFire") },
      new() { Id = "fire_r_check_batch",       Label = Loc.S("CalcTaskKind_fire_r_check_batch"),       GroupKey = "fire",  Group = Loc.S("CalcTaskGroupFire") },
      new() { Id = "fire_r_time",              Label = Loc.S("CalcTaskKind_fire_r_time"),              GroupKey = "fire",  Group = Loc.S("CalcTaskGroupFire") },
      new() { Id = "fire_thermal_curvature",   Label = Loc.S("CalcTaskKind_fire_thermal_curvature"),   GroupKey = "fire",  Group = Loc.S("CalcTaskGroupFire") },
      // Прочие
      new() { Id = "prestress_loss",           Label = Loc.S("CalcTaskKind_prestress_loss"),           GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
      new() { Id = "opensees_section_moment_curvature", Label = Loc.S("CalcTaskKind_opensees_section_moment_curvature"), GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
      new() { Id = "opensees_section_interaction_nm", Label = Loc.S("CalcTaskKind_opensees_section_interaction_nm"), GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
      new() { Id = "opensees_section_interaction_n_mx_my", Label = Loc.S("CalcTaskKind_opensees_section_interaction_n_mx_my"), GroupKey = "other", Group = Loc.S("CalcTaskGroupOther") },
   ];

   public ListCollectionView AvailableKindsView { get; }

   public List<CalcTaskSolverItem> SolverMethods { get; } =
   [
      new() { Id = "bisection", Label = Loc.S("LimitForceSolver_Bisection") },
      new() { Id = "fast",      Label = Loc.S("LimitForceSolver_Fast") },
   ];

   public ObservableCollection<CrossSection> Sections { get; }
   public ObservableCollection<FireSectionDef> FireSections { get; }
   public ObservableCollection<ForceSet> ForceSets { get; }
   public ObservableCollection<LoadItem> ForceItems { get; } = [];
   public ListCollectionView ForceItemsView { get; private set; } = null!;
   /// <summary>Поиск вида задачи: каждое слово — подстрока названия или группы; выбранный вид всегда остаётся в списке.</summary>
   public string KindFilter
   {
      get => _kindFilter;
      set
      {
         _kindFilter = value ?? "";
         OnPropertyChanged();
         AvailableKindsView?.Refresh();
         OnPropertyChanged(nameof(KindFilterInfo));
         OnPropertyChanged(nameof(HasKindFilterInfo));
      }
   }

   /// <summary>Вид проходит поиск.</summary>
   public static bool KindMatches(CalcTaskKindItem k, string filter) =>
      filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w =>
         k.Label.Contains(w, StringComparison.CurrentCultureIgnoreCase) || k.Group.Contains(w, StringComparison.CurrentCultureIgnoreCase));

   /// <summary>Подсказка под списком: сколько найдено или «ничего не найдено».</summary>
   public string KindFilterInfo
   {
      get
      {
         if (string.IsNullOrWhiteSpace(_kindFilter)) return "";
         int n = AvailableKinds.Count(k => KindMatches(k, _kindFilter));
         return n == 0
            ? Loc.S("CalcTaskKindFilterNone", "Ничего не найдено — измените запрос.")
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.S("CalcTaskKindFilterCount", "Найдено видов: {0} — Enter или ↓ раскрывает список."), n);
      }
   }
   public bool HasKindFilterInfo => KindFilterInfo.Length > 0;

   public string ForceItemFilter
   {
      get => _forceItemFilter;
      set { _forceItemFilter = value; OnPropertyChanged(); ForceItemsView?.Refresh(); }
   }

   public List<CalcType> CalcTypes { get; } = [CalcType.C, CalcType.CL, CalcType.N, CalcType.NL];
   public List<CalcType> FilteredCalcTypes
   {
       get
       {
           if (IsShellSimpl)
               return IsShellSimplSls
                   ? [CalcType.N, CalcType.NL]
                   : [CalcType.C, CalcType.CL];
           if (IsShellLayered)
               return IsShellLayeredSls
                   ? [CalcType.N, CalcType.NL]
                   : [CalcType.C, CalcType.CL];
           if (IsCracking || IsCrackingBatch || IsCrackWidthAny || IsTotalCurvatureAny || IsSp63Deflection || IsCrackSurface)
               return [CalcType.N, CalcType.NL];
           return CalcTypes;
       }
   }

   public ICommand OkCommand { get; }

   public CalcTaskPropsDlgVM(AppViewModel app, CalcTask? existing, Window window, string? groupKey = null)
   {
      _app = app;
      _window = window;
      _existingNum = existing?.Num ?? 0;

      _allSections = [..app.CrossSections];
      FireSections = new ObservableCollection<FireSectionDef>(app.FireSections);
      ForceSets = new ObservableCollection<ForceSet>(app.BarForceSets);
      LoadHistory = new LoadHistoryParamsVM(ForceSets);
      // Ручные усилия подбора арматуры скрывают общий выбор набора усилий — как у других видов с ручным вводом.
      RebarDesign.PropertyChanged += (_, e) =>
      {
         if (e.PropertyName is nameof(RebarDesignParamsVM.UseManualForces) or nameof(RebarDesignParamsVM.AllowManualForces))
         {
            OnPropertyChanged(nameof(ShowStandardForce));
            OnPropertyChanged(nameof(ShowForceItem));
         }
      };
      Sections = new ObservableCollection<CrossSection>();
      ShellSimplSections = new ObservableCollection<PlateSection>(app.PlateSections);
      ShellForceSets = new ObservableCollection<ForceSet>(app.ShellForceSets);
      FilterSections();

      AvailableKindsView = new ListCollectionView(AvailableKinds);
      AvailableKindsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CalcTaskKindItem.Group)));
      AvailableKindsView.Filter = o => o is CalcTaskKindItem k && (ReferenceEquals(k, selectedKind) || KindMatches(k, _kindFilter));

      ForceItemsView      = new ListCollectionView(ForceItems);
      ShellForceItemsView = new ListCollectionView(ShellForceItems);
      ForceItemsView.Filter      = o => Pass(_forceItemFilter,      ((LoadItem)o).Label);
      ShellForceItemsView.Filter = o => Pass(_shellForceItemFilter, ((ShellLoadItem)o).Label);

      CrackWidthLongForceItemsView = new ListCollectionView(CrackWidthLongForceItems);
      CrackWidthLongForceItemsView.Filter = o => Pass(_crackWidthLongForceItemFilter, ((LoadItem)o).Label);

      if (existing != null)
      {
         // Загрузка задачи: выбор сохранённой строки набора не должен затирать сохранённые усилия пластины
         // (предзаполнение из строки — только при выборе пользователем).
         _suppressShellPrefill = true;
         Tag = existing.Tag;
         Kind = existing.Kind;
         SelectedSection = _allSections.FirstOrDefault(s => s.Id == existing.SectionId);
         SelectedForceSet = ForceSets.FirstOrDefault(fs => fs.Id == existing.ForceSetId);
         SelectedForceItem = ForceItems.FirstOrDefault(fi => fi.Id == existing.ForceItemId);
         SelectedCalcType = existing.CalcType;
         if (existing.Kind is "punching" or "punching_batch") _punchingParamsJson = existing.ParamsJson;

         if (existing.Kind is "rebar_design" or "rebar_design_batch")
            RebarDesign.Load(RebarDesignParams.Parse(existing.ParamsJson));

         if (existing.Kind == "opensees_section_interaction_n_mx_my")
         {
            var spatial = OpenSeesSpatialInteractionParams.Parse(existing.ParamsJson);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            OpenSeesAngleStepDegrees = spatial.AngleStepDegrees.ToString("G6", inv);
            OpenSeesAdditionalAxialSlices = spatial.AdditionalAxialSlices.ToString(inv);
             OpenSeesCurvatureStep = spatial.CurvatureStep.ToString("G6", inv);
             OpenSeesMaxSteps = spatial.MaxSteps.ToString(inv);
            OpenSeesTimeoutSeconds = spatial.TimeoutSeconds.ToString(inv);
            OpenSeesExecutablePath = spatial.ExecutablePath ?? "";
            SelectedForceSet = ForceSets.FirstOrDefault(fs => fs.Id == existing.ForceSetId);
            SelectedForceItem = null;
         }

         if (existing.Kind == "load_history")
            LoadHistory.Load(LoadHistoryParams.Parse(existing.ParamsJson));

         if (existing.Kind is "limit_surface" or "crack_surface" or "acrc_surface")
         {
            LimitSurfaceAccuracy = LimitSurfaceTaskParams.Parse(existing.ParamsJson).Accuracy;
            LimitSurfaceUseForceSet = existing.ForceSetId != 0;
            SelectedForceSet = ForceSets.FirstOrDefault(fs => fs.Id == existing.ForceSetId);
            SelectedForceItem = null;
         }

         _fireParams = FireTaskParamsBuilder.Parse(existing.Kind, existing.ParamsJson);
         if (existing.Kind == "fire_thermal_curvature")
         {
            var cp = FireThermalCurvatureParams.Parse(existing.ParamsJson);
            _fireParams.FireSectionId = cp.FireSectionId;
            _fireParams.SnapshotTimeMin = cp.SnapshotTimeMin;
            FireNormalizedLimit = cp.NormalizedLimitMin.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);
            FireTensionAtHeatedFace = cp.TensionRebarAtHeatedFace;
         }
         if (_fireParams.FireSectionId > 0)
            SelectedFireSection = FireSections.FirstOrDefault(f => f.Id == _fireParams.FireSectionId);

         if ((existing.Kind == "strain_state" || IsLimitSingleKind(existing.Kind) || existing.Kind == "cracking")
             && !string.IsNullOrWhiteSpace(existing.ParamsJson) && existing.ParamsJson != "{}")
         {
            var lp = LimitForceParams.Parse(existing.ParamsJson);
            if (existing.Kind != "strain_state")
               SolverId = lp.Solver;

            if (existing.ForceSetId == 0 || existing.Kind == "strain_state")
            {
               var inv = System.Globalization.CultureInfo.InvariantCulture;
               if (lp.N.HasValue)  ManualN  = lp.N.Value.ToString("G6", inv);
               if (lp.Mx.HasValue) ManualMx = lp.Mx.Value.ToString("G6", inv);
               if (lp.My.HasValue) ManualMy = lp.My.Value.ToString("G6", inv);
            }
            else if (existing.ForceItemId != 0)
            {
               var fi = ForceItems.FirstOrDefault(i => i.Id == existing.ForceItemId);
               if (fi != null)
               {
                  var inv = System.Globalization.CultureInfo.InvariantCulture;
                  ManualN  = fi.N .ToString("G6", inv);
                  ManualMx = fi.Mx.ToString("G6", inv);
                  ManualMy = fi.My.ToString("G6", inv);
               }
            }
         }
         else if (IsLimitKind)
            SolverId = LimitForceParams.Parse(existing.ParamsJson).Solver;

          if ((existing.Kind is "strain_state" or "strain_state_batch" or "limit_moment" or "limit_moment_batch"
              or "crack_width" or "crack_width_batch")
              && !string.IsNullOrWhiteSpace(existing.ParamsJson) && existing.ParamsJson != "{}")
          {
             var ep = LimitForceParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             EtaEnabled   = ep.EtaEnabled;
             EtaIterative = ep.EtaIterative;
             if (ep.EtaL.HasValue)    EtaL    = ep.EtaL.Value.ToString("G6", inv);
             if (ep.EtaMuX.HasValue)  EtaMuX  = ep.EtaMuX.Value.ToString("G6", inv);
             if (ep.EtaMuY.HasValue)  EtaMuY  = ep.EtaMuY.Value.ToString("G6", inv);
             if (ep.EtaPsiX.HasValue) EtaPsiX = ep.EtaPsiX.Value.ToString("G6", inv);
             if (ep.EtaPsiY.HasValue) EtaPsiY = ep.EtaPsiY.Value.ToString("G6", inv);
             if (ep.EtaSlendernessThreshold.HasValue)
                EtaSlendernessThreshold = ep.EtaSlendernessThreshold.Value.ToString("G6", inv);
          }

          if (existing.Kind.StartsWith("shell_simpl_"))
          {
             var sp = ShellSimplParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             ShellSimplNx  = sp.Nx.ToString("G6", inv);
             ShellSimplNy  = sp.Ny.ToString("G6", inv);
             ShellSimplNxy = sp.Nxy.ToString("G6", inv);
             ShellSimplMx  = sp.Mx.ToString("G6", inv);
             ShellSimplMy  = sp.My.ToString("G6", inv);
             ShellSimplMxy = sp.Mxy.ToString("G6", inv);
             ShellSimplQx  = sp.Qx.ToString("G6", inv);
             ShellSimplQy  = sp.Qy.ToString("G6", inv);
             ShellSimplStepDeg = sp.StepDeg.ToString("G6", inv);
             ShellSimplAcrcLim = sp.AcrcLimMm.ToString("G6", inv);
             ShellSimplPhi1 = sp.Phi1.ToString("G6", inv);
             ShellSimplPhi2 = sp.Phi2.ToString("G6", inv);
             ShellSimplStripModelIndex = sp.Model == CScore.StripModel.Ndm ? 0 : 1;
             IncludeCapraShear = !sp.IgnoreShear;
             ShellSimplCapriCheckModeIndex = sp.CapriMode == CScore.CapriCheckMode.Constraints ? 1 : 0;
             SelectedShellSimplSection = ShellSimplSections.FirstOrDefault(s => s.Id == existing.SectionId);
             if (existing.ForceSetId != 0)
             {
                 SelectedShellForceSet = ShellForceSets.FirstOrDefault(fs => fs.Id == existing.ForceSetId);
                 if (existing.ForceItemId != 0)
                     SelectedShellForceItem = ShellForceItems.FirstOrDefault(i => i.Id == existing.ForceItemId);
             }
          }

          if (existing.Kind is "shell_strain_state" or "shell_strain_state_batch"
              or "shell_layered_uls" or "shell_layered_uls_batch")
          {
             var sp = ShellStrainParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             ShellSimplNx  = sp.Nx.ToString("G6", inv);
             ShellSimplNy  = sp.Ny.ToString("G6", inv);
             ShellSimplNxy = sp.Nxy.ToString("G6", inv);
             ShellSimplMx  = sp.Mx.ToString("G6", inv);
             ShellSimplMy  = sp.My.ToString("G6", inv);
             ShellSimplMxy = sp.Mxy.ToString("G6", inv);
             SelectedShellSimplSection = ShellSimplSections.FirstOrDefault(s => s.Id == existing.SectionId);
             if (existing.ForceSetId != 0)
                 SelectedShellForceSet = ShellForceSets.FirstOrDefault(fs => fs.Id == existing.ForceSetId);
          }

          if (existing.Kind is "shell_layered_sls" or "shell_layered_sls_batch")
          {
             var sp = ShellLayeredSlsParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             ShellSimplNx  = sp.Nx.ToString("G6", inv);
             ShellSimplNy  = sp.Ny.ToString("G6", inv);
             ShellSimplNxy = sp.Nxy.ToString("G6", inv);
             ShellSimplMx  = sp.Mx.ToString("G6", inv);
             ShellSimplMy  = sp.My.ToString("G6", inv);
             ShellSimplMxy = sp.Mxy.ToString("G6", inv);
             ShellSimplAcrcLim = sp.AcrcLimMm.ToString("G6", inv);
             ShellSimplPhi1 = sp.Phi1.ToString("G6", inv);
             ShellSimplPhi2 = sp.Phi2.ToString("G6", inv);
             AutoStressToForce = sp.AutoStressToForce;
             SelectedShellSimplSection = ShellSimplSections.FirstOrDefault(s => s.Id == existing.SectionId);
             if (existing.ForceSetId != 0)
                 SelectedShellForceSet = ShellForceSets.FirstOrDefault(fs => fs.Id == existing.ForceSetId);
          }

          // Загрузка параметров стальных задач при редактировании
          if (IsSteelCheck && !string.IsNullOrWhiteSpace(existing.ParamsJson) && existing.ParamsJson != "{}")
          {
              var sp = CScore.Sp16.SteelDesignParams.Parse(existing.ParamsJson);
              var inv = System.Globalization.CultureInfo.InvariantCulture;
              SteelEditor.Load(sp);

              if (sp.ManualForces != null && !IsSteelBatch)
              {
                  // Сначала режим (он подставляет значения из строки набора), затем сохранённые значения.
                  SteelUseManualForces = true;
                  ManualN  = sp.ManualForces.N .ToString("G6", inv);
                  ManualMx = sp.ManualForces.Mx.ToString("G6", inv);
                  ManualMy = sp.ManualForces.My.ToString("G6", inv);
                  SteelManualVx = sp.ManualForces.Qy.ToString("G6", inv);
                  SteelManualVy = sp.ManualForces.Qz.ToString("G6", inv);
                  SteelManualT  = sp.ManualForces.Mz.ToString("G6", inv);
              }
          }

          if (existing.Kind is "crack_width" or "crack_width_batch" or "acrc_surface")
          {
             var cwp = CrackWidthTaskParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             CrackWidthAcrcUltLong  = cwp.AcrcUltLong.ToString("G6", inv);
             CrackWidthAcrcUltShort = cwp.AcrcUltShort.ToString("G6", inv);
             CrackWidthPhi2         = cwp.Phi2 >= 0.65 ? "0.8" : "0.5";
             CrackWidthForcesMode   = cwp.ForcesMode;
             CrackWidthLongShare    = cwp.LongShare.ToString("G6", inv);
             CrackWidthLongPartUseNL = cwp.LongPartUseNL;
             if (cwp.NLongManual.HasValue)  CrackWidthManualNLong  = cwp.NLongManual.Value.ToString("G6", inv);
             if (cwp.MxLongManual.HasValue) CrackWidthManualMxLong = cwp.MxLongManual.Value.ToString("G6", inv);
             if (cwp.MyLongManual.HasValue) CrackWidthManualMyLong = cwp.MyLongManual.Value.ToString("G6", inv);
             if (cwp.ForceSetLongId.HasValue)
             {
                SelectedCrackWidthLongForceSet = ForceSets.FirstOrDefault(fs => fs.Id == cwp.ForceSetLongId.Value);
                if (cwp.ForceItemLongId.HasValue)
                   SelectedCrackWidthLongForceItem = CrackWidthLongForceItems.FirstOrDefault(i => i.Id == cwp.ForceItemLongId.Value);
             }
             if (cwp.N.HasValue)  ManualN  = cwp.N.Value.ToString("G6", inv);
             if (cwp.Mx.HasValue) ManualMx = cwp.Mx.Value.ToString("G6", inv);
             if (cwp.My.HasValue) ManualMy = cwp.My.Value.ToString("G6", inv);
          }

          if (existing.Kind is "total_curvature" or "total_curvature_batch")
          {
             var tcp = TotalCurvatureTaskParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             TotalCurvatureForcesMode = tcp.ForcesMode;
             TotalCurvatureLongShare = tcp.LongShare.ToString("G6", inv);
             if (tcp.MxLongManual.HasValue)
                TotalCurvatureManualMxLong = tcp.MxLongManual.Value.ToString("G6", inv);
             if (tcp.MyLongManual.HasValue)
                TotalCurvatureManualMyLong = tcp.MyLongManual.Value.ToString("G6", inv);
             if (tcp.N.HasValue)  ManualN  = tcp.N.Value.ToString("G6", inv);
             if (tcp.Mx.HasValue) ManualMx = tcp.Mx.Value.ToString("G6", inv);
             if (tcp.My.HasValue) ManualMy = tcp.My.Value.ToString("G6", inv);
          }

          if (existing.Kind == "moment_curvature_biaxial")
          {
             var mcp = MomentCurvatureBiaxialTaskParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             MomentCurvatureNMode = mcp.NMode;
             MomentCurvatureUsePsi = mcp.UsePsi;
             MomentCurvatureAuxPointsText = (mcp.AuxPointsPerSegment ?? 10).ToString();
             MomentCurvatureStepMode = mcp.StepMode;
             if (mcp.N.HasValue)  ManualN  = mcp.N.Value.ToString("G6", inv);
             if (mcp.Mx.HasValue) ManualMx = mcp.Mx.Value.ToString("G6", inv);
             if (mcp.My.HasValue) ManualMy = mcp.My.Value.ToString("G6", inv);
          }

          if (IsTorsion && !string.IsNullOrWhiteSpace(existing.ParamsJson) && existing.ParamsJson != "{}")
          {
              var tp = TorsionParams.Parse(existing.ParamsJson);
              var inv = System.Globalization.CultureInfo.InvariantCulture;
              TorsionElementSize = tp.ElementSize.ToString("G6", inv);
              if (tp.MkKNm != 0) TorsionMk = tp.MkKNm.ToString("G6", inv);
              if (tp.VxKN != 0) TorsionVx = tp.VxKN.ToString("G6", inv);
              if (tp.VyKN != 0) TorsionVy = tp.VyKN.ToString("G6", inv);
              if (tp.NkN != 0) TorsionN = tp.NkN.ToString("G6", inv);
              if (tp.MxKNm != 0) TorsionMx = tp.MxKNm.ToString("G6", inv);
              if (tp.MyKNm != 0) TorsionMy = tp.MyKNm.ToString("G6", inv);
              TorsionTriangulationIndex = tp.Triangulation == CSTriangulation.TriangulationMethod.Ruppert ? 1 : 0;
              TorsionAutoConverge = tp.AutoConverge;
              TorsionFemOrderIndex = tp.FemOrder == "quadratic" ? 1 : 0;
              if (tp.AutoH0 > 0)
              {
                  torsionAutoH0 = tp.AutoH0.ToString("G6", inv);
                  _torsionH0UserOverride = true;
                  OnPropertyChanged(nameof(TorsionAutoH0));
              }
              if (tp.AutoRuns >= 2)
                  TorsionAutoRuns = tp.AutoRuns.ToString(inv);
          }

          if (IsShearInclined && !string.IsNullOrWhiteSpace(existing.ParamsJson)
              && existing.ParamsJson != "{}")
          {
              var sip = ShearInclinedParams.Parse(existing.ParamsJson);
              var inv = System.Globalization.CultureInfo.InvariantCulture;
              ShearForceSource = sip.ForceSource;
              ShearApplicabilityMode = sip.ResolveApplicabilityMode();
              ShearEquivalentConfirmed = sip.EquivalentSectionConfirmed;
              ShearEquivalentNote = sip.EquivalentSectionNote;
              ShearOverrideVyB = sip.OverridesVy?.B?.ToString("G6", inv) ?? "";
              ShearOverrideVxB = sip.OverridesVx?.B?.ToString("G6", inv) ?? "";
              ShearElementKind = sip.ElementKind;
              ShearDistributedLoad = sip.DistributedLoad.ToString("G6", inv);
              ShearDistanceToSupport = sip.DistanceToSupport.ToString("G6", inv);
              ShearSupportDirection = sip.SupportDirection;
              ShearSupportAtStart = sip.SupportAtStart;
              ShearSupportAtEnd = sip.SupportAtEnd;
              ShearFemStepIndex = sip.FemStepIndex?.ToString(inv) ?? "";
              ShearPlanes = sip.Planes;
              ShearCheckMoment = sip.CheckMoment;
              ShearBarCutoffsText = string.Join(' ', sip.BarCutoffs.Select(c => c.ToString("G6", inv)));
              ShearConstructiveConfirmed = sip.ConstructiveRequirements103Confirmed;
              if (sip.ManualForces is { } mf)
              {
                 ShearManualN  = mf.N .ToString("G6", inv);
                 ShearManualMx = mf.Mx.ToString("G6", inv);
                 ShearManualMy = mf.My.ToString("G6", inv);
                 ShearManualVy = mf.Vy.ToString("G6", inv);
                 ShearManualVx = mf.Vx.ToString("G6", inv);
                 ShearManualT  = mf.T .ToString("G6", inv);
              }
              else if (existing.ForceItemId != 0
                       && ForceItems.FirstOrDefault(i => i.Id == existing.ForceItemId) is { } row)
              {
                 // Задача, сохранённая до появления ручного ввода: показываем усилия её строки,
                 // чтобы их можно было поправить.
                 ShearManualN  = row.N .ToString("G6", inv);
                 ShearManualMx = row.Mx.ToString("G6", inv);
                 ShearManualMy = row.My.ToString("G6", inv);
                 ShearManualVy = row.Vy.ToString("G6", inv);
                 ShearManualVx = row.Vx.ToString("G6", inv);
                 ShearManualT  = row.T .ToString("G6", inv);
              }
              // StationStep/ProjectionStep/MomentZoneLength/AnchorageFactor не читаются в UI:
              // сохранённые в старой задаче значения переносятся в новый ParamsJson как есть
              // (см. BuildShearInclinedParams), новые задачи берут их из настроек расчёта.
              _shearLegacySteps = sip;
          }

          if (existing.Kind == "sp63_normal"
              && !string.IsNullOrWhiteSpace(existing.ParamsJson)
              && existing.ParamsJson != "{}")
          {
             var snp = Sp63NormalTaskParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             Sp63NormalShapeKind = snp.ShapeKind;
             Sp63NormalAxis = snp.Axis;
             Sp63NormalStructuralScheme = snp.StructuralScheme;
             Sp63NormalElementType = string.IsNullOrWhiteSpace(snp.ElementType)
                ? "reinforced" : snp.ElementType;
             Sp63NormalCracksNotAllowed = snp.CracksNotAllowed;
             Sp63NormalElementKind = string.IsNullOrWhiteSpace(snp.ElementKind)
                ? "unspecified" : snp.ElementKind;
             Sp63NormalExposureCondition = string.IsNullOrWhiteSpace(snp.ExposureCondition)
                ? "unspecified" : snp.ExposureCondition;
             Sp63NormalIsPrecast = snp.IsPrecast;
             Sp63NormalElementLength = snp.ElementLengthOrRestraintDistance?.ToString("G6", inv) ?? "";
             Sp63NormalEffectiveLengthL0 = snp.EffectiveLengthL0?.ToString("G6", inv) ?? "";
             Sp63NormalSpanLength = snp.SpanLength?.ToString("G6", inv) ?? "";
             Sp63NormalStabilityMode = snp.StabilityMode;
             Sp63NormalPsi = snp.Psi.ToString("G6", inv);
             Sp63NormalSlendernessThreshold = snp.SlendernessThreshold.ToString("G6", inv);
             Sp63NormalUseManualForces = snp.UseManualForces;
             if (snp.UseManualForces)
             {
                if (snp.N.HasValue)  Sp63NormalManualN  = snp.N.Value.ToString("G6", inv);
                if (snp.Mx.HasValue) Sp63NormalManualMx = snp.Mx.Value.ToString("G6", inv);
                if (snp.My.HasValue) Sp63NormalManualMy = snp.My.Value.ToString("G6", inv);
             }
          }

          if (existing.Kind == "sp63_crack_width"
              && !string.IsNullOrWhiteSpace(existing.ParamsJson)
              && existing.ParamsJson != "{}")
          {
             var scwp = Sp63CrackWidthTaskParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             Sp63CrackWidthShapeKind = scwp.ShapeKind;
             Sp63CrackWidthAxis = scwp.Axis;
             Sp63CrackWidthPhi1 = scwp.Phi1.ToString("G6", inv);
             Sp63CrackWidthPhi2 = scwp.Phi2.ToString("G6", inv);
             Sp63CrackWidthAcrcLimMm = scwp.AcrcLimMm.ToString("G6", inv);
             Sp63CrackWidthMode = Sp63CrackWidthTaskParams.TryParseMode(scwp.Mode, out var crackMode)
                && crackMode == CScore.Sp63.CrackWidth.Sp63CrackWidthMode.LongAndShort
                ? "long_and_short" : "single_term";
             Sp63CrackWidthLongTermShare = scwp.LongTermShare.ToString("G6", inv);
             Sp63CrackWidthAcrcLimShortMm = scwp.AcrcLimShortMm.ToString("G6", inv);
             Sp63CrackWidthHumidity = string.IsNullOrWhiteSpace(scwp.Humidity) ? "40_75" : scwp.Humidity;
             Sp63CrackWidthWplMethod = string.IsNullOrWhiteSpace(scwp.WplMethod) ? "gamma" : scwp.WplMethod;
             Sp63CrackWidthUseManualForces = scwp.UseManualForces;
             if (scwp.UseManualForces)
             {
                if (scwp.N.HasValue)  Sp63CrackWidthManualN  = scwp.N.Value.ToString("G6", inv);
                if (scwp.Mx.HasValue) Sp63CrackWidthManualMx = scwp.Mx.Value.ToString("G6", inv);
                if (scwp.My.HasValue) Sp63CrackWidthManualMy = scwp.My.Value.ToString("G6", inv);
             }
          }

          if (existing.Kind == "sp63_deflection"
              && !string.IsNullOrWhiteSpace(existing.ParamsJson)
              && existing.ParamsJson != "{}")
          {
             var dfp = Sp63DeflectionTaskParams.Parse(existing.ParamsJson);
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             Sp63DeflectionShapeKind = string.IsNullOrWhiteSpace(dfp.ShapeKind) ? "rectangular" : dfp.ShapeKind;
            Sp63DeflectionAxis = dfp.Axis;
             Sp63DeflectionScheme = dfp.Scheme ?? "";
             Sp63DeflectionForcesMode = dfp.ForcesMode;
             Sp63DeflectionSpan = dfp.SpanM.ToString("G6", inv);
             Sp63DeflectionLimit = dfp.DeflectionLimitMm.ToString("G6", inv);
             Sp63DeflectionShare = dfp.LongTermShare.ToString("G6", inv);
             Sp63DeflectionHumidity = dfp.Humidity;
             Sp63DeflectionWplMethod = string.IsNullOrWhiteSpace(dfp.WplMethod) ? "gamma" : dfp.WplMethod;
             Sp63DeflectionUseManualForces = dfp.UseManualForces;
             if (dfp.N.HasValue) Sp63DeflectionN = dfp.N.Value.ToString("G6", inv);
             if (dfp.Mx.HasValue) Sp63DeflectionMx = dfp.Mx.Value.ToString("G6", inv);
             if (dfp.My.HasValue) Sp63DeflectionMy = dfp.My.Value.ToString("G6", inv);
             if (dfp.NLongManual.HasValue) Sp63DeflectionNLong = dfp.NLongManual.Value.ToString("G6", inv);
             if (dfp.MxLongManual.HasValue) Sp63DeflectionMxLong = dfp.MxLongManual.Value.ToString("G6", inv);
             if (dfp.MyLongManual.HasValue) Sp63DeflectionMyLong = dfp.MyLongManual.Value.ToString("G6", inv);
          }

          NotifyTorsionForceProps();
          RefreshTorsionLmin();
          _suppressShellPrefill = false;
       }
       else
       {
          SelectedKind = app.PendingPunchingKind is { } pendingKind && AvailableKinds.FirstOrDefault(k => k.Id == pendingKind) is { } pk
              ? pk
              : groupKey != null
              ? AvailableKinds.FirstOrDefault(k => k.GroupKey == groupKey) ?? AvailableKinds[0]
              : AvailableKinds[0];
          // Задача по узлу продавливания: ссылка на узел сразу в параметрах.
          if (app.PendingPunchingJointId is { } pendingJoint)
             _punchingParamsJson = new OpenCS.Tasks.PunchingTaskParams { JointId = pendingJoint }.ToJson();
          SelectedSolver = SolverMethods[0];
          SelectedSection = Sections.FirstOrDefault();
          SelectedFireSection = FireSections.FirstOrDefault();
          SelectedForceSet = ForceSets.FirstOrDefault();
          SelectedCalcType = CalcType.C;
          SelectedShellSimplSection = ShellSimplSections.FirstOrDefault();
          SelectedShellForceSet = ShellForceSets.FirstOrDefault();
       }

      BuildPunchingJointChoices();
      OkCommand = new RelayCommand(_ => Commit());
      RefreshTorsionMeshPreview();
      RefreshTorsionLmin();
   }

   void RefreshTorsionLmin()
   {
      if (!IsTorsion || SelectedSection?.Areas == null || SelectedSection.Areas.Count == 0)
      {
         TorsionLminText = "—";
         _lastTorsionLmin = double.NaN;
         OnPropertyChanged(nameof(TorsionLminText));
         return;
      }

      try
      {
         var boundary = SelectedSection.Areas[0].FromMaterialArea();
         double lmin = TorsionBoundaryMetrics.MinEdgeLength(boundary);
         var inv = System.Globalization.CultureInfo.InvariantCulture;
         if (!double.IsFinite(lmin) || lmin <= 0)
         {
            TorsionLminText = "—";
            _lastTorsionLmin = double.NaN;
         }
         else
         {
            TorsionLminText = lmin.ToString("G6", inv) + " м";
            bool shouldFillH0 = !_torsionH0UserOverride
               || !double.IsFinite(_lastTorsionLmin)
               || (double.TryParse(torsionAutoH0.Replace(',', '.'),
                      System.Globalization.NumberStyles.Float, inv, out var cur)
                   && Math.Abs(cur - _lastTorsionLmin) < 1e-15 * Math.Max(1, Math.Abs(_lastTorsionLmin)));
            _lastTorsionLmin = lmin;
            if (shouldFillH0)
            {
               _torsionH0UserOverride = false;
               torsionAutoH0 = lmin.ToString("G6", inv);
               OnPropertyChanged(nameof(TorsionAutoH0));
            }
         }
         OnPropertyChanged(nameof(TorsionLminText));
      }
      catch
      {
         TorsionLminText = "—";
         _lastTorsionLmin = double.NaN;
         OnPropertyChanged(nameof(TorsionLminText));
      }
   }

   void RefreshTorsionMeshPreview()
   {
      UpdateDialogWidth();
      _torsionPreviewDebounceCts?.Cancel();
      _torsionPreviewDebounceCts?.Dispose();
      var cts = new CancellationTokenSource();
      _torsionPreviewDebounceCts = cts;
      Task.Run(async () =>
      {
         try { await Task.Delay(350, cts.Token).ConfigureAwait(false); }
         catch (OperationCanceledException) { return; }
         Application.Current?.Dispatcher.Invoke(ApplyTorsionMeshPreview);
      });
   }

   void ApplyTorsionMeshPreview()
   {
      if (!IsTorsionFem || TorsionAutoConverge)
      {
         TorsionMeshPreview.Configure(null, 0);
         return;
      }

      var inv = System.Globalization.CultureInfo.InvariantCulture;
      string raw = (TorsionElementSize ?? "").Trim().Replace(',', '.');
      double elem = double.TryParse(raw, System.Globalization.NumberStyles.Float, inv, out var es) && es > 0
         ? es : 0.05;
      TorsionMeshPreview.Configure(SelectedSection, elem, _torsionTriangulationIndex == 0
          ? CSTriangulation.TriangulationMethod.AdvancingFront
          : CSTriangulation.TriangulationMethod.Ruppert);
   }

   void UpdateDialogWidth() => _window.Width = IsTorsionFem ? 860 : IsLoadHistory ? 1040 : 480;

   /// <summary>Разбирает число из поля нормальной проверки с поддержкой русской запятой.</summary>
   static bool TryParseSp63NormalNumber(string text, bool optional, bool positive, out double? value)
   {
      value = null;
      string raw = (text ?? "").Trim();
      if (raw.Length == 0)
         return optional;

      if (!double.TryParse(raw.Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsed)
          || !double.IsFinite(parsed)
          || (positive && parsed <= 0))
         return false;

      value = parsed;
      return true;
   }

   readonly int _existingNum;

   /// <summary>Имя задачи из формы; пусто — имя по умолчанию по номеру задачи (новой — следующему).</summary>
   string TagOrDefault() => string.IsNullOrWhiteSpace(Tag)
      ? CalcTaskAuthoring.DefaultTag(Kind, _existingNum > 0 ? _existingNum : CalcTaskAuthoring.NextNum(_app.db))
      : Tag.Trim();

   /// <summary>
   /// «ОК»: задача собирается из формы, затем проверяются числа полей (запятая или точка; нераспознанное — ошибка, а
   /// не ноль) и вся задача службой <see cref="CalcTaskAuthoring"/> — той же проверкой, что у консоли.
   /// </summary>
   void Commit()
   {
      _numberErrors.Clear();
      Result = null;
      CommitCore();
      if (Result == null) return;
      // Скрытые для вида поля формы (набор и строка предвыбраны по умолчанию) в задачу не попадают.
      if (CalcTaskKinds.Get(Result.Kind) is { } spec)
      {
         if (spec.Set == CalcTaskRefNeed.None) { Result.ForceSetId = 0; Result.ForceItemId = 0; }
         if (spec.Row == CalcTaskRefNeed.None) Result.ForceItemId = 0;
         if (spec.Section == CalcTaskSectionKind.None) Result.SectionId = 0;
      }
      var messages = new List<string>(_numberErrors);
      if (messages.Count == 0)
         messages.AddRange(CalcTaskAuthoring.Validate(_app.db, Result).Select(e => e.Message).Distinct());
      if (messages.Count > 0)
      {
         Result = null;
         _app.Notifier.Warning(string.Join(Environment.NewLine, messages), Loc.S("Warning"));
         return;
      }
      (Accept ?? (() => _window.DialogResult = true))();
   }

   /// <summary>Закрытие окна с «ОК» (тесты подменяют: окно не показано модально).</summary>
   internal Action? Accept { get; set; }

   /// <summary>Собирает задачу из формы по виду (Result); ошибки ветки — сообщением, Result остаётся null.</summary>
   void CommitCore()
   {
      if (IsPunching)
      {
         // Пакету нужен набор усилий целиком.
         if (IsPunchingBatch && SelectedForceSet == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
            return;
         }
         // Сечение не нужно; строка набора — необязательный источник усилий для окна параметров.
         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = 0,
            ForceSetId = SelectedForceSet?.Id ?? 0,
            ForceItemId = SelectedForceSet != null && !IsPunchingBatch ? SelectedForceItem?.Id ?? 0 : 0,
            CalcType = SelectedCalcType,
            ParamsJson = _punchingParamsJson
         };
         return;
      }

      if (IsLimitSurface)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         if (LimitSurfaceUseForceSet && SelectedForceSet == null)
         {
            _app.Notifier.Warning(Loc.S("LimitSurfaceNeedForceSet"), Loc.S("Warning"));
            return;
         }

         string surfaceJson = new LimitSurfaceTaskParams { Accuracy = LimitSurfaceAccuracy }.ToJson();
         if (IsAcrcSurface)
         {
            // Ширина раскрытия: параметры crack_width (режим «доля», k ∈ (0; 1]) и точность — в одном ParamsJson.
            var invAc = System.Globalization.CultureInfo.InvariantCulture;
            if (!NumberInput.TryParse(CrackWidthLongShare, out var k)
                || !(k > 0 && k <= 1))
            {
               _app.Notifier.Warning(Loc.S("AcrcSurface_LongShareInvalid"), Loc.S("Warning"));
               return;
            }
            if (!NumberInput.TryParse(CrackWidthAcrcUltLong, out var ultLong)
                || !NumberInput.TryParse(CrackWidthAcrcUltShort, out var ultShort)
                || !(ultLong > 0) || !(ultShort > 0))
            {
               _app.Notifier.Warning(Loc.S("AcrcSurface_UltInvalid"), Loc.S("Warning"));
               return;
            }
            double phi2Ac = Num(CrackWidthPhi2, "CrackWidthPhi2");
            var node = System.Text.Json.Nodes.JsonNode.Parse(new CrackWidthTaskParams
            {
               AcrcUltLong = ultLong, AcrcUltShort = ultShort, Phi2 = phi2Ac,
               ForcesMode = "share", LongShare = k, LongPartUseNL = CrackWidthLongPartUseNL,
            }.ToJson())!.AsObject();
            foreach (var (key, value) in System.Text.Json.Nodes.JsonNode.Parse(surfaceJson)!.AsObject())
               node[key] = value?.DeepClone();
            surfaceJson = node.ToJsonString();
         }

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = LimitSurfaceUseForceSet ? SelectedForceSet!.Id : 0,
            ForceItemId = 0,
            CalcType = SelectedCalcType,
            ParamsJson = surfaceJson
         };
         return;
      }

      if (IsOpenSeesSpatialInteraction)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         if (SelectedForceSet == null)
         {
            _app.Notifier.Warning(Loc.S("OpenSeesSpatialNeedForceSet"), Loc.S("Warning"));
            return;
         }

         var inv = System.Globalization.CultureInfo.InvariantCulture;
         string ParseNumberText(string value) => (value ?? "").Trim().Replace(',', '.');
         if (!NumberInput.TryParse(ParseNumberText(OpenSeesAngleStepDegrees), out double angleStep) ||
             !int.TryParse((OpenSeesAdditionalAxialSlices ?? "").Trim(), out int additionalAxialSlices) ||
              !NumberInput.TryParse(ParseNumberText(OpenSeesCurvatureStep), out double curvatureStep) ||
              !int.TryParse((OpenSeesMaxSteps ?? "").Trim(), out int maxSteps) ||
             !int.TryParse((OpenSeesTimeoutSeconds ?? "").Trim(), out int timeoutSeconds))
         {
            _app.Notifier.Warning(Loc.S("OpenSeesSpatialInvalidParams"), Loc.S("Warning"));
            return;
         }

         try
         {
            _ = OpenSeesSpatialInteractionParams.ExtractAxialForcesKn(SelectedForceSet);
            OpenSeesSpatialInteractionParams parameters = new()
            {
               AngleStepDegrees = angleStep,
               AdditionalAxialSlices = additionalAxialSlices,
                CurvatureStep = curvatureStep,
                MaxSteps = maxSteps,
               TimeoutSeconds = timeoutSeconds,
               ExecutablePath = string.IsNullOrWhiteSpace(OpenSeesExecutablePath)
                  ? null
                  : OpenSeesExecutablePath.Trim()
            };
            OpenSeesSpatialInteractionParams validated =
               OpenSeesSpatialInteractionParams.Parse(parameters.ToJson());

            Result = new CalcTask
            {
               Tag = TagOrDefault(),
               Kind = Kind,
               SectionId = SelectedSection.Id,
               ForceSetId = SelectedForceSet.Id,
               ForceItemId = 0,
               CalcType = SelectedCalcType,
               ParamsJson = validated.ToJson()
            };
         }
         catch (ArgumentException)
         {
            _app.Notifier.Warning(Loc.S("OpenSeesSpatialInvalidParams"), Loc.S("Warning"));
         }
         return;
      }

      if (IsSp63Deflection)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }
         if (!Sp63DeflectionUseManualForces && (SelectedForceSet == null || SelectedForceItem == null))
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
            return;
         }

         if (!TryParseSp63NormalNumber(Sp63DeflectionSpan, false, true, out var span)
             || !TryParseSp63NormalNumber(Sp63DeflectionLimit, false, true, out var limit)
             || !TryParseSp63NormalNumber(Sp63DeflectionShare, false, false, out var share)
             || share is < 0 or > 1)
         {
            _app.Notifier.Warning(Loc.S("Sp63Deflection_InvalidTaskParams"), Loc.S("Warning"));
            return;
         }
         double? n = null, mx = null, my = null;
         if (Sp63DeflectionUseManualForces
             && (!TryParseSp63NormalNumber(Sp63DeflectionN, false, false, out n)
                 || !TryParseSp63NormalNumber(Sp63DeflectionMx, false, false, out mx)
                 || !TryParseSp63NormalNumber(Sp63DeflectionMy, false, false, out my)))
         {
            _app.Notifier.Warning(Loc.S("Sp63Deflection_InvalidTaskParams"), Loc.S("Warning"));
            return;
         }
         double? nl = null, mxl = null, myl = null;
         if (Sp63DeflectionForcesMode == "manual"
             && (!TryParseSp63NormalNumber(Sp63DeflectionNLong, false, false, out nl)
                 || !TryParseSp63NormalNumber(Sp63DeflectionMxLong, false, false, out mxl)
                 || !TryParseSp63NormalNumber(Sp63DeflectionMyLong, false, false, out myl)))
         {
            _app.Notifier.Warning(Loc.S("Sp63Deflection_InvalidTaskParams"), Loc.S("Warning"));
            return;
         }

         var deflectionParams = new Sp63DeflectionTaskParams
         {
            ShapeKind = Sp63DeflectionShapeKind,
            Axis = Sp63DeflectionAxis,
            Scheme = Sp63DeflectionScheme,
            SpanM = span!.Value,
            DeflectionLimitMm = limit!.Value,
            Humidity = Sp63DeflectionHumidity,
            WplMethod = Sp63DeflectionWplMethod,
            ForcesMode = Sp63DeflectionForcesMode,
            LongTermShare = share!.Value,
            UseManualForces = Sp63DeflectionUseManualForces,
            N = n, Mx = mx, My = my,
            NLongManual = nl, MxLongManual = mxl, MyLongManual = myl
         };
         if (!deflectionParams.TryToOptions(out _, out _))
         {
            _app.Notifier.Warning(Loc.S("Sp63Deflection_InvalidTaskParams"), Loc.S("Warning"));
            return;
         }

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = Sp63DeflectionUseManualForces ? 0 : SelectedForceSet!.Id,
            ForceItemId = Sp63DeflectionUseManualForces ? 0 : SelectedForceItem!.Id,
            CalcType = SelectedCalcType,
            ParamsJson = deflectionParams.ToJson()
         };
         return;
      }

      if (IsSp63Normal)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         if (!Sp63NormalUseManualForces
             && (SelectedForceSet == null || SelectedForceItem == null))
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
            return;
         }

         if (!TryParseSp63NormalNumber(Sp63NormalElementLength, optional: true, positive: true,
                out var elementLength)
             || !TryParseSp63NormalNumber(Sp63NormalEffectiveLengthL0, optional: true, positive: true,
                out var effectiveLengthL0)
             || !TryParseSp63NormalNumber(Sp63NormalSpanLength, optional: true, positive: true,
                out var spanLength)
             || !TryParseSp63NormalNumber(Sp63NormalPsi, optional: false, positive: false,
                out var psi)
             || !TryParseSp63NormalNumber(Sp63NormalSlendernessThreshold, optional: false, positive: true,
                out var slendernessThreshold))
         {
            _app.Notifier.Warning(Loc.S("Sp63NormalInvalidTaskParams"), Loc.S("Warning"));
            return;
         }

         double? n = null, mx = null, my = null;
         if (Sp63NormalUseManualForces
             && (!TryParseSp63NormalNumber(Sp63NormalManualN, optional: false, positive: false, out n)
                 || !TryParseSp63NormalNumber(Sp63NormalManualMx, optional: false, positive: false, out mx)
                 || !TryParseSp63NormalNumber(Sp63NormalManualMy, optional: false, positive: false, out my)))
         {
            _app.Notifier.Warning(Loc.S("Sp63NormalInvalidTaskParams"), Loc.S("Warning"));
            return;
         }

         var normalParams = new Sp63NormalTaskParams
         {
            ShapeKind = Sp63NormalShapeKind,
            Axis = Sp63NormalAxis,
            StructuralScheme = Sp63NormalStructuralScheme,
            ElementType = Sp63NormalElementType,
            // Флаг относится только к бетонному элементу; для железобетонного не сохраняется.
            CracksNotAllowed = ShowSp63NormalCracksNotAllowed && Sp63NormalCracksNotAllowed,
            ElementKind = Sp63NormalElementKind,
            ExposureCondition = Sp63NormalExposureCondition,
            IsPrecast = Sp63NormalIsPrecast,
            ElementLengthOrRestraintDistance = elementLength,
            EffectiveLengthL0 = effectiveLengthL0,
            SpanLength = spanLength,
            StabilityMode = Sp63NormalStabilityMode,
            Psi = psi!.Value,
            SlendernessThreshold = slendernessThreshold!.Value,
            UseManualForces = Sp63NormalUseManualForces,
            N = n,
            Mx = mx,
            My = my
         };

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = Sp63NormalUseManualForces ? 0 : SelectedForceSet!.Id,
            ForceItemId = Sp63NormalUseManualForces ? 0 : SelectedForceItem!.Id,
            CalcType = SelectedCalcType,
            ParamsJson = normalParams.ToJson()
         };
         return;
      }

      if (IsSp63CrackWidth)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         if (!Sp63CrackWidthUseManualForces
             && (SelectedForceSet == null || SelectedForceItem == null))
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
            return;
         }

         if (!TryParseSp63NormalNumber(Sp63CrackWidthPhi1, optional: false, positive: true,
                out var phi1)
             || !TryParseSp63NormalNumber(Sp63CrackWidthPhi2, optional: false, positive: true,
                out var phi2)
             || !TryParseSp63NormalNumber(Sp63CrackWidthAcrcLimMm, optional: false, positive: true,
                out var acrcLimMm)
             || !TryParseSp63NormalNumber(Sp63CrackWidthAcrcLimShortMm, optional: false, positive: true,
                out var acrcLimShortMm)
             || !TryParseSp63NormalNumber(Sp63CrackWidthLongTermShare, optional: false, positive: false,
                out var longTermShare)
             || longTermShare is < 0 or > 1)
         {
            _app.Notifier.Warning(Loc.S("Sp63CrackWidthInvalidTaskParams"), Loc.S("Warning"));
            return;
         }

         double? n = null, mx = null, my = null;
         if (Sp63CrackWidthUseManualForces
             && (!TryParseSp63NormalNumber(Sp63CrackWidthManualN, optional: false, positive: false, out n)
                 || !TryParseSp63NormalNumber(Sp63CrackWidthManualMx, optional: false, positive: false, out mx)
                 || !TryParseSp63NormalNumber(Sp63CrackWidthManualMy, optional: false, positive: false, out my)))
         {
            _app.Notifier.Warning(Loc.S("Sp63CrackWidthInvalidTaskParams"), Loc.S("Warning"));
            return;
         }

         var crackWidthParams = new Sp63CrackWidthTaskParams
         {
            ShapeKind = Sp63CrackWidthShapeKind,
            Axis = Sp63CrackWidthAxis,
            Phi1 = phi1!.Value,
            Phi2 = phi2!.Value,
            AcrcLimMm = acrcLimMm!.Value,
            Mode = Sp63CrackWidthMode,
            LongTermShare = longTermShare!.Value,
            AcrcLimShortMm = acrcLimShortMm!.Value,
            Humidity = Sp63CrackWidthHumidity,
            WplMethod = Sp63CrackWidthWplMethod,
            UseManualForces = Sp63CrackWidthUseManualForces,
            N = n,
            Mx = mx,
            My = my
         };

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = Sp63CrackWidthUseManualForces ? 0 : SelectedForceSet!.Id,
            ForceItemId = Sp63CrackWidthUseManualForces ? 0 : SelectedForceItem!.Id,
            CalcType = SelectedCalcType,
            ParamsJson = crackWidthParams.ToJson()
         };
         return;
      }

      if (IsLoadHistory)
      {
         if (SelectedSection is not StagedSection)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }
         var historyParams = LoadHistory.Build(out var historyErrors);
         if (historyErrors.Count > 0)
         {
            _app.Notifier.Warning(string.Join(Environment.NewLine, historyErrors.Select(c => Loc.S("LoadHistoryErr_" + c))), Loc.S("Warning"));
            return;
         }
         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = 0,
            ForceItemId = 0,
            CalcType = SelectedCalcType,
            ParamsJson = historyParams.ToJson()
         };
         return;
      }

      if (IsShellStrain)
      {
          if (SelectedShellSimplSection == null)
          {
             _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
             return;
          }

          var invs = System.Globalization.CultureInfo.InvariantCulture;
          if (IsShellStrainBatch)
          {
              if (SelectedShellForceSet == null)
              {
                  _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
                  return;
              }
              Result = new CalcTask
              {
                  Tag = TagOrDefault(),
                  Kind = Kind,
                  SectionId = SelectedShellSimplSection.Id,
                  ForceSetId = SelectedShellForceSet.Id,
                  ForceItemId = 0,
                  CalcType = SelectedCalcType,
                  ParamsJson = JsonSerializer.Serialize(new ShellStrainParams { AutoStressToForce = AutoStressToForce })
              };
              return;
          }

          double snx  = Num(ShellSimplNx, "ShellSimplNx", 0);
          double sny  = Num(ShellSimplNy, "ShellSimplNy", 0);
          double snxy = Num(ShellSimplNxy, "ShellSimplNxy", 0);
          double smx  = Num(ShellSimplMx, "ShellSimplMx", 0);
          double smy  = Num(ShellSimplMy, "ShellSimplMy", 0);
          double smxy = Num(ShellSimplMxy, "ShellSimplMxy", 0);

          Result = new CalcTask
          {
              Tag = TagOrDefault(),
              Kind = Kind,
              SectionId = SelectedShellSimplSection.Id,
              ForceSetId = 0,
              ForceItemId = 0,
              CalcType = SelectedCalcType,
              ParamsJson = JsonSerializer.Serialize(new ShellStrainParams
              {
                  Nx = snx, Ny = sny, Nxy = snxy, Mx = smx, My = smy, Mxy = smxy,
                  AutoStressToForce = AutoStressToForce
              })
          };
          return;
      }

      if (IsShellLayeredSls)
      {
          if (SelectedShellSimplSection == null)
          {
             _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
             return;
          }

          var inv = System.Globalization.CultureInfo.InvariantCulture;
          double nx  = Num(ShellSimplNx, "ShellSimplNx", 0);
          double ny  = Num(ShellSimplNy, "ShellSimplNy", 0);
          double nxy = Num(ShellSimplNxy, "ShellSimplNxy", 0);
          double mx  = Num(ShellSimplMx, "ShellSimplMx", 0);
          double my  = Num(ShellSimplMy, "ShellSimplMy", 0);
          double mxy = Num(ShellSimplMxy, "ShellSimplMxy", 0);
          double acrcLim = Num(ShellSimplAcrcLim, "ShellSimplAcrcLim", 0.3);
          double phi1 = Num(ShellSimplPhi1, "ShellSimplPhi1", 1.0);
          double phi2 = Num(ShellSimplPhi2, "ShellSimplPhi2", 0.5);

          if (IsShellLayeredBatch)
          {
              if (SelectedShellForceSet == null)
              {
                  _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
                  return;
              }
              Result = new CalcTask
              {
                  Tag = TagOrDefault(),
                  Kind = Kind,
                  SectionId = SelectedShellSimplSection.Id,
                  ForceSetId = SelectedShellForceSet.Id,
                  ForceItemId = 0,
                  CalcType = SelectedCalcType,
                  ParamsJson = new ShellLayeredSlsParams
                  {
                      AcrcLimMm = acrcLim, Phi1 = phi1, Phi2 = phi2,
                      AutoStressToForce = AutoStressToForce
                  }.ToJson()
              };
              return;
          }

          Result = new CalcTask
          {
              Tag = TagOrDefault(),
              Kind = Kind,
              SectionId = SelectedShellSimplSection.Id,
              ForceSetId = 0,
              ForceItemId = 0,
              CalcType = SelectedCalcType,
              ParamsJson = new ShellLayeredSlsParams
              {
                  Nx = nx, Ny = ny, Nxy = nxy, Mx = mx, My = my, Mxy = mxy,
                  AcrcLimMm = acrcLim, Phi1 = phi1, Phi2 = phi2,
                  AutoStressToForce = AutoStressToForce
              }.ToJson()
          };
          return;
      }

      if (IsShellLayered)
      {
          if (SelectedShellSimplSection == null)
          {
             _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
             return;
          }

          var invs = System.Globalization.CultureInfo.InvariantCulture;
          if (IsShellLayeredBatch)
          {
              if (SelectedShellForceSet == null)
              {
                  _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
                  return;
              }
              Result = new CalcTask
              {
                  Tag = TagOrDefault(),
                  Kind = Kind,
                  SectionId = SelectedShellSimplSection.Id,
                  ForceSetId = SelectedShellForceSet.Id,
                  ForceItemId = 0,
                  CalcType = SelectedCalcType,
                  ParamsJson = JsonSerializer.Serialize(new ShellStrainParams { AutoStressToForce = AutoStressToForce })
              };
              return;
          }

          double snx  = Num(ShellSimplNx, "ShellSimplNx", 0);
          double sny  = Num(ShellSimplNy, "ShellSimplNy", 0);
          double snxy = Num(ShellSimplNxy, "ShellSimplNxy", 0);
          double smx  = Num(ShellSimplMx, "ShellSimplMx", 0);
          double smy  = Num(ShellSimplMy, "ShellSimplMy", 0);
          double smxy = Num(ShellSimplMxy, "ShellSimplMxy", 0);

          Result = new CalcTask
          {
              Tag = TagOrDefault(),
              Kind = Kind,
              SectionId = SelectedShellSimplSection.Id,
              ForceSetId = 0,
              ForceItemId = 0,
              CalcType = SelectedCalcType,
              ParamsJson = JsonSerializer.Serialize(new ShellStrainParams
              {
                  Nx = snx, Ny = sny, Nxy = snxy, Mx = smx, My = smy, Mxy = smxy,
                  AutoStressToForce = AutoStressToForce
              })
          };
          return;
      }

      if (IsShellSimpl)
      {
          if (SelectedShellSimplSection == null)
          {
             _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
             return;
          }

          var inv = System.Globalization.CultureInfo.InvariantCulture;
          double stepDeg  = Num(ShellSimplStepDeg, "ShellSimplStepDeg", 10.0);
          double acrcLim  = Num(ShellSimplAcrcLim, "ShellSimplAcrcLim", 0.3);
          double phi1     = Num(ShellSimplPhi1, "ShellSimplPhi1", 1.0);
          double phi2     = Num(ShellSimplPhi2, "ShellSimplPhi2", 0.5);

          if (IsShellSimplBatch)
          {
              if (SelectedShellForceSet == null)
              {
                  _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
                  return;
              }
              Result = new CalcTask
              {
                  Tag = TagOrDefault(),
                  Kind = Kind,
                  SectionId = SelectedShellSimplSection.Id,
                  ForceSetId  = SelectedShellForceSet.Id,
                  ForceItemId = 0,
                  CalcType = SelectedCalcType,
                  ParamsJson = JsonSerializer.Serialize(new ShellSimplParams
                  {
                      StepDeg = stepDeg, AcrcLimMm = acrcLim,
                      Phi1 = phi1, Phi2 = phi2,
                      AutoStressToForce = AutoStressToForce,
                      StripModel = ShellSimplStripModelKey,
                      IgnoreShear = ShowCapraShearOption && !IncludeCapraShear,
                      CapriCheckMode = ShellSimplCapriCheckModeKey
                  })
              };
              return;
          }

          double nx  = Num(ShellSimplNx, "ShellSimplNx", 0);
          double ny  = Num(ShellSimplNy, "ShellSimplNy", 0);
          double nxy = Num(ShellSimplNxy, "ShellSimplNxy", 0);
          double mx  = Num(ShellSimplMx, "ShellSimplMx", 0);
          double my  = Num(ShellSimplMy, "ShellSimplMy", 0);
          double mxy = Num(ShellSimplMxy, "ShellSimplMxy", 0);
          // Поперечная сила — только в задачах ПС1; в ПС2 поля скрыты и не сохраняются.
          double qx = ShowShellSimplShear ? Num(ShellSimplQx, "ShellSimplQx") : 0;
          double qy = ShowShellSimplShear ? Num(ShellSimplQy, "ShellSimplQy") : 0;

          Result = new CalcTask
          {
              Tag = TagOrDefault(),
              Kind = Kind,
              SectionId = SelectedShellSimplSection.Id,
              ForceSetId  = SelectedShellForceSet?.Id ?? 0,
              ForceItemId = SelectedShellForceItem?.Id ?? 0,
              CalcType = SelectedCalcType,
              ParamsJson = JsonSerializer.Serialize(new ShellSimplParams
              {
                  Nx = nx, Ny = ny, Nxy = nxy,
                  Mx = mx, My = my, Mxy = mxy,
                  Qx = qx, Qy = qy,
                  StepDeg = stepDeg, AcrcLimMm = acrcLim,
                  Phi1 = phi1, Phi2 = phi2,
                  AutoStressToForce = AutoStressToForce,
                  StripModel = ShellSimplStripModelKey,
                      IgnoreShear = ShowCapraShearOption && !IncludeCapraShear,
                      CapriCheckMode = ShellSimplCapriCheckModeKey
              })
          };
          return;
      }

      if (IsCrackWidthAny)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         var invCw = System.Globalization.CultureInfo.InvariantCulture;
         double acrcLong = Num(CrackWidthAcrcUltLong, "CrackWidthAcrcUltLong");
         double acrcShort = Num(CrackWidthAcrcUltShort, "CrackWidthAcrcUltShort");
         double phi2 = Num(CrackWidthPhi2, "CrackWidthPhi2");
         double longShare = Num(CrackWidthLongShare, "CrackWidthLongShare");

         var cwp = new CrackWidthTaskParams
         {
            AcrcUltLong = acrcLong,
            AcrcUltShort = acrcShort,
            Phi2 = phi2,
            ForcesMode = CrackWidthForcesMode,
            LongShare = longShare,
            LongPartUseNL = CrackWidthLongPartUseNL
         };

         if (IsCrackWidthBatch)
         {
            if (SelectedForceSet == null)
            {
               _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
               return;
            }
            if (CrackWidthForcesMode == "two_sets")
               cwp.ForceSetLongId = SelectedCrackWidthLongForceSet?.Id;

            Result = new CalcTask
            {
               Tag = TagOrDefault(),
               Kind = Kind,
               SectionId = SelectedSection.Id,
               ForceSetId = SelectedForceSet.Id,
               ForceItemId = 0,
               CalcType = SelectedCalcType,
               ParamsJson = MergeCrackParamsWithEta(cwp)
            };
            return;
         }

         // Одиночная crack_width: полная нагрузка — через ManualN/Mx/My (ShowManualForces=true).
         double nTotal = Num(ManualN, "ManualN");
         double mxTotal = Num(ManualMx, "ManualMx");
         double myTotal = Num(ManualMy, "ManualMy");
         cwp.N = nTotal; cwp.Mx = mxTotal; cwp.My = myTotal;

         if (CrackWidthForcesMode == "manual")
         {
            double nLongM = Num(CrackWidthManualNLong, "CrackWidthManualNLong");
            double mxLongM = Num(CrackWidthManualMxLong, "CrackWidthManualMxLong");
            double myLongM = Num(CrackWidthManualMyLong, "CrackWidthManualMyLong");
            cwp.NLongManual = nLongM; cwp.MxLongManual = mxLongM; cwp.MyLongManual = myLongM;
         }
         else if (CrackWidthForcesMode == "force_item_long")
         {
            if (SelectedCrackWidthLongForceSet == null || SelectedCrackWidthLongForceItem == null)
            {
               _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
               return;
            }
            cwp.ForceSetLongId = SelectedCrackWidthLongForceSet.Id;
            cwp.ForceItemLongId = SelectedCrackWidthLongForceItem.Id;
         }

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = 0,
            ForceItemId = 0,
            CalcType = SelectedCalcType,
            ParamsJson = MergeCrackParamsWithEta(cwp)
         };
         return;
      }

      if (IsTotalCurvatureAny)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         var invTc = System.Globalization.CultureInfo.InvariantCulture;
         double longShare = Num(TotalCurvatureLongShare, "TotalCurvatureLongShare");
         var tcp = new TotalCurvatureTaskParams
         {
            ForcesMode = TotalCurvatureForcesMode,
            LongShare = longShare
         };

         if (IsTotalCurvatureBatch)
         {
            if (SelectedForceSet == null)
            {
               _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
               return;
            }

            Result = new CalcTask
            {
               Tag = TagOrDefault(),
               Kind = Kind,
               SectionId = SelectedSection.Id,
               ForceSetId = SelectedForceSet.Id,
               ForceItemId = 0,
               CalcType = SelectedCalcType,
               ParamsJson = tcp.ToJson()
            };
            return;
         }

         double nTotal = Num(ManualN, "ManualN");
         double mxTotal = Num(ManualMx, "ManualMx");
         double myTotal = Num(ManualMy, "ManualMy");
         tcp.N = nTotal;
         tcp.Mx = mxTotal;
         tcp.My = myTotal;
         if (TotalCurvatureForcesMode == "manual")
         {
            double mxLongManual = Num(TotalCurvatureManualMxLong, "TotalCurvatureManualMxLong");
            double myLongManual = Num(TotalCurvatureManualMyLong, "TotalCurvatureManualMyLong");
            tcp.MxLongManual = mxLongManual;
            tcp.MyLongManual = myLongManual;
         }

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = 0,
            ForceItemId = 0,
            CalcType = SelectedCalcType,
            ParamsJson = tcp.ToJson()
         };
         return;
      }

      if (IsMomentCurvatureBiaxial)
      {
         if (SelectedSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
            return;
         }

         var invMc = System.Globalization.CultureInfo.InvariantCulture;
         double mcN = Num(ManualN, "ManualN");
         double mcMx = Num(ManualMx, "ManualMx");
         double mcMy = Num(ManualMy, "ManualMy");

         var mcp = new MomentCurvatureBiaxialTaskParams
         {
            N = mcN, Mx = mcMx, My = mcMy,
            NMode = MomentCurvatureNMode,
            UsePsi = MomentCurvatureUsePsi,
            AuxPointsPerSegment = MomentCurvatureAuxPointsValue,
            StepMode = MomentCurvatureStepMode
         };

         Result = new CalcTask
         {
            Tag = TagOrDefault(),
            Kind = Kind,
            SectionId = SelectedSection.Id,
            ForceSetId = 0,
            ForceItemId = 0,
            CalcType = SelectedCalcType,
            ParamsJson = mcp.ToJson()
         };
         return;
      }

      if (IsTorsion)
      {
          if (SelectedSection == null)
          {
              _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
              return;
          }

          var inv = System.Globalization.CultureInfo.InvariantCulture;
          double elem = Num(TorsionElementSize, "TorsionElementSize", 0.05);
          if (elem <= 0) elem = 0.05;
          double mkManual = Num(TorsionMk, "TorsionMk");
          double vxManual = Num(TorsionVx, "TorsionVx");
          double vyManual = Num(TorsionVy, "TorsionVy");
          double nManual = Num(TorsionN, "TorsionN");
          double mxManual = Num(TorsionMx, "TorsionMx");
          double myManual = Num(TorsionMy, "TorsionMy");

          double autoH0 = 0;
          int autoRuns = 0;
          if (TorsionAutoConverge)
          {
              string hRaw = (TorsionAutoH0 ?? "").Trim().Replace(',', '.');
              if (!NumberInput.TryParse(hRaw, out autoH0) || autoH0 <= 0)
              {
                  _app.Notifier.Warning(Loc.S("TorsionAutoH0Invalid"), Loc.S("Warning"));
                  return;
              }
              if (!int.TryParse((TorsionAutoRuns ?? "").Trim(), out autoRuns) || autoRuns < 2)
              {
                  _app.Notifier.Warning(Loc.S("TorsionAutoRunsInvalid"), Loc.S("Warning"));
                  return;
              }
          }

          if (SelectedForceSet != null && SelectedForceItem == null && mkManual <= 0)
          {
              _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
              return;
          }

          Result = new CalcTask
          {
              Tag = TagOrDefault(),
              Kind = Kind,
              SectionId = SelectedSection.Id,
              ForceSetId = SelectedForceSet?.Id ?? 0,
              ForceItemId = SelectedForceItem?.Id ?? 0,
              CalcType = SelectedCalcType,
              ParamsJson = new TorsionParams
              {
                  ElementSize = elem,
                  MkKNm = mkManual,
                  VxKN = vxManual,
                  VyKN = vyManual,
                  NkN = nManual,
                  MxKNm = mxManual,
                  MyKNm = myManual,
                  Triangulation = _torsionTriangulationIndex == 0
                      ? CSTriangulation.TriangulationMethod.AdvancingFront
                      : CSTriangulation.TriangulationMethod.Ruppert,
                  AutoConverge = TorsionAutoConverge,
                  FemOrder = _torsionFemOrderIndex == 1 ? "quadratic" : "linear",
                  AutoH0 = TorsionAutoConverge ? autoH0 : 0,
                  AutoRuns = TorsionAutoConverge ? autoRuns : 0
              }.ToJson()
          };
          return;
      }

      if (IsSteelCheck)
      {
          if (SelectedSection == null)
          {
              _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
              return;
          }

          // Нераспознанное число не должно молча становиться 0: lef = 0 даёт φ = 1 и «проходящую» устойчивость.
          if (!SteelEditor.TryBuild(out var steelParams, out var steelError))
          {
              _app.Notifier.Warning(steelError, Loc.S("Warning"));
              return;
          }

          CScore.Sp16.SteelManualForces? mf = null;
          bool steelManual = SteelUseManualForces && !IsSteelBatch;
          if (IsSteelBatch)
          {
              if (SelectedForceSet == null)
              {
                  _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
                  return;
              }
          }
          else if (steelManual)
          {
              double?[] values = [SteelDesignParamsEditorVM.ParseNumber(ManualN), SteelDesignParamsEditorVM.ParseNumber(ManualMx),
                  SteelDesignParamsEditorVM.ParseNumber(ManualMy), SteelDesignParamsEditorVM.ParseNumber(SteelManualVx),
                  SteelDesignParamsEditorVM.ParseNumber(SteelManualVy), SteelDesignParamsEditorVM.ParseNumber(SteelManualT)];
              if (values.Any(v => v == null))
              {
                  _app.Notifier.Warning(Loc.S("Sp16InvalidForces"), Loc.S("Warning"));
                  return;
              }
              // Совместимый формат: Qy = Vx, Qz = Vy, Mz = T.
              mf = new CScore.Sp16.SteelManualForces
              {
                  N = values[0]!.Value, Mx = values[1]!.Value, My = values[2]!.Value,
                  Qy = values[3]!.Value, Qz = values[4]!.Value, Mz = values[5]!.Value,
              };
          }
          else if (Kind != "steel_constructive" && (SelectedForceSet == null || SelectedForceItem == null))
          {
              // Предельной гибкости усилия не обязательны; остальным видам нужна строка набора.
              _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
              return;
          }

          Result = new CalcTask
          {
              Tag = TagOrDefault(),
              Kind = Kind,
              SectionId = SelectedSection.Id,
              ForceSetId = steelManual ? 0 : (SelectedForceSet?.Id ?? 0),
              ForceItemId = steelManual || IsSteelBatch ? 0 : (SelectedForceItem?.Id ?? 0),
              CalcType = SelectedCalcType,
              ParamsJson = (steelParams with { ManualForces = mf }).ToJson()
          };
          return;
      }

      if (IsFireKind)
      {
         if (SelectedFireSection == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedFireSection"), Loc.S("Warning"));
            return;
         }
          SelectedSection = _allSections.FirstOrDefault(s => s.Id == SelectedFireSection.SectionId);

         if (FireTaskParamsBuilder.NeedsForceSet(Kind) && SelectedForceSet == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
            return;
         }
         if (FireTaskParamsBuilder.NeedsForceItem(Kind) && SelectedForceItem == null)
         {
            _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
            return;
         }
       }

       if (SelectedSection == null)
       {
          _app.Notifier.Warning(Loc.S("CalcTaskNeedSection"), Loc.S("Warning"));
          return;
       }

       if (IsLimitBatch && SelectedForceSet == null)
       {
          _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
          return;
       }

       if (!ShowManualForces && !ShowShearManualForces && !IsShearInclinedBatch
           && !IsLimitBatch && ShowForceItem && (SelectedForceSet == null || SelectedForceItem == null))
       {
          _app.Notifier.Warning(Loc.S("CalcTaskNeedForceItem"), Loc.S("Warning"));
          return;
       }

       // Наклонное сечение без поперечной силы проверять нечего: расчёт даст пустой результат.
       if (ShowShearManualForces && !BuildShearInclinedParams().ManualForces!.HasShearForce)
       {
          _app.Notifier.Warning(Loc.S("ShearInclinedNeedShearForce"), Loc.S("Warning"));
          return;
       }

       if (SupportsEta && EtaEnabled)
       {
          // Пустые μ и порог — умолчания; введённые — числа больше нуля (нераспознанное — не «умолчание»).
          static bool PositiveOrEmpty(string? text) =>
             string.IsNullOrWhiteSpace(text) || NumberInput.TryParse(text, out var v) && v > 0;
          bool validL   = NumberInput.TryParse(EtaL, out var lCheck) && lCheck > 0;
          bool validMuX = PositiveOrEmpty(EtaMuX);
          bool validMuY = PositiveOrEmpty(EtaMuY);
          bool validThreshold = PositiveOrEmpty(EtaSlendernessThreshold);
          if (!validL || !validMuX || !validMuY)
          {
             _app.Notifier.Warning(Loc.S("EtaNeedL0"), Loc.S("Warning"));
             return;
          }
          if (!validThreshold)
          {
             _app.Notifier.Warning(Loc.S("EtaInvalidThreshold"), Loc.S("Warning"));
             return;
          }
       }

       string paramsJson = "{}";
       if (Kind == "fire_thermal_curvature" && SelectedFireSection != null)
       {
          double normalizedLimit = string.IsNullOrWhiteSpace(FireNormalizedLimit) ? 120.0 : Num(FireNormalizedLimit, "FireNormalizedLimit", 120.0);
          if (!(normalizedLimit > 0)) _numberErrors.Add(string.Format(Loc.S("CalcTaskErrPositive"), FieldSymbol("FireNormalizedLimit")));
          paramsJson = new FireThermalCurvatureParams
          {
             FireSectionId = SelectedFireSection.Id,
             SnapshotTimeMin = _fireParams.SnapshotTimeMin,
             NormalizedLimitMin = normalizedLimit,
             TensionRebarAtHeatedFace = FireTensionAtHeatedFace,
             CompressionZoneMethod = "auto"
          }.ToJson();
       }
       else if (IsFireKind && SelectedFireSection != null)
       {
          paramsJson = FireTaskParamsBuilder.Build(
             Kind,
             SelectedFireSection.Id,
             _fireParams.SnapshotTimeMin,
             _fireParams.Method);
       }
       else if (ShowManualForces)
       {
          var inv = System.Globalization.CultureInfo.InvariantCulture;
          double n  = Num(ManualN, "ManualN", 0);
          double mx = Num(ManualMx, "ManualMx", 0);
          double my = Num(ManualMy, "ManualMy", 0);
          if (IsLimitSingle)
          {
             var lfp = new LimitForceParams { Solver = SolverId, N = n, Mx = mx, My = my };
             if (Kind == "limit_moment" && EtaEnabled) ApplyEtaParams(lfp, inv);
             paramsJson = lfp.ToJson();
          }
          else if (IsStrainState)
          {
             var lfp = new LimitForceParams { N = n, Mx = mx, My = my };
             if (EtaEnabled) ApplyEtaParams(lfp, inv);
             paramsJson = lfp.ToJson();
          }
          else
             paramsJson = JsonSerializer.Serialize(new { N = n, Mx = mx, My = my });
       }
       else if (Kind == "strain_state_batch")
       {
          if (EtaEnabled)
          {
             var inv = System.Globalization.CultureInfo.InvariantCulture;
             var lfp = new LimitForceParams();
             ApplyEtaParams(lfp, inv);
             paramsJson = lfp.ToJson();
          }
       }
       else if (IsLimitKind)
       {
          var lfp = new LimitForceParams { Solver = SolverId };
          if (Kind == "limit_moment_batch" && EtaEnabled)
             ApplyEtaParams(lfp, System.Globalization.CultureInfo.InvariantCulture);
          paramsJson = lfp.ToJson();
       }

       if (IsShearInclined)
          paramsJson = BuildShearInclinedParams().ToJson();

       // Подбор продольной арматуры: параметры панели; набор усилий нужен, если усилия не вводятся вручную.
       RebarDesignParams? rebarParams = IsRebarDesign ? RebarDesign.ToParams() : null;
       if (rebarParams != null && !new ParametricRcSectionProjectService(_app.db).TryGetDefinition(SelectedSection, out _))
       {
          _app.Notifier.Warning(Loc.S("RebarDesignSectionHint"), Loc.S("Warning"));
          return;
       }
       if (rebarParams is { UseManualForces: false } && SelectedForceSet == null)
       {
          _app.Notifier.Warning(Loc.S("CalcTaskNeedForceSet"), Loc.S("Warning"));
          return;
       }
       if (rebarParams?.Eta is { Enabled: true } rebarEta && !(rebarEta.LengthM > 0))
       {
          _app.Notifier.Warning(Loc.S("EtaNeedL0"), Loc.S("Warning"));
          return;
       }
       if (rebarParams != null)
       {
          if (!rebarParams.ValidSearch())
          {
             _app.Notifier.Warning(Loc.S("RebarDesignInvalidInput"), Loc.S("Warning"));
             return;
          }
          if (RebarDesign.InvalidDiameter is { } invalid)
          {
             _app.Notifier.Warning(string.Format(Loc.S("RebarDesignErrToken"), invalid), Loc.S("Warning"));
             return;
          }
          paramsJson = rebarParams.ToJson();
          var errors = CalcTaskAuthoring.ValidateParams(Kind, paramsJson);
          if (errors.Count > 0)
          {
             _app.Notifier.Warning(string.Join(Environment.NewLine, errors.Select(error => error.Message)), Loc.S("Warning"));
             return;
          }
       }

      Result = new CalcTask
      {
         Tag = TagOrDefault(),
         Kind = Kind,
         SectionId = SelectedSection.Id,
         // Для strain_state и limit_* (одиночных) силы в ParamsJson — ForceItemId не используется
         ForceSetId  = ShowManualForces || rebarParams is { UseManualForces: true } ? 0 : (SelectedForceSet?.Id ?? 0),
         ForceItemId = ShowManualForces ? 0 : (ShowForceItem ? (SelectedForceItem?.Id ?? 0) : 0),
         CalcType = SelectedCalcType,
         ParamsJson = paramsJson
      };

   }

   /// <summary>
   /// Переносит поля блока η (п. 8.1.15) диалога в <see cref="LimitForceParams"/>.
   /// Общая логика для одиночной (strain_state, ручные усилия) и пакетной
   /// (strain_state_batch, усилия из ForceSet) задач — набор η-параметров
   /// (L, μx/μy, ψx/ψy, порог гибкости) одинаков и не зависит от конкретной
   /// силовой позиции.
   /// </summary>
   void ApplyEtaParams(LimitForceParams lfp, System.Globalization.CultureInfo inv)
   {
      lfp.EtaEnabled   = true;
      lfp.EtaIterative = EtaIterative;
      // Обязательна только L; пустые μ, ψ и порог — умолчания расчёта, нераспознанные — ошибка (а не умолчание).
      lfp.EtaL = Num(EtaL, "EtaL");
      lfp.EtaMuX = NumOpt(EtaMuX, "EtaMuX") ?? lfp.EtaMuX;
      lfp.EtaMuY = NumOpt(EtaMuY, "EtaMuY") ?? lfp.EtaMuY;
      lfp.EtaSlendernessThreshold = NumOpt(EtaSlendernessThreshold, "EtaSlendernessThreshold") ?? lfp.EtaSlendernessThreshold;
      if (!EtaIterative && !IsCrackWidthAny)
      {
         lfp.EtaPsiX = NumOpt(EtaPsiX, "EtaPsiX") ?? lfp.EtaPsiX;
         lfp.EtaPsiY = NumOpt(EtaPsiY, "EtaPsiY") ?? lfp.EtaPsiY;
      }
   }

   readonly List<string> _numberErrors = [];

   /// <summary>
   /// Число поля формы: десятичный разделитель — запятая или точка. Нераспознанный или пустой ввод попадает в список
   /// ошибок (задача не сохраняется), а не превращается молча в ноль или умолчание.
   /// </summary>
   double Num(string? text, string field, double fallback = 0)
   {
      if (NumberInput.TryParse(text, out double v)) return v;
      string message = string.Format(Loc.S("CalcTaskErrNumber"), FieldSymbol(field), text ?? "");
      if (!_numberErrors.Contains(message)) _numberErrors.Add(message);
      return fallback;
   }

   /// <summary>Необязательное число: пустое поле — null, нераспознанное — ошибка.</summary>
   double? NumOpt(string? text, string field) => string.IsNullOrWhiteSpace(text) ? null : Num(text, field);

   /// <summary>Обозначение поля для сообщения: имя свойства без префикса группы (ShellSimplNx → Nx, EtaMuX → μx).</summary>
   internal static string FieldSymbol(string property)
   {
      string s = property;
      foreach (var prefix in new[] { "ShellSimpl", "Manual", "TorsionAuto", "Torsion", "CrackWidthManual", "CrackWidth",
                   "TotalCurvatureManual", "TotalCurvature", "ShearManual", "Shear", "Eta" })
         if (s.StartsWith(prefix, StringComparison.Ordinal) && s.Length > prefix.Length) { s = s[prefix.Length..]; break; }
      return s switch
      {
         "Phi1" => "φ1", "Phi2" => "φ2", "MuX" => "μx", "MuY" => "μy", "PsiX" => "ψx", "PsiY" => "ψy",
         "AcrcLim" => "acrc,lim", "AcrcUltLong" => "acrc,ult,l", "AcrcUltShort" => "acrc,ult,s",
         "StepDeg" => "Δα", "SlendernessThreshold" => "λ", "ElementSize" => "h", "H0" => "h0",
         _ => s
      };
   }

   /// <summary>Собирает параметры задачи расчёта наклонных сечений из полей диалога.</summary>
   ShearInclinedParams BuildShearInclinedParams()
   {
      var inv = System.Globalization.CultureInfo.InvariantCulture;
      var style = System.Globalization.NumberStyles.Float;

      // Обрывы стержней — через пробел или «;»: запятая — десятичный разделитель («1,5 2,4»); «1.5, 2.4» тоже читается.
      var cutoffs = (ShearBarCutoffsText ?? "")
         .Split([' ', ';', '\t'], StringSplitOptions.RemoveEmptyEntries)
         .Select(part => part.TrimEnd(','))
         .Where(part => part.Length > 0)
         .Select(part => Num(part, "BarCutoffs"))
         .ToArray();

      int? femStep = int.TryParse(ShearFemStepIndex, style, inv, out var stepValue)
         ? (int)stepValue
         : null;

      double? NullableNum(string text, string field) => NumOpt(text, field);

      return new ShearInclinedParams
      {
         ApplicabilityMode = ShearApplicabilityMode,
         EquivalentSectionConfirmed = ShearEquivalentConfirmed,
         EquivalentSectionNote = ShearEquivalentNote ?? "",
         ForceSource = ShearForceSource,
         ElementKind = ShearElementKind,
         DistributedLoad = NumOpt(ShearDistributedLoad, "ShearDistributedLoad") ?? 0,
         DistanceToSupport = NumOpt(ShearDistanceToSupport, "ShearDistanceToSupport") ?? 0,
         SupportDirection = ShearSupportDirection,
         SupportAtStart = ShearSupportAtStart,
         SupportAtEnd = ShearSupportAtEnd,
         FemStepIndex = femStep,
         Planes = ShearPlanes,
         CheckMoment = ShearCheckMoment,
         BarCutoffs = cutoffs,
         ConstructiveRequirements103Confirmed = ShearConstructiveConfirmed,
         // При источнике «профиль из FEM» усилия строятся по результатам расчёта схемы,
         // поэтому ручные значения не сохраняются и не участвуют в расчёте.
         ManualForces = ShowShearManualForces
            ? new ShearManualForces
              {
                 N  = Num(ShearManualN, "ShearManualN"),
                 Mx = Num(ShearManualMx, "ShearManualMx"),
                 My = Num(ShearManualMy, "ShearManualMy"),
                 Vy = Num(ShearManualVy, "ShearManualVy"),
                 Vx = Num(ShearManualVx, "ShearManualVx"),
                 T = Num(ShearManualT, "ShearManualT")
              }
            : null,
         // Диалог пока редактирует только b; остальные старые переопределения нельзя
         // потерять при открытии и повторном сохранении задачи.
         OverridesVy = NullableNum(ShearOverrideVyB, "ShearOverrideVyB") is double vyB
            ? (_shearLegacySteps?.OverridesVy ?? new ShearInclinedOverrides()) with { B = vyB }
            : _shearLegacySteps?.OverridesVy,
         OverridesVx = NullableNum(ShearOverrideVxB, "ShearOverrideVxB") is double vxB
            ? (_shearLegacySteps?.OverridesVx ?? new ShearInclinedOverrides()) with { B = vxB }
            : _shearLegacySteps?.OverridesVx,
         // Задача, сохранённая до переноса этих параметров в настройки расчёта, сохраняет
         // свои значения при пересохранении: правка соседнего поля не должна менять результат.
         StationStep = _shearLegacySteps?.StationStep,
         ProjectionStep = _shearLegacySteps?.ProjectionStep,
         MomentZoneLength = _shearLegacySteps?.MomentZoneLength,
         AnchorageFactor = _shearLegacySteps?.AnchorageFactor
      };
   }

   /// <summary>Объединяет ParamsJson трещин с полями η (если включены).</summary>
   string MergeCrackParamsWithEta(CrackWidthTaskParams cwp)
   {
      string crackJson = cwp.ToJson();
      if (!EtaEnabled)
         return crackJson;

      var lfp = new LimitForceParams();
      ApplyEtaParams(lfp, System.Globalization.CultureInfo.InvariantCulture);
      using var crackDoc = System.Text.Json.JsonDocument.Parse(crackJson);
      using var etaDoc = System.Text.Json.JsonDocument.Parse(lfp.ToJson());
      var dict = new Dictionary<string, System.Text.Json.JsonElement>();
      foreach (var prop in crackDoc.RootElement.EnumerateObject())
         dict[prop.Name] = prop.Value.Clone();
      foreach (var prop in etaDoc.RootElement.EnumerateObject())
      {
         // Не затирать N/Mx/My трещин нулями из LimitForceParams.ToJson().
         if (prop.Name is "N" or "Mx" or "My" or "solver")
            continue;
         dict[prop.Name] = prop.Value.Clone();
      }
      return System.Text.Json.JsonSerializer.Serialize(dict);
   }
}
