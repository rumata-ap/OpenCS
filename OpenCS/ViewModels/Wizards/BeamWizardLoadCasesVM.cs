using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CScore.Combinations;
using CScore.Fem.Wizards;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Строка нагрузки мастера балки: все поля <see cref="BeamLoadParams"/>; поля другого вида неактивны.</summary>
public sealed class BeamLoadRowVM : FemWizardFieldVM
{
    BeamLoadKind _kind;
    string _span = "all";
    BeamLoadDirection _direction;
    double _q1, _x, _fx, _fy, _fz, _mx, _my, _mz;
    double? _q2, _from, _to;
    bool _spatial;

    public BeamLoadRowVM(ObservableCollection<WizardOption<string>> spanOptions) => SpanOptions = spanOptions;

    /// <summary>Участки балки (общий список хозяина, меняется на месте).</summary>
    public ObservableCollection<WizardOption<string>> SpanOptions { get; }

    /// <summary>Направления распределённой нагрузки.</summary>
    public static IReadOnlyList<WizardOption<BeamLoadDirection>> Directions =>
        [new(BeamLoadDirection.Z, Loc.S("WizardDirZ")), new(BeamLoadDirection.Y, Loc.S("WizardDirY"))];

    public BeamLoadKind Kind
    {
        get => _kind;
        set
        {
            if (!Set(ref _kind, value)) return;
            OnPropertyChanged(nameof(IsDistributed));
            OnPropertyChanged(nameof(IsPoint));
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(IgnoredInPlane));
        }
    }

    public bool IsDistributed => _kind == BeamLoadKind.Distributed;
    public bool IsPoint => _kind == BeamLoadKind.Point;
    /// <summary>Подпись вида в таблице.</summary>
    public string KindLabel => Loc.S(IsDistributed ? "WizardAddDistributed" : "WizardAddPoint");

    /// <summary>Пространственный режим: поля по Y и моменты Mx, Mz доступны.</summary>
    public bool Spatial
    {
        get => _spatial;
        set
        {
            if (_spatial == value) return;
            _spatial = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IgnoredInPlane));
        }
    }

    /// <summary>
    /// В плоской схеме нагрузка (или её часть) не попадёт в расчёт: распределённая по Y, у сосредоточенной — Fy, Mx, Mz.
    /// Поля по Y скрыты, поэтому строка предупреждает об этом сама.
    /// </summary>
    public bool IgnoredInPlane => !_spatial && (IsDistributed ? _direction == BeamLoadDirection.Y : _fy != 0 || _mx != 0 || _mz != 0);

    /// <summary>Участок; null от списка при его замене игнорируется.</summary>
    public string? Span
    {
        get => _span;
        set
        {
            if (value != null) Set(ref _span, value);
        }
    }

    public BeamLoadDirection Direction { get => _direction; set { if (Set(ref _direction, value)) OnPropertyChanged(nameof(IgnoredInPlane)); } }
    public double Q1 { get => _q1; set => Set(ref _q1, value); }
    public double? Q2 { get => _q2; set => Set(ref _q2, value); }
    public double? From { get => _from; set => Set(ref _from, value); }
    public double? To { get => _to; set => Set(ref _to, value); }
    public double X { get => _x; set => Set(ref _x, value); }
    public double Fx { get => _fx; set => Set(ref _fx, value); }
    public double Fy { get => _fy; set { if (Set(ref _fy, value)) OnPropertyChanged(nameof(IgnoredInPlane)); } }
    public double Fz { get => _fz; set => Set(ref _fz, value); }
    public double Mx { get => _mx; set { if (Set(ref _mx, value)) OnPropertyChanged(nameof(IgnoredInPlane)); } }
    public double My { get => _my; set => Set(ref _my, value); }
    public double Mz { get => _mz; set { if (Set(ref _mz, value)) OnPropertyChanged(nameof(IgnoredInPlane)); } }

    public BeamLoadParams ToParams() => new()
    {
        Kind = _kind, Span = _span, Direction = _direction, Q1 = _q1, Q2 = _q2, From = _from, To = _to, X = _x,
        Fx = _fx, Fy = _fy, Fz = _fz, Mx = _mx, My = _my, Mz = _mz,
    };

    public static BeamLoadRowVM Create(BeamLoadParams p, ObservableCollection<WizardOption<string>> spans, bool spatial) => new(spans)
    {
        _kind = p.Kind, _span = p.Span, _direction = p.Direction, _q1 = p.Q1, _q2 = p.Q2, _from = p.From, _to = p.To, _x = p.X,
        _fx = p.Fx, _fy = p.Fy, _fz = p.Fz, _mx = p.Mx, _my = p.My, _mz = p.Mz, _spatial = spatial,
    };
}

