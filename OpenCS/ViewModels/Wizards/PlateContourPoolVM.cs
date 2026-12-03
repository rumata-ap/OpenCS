using CScore;
using CScore.Fem.Wizards;
using CScore.Planar;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Контур пула в диалоге выбора: имя, набор геометрии, флажок «отверстие».</summary>
public sealed class PlateContourPoolItemVM(Contour contour) : ViewModelBase
{
    bool _isHole;

    public Contour Contour { get; } = contour;
    public string Title => string.IsNullOrEmpty(Contour.GeometrySet) ? Contour.Tag : $"{Contour.Tag} ({Contour.GeometrySet})";
    public bool IsHole { get => _isHole; set { if (_isHole == value) return; _isHole = value; OnPropertyChanged(); } }

    /// <summary>Вершины без повтора первой, м.</summary>
    public List<double[]> Loop()
    {
        var (x, y) = PlanarRegionTopologyValidator.ToOpenLoop(Contour.X, Contour.Y);
        return [.. x.Select((xi, i) => new[] { xi, y[i] })];
    }
}

/// <summary>
/// Диалог «Контур плиты из пула контуров проекта»: внешний контур — выбранный в списке, отверстия — отмеченные флажком
/// (кроме выбранного). Координаты пула — в метрах.
/// </summary>
public sealed class PlateContourPoolVM : ViewModelBase
{
    PlateContourPoolItemVM? _hull;

    public PlateContourPoolVM(IEnumerable<Contour> contours)
    {
        Items = [.. contours.Where(c => c.X.Count >= 3 && !c.IsPolyline).Select(c => new PlateContourPoolItemVM(c))];
        _hull = Items.FirstOrDefault(i => i.Contour.Type == ContourType.Hull) ?? Items.FirstOrDefault();
    }

    public IReadOnlyList<PlateContourPoolItemVM> Items { get; }

    public PlateContourPoolItemVM? Hull
    {
        get => _hull;
        set { if (_hull == value) return; _hull = value; OnPropertyChanged(); OnPropertyChanged(nameof(CanApply)); }
    }

    public bool CanApply => _hull != null;

    public PlateContourImport? Import() => _hull is not { } h ? null : new PlateContourImport(new PlateContourParams
    {
        Hull = h.Loop(),
        Holes = [.. Items.Where(i => i.IsHole && i != h).Select(i => i.Loop())],
    }, null);
}
