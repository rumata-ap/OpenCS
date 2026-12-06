using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CScore.Fem.Wizards;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Вершина контура плиты (x; y), м.</summary>
public sealed class PlateVertexRowVM : ViewModelBase
{
    double _x, _y;

    public PlateVertexRowVM() { }
    public PlateVertexRowVM(double x, double y) => (_x, _y) = (x, y);

    public double X { get => _x; set { if (_x == value) return; _x = value; OnPropertyChanged(); } }
    public double Y { get => _y; set { if (_y == value) return; _y = value; OnPropertyChanged(); } }

    public double[] ToArray() => [_x, _y];
}

/// <summary>Отверстие плиты: номер и вершины.</summary>
public sealed class PlateHoleVM : ViewModelBase
{
    int _number;

    public PlateHoleVM(IEnumerable<PlateVertexRowVM> vertices) => Vertices = new(vertices);

    public int Number { get => _number; set { if (_number == value) return; _number = value; OnPropertyChanged(); OnPropertyChanged(nameof(Title)); } }
    public string Title => string.Format(Loc.S("WizardPlateHoleN"), _number);
    public ObservableCollection<PlateVertexRowVM> Vertices { get; }
}

/// <summary>Контур, полученный извне (DXF или пул контуров), его источник и группы колонн, стен и балок из DXF (null —
/// слоя такой роли нет).</summary>
public sealed record PlateContourImport(PlateContourParams Contour, PlatePlanSourceParams? Source,
    IReadOnlyList<PlateColumnGroupParams>? Columns = null, IReadOnlyList<PlateWallGroupParams>? Walls = null,
    IReadOnlyList<PlateBeamGroupParams>? Beams = null, IReadOnlyList<PlateZoneParams>? Zones = null);

/// <summary>
/// Контур мастера плиты: режим «Пресет» (вершины строятся из размеров, пока <see cref="IsPresetLive"/>) или «Вершины»
/// (таблица внешнего контура и отверстий). Правка вершины внешнего контура переводит в «Вершины»; отверстия задаются
/// в обоих режимах и при перестроении пресета сохраняются. Вставка таблицы из буфера, сдвиг,
/// поворот, перенос левого нижнего угла габарита в начало, контур из DXF и из пула — через задаваемые окном функции.
/// </summary>
public sealed class PlateContourVM : ViewModelBase
{
    readonly Func<double> _meshStep;
    bool _presetLive = true, _muted;
    PlateContourPresetKind _presetKind = PlateContourPresetKind.Rect;
    double _a = 6, _b = 6, _c = 2, _d = 2, _shiftDx, _shiftDy, _rotateDeg = 90;
    int _n = 6;
    string? _presetError;
    PlateHoleVM? _selectedHole;

    public PlateContourVM(Func<double> meshStep)
    {
        _meshStep = meshStep;
        Hull.CollectionChanged += OnVerticesChanged;
        Holes.CollectionChanged += (_, _) => { Renumber(); Edited(hull: false); };
        AddHoleCommand = new RelayCommand(_ => AddHole());
        RemoveHoleCommand = new RelayCommand(_ => RemoveHole(), _ => SelectedHole != null);
        PasteHullCommand = new RelayCommand(_ => PasteHullText(System.Windows.Clipboard.GetText()));
        PasteHoleCommand = new RelayCommand(_ => PasteHoleText(System.Windows.Clipboard.GetText()), _ => SelectedHole != null);
        ShiftCommand = new RelayCommand(_ => Shift(_shiftDx, _shiftDy));
        RotateCommand = new RelayCommand(_ => Rotate(_rotateDeg));
        ToOriginCommand = new RelayCommand(_ => ToOrigin());
        FromDxfCommand = new RelayCommand(_ => Import(DxfPicker), _ => DxfPicker != null);
        FromPoolCommand = new RelayCommand(_ => Import(PoolPicker), _ => PoolPicker != null);
        Rebuild();
    }

    /// <summary>Контур поменялся (вершины, отверстия, пресет).</summary>
    public event Action? Changed;

    /// <summary>Из DXF пришли группы колонн (до <see cref="Changed"/>): заменяют группы прошлого импорта.</summary>
    public event Action<IReadOnlyList<PlateColumnGroupParams>>? ColumnsImported;

