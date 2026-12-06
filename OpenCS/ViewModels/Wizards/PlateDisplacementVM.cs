using System.Collections.ObjectModel;
using System.Globalization;
using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Точка поля смещений: x, y, м; z, м (пусто — по плану мастера); Ux, Uy, Uz — мм; φx, φy, φz — мрад.</summary>
public sealed class PlateDisplacementPointRowVM : FemWizardFieldVM
{
    double _x, _y, _ux, _uy, _uz, _rx, _ry, _rz;
    double? _z;

    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double Ux { get => _ux; set => Set(ref _ux, value); }
    public double Uy { get => _uy; set => Set(ref _uy, value); }
    public double Uz { get => _uz; set => Set(ref _uz, value); }
    public double Rx { get => _rx; set => Set(ref _rx, value); }
    public double Ry { get => _ry; set => Set(ref _ry, value); }
    public double Rz { get => _rz; set => Set(ref _rz, value); }

    /// <summary>Отметка точки, м; null — низ колонны-стержня в этой точке плана или отметка плиты.</summary>
    public double? Z
    {
        get => _z;
        set { if (Set(ref _z, value)) OnPropertyChanged(nameof(ZText)); }
    }

    /// <summary>Z текстом для таблицы: пусто — по плану; неверное число не принимается.</summary>
    public string ZText
    {
        get => _z is double z ? z.ToString("0.###", CultureInfo.CurrentCulture) : "";
        set
        {
            if (string.IsNullOrWhiteSpace(value)) Z = null;
            else if (double.TryParse(value.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double z)
                     && double.IsFinite(z)) Z = z;
            OnPropertyChanged();
        }
    }

    public PlateDisplacementPoint ToParams() => new()
    {
        X = _x, Y = _y, Z = _z, Ux = _ux, Uy = _uy, Uz = _uz, Rx = _rx, Ry = _ry, Rz = _rz,
    };

    public static PlateDisplacementPointRowVM Create(PlateDisplacementPoint p) => new()
    {
        _x = p.X, _y = p.Y, _z = p.Z, _ux = p.Ux, _uy = p.Uy, _uz = p.Uz, _rx = p.Rx, _ry = p.Ry, _rz = p.Rz,
    };
}

/// <summary>
/// Поле заданных смещений опор мастера плиты: имя, загружение мастера, перенос на опоры (по точкам / интерполяция) и
/// радиус, точки (таблица со вставкой из буфера или «Взять из результата…»), сдвиг совмещения и происхождение. Подпись —
/// «Имя — загружение, n точ.»; ошибки — под полями и в списке. Любая правка — <see cref="FemWizardFieldVM.Edited"/>.
/// </summary>
public sealed class PlateDisplacementVM : FemWizardFieldVM
{
    string _name = "", _loadCase = "";
    string? _origin;
    PlateDisplacementMethod _method;
    double _radius = 0.5, _shiftX, _shiftY, _shiftZ;
    IReadOnlyList<string> _loadCaseOptions = [];
    string? _nameError, _loadCaseError, _pointsError, _radiusError, _fitSummary;

    public PlateDisplacementVM()
    {
        Points.CollectionChanged += (_, e) =>
        {
            foreach (PlateDisplacementPointRowVM r in e.NewItems ?? Array.Empty<object>()) r.Edited += _ => RaiseEdited("points");
            OnPropertyChanged(nameof(Title));
            RaiseEdited("points");
        };
        PasteCommand = new RelayCommand(_ => Paste(System.Windows.Clipboard.GetText()));
    }

