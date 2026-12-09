using System.Globalization;
using CScore;
using OpenCS.Services.Limit;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>
/// Параметры постановки «Предельное равновесие плит (МПР)» в окне: шаг (сам/вручную), модель моментов, вид расчёта,
/// плиты, галочка схем пластин (схема излома рисуется в редакторе пластины).
/// </summary>
public sealed class LimitPlateParamsVM : ViewModelBase
{
    bool _autoH = true;
    string _hText = "0,25";
    PlateLimitMomentModel _moments = PlateLimitMomentModel.Formulas;
    CalcType _calcType = CalcType.C;
    string _platesText = "";
    bool _useUserYieldLines = true;
    string? _error;

    public bool AutoH { get => _autoH; set { if (_autoH == value) return; _autoH = value; OnPropertyChanged(); } }
    public string HText { get => _hText; set { if (_hText == value) return; _hText = value; OnPropertyChanged(); } }
    public PlateLimitMomentModel Moments { get => _moments; set { if (_moments == value) return; _moments = value; OnPropertyChanged(); } }
    public CalcType CalcType { get => _calcType; set { if (_calcType == value) return; _calcType = value; OnPropertyChanged(); } }
    /// <summary>Теги плит через запятую; пусто — все плиты схемы.</summary>
    public string PlatesText { get => _platesText; set { if (_platesText == value) return; _platesText = value; OnPropertyChanged(); } }

    /// <summary>Считать схемы линий излома пластин вместе с автопоиском.</summary>
    public bool UseUserYieldLines
    {
        get => _useUserYieldLines;
        set { if (_useUserYieldLines == value) return; _useUserYieldLines = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<PlateLimitMomentModel> MomentModels { get; } = [PlateLimitMomentModel.Formulas, PlateLimitMomentModel.Ndm];
    public IReadOnlyList<CalcType> CalcTypes { get; } = [CalcType.C, CalcType.CL, CalcType.N, CalcType.NL];

    /// <summary>Ошибка ввода; null — нет.</summary>
    public string? Error { get => _error; private set { if (_error == value) return; _error = value; OnPropertyChanged(); } }

    public void Load(FemPlateLimitParams p)
    {
        AutoH = p.H is null;
        HText = (p.H ?? 0.25).ToString(CultureInfo.CurrentCulture);
        Moments = p.Moments;
        CalcType = p.CalcType;
        PlatesText = string.Join(", ", p.Plates);
        UseUserYieldLines = p.UseUserYieldLines;
    }

    /// <summary>Параметры по полям; null — ошибка (в <see cref="Error"/>).</summary>
    public FemPlateLimitParams? TryBuild()
    {
        Error = null;
        double? h = null;
        if (!AutoH)
        {
            if (!double.TryParse(HText.Replace('.', ',').Trim(), NumberStyles.Float, CultureInfo.GetCultureInfo("ru-RU"), out double v) || !(v >= 0.01 && v <= 5))
            {
                Error = Loc.S("FemLimitHInvalid");
                return null;
            }
            h = v;
        }
        return new FemPlateLimitParams
        {
            H = h, Moments = Moments, CalcType = CalcType, UseUserYieldLines = UseUserYieldLines,
            Plates = PlatesText.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };
    }
}