    /// <summary>Из DXF пришли группы стен (до <see cref="Changed"/>): заменяют группы прошлого импорта.</summary>
    public event Action<IReadOnlyList<PlateWallGroupParams>>? WallsImported;

    /// <summary>Из DXF пришли группы балок (до <see cref="Changed"/>): заменяют группы прошлого импорта.</summary>
    public event Action<IReadOnlyList<PlateBeamGroupParams>>? BeamsImported;

    /// <summary>Из DXF пришли зоны и линии нагрузок (до <see cref="Changed"/>): заменяют зоны прошлого импорта.</summary>
    public event Action<IReadOnlyList<PlateZoneParams>>? ZonesImported;

    public static IReadOnlyList<WizardOption<PlateContourPresetKind>> PresetKinds =>
    [
        new(PlateContourPresetKind.Rect, Loc.S("WizardPlatePresetRect")), new(PlateContourPresetKind.LShape, Loc.S("WizardPlatePresetL")),
        new(PlateContourPresetKind.UShape, Loc.S("WizardPlatePresetU")), new(PlateContourPresetKind.Circle, Loc.S("WizardPlatePresetCircle")),
        new(PlateContourPresetKind.Polygon, Loc.S("WizardPlatePresetPolygon")),
    ];

    /// <summary>Режим «Пресет»: вершины строятся из размеров пресета.</summary>
    public bool IsPresetLive
    {
        get => _presetLive;
        set
        {
            if (_presetLive == value) return;
            _presetLive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsVertexMode));
            if (value) Rebuild();
        }
    }
    public bool IsVertexMode { get => !_presetLive; set => IsPresetLive = !value; }

    public PlateContourPresetKind PresetKind
    {
        get => _presetKind;
        set
        {
            if (_presetKind == value) return;
            _presetKind = value;
            OnPropertyChanged();
            // круг: N = 0 — число сторон по шагу сетки; многоугольник — не меньше трёх сторон
            if (value == PlateContourPresetKind.Circle) _n = 0;
            else if (value == PlateContourPresetKind.Polygon && _n < 3) _n = 6;
            OnPropertyChanged(nameof(PresetN));
            foreach (var n in new[] { nameof(HasC), nameof(HasD), nameof(HasN), nameof(HasB), nameof(PresetALabel) }) OnPropertyChanged(n);
            Rebuild();
        }
    }
    public double PresetA { get => _a; set => SetPreset(ref _a, value); }
    public double PresetB { get => _b; set => SetPreset(ref _b, value); }
    public double PresetC { get => _c; set => SetPreset(ref _c, value); }
    public double PresetD { get => _d; set => SetPreset(ref _d, value); }
    public int PresetN { get => _n; set { if (_n == value) return; _n = value; OnPropertyChanged(); Rebuild(); } }

    public bool HasB => _presetKind is PlateContourPresetKind.Rect or PlateContourPresetKind.LShape or PlateContourPresetKind.UShape;
    public bool HasC => _presetKind is PlateContourPresetKind.LShape or PlateContourPresetKind.UShape;
    public bool HasD => HasC;
    public bool HasN => _presetKind is PlateContourPresetKind.Circle or PlateContourPresetKind.Polygon;
    public string PresetALabel => Loc.S(_presetKind is PlateContourPresetKind.Circle or PlateContourPresetKind.Polygon
        ? "WizardPlatePresetDiameter" : "WizardPlateA");

    /// <summary>Пресет не строится (вырез больше габарита и т. п.): вершины прежние.</summary>
    public string? PresetError { get => _presetError; private set { if (_presetError == value) return; _presetError = value; OnPropertyChanged(); } }

    public ObservableCollection<PlateVertexRowVM> Hull { get; } = [];
    public ObservableCollection<PlateHoleVM> Holes { get; } = [];
    public PlateHoleVM? SelectedHole
    {
        get => _selectedHole;
        set { if (_selectedHole == value) return; _selectedHole = value; OnPropertyChanged(); }
    }

    public double ShiftDx { get => _shiftDx; set { _shiftDx = value; OnPropertyChanged(); } }
    public double ShiftDy { get => _shiftDy; set { _shiftDy = value; OnPropertyChanged(); } }
    public double RotateDeg { get => _rotateDeg; set { _rotateDeg = value; OnPropertyChanged(); } }

    /// <summary>Источник контура (DXF) для повтора; сбрасывается правкой.</summary>
    public PlatePlanSourceParams? Source { get; private set; }

    /// <summary>Окно выбора контура из DXF; null — недоступно (тесты, консоль).</summary>
    public Func<PlateContourImport?>? DxfPicker { get; set; }
    /// <summary>Окно выбора контура из пула проекта; null — недоступно.</summary>
    public Func<PlateContourImport?>? PoolPicker { get; set; }

    public ICommand AddHoleCommand { get; }
    public ICommand RemoveHoleCommand { get; }
    public ICommand PasteHullCommand { get; }
    public ICommand PasteHoleCommand { get; }
    public ICommand ShiftCommand { get; }
    public ICommand RotateCommand { get; }
    public ICommand ToOriginCommand { get; }
    public ICommand FromDxfCommand { get; }
    public ICommand FromPoolCommand { get; }

    public PlateContourParams ToParams() => new()
    {
        Hull = [.. Hull.Select(v => v.ToArray())],
        Holes = [.. Holes.Select(h => h.Vertices.Select(v => v.ToArray()).ToList())],
        Z = _z,
        Preset = _presetLive ? new() { Kind = _presetKind, A = _a, B = _b, C = _c, D = _d, N = HasN ? _n : 0 } : null,
    };

    double _z;

    /// <summary>Загрузка контура: есть пресет — режим «Пресет» с его размерами, иначе «Вершины».</summary>
    public void Load(PlateContourParams c, PlatePlanSourceParams? source = null)
    {
        Mute(() =>
        {
            _z = c.Z;
            _presetLive = c.Preset != null;
            if (c.Preset is { } p) (_presetKind, _a, _b, _c, _d, _n) = (p.Kind, p.A, p.B, p.C, p.D, p.N);
            SetVertices(c.Hull, c.Holes);
        });
        Source = source;
        foreach (var n in new[] { nameof(IsPresetLive), nameof(IsVertexMode), nameof(PresetKind), nameof(PresetA), nameof(PresetB),
                     nameof(PresetC), nameof(PresetD), nameof(PresetN), nameof(HasB), nameof(HasC), nameof(HasD), nameof(HasN),
                     nameof(PresetALabel) })
            OnPropertyChanged(n);
        PresetError = null;
    }

    /// <summary>Высота плиты, м (не редактируется в окне — переносится).</summary>
    public double Z => _z;

    /// <summary>
    /// Внешний контур из текста таблицы (Excel): строки — вершины, столбцы x и y через табуляцию, «;» или «,» (при
    /// десятичной точке); десятичная запятая — при разделителе табуляция или «;». Ошибка разбора — контур прежний.
    /// </summary>
    public bool PasteHullText(string text)
    {
        if (ParseTable(text) is not { Count: >= 3 } pts) return false;
        Mute(() => { Hull.Clear(); foreach (var (x, y) in pts) Hull.Add(Row(x, y)); });
        Edited();
        return true;
    }

    /// <summary>Вершины выбранного отверстия из текста таблицы — как <see cref="PasteHullText"/>.</summary>
    public bool PasteHoleText(string text)
    {
        if (SelectedHole is not { } h || ParseTable(text) is not { Count: >= 3 } pts) return false;
        Mute(() => { h.Vertices.Clear(); foreach (var (x, y) in pts) h.Vertices.Add(Row(x, y)); });
        Edited(hull: false);
        return true;
    }

    /// <summary>Разбор таблицы координат; null — не разобрана.</summary>
    public static List<(double X, double Y)>? ParseTable(string? text) =>
        ParseRows(text, 2)?.Select(r => (r[0], r[1])).ToList();

    /// <summary>
    /// Разбор таблицы чисел: строки — записи, столбцы — как у <see cref="PasteHullText"/>; в строке не меньше
    /// <paramref name="minColumns"/> чисел (лишние сохраняются). Null — не разобрана.
    /// </summary>
    public static List<double[]>? ParseRows(string? text, int minColumns)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var result = new List<double[]>();
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            // табуляция, «;», «,»; без них — пробелы
            string[] cells = line.Contains('\t') ? line.Split('\t') : line.Contains(';') ? line.Split(';')
                : line.Contains(',') ? line.Split(',') : line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool commaDecimal = line.Contains('\t') || line.Contains(';');
            var nums = new List<double>();
            foreach (var cell in cells.Select(c => c.Trim()).Where(c => c.Length > 0))
            {
                string s = commaDecimal ? cell.Replace(',', '.') : cell;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return null;
                nums.Add(v);
            }
            if (nums.Count < minColumns) return null;
            result.Add([.. nums]);
        }
        return result;
    }

    /// <summary>Сдвиг всех вершин на (dx; dy), м.</summary>
    public void Shift(double dx, double dy) => Transform((x, y) => (x + dx, y + dy));

    /// <summary>Поворот против часовой на <paramref name="deg"/>° вокруг центра габарита внешнего контура.</summary>
    public void Rotate(double deg)
    {
        if (Hull.Count == 0) return;
        double cx = (Hull.Min(v => v.X) + Hull.Max(v => v.X)) / 2, cy = (Hull.Min(v => v.Y) + Hull.Max(v => v.Y)) / 2;
        double a = deg * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
        Transform((x, y) => (Round(cx + (x - cx) * cos - (y - cy) * sin), Round(cy + (x - cx) * sin + (y - cy) * cos)));
    }

    /// <summary>Левый нижний угол габарита внешнего контура — в (0; 0).</summary>
    public void ToOrigin()
    {
        if (Hull.Count == 0) return;
        double x0 = Hull.Min(v => v.X), y0 = Hull.Min(v => v.Y);
        Transform((x, y) => (x - x0, y - y0));
    }

    /// <summary>Округление до 1e-9 м: поворот на 90° не оставляет хвостов 1e-16.</summary>
    static double Round(double v) => Math.Round(v, 9);

    void Transform(Func<double, double, (double, double)> f)
    {
        Mute(() =>
        {
            foreach (var v in Hull.Concat(Holes.SelectMany(h => h.Vertices))) (v.X, v.Y) = f(v.X, v.Y);
        });
        Edited();
    }

    /// <summary>
    /// Новое квадратное отверстие (1 м, у малой плиты — четверть меньшего габарита) в ближайшем к центру габарита
    /// свободном месте внутри плиты: у Г- и П-образной центр габарита может быть вне плиты (ручная проверка 03.12),
    /// а второе отверстие легло бы поверх первого. Места нет — в центре, ошибку покажет проверка контура.
    /// </summary>
    void AddHole()
    {
        var c = ToParams();
        double x0 = Hull.Count > 0 ? Hull.Min(v => v.X) : 0, x1 = Hull.Count > 0 ? Hull.Max(v => v.X) : 0;
        double y0 = Hull.Count > 0 ? Hull.Min(v => v.Y) : 0, y1 = Hull.Count > 0 ? Hull.Max(v => v.Y) : 0;
        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
        double side = Math.Min(1.0, Math.Min(x1 - x0, y1 - y0) / 4);
        if (side <= 0) side = 1.0;
        List<double[]> Square(double x, double y) =>
            [[x - side / 2, y - side / 2], [x + side / 2, y - side / 2], [x + side / 2, y + side / 2], [x - side / 2, y + side / 2]];
        bool Fits(List<double[]> q) =>
            q.All(v => PlateContourGeometry.Inside(c, v[0], v[1], 0))
            && !PlateContourGeometry.LoopsTouch(c.Hull, q)
            && c.Holes.All(h => !PlateContourGeometry.LoopsTouch(h, q) && !PlateContourGeometry.InsideLoop(q, h[0][0], h[0][1])
                                && !PlateContourGeometry.InsideLoop(h, q[0][0], q[0][1]));
        const int n = 20;
        var spot = Enumerable.Range(0, (n + 1) * (n + 1))
            .Select(k => (X: x0 + (x1 - x0) * (k % (n + 1)) / n, Y: y0 + (y1 - y0) * (k / (n + 1)) / n))
            .OrderBy(p => (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy))
            .Select(p => Square(p.X, p.Y))
            .FirstOrDefault(q => Hull.Count >= 3 && Fits(q)) ?? Square(cx, cy);
        var h = new PlateHoleVM([.. spot.Select(v => Row(Math.Round(v[0], 3), Math.Round(v[1], 3)))]);
        h.Vertices.CollectionChanged += OnVerticesChanged;
        Holes.Add(h);
        SelectedHole = h;
    }

    void RemoveHole()
    {
        if (SelectedHole is not { } h) return;
        int i = Holes.IndexOf(h);
        Holes.Remove(h);
        SelectedHole = Holes.Count == 0 ? null : Holes[Math.Min(i, Holes.Count - 1)];
    }

    void Import(Func<PlateContourImport?>? picker)
    {
        if (picker?.Invoke() is not { } r) return;
        Load(r.Contour, r.Source);
        if (r.Columns != null) ColumnsImported?.Invoke(r.Columns);
        if (r.Walls != null) WallsImported?.Invoke(r.Walls);
        if (r.Beams != null) BeamsImported?.Invoke(r.Beams);
        if (r.Zones != null) ZonesImported?.Invoke(r.Zones);
        Changed?.Invoke();
    }

    void SetPreset(ref double field, double value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        OnPropertyChanged(name);
        Rebuild();
    }

    /// <summary>Вершины из пресета (в режиме «Пресет»).</summary>
    void Rebuild()
    {
        if (!_presetLive) return;
        PlateContourParams c;
        try
        {
            c = PlateContourPresets.Build(new() { Kind = _presetKind, A = _a, B = _b, C = _c, D = _d, N = HasN ? _n : 0 }, _meshStep());
            if (c.Hull.Any(v => !double.IsFinite(v[0]) || !double.IsFinite(v[1]))) throw new ArgumentException();
        }
        catch (ArgumentException)
        {
            PresetError = Loc.S("WizardPlatePresetBad");
            return;
        }
        PresetError = null;
        // отверстия пресет не строит — остаются как были
        var holes = Holes.Select(h => h.Vertices.Select(v => v.ToArray()).ToList()).ToList();
        Mute(() => SetVertices(c.Hull, holes));
        Source = null;
        Changed?.Invoke();
    }

    void SetVertices(IEnumerable<double[]> hull, IEnumerable<List<double[]>> holes)
    {
        Hull.Clear();
        foreach (var v in hull) Hull.Add(Row(v[0], v[1]));
        foreach (var h in Holes) h.Vertices.CollectionChanged -= OnVerticesChanged;
        Holes.Clear();
        foreach (var loop in holes)
        {
            var h = new PlateHoleVM(loop.Select(v => Row(v[0], v[1])));
            h.Vertices.CollectionChanged += OnVerticesChanged;
            Holes.Add(h);
        }
        SelectedHole = Holes.FirstOrDefault();
    }

    PlateVertexRowVM Row(double x, double y)
    {
        var r = new PlateVertexRowVM(x, y);
        r.PropertyChanged += OnVertexChanged;
        return r;
    }

    void OnVertexChanged(object? sender, PropertyChangedEventArgs e) => Edited(hull: sender is PlateVertexRowVM r && Hull.Contains(r));

    void OnVerticesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // строка, добавленная в таблице (DataGrid создаёт её конструктором без подписки), — подписать
        if (e.NewItems != null)
            foreach (PlateVertexRowVM r in e.NewItems)
            {
                r.PropertyChanged -= OnVertexChanged;
                r.PropertyChanged += OnVertexChanged;
            }
        Edited(hull: ReferenceEquals(sender, Hull));
    }

    void Renumber()
    {
        for (int i = 0; i < Holes.Count; i++) Holes[i].Number = i + 1;
    }

    /// <summary>Правка вершин или отверстий: источник сброшен, событие; правка внешнего контура (<paramref name="hull"/>)
    /// переводит в режим «Вершины» — отверстия пресет не строит, их правка его не отменяет.</summary>
    void Edited(bool hull = true)
    {
        if (_muted) return;
        if (hull && _presetLive)
        {
            _presetLive = false;
            OnPropertyChanged(nameof(IsPresetLive));
            OnPropertyChanged(nameof(IsVertexMode));
        }
        Source = null;
        Changed?.Invoke();
    }

    void Mute(Action a)
    {
        bool was = _muted;
        _muted = true;
        try { a(); }
        finally { _muted = was; }
        Renumber();
    }
}
