using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>
/// Окно «Мастер схемы»: вид мастера, имя схемы, флажок «создать линейный расчёт», ошибки и «Создать». Параметры
/// открываются из <c>wizards.json</c> (нет — умолчания) и пишутся туда только после успешного создания.
/// </summary>
public sealed class FemWizardWindowVM : ViewModelBase
{
    readonly IProjectContext _app;
    readonly ISteelSortament? _sortament;
    readonly string? _prefsPath;
    string _schemaTag;
    string? _tagError, _failure;
    bool _createAnalysis = true, _isBusy;
    string _kind = "beam";
    IFemWizardPageVM _current;

    public FemWizardWindowVM(IProjectContext app, ISteelSortament? sortament, string? prefsPath)
    {
        _app = app;
        _sortament = sortament;
        _prefsPath = prefsPath;
        Kinds = [new("beam", Loc.S("WizardKindBeam")), new("frame", Loc.S("WizardKindFrame")), new("truss", Loc.S("WizardKindTruss")),
            new("plate", Loc.S("WizardKindPlate"))];
        var sections = app.Db.CrossSections.Select(s => s.Tag).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList();
        var gamma = app.CalcSettings.ToSp20GammaDefaults();
        var prefs = FemWizardPreferences.Load(prefsPath);
        Beam = new BeamWizardVM(sections, sortament, gamma, p => FemWizardAuthoring.Validate(app.Db, p, null, sortament));
        Beam.Load(prefs.Beam ?? FemWizardDefaults.Beam());
        Frame = new FrameWizardVM(sections, sortament, gamma, p => FemWizardAuthoring.Validate(app.Db, p, null, sortament));
        Frame.Load(prefs.Frame ?? FemWizardDefaults.Frame());
        Truss = new TrussWizardVM(sections, sortament, gamma, p => FemWizardAuthoring.Validate(app.Db, p, null, sortament));
        Truss.Load(prefs.Truss ?? FemWizardDefaults.Truss());
        var plates = app.Db.PlateSections.Select(s => s.Tag).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList();
        Plate = new PlateWizardVM(plates, gamma, p => FemWizardAuthoring.Validate(app.Db, p, null, sortament))
        {
            PoolContours = [.. app.Db.Contours],
        };
        Plate.Load(prefs.Plate ?? FemWizardDefaults.Plate());
        foreach (IFemWizardPageVM page in new IFemWizardPageVM[] { Beam, Frame, Truss, Plate })
            page.Changed += () =>
            {
                if (page != Current) return;
                _failure = null;
                RaiseState();
            };
        _current = Beam;
        _schemaTag = FemSchemaAuthoring.DefaultTag(app.Db);
        CreateCommand = new RelayCommand(async _ => await CreateAsync(), _ => CanCreate);
    }

    /// <summary>Виды мастеров: балка, рама, ферма, плита.</summary>
    public IReadOnlyList<WizardOption<string>> Kinds { get; }

