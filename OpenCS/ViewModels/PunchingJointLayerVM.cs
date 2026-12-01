using System.Globalization;
using System.Windows.Media;
using CScore.PlateRebar;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Что показывает слой узлов продавливания 3D-вида схемы.</summary>
public enum PunchingJointDisplayMode { Hidden, Contours, Utilization, Qsw }

/// <summary>
/// Слой узлов продавливания проекта в 3D-виде схемы: режим, подписи значений, цвета линий по шкалам мозаик,
/// легенда и подсказки. Глифы читаются лениво и перечитываются <see cref="Reload"/>.
/// </summary>
public sealed class PunchingJointLayerVM : ViewModelBase
{
    /// <summary>Цвет линий режима «Контуры».</summary>
    public static Color ContourColor => Color.FromRgb(0x1F, 0x3A, 0x93);
    /// <summary>Опора, капитель и не определяющие варианты в цветных режимах.</summary>
    public static Color NeutralColor => Color.FromRgb(0x70, 0x70, 0x78);
    /// <summary>Узел без результатов.</summary>
    public static Color NoDataColor => Color.FromRgb(0xA0, 0xA0, 0xA0);
    /// <summary>Полоса «0» (Кисп 0, «не требуется»): белая полоса мозаик на белом фоне не видна.</summary>
    public static Color ZeroBandColor => Color.FromRgb(0x1A, 0x98, 0x50);

    // Выбор пользователя в этом сеансе: новый 3D-вид (повторное открытие схемы) начинает с него, а не с умолчания.
    static PunchingJointDisplayMode? s_mode;
    static PunchingJointDisplayMode s_lastShown = PunchingJointDisplayMode.Contours;
    internal static bool SessionShowValues = true;

    /// <summary>Забыть выбор сеанса (тесты).</summary>
    internal static void ResetSession()
    {
        s_mode = null;
        s_lastShown = PunchingJointDisplayMode.Contours;
        SessionShowValues = true;
    }

    readonly Func<PunchingJointGlyphSet> _load;
    PunchingJointGlyphSet? _glyphs;
    PunchingJointDisplayMode? _mode = s_mode;
    PunchingJointDisplayMode _lastShown = s_lastShown;
    bool _showValues = SessionShowValues;
    PlateRebarMosaicScale? _scale;
    Color[] _bandColors = [];

    public PunchingJointLayerVM(Func<PunchingJointGlyphSet> load) => _load = load;

    /// <summary>Глифы узлов проекта (читаются при первом обращении).</summary>
    public PunchingJointGlyphSet Glyphs => _glyphs ??= _load();

    /// <summary>В проекте есть узлы — подменю видно.</summary>
    public bool HasJoints => Glyphs.Total > 0;

    /// <summary>Режим; по умолчанию «Контуры», если есть показываемые узлы.</summary>
    public PunchingJointDisplayMode Mode
    {
        get => _mode ?? (Glyphs.Glyphs.Count > 0 ? PunchingJointDisplayMode.Contours : PunchingJointDisplayMode.Hidden);
        set
        {
            if (_mode == value) return;
            _mode = s_mode = value;
            if (value != PunchingJointDisplayMode.Hidden) _lastShown = s_lastShown = value;
            _scale = null;
            RaiseAll();
        }
    }

    // Пункты-переключатели меню: повторный щелчок по отмеченному снимает IsChecked — уведомлением возвращаем галочку.
    public bool ModeHidden { get => Mode == PunchingJointDisplayMode.Hidden; set { if (value) Mode = PunchingJointDisplayMode.Hidden; else OnPropertyChanged(); } }
    public bool ModeContours { get => Mode == PunchingJointDisplayMode.Contours; set { if (value) Mode = PunchingJointDisplayMode.Contours; else OnPropertyChanged(); } }
    public bool ModeUtilization { get => Mode == PunchingJointDisplayMode.Utilization; set { if (value) Mode = PunchingJointDisplayMode.Utilization; else OnPropertyChanged(); } }
    public bool ModeQsw { get => Mode == PunchingJointDisplayMode.Qsw; set { if (value) Mode = PunchingJointDisplayMode.Qsw; else OnPropertyChanged(); } }

    /// <summary>Числа у цветных режимов.</summary>
    public bool ShowValues
    {
        get => _showValues;
        set { if (_showValues == value) return; _showValues = SessionShowValues = value; OnPropertyChanged(); }
    }

    /// <summary>«Показать все» — последний показанный режим (по умолчанию «Контуры»), «Скрыть все» — «Не показывать».</summary>
    public void SetShown(bool show)
    {
        if (!show) { if (Mode != PunchingJointDisplayMode.Hidden) _lastShown = s_lastShown = Mode; Mode = PunchingJointDisplayMode.Hidden; }
        else Mode = _lastShown; // без узлов рисовать нечего, подменю скрыто
    }

