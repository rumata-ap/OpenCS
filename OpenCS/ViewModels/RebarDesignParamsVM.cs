using System.Globalization;
using CScore.Design;
using CScore.Fem;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>
/// Параметры задачи подбора продольной арматуры (<c>rebar_design</c> и <c>rebar_design_batch</c>) в диалоге задачи:
/// сортамент и конструктивные ограничения, режим симметрии, проценты армирования, учёт η (п. 8.1.15 СП 63.13330)
/// и ручные усилия. Обмен с <c>CalcTask.ParamsJson</c> — через <see cref="Load"/> и <see cref="ToParams"/>.
/// </summary>
public sealed class RebarDesignParamsVM : ViewModelBase
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Загруженные параметры η: панель правит не все поля (ψ, порог), остальные сохраняются как были.</summary>
    FemEtaParams _etaTemplate = new();

    string _diametersText = "";
    double _minSpacingMm = 25;
    int _minCount;
    int _maxCount = 6;
    string _symmetry = "auto";
    bool _useSp63MinPercent = true;
    double? _minPercentOverride;
    double _maxPercent = 5.0;
    bool _etaEnabled;
    double? _etaL;
    double _etaMuX = 1.0;
    double _etaMuY = 1.0;
    bool _etaIterative;
    bool _allowManualForces = true;
    bool _useManualForces;
    double _n, _mx, _my;

    /// <summary>Новая форма заполняется умолчаниями параметров задачи.</summary>
    public RebarDesignParamsVM() => Load(new RebarDesignParams());

    /// <summary>Допустимые диаметры стержней строкой через запятую или пробел, мм.</summary>
    public string DiametersText { get => _diametersText; set { _diametersText = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }

    /// <summary>Минимальное расстояние в свету между стержнями, мм.</summary>
    public double MinSpacingMm { get => _minSpacingMm; set { _minSpacingMm = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }

    /// <summary>Минимальное число стержней в зоне.</summary>
    public int MinCount { get => _minCount; set { _minCount = value; OnPropertyChanged(); } }

    /// <summary>Максимальное число стержней в зоне.</summary>
    public int MaxCount { get => _maxCount; set { _maxCount = value; OnPropertyChanged(); } }

    /// <summary>Режим симметрии: "auto", "none", "mx", "my" или "both" (проверяется авторингом задачи).</summary>
    public string Symmetry { get => _symmetry; set { _symmetry = value; OnPropertyChanged(); } }

    /// <summary>Минимальный процент армирования принимается по СП 63.13330.</summary>
    public bool UseSp63MinPercent
    {
        get => _useSp63MinPercent;
        set
        {
            _useSp63MinPercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MinPercentOverrideEnabled));
        }
    }

    /// <summary>Переопределение минимального процента армирования можно задать только вне режима «по СП 63».</summary>
    public bool MinPercentOverrideEnabled => !UseSp63MinPercent;

    /// <summary>Переопределение минимального процента армирования, %; null — по СП 63.</summary>
    public double? MinPercentOverride { get => _minPercentOverride; set { _minPercentOverride = value; OnPropertyChanged(); } }

    /// <summary>Максимальный процент армирования, %.</summary>
    public double MaxPercent { get => _maxPercent; set { _maxPercent = value; OnPropertyChanged(); } }

    /// <summary>Учитывать влияние прогиба (η, п. 8.1.15 СП 63.13330).</summary>
    public bool EtaEnabled
    {
        get => _etaEnabled;
        set { _etaEnabled = value; OnPropertyChanged(); }
    }

    /// <summary>Длина элемента между раскреплениями, м; null — не задана.</summary>
    public double? EtaL { get => _etaL; set { _etaL = value; OnPropertyChanged(); } }

    /// <summary>Коэффициент расчётной длины в плоскости Mx.</summary>
    public double EtaMuX { get => _etaMuX; set { _etaMuX = value; OnPropertyChanged(); } }

    /// <summary>Коэффициент расчётной длины в плоскости My.</summary>
    public double EtaMuY { get => _etaMuY; set { _etaMuY = value; OnPropertyChanged(); } }

    /// <summary>Уточнённый (итерационный) расчёт η по жёсткости из НДС.</summary>
    public bool EtaIterative { get => _etaIterative; set { _etaIterative = value; OnPropertyChanged(); } }

    /// <summary>
    /// Ручные усилия применимы к виду задачи: пакетный подбор берёт усилия из набора целиком,
    /// поэтому блок ручных усилий у него скрыт.
    /// </summary>
    public bool AllowManualForces
    {
        get => _allowManualForces;
        set
        {
            _allowManualForces = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ManualForcesActive));
        }
    }

    /// <summary>Усилия заданы вручную, а не строкой набора.</summary>
    public bool UseManualForces
    {
        get => _useManualForces;
        set
        {
            _useManualForces = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ManualForcesActive));
        }
    }

    /// <summary>Ручные усилия участвуют в задаче: блок разрешён видом и включён пользователем.</summary>
    public bool ManualForcesActive => AllowManualForces && UseManualForces;

    /// <summary>Ручная продольная сила N, кН.</summary>
    public double N { get => _n; set { _n = value; OnPropertyChanged(); } }

    /// <summary>Ручной момент Mx, кН·м.</summary>
    public double Mx { get => _mx; set { _mx = value; OnPropertyChanged(); } }

    /// <summary>Ручной момент My, кН·м.</summary>
    public double My { get => _my; set { _my = value; OnPropertyChanged(); } }

    /// <summary>Заполняет форму сохранёнными параметрами задачи.</summary>
    public int MaxRows { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } } = 1;
    public double VerticalSpacingMm { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } } = 30;
    public double? SurfaceCoverMm { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }
    public double StirrupMm { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }
    public bool VerticalCasting { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }
    public bool SameDiameter { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }
    public bool NonIncreasing { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }
    public bool Exact { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } }
    public int Budget { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } } = 400;
    public int TopK { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } } = 5;
    public string Objective { get; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); } } = "area";

    /// <summary>Ось и минимальные расстояния для наибольшего диаметра.</summary>
    public string Preview
    {
        get
        {
            if (SurfaceCoverMm is not double cover) return "";
            int mm = ParseDiameters(DiametersText).DefaultIfEmpty().Max();
            double gap = Math.Max(Math.Max(MinSpacingMm, mm), VerticalCasting ? 50 : 25);
            return string.Format(Loc.S("RebarDesignPreview"),mm,cover+StirrupMm+mm*.5,gap,Math.Max(gap,30));
        }
    }

    public void Load(RebarDesignParams p)
    {
        MaxRows = p.MaxRows;
        VerticalSpacingMm = p.VerticalSpacingMm;
        SurfaceCoverMm = p.SurfaceCoverMm;
        StirrupMm = p.StirrupMm;
        VerticalCasting = p.VerticalCasting;
        SameDiameter = p.SameDiameter;
        NonIncreasing = p.NonIncreasing;
        Exact = p.Exact;
        Budget = p.Budget;
        TopK = p.TopK;
        Objective = p.Objective;
        _etaTemplate = p.Eta ?? new FemEtaParams();
        DiametersText = string.Join(", ", p.DiametersMm is { Length: > 0 } ? p.DiametersMm : new RebarDesignParams().DiametersMm);
        MinSpacingMm = p.MinSpacingMm;
        MinCount = p.MinCount;
        MaxCount = p.MaxCount;
        Symmetry = string.IsNullOrWhiteSpace(p.Symmetry) ? "auto" : p.Symmetry;
        UseSp63MinPercent = p.MinPercentOverride is null;
        MinPercentOverride = p.MinPercentOverride;
        MaxPercent = p.MaxPercent;
        EtaEnabled = p.Eta is { Enabled: true };
        EtaL = p.Eta?.LengthM;
        EtaMuX = p.Eta?.MuX ?? 1.0;
        EtaMuY = p.Eta?.MuY ?? 1.0;
        EtaIterative = p.Eta?.Iterative == true;
        UseManualForces = p.UseManualForces;
        N = p.N;
        Mx = p.Mx;
        My = p.My;
    }

    /// <summary>Собирает параметры задачи из полей формы.</summary>
    public RebarDesignParams ToParams() => new()
    {
        MaxRows = MaxRows,
        VerticalSpacingMm = VerticalSpacingMm,
        SurfaceCoverMm = SurfaceCoverMm,
        StirrupMm = StirrupMm,
        VerticalCasting = VerticalCasting,
        SameDiameter = SameDiameter,
        NonIncreasing = NonIncreasing,
        Exact = Exact,
        Budget = Budget,
        TopK = TopK,
        Objective = Objective,
        DiametersMm = ParseDiameters(DiametersText),
        MinSpacingMm = MinSpacingMm,
        MinCount = MinCount,
        MaxCount = MaxCount,
        Symmetry = Symmetry,
        MinPercentOverride = UseSp63MinPercent ? null : MinPercentOverride,
        MaxPercent = MaxPercent,
        Eta = EtaEnabled
            ? new FemEtaParams
            {
                Enabled = true,
                Iterative = EtaIterative,
                LengthM = EtaL,
                MuX = EtaMuX,
                MuY = EtaMuY,
                // ψ и предельную гибкость панель не правит — сохраняем загруженные значения.
                PsiMode = _etaTemplate.PsiMode,
                PsiX = _etaTemplate.PsiX,
                PsiY = _etaTemplate.PsiY,
                SlendernessThreshold = _etaTemplate.SlendernessThreshold,
            }
            : null,
        UseManualForces = ManualForcesActive,
        N = N,
        Mx = Mx,
        My = My,
    };

    /// <summary>
    /// Диаметры из строки: разделители — запятая, точка с запятой и пробелы; неразборчивые и
    /// неположительные значения отбрасываются. Пустая строка — умолчания параметров задачи.
    /// </summary>
    static int[] ParseDiameters(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new RebarDesignParams().DiametersMm;

        var diameters = new List<int>();
        foreach (var token in DiameterTokens(text))
            if (int.TryParse(token, NumberStyles.Integer, Inv, out int diameter)
                && diameter > 0 && !diameters.Contains(diameter))
                diameters.Add(diameter);
        return [.. diameters];
    }

    static string[] DiameterTokens(string text) => text.Replace(',', ' ').Replace(';', ' ')
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Первое ошибочное значение сортамента для предупреждения перед сохранением.</summary>
    public string? InvalidDiameter => DiameterTokens(DiametersText).FirstOrDefault(token =>
        !int.TryParse(token, NumberStyles.Integer, Inv, out int diameter) || diameter <= 0);
}
