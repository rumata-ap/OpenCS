using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CScore;
using OpenCS.Services.Limit;
using OpenCS.Utilites;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.ViewModels;

/// <summary>Линия излома пользователя в окне постановки: вершины текстом «x y» по строке.</summary>
public sealed class LimitYieldLineItem : ViewModelBase
{
    string _text = "";
    int _number;

    /// <summary>Вершины: строка — «x y» (м, общие оси): через пробел с точкой, или «;» / табуляция с запятой (как таблица
    /// контура мастера, <see cref="PlateContourVM.ParseRows"/>).</summary>
    public string Text
    {
        get => _text;
        set { if (_text == value) return; _text = value; OnPropertyChanged(); OnPropertyChanged(nameof(Caption)); }
    }

    public int Number
    {
        get => _number;
        set { if (_number == value) return; _number = value; OnPropertyChanged(); OnPropertyChanged(nameof(Caption)); }
    }

    /// <summary>Вершины или null — текст не разобран.</summary>
    public List<double[]>? Points => PlateContourVM.ParseRows(Text, 2)?.Select(r => new[] { r[0], r[1] }).ToList();

    /// <summary>«Линия 2 — 3 верш.»</summary>
    public string Caption => string.Format(Loc.S("LimitYieldLineCaption"), Number, Points?.Count ?? 0);
}

/// <summary>
/// Параметры постановки «Предельное равновесие плит (МПР)» в окне: шаг (сам/вручную), модель моментов, вид расчёта,
/// плиты, линии излома пользователя (список + вершины выбранной; «Взять из результата» — найденная схема для правки).
/// </summary>
public sealed class LimitPlateParamsVM : ViewModelBase
{
    bool _autoH = true;
    string _hText = "0,25";
    PlateLimitMomentModel _moments = PlateLimitMomentModel.Formulas;
    CalcType _calcType = CalcType.C;
    string _platesText = "";
    LimitYieldLineItem? _selected;
    string? _error;

    public LimitPlateParamsVM()
    {
        AddLineCommand = new RelayCommand(_ => AddLine());
        RemoveLineCommand = new RelayCommand(_ => RemoveLine(), _ => Selected != null);
        TakeFromResultCommand = new RelayCommand(_ => TakeFromResult(), _ => Result != null);
    }

    public bool AutoH { get => _autoH; set { if (_autoH == value) return; _autoH = value; OnPropertyChanged(); } }
    public string HText { get => _hText; set { if (_hText == value) return; _hText = value; OnPropertyChanged(); } }
    public PlateLimitMomentModel Moments { get => _moments; set { if (_moments == value) return; _moments = value; OnPropertyChanged(); } }
    public CalcType CalcType { get => _calcType; set { if (_calcType == value) return; _calcType = value; OnPropertyChanged(); } }
    /// <summary>Теги плит через запятую; пусто — все плиты схемы.</summary>
    public string PlatesText { get => _platesText; set { if (_platesText == value) return; _platesText = value; OnPropertyChanged(); } }

    public IReadOnlyList<PlateLimitMomentModel> MomentModels { get; } = [PlateLimitMomentModel.Formulas, PlateLimitMomentModel.Ndm];
    public IReadOnlyList<CalcType> CalcTypes { get; } = [CalcType.C, CalcType.CL, CalcType.N, CalcType.NL];

    public ObservableCollection<LimitYieldLineItem> Lines { get; } = [];

    public LimitYieldLineItem? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelected));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Линия выбрана — поле вершин доступно (без выбора набранное пропало бы).</summary>
    public bool HasSelected => _selected != null;

    /// <summary>Ошибка ввода под таблицей; null — нет.</summary>
    public string? Error { get => _error; private set { if (_error == value) return; _error = value; OnPropertyChanged(); } }

    /// <summary>Сохранённая сводка постановки — источник «Взять из результата»; null — результата нет.</summary>
    public FemPlateLimitSummary? Result { get; set; }

    public ICommand AddLineCommand { get; }
    public ICommand RemoveLineCommand { get; }
    public ICommand TakeFromResultCommand { get; }

    public void Load(FemPlateLimitParams p)
    {
        AutoH = p.H is null;
        HText = (p.H ?? 0.25).ToString(CultureInfo.CurrentCulture);
        Moments = p.Moments;
        CalcType = p.CalcType;
        PlatesText = string.Join(", ", p.Plates);
        Lines.Clear();
        foreach (var l in p.YieldLines) Lines.Add(new LimitYieldLineItem { Text = Rows(l) });
        Renumber();
        Selected = Lines.FirstOrDefault();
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
        var lines = new List<List<double[]>>();
        foreach (var l in Lines)
        {
            if (string.IsNullOrWhiteSpace(l.Text)) continue;
            if (l.Points is not { Count: >= 2 } pts)
            {
                Selected = l;
                Error = string.Format(Loc.S("LimitYieldLineError"), l.Number) + " " + Loc.S("FemLimitYieldLineInvalid");
                return null;
            }
            lines.Add(pts);
        }
        return new FemPlateLimitParams
        {
            H = h, Moments = Moments, CalcType = CalcType, YieldLines = lines,
            Plates = PlatesText.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };
    }

    void AddLine()
    {
        var l = new LimitYieldLineItem();
        Lines.Add(l);
        Renumber();
        Selected = l;
    }

    void RemoveLine()
    {
        if (Selected is not { } s) return;
        int i = Lines.IndexOf(s);
        Lines.Remove(s);
        Renumber();
        Error = null; // ошибка могла относиться к удалённой линии; остальные проверит OK
        Selected = Lines.Count == 0 ? null : Lines[Math.Min(i, Lines.Count - 1)];
    }

    /// <summary>Линии найденной схемы (все плиты; линии с долей работы ≥ 0,1 %) — в список вместо прежних.</summary>
    public void TakeFromResult()
    {
        if (Result == null) return;
        Lines.Clear();
        foreach (var l in Result.Plates.Where(p => p.Ok).SelectMany(p => p.Lines).Where(l => l.WorkShare >= 0.001 && l.Points.Count >= 2))
            Lines.Add(new LimitYieldLineItem { Text = Rows(l.Points.Select(q => new[] { q[0], q[1] }).ToList()) });
        Renumber();
        Selected = Lines.FirstOrDefault();
    }

    void Renumber()
    {
        for (int i = 0; i < Lines.Count; i++) Lines[i].Number = i + 1;
    }

    static string Rows(IEnumerable<double[]> pts) =>
        string.Join(Environment.NewLine, pts.Select(q => $"{q[0].ToString("0.###", CultureInfo.InvariantCulture)} {q[1].ToString("0.###", CultureInfo.InvariantCulture)}"));
}
