using CScore.Fem.Wizards;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>
/// Окно «Мастер схемы»: вид мастера, имя схемы, флажок «создать линейный расчёт», ошибки и «Создать». Параметры
/// открываются из <c>wizards.json</c> (нет — умолчания) и пишутся туда только после успешного создания. Имя схемы по
/// умолчанию — по виду мастера («Плита», «Плита 2»…), пока его не правили. «Открыть в мастере» (<see cref="OpenFor"/>)
/// загружает параметры созданной мастером схемы: «Пересоздать» заменяет её схемой по новым параметрам с тем же именем,
/// «Создать» — новая схема рядом (имя должно быть свободно).
/// </summary>
public sealed class FemWizardWindowVM : ViewModelBase
{
    readonly IProjectContext _app;
    readonly ISteelSortament? _sortament;
    readonly string? _prefsPath;
    string _schemaTag;
    string? _tagError, _failure;
    bool _createAnalysis = true, _isBusy, _tagTouched;
    string _kind = "beam";
    IFemWizardPageVM _current;
    CScore.Fem.FemSchema? _editedSchema;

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
        Plate = new PlateWizardVM(plates, gamma, p => FemWizardAuthoring.Validate(app.Db, p, null, sortament), sections, sortament,
            app.Db.GetCoordinateGrids(null))
        {
            PoolContours = [.. app.Db.Contours],
            ResultSource = () => new PlateDisplacementResultVM(app.Db),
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
        _schemaTag = KindTag("beam");
        CreateCommand = new RelayCommand(async _ => await CreateAsync(), _ => CanCreate);
        RecreateCommand = new RelayCommand(async _ => await RecreateAsync(), _ => CanRecreate);
    }

    /// <summary>Свободное имя по виду мастера: «Балка», «Балка 2»…</summary>
    string KindTag(string kind) => FemSchemaAuthoring.FreeTag(_app.Db, Kinds.First(k => k.Value == kind).Label);