    /// <summary>Вид мастера; смена показывает его страницу (параметры другой страницы сохраняются до закрытия окна).</summary>
    public string Kind
    {
        get => _kind;
        set
        {
            if (_kind == value || value is not ("beam" or "frame" or "truss" or "plate")) return;
            _kind = value;
            _current = value switch { "frame" => Frame, "truss" => Truss, "plate" => Plate, _ => Beam };
            _failure = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Current));
            RaiseState();
        }
    }

    /// <summary>Страница выбранного мастера.</summary>
    public IFemWizardPageVM Current => _current;
    public BeamWizardVM Beam { get; }
    public FrameWizardVM Frame { get; }
    public TrussWizardVM Truss { get; }
    public PlateWizardVM Plate { get; }
    public RelayCommand CreateCommand { get; }

    /// <summary>Создан: схема, сетка, постановка; окно закрывается, результат показывает хозяин.</summary>
    public event Action<FemWizardResult>? Created;

    /// <summary>Имя схемы; пусто — будет свободное «Схема N».</summary>
    public string SchemaTag
    {
        get => _schemaTag;
        set
        {
            _schemaTag = value ?? "";
            OnPropertyChanged();
            TagError = string.IsNullOrWhiteSpace(_schemaTag) ? null : FemSchemaAuthoring.TagError(_app.Db, _schemaTag);
        }
    }

    public string? TagError
    {
        get => _tagError;
        private set
        {
            _tagError = value;
            OnPropertyChanged();
            RaiseState();
        }
    }

    /// <summary>Создать линейный расчёт по всем загружениям и посчитать.</summary>
    public bool CreateAnalysis
    {
        get => _createAnalysis;
        set
        {
            _createAnalysis = value;
            OnPropertyChanged();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            _isBusy = value;
            OnPropertyChanged();
            RaiseState();
        }
    }

    public bool CanCreate => !_isBusy && _current.Errors.Count == 0 && _tagError == null;

    /// <summary>Подсказка у «Создать»: первая ошибка с подписью поля или отказ службы.</summary>
    public string CreateHint
    {
        get
        {
            if (_failure != null) return _failure;
            if (_tagError != null) return string.Format(Loc.S("WizardFixHint"), $"{Loc.S("WizardSchemaTag")} — {_tagError}");
            var first = _current.Errors.FirstOrDefault();
            return first == null ? "" : string.Format(Loc.S("WizardFixHint"), $"{_current.PathLabel(first.Path)} — {first.Message}");
        }
    }

    void RaiseState()
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CreateHint));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Полная проверка (имя, сечение проекта, классы, сортамент) и создание; ошибки — под полями.</summary>
    public async Task CreateAsync()
    {
        if (_isBusy) return;
        string? tag = string.IsNullOrWhiteSpace(_schemaTag) ? null : _schemaTag.Trim();
        // по виду: полная проверка, создание и запись параметров в wizards.json после успеха
        List<FieldError> errors;
        Func<Task<FemWizardResult>> create;
        Action save;
        if (_kind == "frame")
        {
            var p = Frame.ToParams();
            errors = FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament);
            create = () => FemWizardAuthoring.CreateFrameAsync(_app, p, tag, _createAnalysis, _sortament, CancellationToken.None);
            save = () => FemWizardPreferences.Update(x => x.Frame = p, _prefsPath);
        }
        else if (_kind == "plate")
        {
            var p = Plate.ToParams();
            errors = FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament);
            create = () => FemWizardAuthoring.CreatePlateAsync(_app, p, tag, _createAnalysis, _sortament, CancellationToken.None);
            save = () => FemWizardPreferences.Update(x => x.Plate = p, _prefsPath);
        }
        else if (_kind == "truss")
        {
            var p = Truss.ToParams();
            errors = FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament);
            create = () => FemWizardAuthoring.CreateTrussAsync(_app, p, tag, _createAnalysis, _sortament, CancellationToken.None);
            save = () => FemWizardPreferences.Update(x => x.Truss = p, _prefsPath);
        }
        else
        {
            var p = Beam.ToParams();
            errors = FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament);
            create = () => FemWizardAuthoring.CreateBeamAsync(_app, p, tag, _createAnalysis, _sortament, CancellationToken.None);
            save = () => FemWizardPreferences.Update(x => x.Beam = p, _prefsPath);
        }
        if (errors.Count > 0)
        {
            Show(errors);
            return;
        }
        IsBusy = true;
        try
        {
            var r = await create();
            if (!r.Ok)
            {
                Show(r.Errors);
                return;
            }
            save();
            Created?.Invoke(r);
        }
        catch (InvalidOperationException ex)
        {
            _failure = ex.Message;
            _app.LogService.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    void Show(IReadOnlyList<FieldError> errors)
    {
        _current.ApplyErrors(errors);
        TagError = errors.FirstOrDefault(e => e.Path == "tag")?.Message;
        var first = errors.FirstOrDefault(e => e.Path != "tag");
        _failure = first == null ? null : string.Format(Loc.S("WizardFixHint"), $"{_current.PathLabel(first.Path)} — {first.Message}");
        RaiseState();
    }
}
