using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CScore.Fem.Wizards;
using CScore.Fem.Wizards.Sketch;
using CScore.Import.Cad;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Слой чертежа в диалоге DXF плиты: имя, число замкнутых контуров, роль.</summary>
public sealed class PlateDxfLayerRowVM(string name, int polygons, PlatePlanLayerRole role, Action changed) : ViewModelBase
{
    PlatePlanLayerRole _role = role;

    public string Name { get; } = name;
    public int Polygons { get; } = polygons;

    public PlatePlanLayerRole Role
    {
        get => _role;
        set
        {
            if (_role == value) return;
            _role = value;
            OnPropertyChanged();
            changed();
        }
    }
}

/// <summary>
/// Диалог «Контур плиты из DXF»: слои с ролями (угаданы по именам — <see cref="PlatePlanFromCad.Guess"/>), единицы
/// чертежа (по <c>$INSUNITS</c>, иначе мм), сдвиг в начало координат; любая правка — пересчёт контура, замечаний и
/// превью плана. Применить можно, если внешний контур получен.
/// </summary>
public sealed class PlateDxfImportVM : ViewModelBase
{
    readonly CadSnapshot _snapshot;
    int _unitIndex;
    bool _shift = true;
    PlatePlanCadResult? _result;
    WizardSketch? _preview;

    /// <summary>Чтение чертежа; ошибки формата — <see cref="OpenCS.Services.Cad.DxfFileException"/>.</summary>
    public PlateDxfImportVM(string path, string columnConcrete = "B25")
    {
        Path = path;
        ColumnConcrete = columnConcrete;
        (_snapshot, double? mpu) = PlateWizardDxf.Read(path);
        int u = OpenCS.Services.Cad.DxfFile.UnitIndexOf(mpu);
        _unitIndex = u >= 0 ? u : 0;
        FileHasUnits = u >= 0;
        // объекты слоя — замкнутые контуры (полилинии и окружности: круглое отверстие или круглая плита) и оси (открытые
        // линии стен и балок)
        foreach (var l in _snapshot.Layers().Where(l => l.Polygons + l.Circles + l.Lines > 0))
            Layers.Add(new PlateDxfLayerRowVM(l.Name, l.Polygons + l.Circles + l.Lines, PlatePlanFromCad.Guess(l.Name), Recompute));
        Recompute();
    }

    public string Path { get; }
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Единицы заданы в файле.</summary>
    public bool FileHasUnits { get; }

    public static IReadOnlyList<WizardOption<PlatePlanLayerRole>> Roles =>
    [
        new(PlatePlanLayerRole.None, Loc.S("PlateDxfRoleNone")), new(PlatePlanLayerRole.Hull, Loc.S("PlateDxfRoleHull")),
        new(PlatePlanLayerRole.Holes, Loc.S("PlateDxfRoleHoles")), new(PlatePlanLayerRole.Columns, Loc.S("PlateDxfRoleColumns")),
        new(PlatePlanLayerRole.Walls, Loc.S("PlateDxfRoleWalls")), new(PlatePlanLayerRole.Beams, Loc.S("PlateDxfRoleBeams")),
        new(PlatePlanLayerRole.Zones, Loc.S("PlateDxfRoleZones")),
    ];

    /// <summary>Зоны и линии нагрузок из слоёв «Зоны» (null — таких слоёв нет).</summary>
    public List<PlateZoneParams>? Zones { get; private set; }

    /// <summary>Группы колонн из слоёв «Колонны» (null — таких слоёв нет).</summary>
    public List<PlateColumnGroupParams>? Columns { get; private set; }

    /// <summary>Группы стен из слоёв «Стены» (null — таких слоёв нет).</summary>
    public List<PlateWallGroupParams>? Walls { get; private set; }

    /// <summary>Группы балок из слоёв «Балки» (null — таких слоёв нет).</summary>
    public List<PlateBeamGroupParams>? Beams { get; private set; }

    /// <summary>Класс бетона новых сечений колонн (бетон плиты окна).</summary>
    public string ColumnConcrete { get; }

    public IReadOnlyList<string> Units { get; } = OpenCS.Services.Cad.DxfFile.UnitLabels();

    public ObservableCollection<PlateDxfLayerRowVM> Layers { get; } = [];
    public ObservableCollection<string> Issues { get; } = [];

    public int UnitIndex
    {
        get => _unitIndex;
        set
        {
            if (_unitIndex == value || value < 0) return;
            _unitIndex = value;
            OnPropertyChanged();
            Recompute();
        }
    }

    public bool ShiftToOrigin
    {
        get => _shift;
        set
        {
            if (_shift == value) return;
            _shift = value;
            OnPropertyChanged();
            Recompute();
        }
    }

    public PlatePlanCadResult? Result { get => _result; private set { _result = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanApply)); } }
    public WizardSketch? Preview { get => _preview; private set { _preview = value; OnPropertyChanged(); } }
    public bool CanApply => _result?.Contour != null;

    PlatePlanCadOptions Options() => new(Layers.ToDictionary(l => l.Name, l => l.Role, StringComparer.OrdinalIgnoreCase),
        OpenCS.Services.Cad.DxfFile.UnitMeters[_unitIndex], _shift);

    void Recompute()
    {
        var r = PlatePlanFromCad.Contour(_snapshot, Options());
        Issues.Clear();
        // единиц в файле нет — выбранные в окне легко пропустить, а ошибка в 10–1000 раз видна только по размерам
        if (!FileHasUnits && r.Contour is { } u)
        {
            var (x0, y0, x1, y1) = PlateContourGeometry.Bounds(u);
            Issues.Add(string.Format(CultureInfo.CurrentCulture, Loc.S("PlateDxf_NoUnits"), Units[_unitIndex], x1 - x0, y1 - y0));
        }
        foreach (var i in r.Issues) Issues.Add(PlateWizardDxf.Text(i));
        var notes = new List<string>();
        Columns = PlateWizardDxf.ColumnGroups(_snapshot, Options(), r, ColumnConcrete, notes);
        Walls = PlateWizardDxf.WallGroups(_snapshot, Options(), r, ColumnConcrete, notes);
        Beams = PlateWizardDxf.BeamGroups(_snapshot, Options(), r, ColumnConcrete, notes);
        Zones = PlateWizardDxf.Zones(_snapshot, Options(), r, notes);
        foreach (var n in notes) Issues.Add(n);
        Result = r;
        if (r.Contour is { } c)
        {
            // превью: контур, номера сторон, колонны, стены и балки, без сетки и нагрузок
            var p = new PlateWizardParams
            {
                Contour = c, MeshStepM = double.MaxValue, ColumnGroups = Columns ?? [], Walls = Walls ?? [], Beams = Beams ?? [],
                Zones = Zones ?? [],
            };
            Preview = PlateWizardSketch.Build(p, -1);
        }
        else Preview = null;
    }

    /// <summary>Итог диалога: контур и источник (для повтора импорта); null — применить нельзя.</summary>
    public PlateContourImport? Import()
    {
        var o = Options();
        return _result?.Contour is { } c ? new PlateContourImport(c, PlateWizardDxf.Source(Path, o, _result), Columns, Walls, Beams, Zones) : null;
    }
}
