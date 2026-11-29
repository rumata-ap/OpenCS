using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using CScore.Grids;
using HelixToolkit.Wpf;
using OpenCS.Utilites;
using OpenCS.Views.Helpers;

namespace OpenCS.Views;

/// <summary>Страница сетки осей из дерева проекта или схемы: сводка и сетка в 3D (оси на всех отметках).</summary>
public partial class CoordinateGridPage : UserControl
{
    readonly AppViewModel _vm;
    readonly int _gridId;
    readonly int? _owner;
    readonly string _ownerName;
    CoordinateGrid? _grid;
    bool _zoomed;

    public CoordinateGridPage(CoordinateGrid grid, string ownerName, AppViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _gridId = grid.Id;
        _owner = grid.OwnerSchemaId;
        _ownerName = ownerName;
        // Подписка — только пока страница на экране, иначе БД удерживала бы закрытые страницы.
        Loaded += (_, _) => { _vm.db.CoordinateGridsChanged += OnGridsChanged; Reload(); };
        Unloaded += (_, _) => _vm.db.CoordinateGridsChanged -= OnGridsChanged;
    }

    void OnGridsChanged(int? owner)
    {
        if (owner == _owner) Reload();
    }

    void Reload()
    {
        _grid = _vm.db.GetCoordinateGrids(_owner).FirstOrDefault(g => g.Id == _gridId);
        Viewport.Children.Clear();
        Viewport.Children.Add(new DefaultLights());
        if (_grid is null)
        {
            TitleText.Text = Loc.S("GridPageDeleted", "Сетка удалена");
            OwnerText.Text = AxesText.Text = LevelsText.Text = "";
            return;
        }
        TitleText.Text = _grid.Name;
        OwnerText.Text = _ownerName;
        AxesText.Text = string.Format(Loc.S("GridPageAxes", "Оси: {0}"),
            _grid.Axes.Count == 0 ? "—" : string.Join(", ", _grid.Axes.Select(a => a.Name)));
        LevelsText.Text = string.Format(Loc.S("GridPageLevels", "Отметки: {0}"),
            _grid.Levels.Count == 0 ? "—" : string.Join("; ", _grid.Levels.Select(l => l.Name)));
        foreach (var v in GridVisualBuilder.Build([_grid], allLevels: true)) Viewport.Children.Add(v);
        if (!_zoomed)
        {
            _zoomed = true;
            Dispatcher.BeginInvoke(ZoomToGrid, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    void ZoomExtents_Click(object sender, RoutedEventArgs e) => ZoomToGrid();

    /// <summary>По линиям сетки: подписи-растры в габарит не входят.</summary>
    void ZoomToGrid()
    {
        var bounds = Rect3D.Empty;
        foreach (var child in Viewport.Children.OfType<LinesVisual3D>())
            foreach (var p in child.Points) bounds.Union(p);
        if (bounds.IsEmpty) return;
        if (Viewport.Camera is ProjectionCamera camera && camera.LookDirection.Length > 0)
        {
            // Как в 3D-виде схемы: камера за габаритом, иначе ближняя часть срезается.
            double diagonal = new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ).Length;
            if (camera.LookDirection.Length < diagonal)
            {
                var target = camera.Position + camera.LookDirection;
                var look = camera.LookDirection;
                look.Normalize();
                camera.LookDirection = look * diagonal;
                camera.Position = target - camera.LookDirection;
            }
        }
        Viewport.ZoomExtents(bounds, 300);
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_grid is not null) _vm.EditCoordinateGrid(_grid);
    }
}
