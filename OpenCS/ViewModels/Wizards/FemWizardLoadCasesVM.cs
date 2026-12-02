using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CScore.Combinations;
using CScore.Fem.Wizards;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Строка нагрузки мастера (балка, рама…): подпись вида, режим пространственной схемы, предупреждение о
/// неучтённых в плоской схеме компонентах.</summary>
public abstract class FemWizardLoadRowVM : FemWizardFieldVM
{
    /// <summary>Подпись вида в таблице.</summary>
    public abstract string KindLabel { get; }

    /// <summary>Пространственный режим (у мастеров без него не используется).</summary>
    public virtual bool Spatial { get; set; }

    /// <summary>В плоской схеме нагрузка (или её часть) не попадёт в расчёт.</summary>
    public virtual bool IgnoredInPlane => false;
}

/// <summary>Строка нагрузки мастера балки: все поля <see cref="BeamLoadParams"/>; поля другого вида неактивны.</summary>
public sealed class BeamLoadRowVM : FemWizardLoadRowVM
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
    public override string KindLabel => Loc.S(IsDistributed ? "WizardAddDistributed" : "WizardAddPoint");

    /// <summary>Пространственный режим: поля по Y и моменты Mx, Mz доступны.</summary>
    public override bool Spatial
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
    public override bool IgnoredInPlane => !_spatial && (IsDistributed ? _direction == BeamLoadDirection.Y : _fy != 0 || _mx != 0 || _mz != 0);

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
public sealed class FemWizardLoadCaseRowVM : FemWizardFieldVM
{
    readonly Sp20GammaDefaults _gamma;
    string _tag = "";
    FemWizardLoadCaseKind _kind;
    double? _gammaF;
    bool _selfWeight, _hasLoadErrors;

    public FemWizardLoadCaseRowVM(Sp20GammaDefaults gamma) => _gamma = gamma;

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

    /// <summary>Нагрузки загружения (строки мастера своего вида).</summary>
    public ObservableCollection<FemWizardLoadRowVM> Loads { get; } = [];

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

    /// <summary>Шапка загружения в параметры мастера <typeparamref name="TCase"/> (нагрузки добавляет мастер).</summary>
    public TCase Header<TCase>() where TCase : FemWizardLoadCaseParams, new() =>
        new() { Tag = _tag, Kind = _kind, GammaF = _gammaF, SelfWeight = _selfWeight };

    /// <summary>Строка по шапке загружения и готовым строкам нагрузок.</summary>
    public static FemWizardLoadCaseRowVM Create(FemWizardLoadCaseParams p, Sp20GammaDefaults gamma, IEnumerable<FemWizardLoadRowVM> loads)
    {
        var row = new FemWizardLoadCaseRowVM(gamma) { _tag = p.Tag, _kind = p.Kind, _gammaF = p.GammaF, _selfWeight = p.SelfWeight };
        foreach (var l in loads) row.Loads.Add(l);
        return row;
    }
}

/// <summary>
/// Загружения мастера и таблица нагрузок выбранного: добавление и удаление загружений и нагрузок (вид новой нагрузки —
/// из <see cref="AddKinds"/>, строку создаёт мастер). Любая правка строк — событие <see cref="FemWizardFieldVM.Edited"/>
/// (хозяин перепроверяет параметры и перерисовывает эскиз).
/// </summary>
public sealed class FemWizardLoadCasesVM : FemWizardFieldVM
{
    readonly Sp20GammaDefaults _gamma;
    readonly Func<string, FemWizardLoadRowVM> _newRow;
    readonly Func<bool> _spatial;
    FemWizardLoadCaseRowVM? _selected;
    FemWizardLoadRowVM? _selectedLoad;

    /// <param name="gamma">γf по умолчанию проекта (подсказки).</param>
    /// <param name="addKinds">Виды новой нагрузки: ключ для <paramref name="newRow"/> и подпись кнопки.</param>
    /// <param name="newRow">Новая строка нагрузки вида со значениями по умолчанию.</param>
    /// <param name="spatial">Пространственный режим мастера (у мастеров без него — false).</param>
    public FemWizardLoadCasesVM(Sp20GammaDefaults gamma, IReadOnlyList<WizardOption<string>> addKinds,
        Func<string, FemWizardLoadRowVM> newRow, Func<bool>? spatial = null)
    {
        _gamma = gamma;
        _newRow = newRow;
        _spatial = spatial ?? (() => false);
        AddKinds = addKinds;
        Cases.CollectionChanged += OnCasesChanged;
        AddCaseCommand = new RelayCommand(_ => AddCase());
        RemoveCaseCommand = new RelayCommand(p => RemoveCase(p as FemWizardLoadCaseRowVM ?? _selected), p => (p ?? _selected) != null);
        AddLoadCommand = new RelayCommand(p => AddLoad(p as string), p => _selected != null && p is string);
        RemoveLoadCommand = new RelayCommand(p => RemoveLoad(p as FemWizardLoadRowVM ?? _selectedLoad), p => (p ?? _selectedLoad) != null);
    }

