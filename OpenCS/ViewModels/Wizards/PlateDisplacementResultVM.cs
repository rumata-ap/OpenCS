using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>
/// «Взять из результата…» для поля смещений (<see cref="FemDisplacementResultSource"/>): источник (расчёт CSfea схемы проекта
/// или снимок ЛИРА-САПР/SCAD), загружение, флажок «только опорные узлы»; итог — точки с Z и отметкой происхождения.
/// Читает БД в потоке окна.
/// </summary>
public sealed class PlateDisplacementResultVM : ViewModelBase
{
    readonly DatabaseService _db;
    FemDisplacementSourceOption? _source;
    FemDisplacementSourceCase? _case;
    IReadOnlyList<FemDisplacementSourceCase> _cases = [];
    bool _onlyConstrained = true;
    string? _notes;

    public PlateDisplacementResultVM(DatabaseService db)
    {
        _db = db;
        Sources = FemDisplacementResultSource.Sources(db);
        if (Sources.Count == 0) _notes = Loc.S("WizardPlateDispNoSources");
        Source = Sources.FirstOrDefault();
    }

    public IReadOnlyList<FemDisplacementSourceOption> Sources { get; }

    public FemDisplacementSourceOption? Source
    {
        get => _source;
        set
        {
            if (_source == value) return;
            _source = value;
            OnPropertyChanged();
            var warnings = new List<string>();
            Cases = value == null ? [] : FemDisplacementResultSource.Cases(_db, value, warnings);
            Notes = warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings);
            Case = Cases.FirstOrDefault();
        }
    }

    public IReadOnlyList<FemDisplacementSourceCase> Cases
    {
        get => _cases;
        private set { _cases = value; OnPropertyChanged(); }
    }

    public FemDisplacementSourceCase? Case
    {
        get => _case;
        set { _case = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanTake)); }
    }

    /// <summary>Только закреплённые узлы источника (опоры, маски, линейные связи).</summary>
    public bool OnlyConstrained { get => _onlyConstrained; set { _onlyConstrained = value; OnPropertyChanged(); } }

    /// <summary>Предупреждения источника; null — нет.</summary>
    public string? Notes { get => _notes; private set { _notes = value; OnPropertyChanged(); } }

    public bool CanTake => _source != null && _case != null;

    /// <summary>Точки выбранного загружения; пусто — замечание в <see cref="Notes"/>, null.</summary>
    public FemDisplacementTable? Take()
    {
        if (_source == null || _case == null) return null;
        var table = FemDisplacementResultSource.Read(_db, _source, _case, _onlyConstrained);
        if (table.Points.Count > 0) return table;
        Notes = string.Join(Environment.NewLine, table.Notes);
        return null;
    }
}