    /// <summary>Схема, открытая в мастере для правки («Открыть в мастере»); null — новая схема.</summary>
    public CScore.Fem.FemSchema? EditedSchema
    {
        get => _editedSchema;
        private set
        {
            _editedSchema = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEditing));
            RaiseState();
        }
    }

    /// <summary>Окно открыто на схеме мастера: видна «Пересоздать».</summary>
    public bool IsEditing => _editedSchema != null;

    public RelayCommand RecreateCommand { get; }

    /// <summary>Подтверждение пересоздания (текст → да/нет); null — без вопроса (тесты, консоль).</summary>
    public Func<string, bool>? Confirm { get; set; }

    public bool CanRecreate => !_isBusy && _editedSchema != null && _current.Errors.Count == 0;

    /// <summary>
    /// Загрузить параметры схемы, созданной мастером: вид, параметры страницы, имя = имя схемы. Параметры не читаются
    /// (повреждены, старый формат) — вид с прежними параметрами и подсказка; схема не трогается и пересоздать её нельзя.
    /// </summary>
    public void OpenFor(CScore.Fem.FemSchema schema)
    {
        if (schema.WizardKind is not ("beam" or "frame" or "truss" or "plate") || string.IsNullOrEmpty(schema.WizardParamsJson)) return;
        Kind = schema.WizardKind;
        try
        {
            string json = schema.WizardParamsJson;
            switch (schema.WizardKind)
            {
                case "beam": Beam.Load(FemWizardJson.Read<BeamWizardParams>(json)); break;
                case "frame": Frame.Load(FemWizardJson.Read<FrameWizardParams>(json)); break;
                case "truss": Truss.Load(FemWizardJson.Read<TrussWizardParams>(json)); break;
                default: Plate.Load(FemWizardJson.Read<PlateWizardParams>(json)); break;
            }
        }
        catch (System.Text.Json.JsonException)
        {
            EditedSchema = null;
            _failure = string.Format(Loc.S("WizardParamsUnreadable"), schema.Tag);
            RaiseState();
            return;
        }
        _failure = null;
        EditedSchema = schema;
        _tagTouched = true;
        SetTag(schema.Tag);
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
            // правка схемы другого вида не продолжается; нетронутое имя — по новому виду
            if (_editedSchema != null && _editedSchema.WizardKind != value) EditedSchema = null;
            if (!_tagTouched) SetTag(KindTag(value));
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

    /// <summary>Имя схемы; пусто — будет свободное «Схема N». Правка пользователем закрепляет имя (смена вида его не
    /// меняет).</summary>
    public string SchemaTag
    {
        get => _schemaTag;
        set
        {
            if ((value ?? "") != _schemaTag) _tagTouched = true;
            SetTag(value);
        }
    }

    void SetTag(string? value)
    {
        _schemaTag = value ?? "";
        OnPropertyChanged(nameof(SchemaTag));
        // имя открытой в мастере схемы — не ошибка (её можно пересоздать), но «Создать» требует другое
        TagError = string.IsNullOrWhiteSpace(_schemaTag) ? null : FemSchemaAuthoring.TagError(_app.Db, _schemaTag, _editedSchema?.Id ?? 0);
    }

    /// <summary>Имя совпадает с именем открытой в мастере схемы.</summary>
    bool TagIsEdited => _editedSchema != null && string.Equals(_schemaTag.Trim(), _editedSchema.Tag.Trim(),
        StringComparison.CurrentCultureIgnoreCase);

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

    public bool CanCreate => !_isBusy && _current.Errors.Count == 0 && _tagError == null && !TagIsEdited;

    /// <summary>Подсказка у «Создать»: первая ошибка с подписью поля или отказ службы; при правке схемы под её же
    /// именем — что делают «Пересоздать» и «Создать».</summary>
    public string CreateHint
    {
        get
        {
            if (_failure != null) return _failure;
            if (_tagError != null) return string.Format(Loc.S("WizardFixHint"), $"{Loc.S("WizardSchemaTag")} — {_tagError}");
            var first = _current.Errors.FirstOrDefault();
            if (first != null) return string.Format(Loc.S("WizardFixHint"), FieldHint(first));
            return TagIsEdited ? Loc.S("WizardEditHint") : "";
        }
    }

    void RaiseState()
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanRecreate));
        OnPropertyChanged(nameof(CreateHint));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>По виду: полная проверка с именем, создание под заданным именем и запись параметров в wizards.json.</summary>
    (List<FieldError> Errors, Func<string?, Task<FemWizardResult>> Create, Action Save) Plan(string? tag)
    {
        switch (_kind)
        {
            case "frame":
            {
                var p = Frame.ToParams();
                return (FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament),
                    t => FemWizardAuthoring.CreateFrameAsync(_app, p, t, _createAnalysis, _sortament, CancellationToken.None),
                    () => FemWizardPreferences.Update(x => x.Frame = p, _prefsPath));
            }
            case "plate":
            {
                var p = Plate.ToParams();
                return (FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament),
                    t => FemWizardAuthoring.CreatePlateAsync(_app, p, t, _createAnalysis, _sortament, CancellationToken.None),
                    () => FemWizardPreferences.Update(x => x.Plate = p, _prefsPath));
            }
            case "truss":
            {
                var p = Truss.ToParams();
                return (FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament),
                    t => FemWizardAuthoring.CreateTrussAsync(_app, p, t, _createAnalysis, _sortament, CancellationToken.None),
                    () => FemWizardPreferences.Update(x => x.Truss = p, _prefsPath));
            }
            default:
            {
                var p = Beam.ToParams();
                return (FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament),
                    t => FemWizardAuthoring.CreateBeamAsync(_app, p, t, _createAnalysis, _sortament, CancellationToken.None),
                    () => FemWizardPreferences.Update(x => x.Beam = p, _prefsPath));
            }
        }
    }

    /// <summary>
    /// «Пересоздать»: после подтверждения схема, открытая в мастере, заменяется новой по текущим параметрам с тем же
    /// именем (<see cref="FemWizardAuthoring.RecreateAsync"/>); ошибки — под полями, схема не трогается.
    /// </summary>
    public async Task RecreateAsync()
    {
        if (_isBusy || _editedSchema is not { } old) return;
        if (Confirm != null && !Confirm(string.Format(Loc.S("WizardRecreateConfirm"), old.Tag))) return;
        // имя проверяется у временного имени службы — здесь только параметры
        var (errors, create, save) = Plan(null);
        await RunAsync(errors, () => FemWizardAuthoring.RecreateAsync(_app, old, create), save);
    }

    /// <summary>Полная проверка (имя, сечение проекта, классы, сортамент) и создание; ошибки — под полями.</summary>
    public async Task CreateAsync()
    {
        if (_isBusy) return;
        string? tag = string.IsNullOrWhiteSpace(_schemaTag) ? null : _schemaTag.Trim();
        var (errors, create, save) = Plan(tag);
        await RunAsync(errors, () => create(tag), save);
    }

    async Task RunAsync(List<FieldError> errors, Func<Task<FemWizardResult>> create, Action save)
    {
        if (_isBusy) return;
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
            if (_editedSchema != null && r.Schema != null && r.Schema.Tag == _editedSchema.Tag) EditedSchema = r.Schema;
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

    /// <summary>«Поле — текст ошибки»; текст, который уже начинается с названия поля («Контур плиты: …»), — без повтора.</summary>
    string FieldHint(FieldError e)
    {
        string label = _current.PathLabel(e.Path);
        return e.Message.StartsWith(label, StringComparison.CurrentCultureIgnoreCase) ? e.Message : $"{label} — {e.Message}";
    }

    void Show(IReadOnlyList<FieldError> errors)
    {
        _current.ApplyErrors(errors);
        TagError = errors.FirstOrDefault(e => e.Path == "tag")?.Message;
        var first = errors.FirstOrDefault(e => e.Path != "tag");
        _failure = first == null ? null : string.Format(Loc.S("WizardFixHint"), FieldHint(first));
        RaiseState();
    }
}