    public ObservableCollection<FemWizardLoadCaseRowVM> Cases { get; } = [];

    /// <summary>Подсказка над таблицей нагрузок (смысл пустых полей мастера).</summary>
    public string LoadsHint { get; init; } = "";

    /// <summary>Виды новой нагрузки (кнопки над таблицей).</summary>
    public IReadOnlyList<WizardOption<string>> AddKinds { get; }

    public RelayCommand AddCaseCommand { get; }
    public RelayCommand RemoveCaseCommand { get; }
    /// <summary>Добавить нагрузку вида-параметра (ключ из <see cref="AddKinds"/>) в выбранное загружение.</summary>
    public RelayCommand AddLoadCommand { get; }
    public RelayCommand RemoveLoadCommand { get; }

    /// <summary>Выбранное загружение (его нагрузки — в таблице и на эскизе).</summary>
    public FemWizardLoadCaseRowVM? SelectedCase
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

    public FemWizardLoadRowVM? SelectedLoad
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
        if (e.NewItems != null) foreach (FemWizardLoadCaseRowVM c in e.NewItems) Attach(c);
        if (e.OldItems != null) foreach (FemWizardLoadCaseRowVM c in e.OldItems) Detach(c);
        OnPropertyChanged(nameof(SelectedCaseIndex));
        RaiseEdited(nameof(Cases));
    }

    void Attach(FemWizardLoadCaseRowVM c)
    {
        c.Edited += OnRowEdited;
        c.Loads.CollectionChanged += OnLoadsChanged;
        foreach (var l in c.Loads) l.Edited += OnRowEdited;
    }

    void Detach(FemWizardLoadCaseRowVM c)
    {
        c.Edited -= OnRowEdited;
        c.Loads.CollectionChanged -= OnLoadsChanged;
        foreach (var l in c.Loads) l.Edited -= OnRowEdited;
    }

    void OnLoadsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null) foreach (FemWizardLoadRowVM l in e.NewItems) l.Edited += OnRowEdited;
        if (e.OldItems != null) foreach (FemWizardLoadRowVM l in e.OldItems) l.Edited -= OnRowEdited;
        RaiseEdited("Loads");
    }

    void OnRowEdited(string name)
    {
        if (name == nameof(FemWizardLoadCaseRowVM.Tag)) OnPropertyChanged(nameof(LoadsTitle));
        RaiseEdited(name);
    }

    /// <summary>Заголовок таблицы нагрузок: имя выбранного загружения.</summary>
    public string LoadsTitle => _selected == null ? "" : string.Format(Loc.S("WizardLoadsOfCase"), _selected.Tag);

    /// <summary>Заменяет загружения (строки — <see cref="Row"/>); выбирается первое с нагрузками (иначе первое).</summary>
    public void Load(IEnumerable<FemWizardLoadCaseRowVM> cases)
    {
        Cases.Clear();
        foreach (var c in cases) Cases.Add(c);
        SelectedCase = Cases.FirstOrDefault(c => c.Loads.Count > 0) ?? Cases.FirstOrDefault();
    }

    /// <summary>Строка загружения: шапка и строки нагрузок.</summary>
    public FemWizardLoadCaseRowVM Row(FemWizardLoadCaseParams header, IEnumerable<FemWizardLoadRowVM> loads) =>
        FemWizardLoadCaseRowVM.Create(header, _gamma, loads);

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
        var row = new FemWizardLoadCaseRowVM(_gamma) { Kind = FemWizardLoadCaseKind.ShortTerm, Tag = tag };
        Cases.Add(row);
        SelectedCase = row;
    }

    void RemoveCase(FemWizardLoadCaseRowVM? row)
    {
        if (row == null) return;
        int i = Cases.IndexOf(row);
        Cases.Remove(row);
        if (_selected == row) SelectedCase = Cases.Count == 0 ? null : Cases[Math.Min(i, Cases.Count - 1)];
    }

    void AddLoad(string? kind)
    {
        if (_selected == null || kind == null) return;
        var row = _newRow(kind);
        row.Spatial = _spatial();
        _selected.Loads.Add(row);
        SelectedLoad = row;
    }

    void RemoveLoad(FemWizardLoadRowVM? row)
    {
        if (row == null) return;
        foreach (var c in Cases)
            if (c.Loads.Remove(row)) break;
        if (_selectedLoad == row) SelectedLoad = null;
    }
}