/// <summary>Строка загружения мастера: имя, вид, γf (пусто — по умолчанию проекта), собственный вес, нагрузки.</summary>
public sealed class BeamLoadCaseRowVM : FemWizardFieldVM
{
    readonly Sp20GammaDefaults _gamma;
    string _tag = "";
    FemWizardLoadCaseKind _kind;
    double? _gammaF;
    bool _selfWeight, _hasLoadErrors;

    public BeamLoadCaseRowVM(Sp20GammaDefaults gamma) => _gamma = gamma;

    /// <summary>Виды загружений.</summary>
    public static IReadOnlyList<WizardOption<FemWizardLoadCaseKind>> Kinds =>
        Enum.GetValues<FemWizardLoadCaseKind>().Select(k => new WizardOption<FemWizardLoadCaseKind>(k, Loc.S("WizardCaseKind" + k))).ToList();

    public string Tag { get => _tag; set => Set(ref _tag, value ?? ""); }

    public FemWizardLoadCaseKind Kind
    {
        get => _kind;
        set
        {
            if (Set(ref _kind, value)) OnPropertyChanged(nameof(GammaFHint));
        }
    }

    public double? GammaF { get => _gammaF; set => Set(ref _gammaF, value); }
    public bool SelfWeight { get => _selfWeight; set => Set(ref _selfWeight, value); }

    /// <summary>Подсказка γf по умолчанию проекта для вида.</summary>
    public string GammaFHint => string.Format(Loc.S("WizardGammaFHint"), DefaultGammaF.ToString("0.0#", CultureInfo.CurrentCulture));

    double DefaultGammaF => _kind switch
    {
        FemWizardLoadCaseKind.Permanent => _gamma.PermanentUnfav,
        FemWizardLoadCaseKind.LongTerm => _gamma.LongTermUnfav,
        _ => _gamma.ShortTermUnfav,
    };

    /// <summary>Нагрузки загружения.</summary>
    public ObservableCollection<BeamLoadRowVM> Loads { get; } = [];

    /// <summary>В нагрузках загружения есть ошибки (видно и у невыбранного загружения).</summary>
    public bool HasLoadErrors
    {
        get => _hasLoadErrors;
        set
        {
            if (_hasLoadErrors == value) return;
            _hasLoadErrors = value;
            OnPropertyChanged();
        }
    }

    public BeamLoadCaseParams ToParams() => new()
    {
        Tag = _tag, Kind = _kind, GammaF = _gammaF, SelfWeight = _selfWeight, Loads = Loads.Select(l => l.ToParams()).ToList(),
    };

    public static BeamLoadCaseRowVM Create(BeamLoadCaseParams p, Sp20GammaDefaults gamma, ObservableCollection<WizardOption<string>> spans,
        bool spatial)
    {
        var row = new BeamLoadCaseRowVM(gamma) { _tag = p.Tag, _kind = p.Kind, _gammaF = p.GammaF, _selfWeight = p.SelfWeight };
        foreach (var l in p.Loads) row.Loads.Add(BeamLoadRowVM.Create(l, spans, spatial));
        return row;
    }
}

/// <summary>
/// Загружения мастера балки и таблица нагрузок выбранного: добавление и удаление загружений и нагрузок. Любая правка
/// строк — событие <see cref="Edited"/> (хозяин перепроверяет параметры и перерисовывает эскиз).
/// </summary>
public sealed class BeamWizardLoadCasesVM : FemWizardFieldVM
{
    readonly Sp20GammaDefaults _gamma;
    readonly ObservableCollection<WizardOption<string>> _spans;
    readonly Func<bool> _spatial;
    BeamLoadCaseRowVM? _selected;
    BeamLoadRowVM? _selectedLoad;

    public BeamWizardLoadCasesVM(Sp20GammaDefaults gamma, ObservableCollection<WizardOption<string>> spans, Func<bool> spatial)
    {
        _gamma = gamma;
        _spans = spans;
        _spatial = spatial;
        Cases.CollectionChanged += OnCasesChanged;
        AddCaseCommand = new RelayCommand(_ => AddCase());
        RemoveCaseCommand = new RelayCommand(p => RemoveCase(p as BeamLoadCaseRowVM ?? _selected), p => (p ?? _selected) != null);
        AddDistributedCommand = new RelayCommand(_ => AddLoad(BeamLoadKind.Distributed), _ => _selected != null);
        AddPointCommand = new RelayCommand(_ => AddLoad(BeamLoadKind.Point), _ => _selected != null);
        RemoveLoadCommand = new RelayCommand(p => RemoveLoad(p as BeamLoadRowVM ?? _selectedLoad), p => (p ?? _selectedLoad) != null);
    }

    public ObservableCollection<BeamLoadCaseRowVM> Cases { get; } = [];

    public RelayCommand AddCaseCommand { get; }
    public RelayCommand RemoveCaseCommand { get; }
    public RelayCommand AddDistributedCommand { get; }
    public RelayCommand AddPointCommand { get; }
    public RelayCommand RemoveLoadCommand { get; }