    /// <summary>Вид без глифов (страницы КонЭ и узла): слой выключен до загрузки, без уведомлений; выбор сеанса не меняется.</summary>
    public void Disable() => _mode = PunchingJointDisplayMode.Hidden;

    /// <summary>Перечитать узлы, сетки и результаты.</summary>
    public void Reload()
    {
        _glyphs = null;
        _scale = null;
        RaiseAll();
    }

    void RaiseAll()
    {
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(ModeHidden)); OnPropertyChanged(nameof(ModeContours));
        OnPropertyChanged(nameof(ModeUtilization)); OnPropertyChanged(nameof(ModeQsw));
        OnPropertyChanged(nameof(Glyphs)); OnPropertyChanged(nameof(HasJoints)); OnPropertyChanged(nameof(MenuTip));
        OnPropertyChanged(nameof(Legend)); OnPropertyChanged(nameof(LegendTitle)); OnPropertyChanged(nameof(HasLegend));
    }

    /// <summary>Подсказка подменю: сколько узлов не показано и почему; пусто — показаны все.</summary>
    public string MenuTip
    {
        get
        {
            var s = Glyphs;
            var parts = new List<string>();
            if (s.SkippedNoPosition > 0) parts.Add(string.Format(Loc.S("Fem3DPunchingSkippedNoPosition"), s.SkippedNoPosition));
            if (s.SkippedLost > 0) parts.Add(string.Format(Loc.S("Fem3DPunchingSkippedLost"), s.SkippedLost));
            if (s.SkippedGeometry > 0) parts.Add(string.Format(Loc.S("Fem3DPunchingSkippedGeometry"), s.SkippedGeometry));
            return parts.Count == 0 ? "" : Loc.S("Fem3DPunchingSkippedPrefix") + " " + string.Join("; ", parts);
        }
    }

    bool Colored => Mode is PunchingJointDisplayMode.Utilization or PunchingJointDisplayMode.Qsw;

    /// <summary>Значение режима: Кисп или требуемая Asw/sw, см²/м.</summary>
    double? Value(PunchingJointGlyph g) => Mode == PunchingJointDisplayMode.Qsw ? g.Results.AswReq : g.Results.Utilization;
    string? Governing(PunchingJointGlyph g) => Mode == PunchingJointDisplayMode.Qsw ? g.Results.QswGoverning : g.Results.UtilizationGoverning;

    /// <summary>Шкала режима: Кисп — пороги мозаик Кисп; Asw/sw — автошкала по конечным значениям узлов.</summary>
    PlateRebarMosaicScale Scale()
    {
        if (_scale is not null) return _scale;
        if (Mode == PunchingJointDisplayMode.Qsw)
        {
            _scale = PlateRebarMosaicScale.Auto(Glyphs.Glyphs.Select(Value).OfType<double>().Where(v => double.IsFinite(v) && v > 0), false);
            _bandColors = PlateRebarMosaicVM.BandColors(_scale, PlateRebarMosaicVM.Palette.Rebar);
        }
        else
        {
            _scale = PlateRebarMosaicScale.Manual(PlateRebarMosaicVM.UtilizationThresholds, false);
            _bandColors = PlateRebarMosaicVM.BandColors(_scale, PlateRebarMosaicVM.Palette.Utilization);
        }
        _bandColors[0] = ZeroBandColor;
        return _scale;
    }

    int Band(double v)
    {
        var scale = Scale();
        return double.IsPositiveInfinity(v) ? scale.Bands.Count - 1 : scale.BandOf(v);
    }

    /// <summary>Цвет значения узла в цветном режиме.</summary>
    Color ValueColor(PunchingJointGlyph g)
    {
        if (Value(g) is not double v) return NoDataColor;
        if (Mode == PunchingJointDisplayMode.Qsw && double.IsPositiveInfinity(v)) return PlateRebarMosaicVM.FailureColor;
        int band = Band(v); // сначала шкала: она же заполняет _bandColors
        return _bandColors[band];
    }

    /// <summary>Линия красится значением узла: расчётный контур определяющего варианта (не найден — все контуры).</summary>
    public bool IsEmphasized(PunchingJointGlyph g, PunchingGlyphLine line)
    {
        if (!Colored || line.Kind != PunchingGlyphLineKind.Contour) return false;
        var gov = Governing(g);
        return gov is null || g.Lines.All(l => l.VariantId != gov) || line.VariantId == gov;
    }

    /// <summary>Цвет линии в текущем режиме.</summary>
    public Color LineColor(PunchingJointGlyph g, PunchingGlyphLine line)
        => !Colored ? ContourColor : IsEmphasized(g, line) ? ValueColor(g) : NeutralColor;

    static string F(double v) => v.ToString("0.##", CultureInfo.CurrentCulture);

    string ValueText(PunchingJointGlyph g) => Value(g) switch
    {
        null => Loc.S("Fem3DPunchingNoData"),
        double v when double.IsPositiveInfinity(v) => "∞",
        0d when Mode == PunchingJointDisplayMode.Qsw => Loc.S("Fem3DPunchingQswNotRequired"),
        double v when Mode == PunchingJointDisplayMode.Qsw => string.Format(Loc.S("Fem3DPunchingQswLabel"), F(v)),
        double v => F(v),
    };

    /// <summary>Подпись у опоры: значение (в цветных режимах при включённых подписях) и имя узла.</summary>
    public string Label(PunchingJointGlyph g) => Colored && ShowValues ? ValueText(g) + "\n" + g.Title : g.Title;

    /// <summary>Подсказка при наведении: имя, Кисп, Asw/sw,req с qsw, число задач с результатами.</summary>
    public string Tip(PunchingJointGlyph g)
    {
        static string U(double? v) => v is not double d ? Loc.S("Fem3DPunchingNoData") : double.IsPositiveInfinity(d) ? "∞" : F(d);
        return string.Join("\n",
            g.Title,
            string.Format(Loc.S("Fem3DPunchingTipUtilization"), U(g.Results.Utilization)),
            string.Format(Loc.S("Fem3DPunchingTipQsw"), g.Results.AswReq switch
            {
                0d => Loc.S("Fem3DPunchingQswNotRequired"),
                double a when double.IsFinite(a) => string.Format(Loc.S("Fem3DPunchingAswValue"), F(a)),
                var a => U(a),
            })
                + (g.Results.QswReq is double q && q > 0 && double.IsFinite(q) ? string.Format(Loc.S("Fem3DPunchingTipQswKn"), F(q)) : ""),
            string.Format(Loc.S("Fem3DPunchingTipTasks"), g.Results.TaskCount));
    }

    /// <summary>Заголовок легенды цветного режима.</summary>
    public string LegendTitle => Mode == PunchingJointDisplayMode.Qsw ? Loc.S("Fem3DPunchingLegendQsw") : Loc.S("Fem3DPunchingLegendUtilization");

    /// <summary>Легенда видна в цветных режимах при показанных узлах.</summary>
    public bool HasLegend => Colored && Glyphs.Glyphs.Count > 0;

    /// <summary>Полосы шкалы с числом узлов; особые строки («не обеспечить», «нет данных») — только непустые.</summary>
    public IReadOnlyList<PlateRebarMosaicLegendItem> Legend
    {
        get
        {
            if (!HasLegend) return [];
            var scale = Scale();
            var counts = new int[scale.Bands.Count];
            int inf = 0, none = 0;
            var finite = new List<double>();
            foreach (var g in Glyphs.Glyphs)
            {
                if (Value(g) is not double v) none++;
                else if (Mode == PunchingJointDisplayMode.Qsw && double.IsPositiveInfinity(v)) inf++;
                else
                {
                    counts[Band(v)]++;
                    if (double.IsFinite(v)) finite.Add(v);
                }
            }
            double min = finite.DefaultIfEmpty(0).Min(), max = finite.DefaultIfEmpty(0).Max();
            var items = new List<PlateRebarMosaicLegendItem>();
            for (int i = 0; i < scale.Bands.Count; i++)
            {
                var band = scale.Bands[i];
                string label = band.IsZero && Mode == PunchingJointDisplayMode.Qsw ? Loc.S("Fem3DPunchingQswNotRequired")
                    // Верхняя открытая полоса выше всех значений: «> 2», а не «2 … 2».
                    : double.IsPositiveInfinity(band.Upper) && max <= band.Lower ? "> " + F(band.Lower)
                    : PlateRebarMosaicVM.BandLabel(band, min, max);
                items.Add(new(PlateRebarMosaicVM.Freeze(_bandColors[i]), label, counts[i]));
            }
            if (inf > 0) items.Add(new(PlateRebarMosaicVM.Freeze(PlateRebarMosaicVM.FailureColor), Loc.S("Fem3DPunchingQswNotEnsured"), inf));
            if (none > 0) items.Add(new(PlateRebarMosaicVM.Freeze(NoDataColor), Loc.S("Fem3DPunchingNoData"), none));
            return items;
        }
    }
}
