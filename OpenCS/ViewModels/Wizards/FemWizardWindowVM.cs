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

    public FemWizardWindowVM(IProjectContext app, ISteelSortament? sortament, string? prefsPath)
    {
        _app = app;
        _sortament = sortament;
        _prefsPath = prefsPath;
        Kinds = [new("beam", Loc.S("WizardKindBeam"))];
        Beam = new BeamWizardVM(app.Db.CrossSections.Select(s => s.Tag).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList(),
            sortament, app.CalcSettings.ToSp20GammaDefaults(),
            p => FemWizardAuthoring.Validate(app.Db, p, null, sortament));
        Beam.Load(FemWizardPreferences.Load(prefsPath).Beam ?? FemWizardDefaults.Beam());
        Beam.Changed += () =>
        {
            _failure = null;
            RaiseState();
        };
        _schemaTag = FemSchemaAuthoring.DefaultTag(app.Db);
        CreateCommand = new RelayCommand(async _ => await CreateAsync(), _ => CanCreate);
    }

    /// <summary>Виды мастеров (срез 1 — только балка).</summary>
    public IReadOnlyList<WizardOption<string>> Kinds { get; }
    public string Kind { get; set; } = "beam";
    public BeamWizardVM Beam { get; }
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

    public bool CanCreate => !_isBusy && Beam.Errors.Count == 0 && _tagError == null;

    /// <summary>Подсказка у «Создать»: первая ошибка с подписью поля или отказ службы.</summary>
    public string CreateHint
    {
        get
        {
            if (_failure != null) return _failure;
            if (_tagError != null) return string.Format(Loc.S("WizardFixHint"), $"{Loc.S("WizardSchemaTag")} — {_tagError}");
            var first = Beam.Errors.FirstOrDefault();
            return first == null ? "" : string.Format(Loc.S("WizardFixHint"), $"{Beam.PathLabel(first.Path)} — {first.Message}");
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
        var p = Beam.ToParams();
        string? tag = string.IsNullOrWhiteSpace(_schemaTag) ? null : _schemaTag.Trim();
        var errors = FemWizardAuthoring.Validate(_app.Db, p, tag, _sortament);
        if (errors.Count > 0)
        {
            Show(errors);
            return;
        }
        IsBusy = true;
        try
        {
            var r = await FemWizardAuthoring.CreateBeamAsync(_app, p, tag, _createAnalysis, _sortament, CancellationToken.None);
            if (!r.Ok)
            {
                Show(r.Errors);
                return;
            }
            FemWizardPreferences.Update(x => x.Beam = p, _prefsPath);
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
        Beam.ApplyErrors(errors);
        TagError = errors.FirstOrDefault(e => e.Path == "tag")?.Message;
        var first = errors.FirstOrDefault(e => e.Path != "tag");
        _failure = first == null ? null : string.Format(Loc.S("WizardFixHint"), $"{Beam.PathLabel(first.Path)} — {first.Message}");
        RaiseState();
    }
}