    /// <summary>Способы переноса на опоры.</summary>
    public static IReadOnlyList<WizardOption<PlateDisplacementMethod>> Methods =>
        [new(PlateDisplacementMethod.Points, Loc.S("WizardPlateDispMethodPoints")),
         new(PlateDisplacementMethod.Interpolate, Loc.S("WizardPlateDispMethodInterpolate"))];

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value ?? "")) OnPropertyChanged(nameof(Title)); }
    }

    /// <summary>Имя загружения мастера.</summary>
    public string? LoadCase
    {
        get => _loadCase;
        // список при замене снимает выбор (null) — имя не теряется
        set { if (value != null && Set(ref _loadCase, value)) OnPropertyChanged(nameof(Title)); }
    }

    /// <summary>Имена загружений мастера для выбора.</summary>
    public IReadOnlyList<string> LoadCaseOptions
    {
        get => _loadCaseOptions;
        set
        {
            if (_loadCaseOptions.SequenceEqual(value)) return;
            _loadCaseOptions = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LoadCase));
            // ComboBox окна сбрасывает выбор при замене списка и в отложенной обработке — имя снова в списке (загружение
            // переименовали и вернули) — выбор возвращается и после неё, иначе поле «Загружение» пусто при верной ссылке
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(LoadCase)),
                System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    public PlateDisplacementMethod Method
    {
        get => _method;
        set { if (Set(ref _method, value)) OnPropertyChanged(nameof(RadiusLabel)); }
    }

    public double Radius { get => _radius; set => Set(ref _radius, value); }

    /// <summary>Подпись радиуса по способу: допуск поиска опоры или радиус влияния.</summary>
    public string RadiusLabel => Loc.S(_method == PlateDisplacementMethod.Points ? "WizardPlateDispTolerance" : "WizardPlateDispRadius");

    public double ShiftX { get => _shiftX; set => Set(ref _shiftX, value); }
    public double ShiftY { get => _shiftY; set => Set(ref _shiftY, value); }
    public double ShiftZ { get => _shiftZ; set => Set(ref _shiftZ, value); }

    /// <summary>Происхождение точек («результат: …»); null — таблица.</summary>
    public string? Origin
    {
        get => _origin;
        set { if (Set(ref _origin, value)) OnPropertyChanged(nameof(HasOrigin)); }
    }

    public bool HasOrigin => !string.IsNullOrEmpty(_origin);

    /// <summary>Итог последнего совмещения (невязка); null — не совмещали.</summary>
    public string? FitSummary { get => _fitSummary; set { _fitSummary = value; OnPropertyChanged(); } }

    public ObservableCollection<PlateDisplacementPointRowVM> Points { get; } = [];

    public System.Windows.Input.ICommand PasteCommand { get; }

    public string Title => string.Format(CultureInfo.CurrentCulture, Loc.S("WizardPlateDispTitle"),
        string.IsNullOrWhiteSpace(_name) ? "—" : _name.Trim(), string.IsNullOrWhiteSpace(_loadCase) ? "—" : _loadCase.Trim(), Points.Count);

    public string? NameError { get => _nameError; private set => Set(ref _nameError, value); }
    public string? LoadCaseError { get => _loadCaseError; private set => Set(ref _loadCaseError, value); }
    public string? PointsError { get => _pointsError; private set => Set(ref _pointsError, value); }
    public string? RadiusError { get => _radiusError; private set => Set(ref _radiusError, value); }

    /// <summary>
    /// Точки из буфера: строки чисел (разделители <c>\t ; ,</c> и пробел): 3 — x y Uz; 9 — x y z Ux Uy Uz φx φy φz; иначе
    /// x y и далее Ux Uy Uz φx φy φz по порядку. Ошибка разбора — точки прежние; происхождение сбрасывается.
    /// </summary>
    public bool Paste(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || PlateContourVM.ParseRows(text, 3) is not { Count: > 0 } rows) return false;
        Points.Clear();
        foreach (var r in rows)
        {
            var row = new PlateDisplacementPointRowVM { X = r[0], Y = r[1] };
            if (r.Length == 3) row.Uz = r[2];
            else
            {
                int o = r.Length >= 9 ? 3 : 2;
                if (r.Length >= 9) row.Z = r[2];
                double At(int k) => o + k < r.Length ? r[o + k] : 0;
                (row.Ux, row.Uy, row.Uz, row.Rx, row.Ry, row.Rz) = (At(0), At(1), At(2), At(3), At(4), At(5));
            }
            Points.Add(row);
        }
        Origin = null;
        return true;
    }

    /// <summary>Точки из результата: координаты источника (с Z), перемещения м/рад → мм/мрад; происхождение.</summary>
    public void SetFromResult(FemDisplacementTable table)
    {
        Points.Clear();
        foreach (var p in table.Points)
        {
            var v = p.Values;
            Points.Add(PlateDisplacementPointRowVM.Create(new PlateDisplacementPoint
            {
                X = R(p.P.X), Y = R(p.P.Y), Z = R(p.P.Z),
                Ux = R(v[0] * 1e3), Uy = R(v[1] * 1e3), Uz = R(v[2] * 1e3), Rx = R(v[3] * 1e3), Ry = R(v[4] * 1e3), Rz = R(v[5] * 1e3),
            }));
        }
        Origin = table.Origin;
        FitSummary = null;
    }

    static double R(double v) => Math.Round(v, 6) + 0.0;

    public PlateDisplacementParams ToParams() => new()
    {
        Name = _name, LoadCase = _loadCase, Method = _method, Radius = _radius, ShiftX = _shiftX, ShiftY = _shiftY,
        ShiftZ = _shiftZ, Origin = _origin, Points = [.. Points.Select(p => p.ToParams())],
    };

    public static PlateDisplacementVM Create(PlateDisplacementParams p)
    {
        var vm = new PlateDisplacementVM
        {
            _name = p.Name, _loadCase = p.LoadCase ?? "", _method = p.Method, _radius = p.Radius, _shiftX = p.ShiftX,
            _shiftY = p.ShiftY, _shiftZ = p.ShiftZ, _origin = p.Origin,
        };
        foreach (var q in p.Points) vm.Points.Add(PlateDisplacementPointRowVM.Create(q));
        return vm;
    }

    /// <summary>Ошибки <c>{prefix}.name|loadCase|points|radius|shift*</c> (и общая строка в списке).</summary>
    public void ApplyErrors(IReadOnlyList<FieldError> errors, string prefix)
    {
        string? Of(string key) => Join(errors.Where(e => e.Path == $"{prefix}.{key}").Select(e => e.Message));
        NameError = Of("name");
        LoadCaseError = Of("loadCase");
        PointsError = Join([Of("points") ?? "", Of("shiftX") ?? "", Of("shiftY") ?? "", Of("shiftZ") ?? ""]);
        RadiusError = Of("radius");
        Error = Join([NameError ?? "", LoadCaseError ?? "", PointsError ?? "", RadiusError ?? ""]);
    }
}