    /// <summary>Выбранное загружение (его нагрузки — в таблице и на эскизе).</summary>
    public BeamLoadCaseRowVM? SelectedCase
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedCaseIndex));
            OnPropertyChanged(nameof(LoadsTitle));
            RaiseEdited(nameof(SelectedCase));
        }
    }

    /// <summary>Номер выбранного загружения; −1 — нет.</summary>
    public int SelectedCaseIndex => _selected == null ? -1 : Cases.IndexOf(_selected);

    public BeamLoadRowVM? SelectedLoad
    {
        get => _selectedLoad;
        set
        {
            _selectedLoad = value;
            OnPropertyChanged();
        }
    }

    void OnCasesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null) foreach (BeamLoadCaseRowVM c in e.NewItems) Attach(c);
        if (e.OldItems != null) foreach (BeamLoadCaseRowVM c in e.OldItems) Detach(c);
        OnPropertyChanged(nameof(SelectedCaseIndex));
        RaiseEdited(nameof(Cases));
    }

    void Attach(BeamLoadCaseRowVM c)
    {
        c.Edited += OnRowEdited;
        c.Loads.CollectionChanged += OnLoadsChanged;
        foreach (var l in c.Loads) l.Edited += OnRowEdited;
    }

    void Detach(BeamLoadCaseRowVM c)
    {
        c.Edited -= OnRowEdited;
        c.Loads.CollectionChanged -= OnLoadsChanged;
        foreach (var l in c.Loads) l.Edited -= OnRowEdited;
    }

    void OnLoadsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null) foreach (BeamLoadRowVM l in e.NewItems) l.Edited += OnRowEdited;
        if (e.OldItems != null) foreach (BeamLoadRowVM l in e.OldItems) l.Edited -= OnRowEdited;
        RaiseEdited("Loads");
    }

    void OnRowEdited(string name)
    {
        if (name == nameof(BeamLoadCaseRowVM.Tag)) OnPropertyChanged(nameof(LoadsTitle));
        RaiseEdited(name);
    }

    /// <summary>Заголовок таблицы нагрузок: имя выбранного загружения.</summary>
    public string LoadsTitle => _selected == null ? "" : string.Format(Loc.S("WizardLoadsOfCase"), _selected.Tag);

    /// <summary>Заменяет загружения; выбирается первое с нагрузками (иначе первое).</summary>
    public void Load(IEnumerable<BeamLoadCaseParams> cases)
    {
        Cases.Clear();
        bool spatial = _spatial();
        foreach (var c in cases) Cases.Add(BeamLoadCaseRowVM.Create(c, _gamma, _spans, spatial));
        SelectedCase = Cases.FirstOrDefault(c => c.Loads.Count > 0) ?? Cases.FirstOrDefault();
    }

    /// <summary>Режим пространственной схемы для строк нагрузок.</summary>
    public void SetSpatial(bool spatial)
    {
        foreach (var c in Cases)
            foreach (var l in c.Loads) l.Spatial = spatial;
        OnPropertyChanged(nameof(Spatial));
    }

    /// <summary>Пространственный режим (поля по Y и моменты Mx, Mz видны).</summary>
    public bool Spatial => _spatial();

    void AddCase()
    {
        int n = Cases.Count + 1;
        string tag;
        do tag = string.Format(Loc.S("WizardCaseNew"), n++);
        while (Cases.Any(c => string.Equals(c.Tag.Trim(), tag, StringComparison.CurrentCultureIgnoreCase)));
        var row = new BeamLoadCaseRowVM(_gamma) { Kind = FemWizardLoadCaseKind.ShortTerm, Tag = tag };
        Cases.Add(row);
        SelectedCase = row;
    }

    void RemoveCase(BeamLoadCaseRowVM? row)
    {
        if (row == null) return;
        int i = Cases.IndexOf(row);
        Cases.Remove(row);
        if (_selected == row) SelectedCase = Cases.Count == 0 ? null : Cases[Math.Min(i, Cases.Count - 1)];
    }

    void AddLoad(BeamLoadKind kind)
    {
        if (_selected == null) return;
        // сосредоточенная — в первый пролёт (участок «все» для неё недопустим)
        string span = kind == BeamLoadKind.Point ? _spans.Select(o => o.Value).FirstOrDefault(v => v != "all" && v != "left" && v != "right")
            ?? _spans.Select(o => o.Value).FirstOrDefault(v => v != "all") ?? "1" : "all";
        var row = new BeamLoadRowVM(_spans) { Spatial = _spatial() };
        row.Kind = kind;
        row.Span = span;
        if (kind == BeamLoadKind.Distributed) row.Q1 = 10; else row.Fz = 10;
        _selected.Loads.Add(row);
        SelectedLoad = row;
    }

    void RemoveLoad(BeamLoadRowVM? row)
    {
        if (row == null) return;
        foreach (var c in Cases)
            if (c.Loads.Remove(row)) break;
        if (_selectedLoad == row) SelectedLoad = null;
    }
}
