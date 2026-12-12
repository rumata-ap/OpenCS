using System.Windows;
using System.Windows.Controls;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS.Views;

public partial class FemMeshNodesView : UserControl
{
    readonly FemMeshNodesSubNode _node;

    internal FemMeshNodesView(FemMeshNodesSubNode node)
    {
        InitializeComponent();
        _node = node;
        Loaded += async (_, _) =>
        {
            var rows = await node.Owner.LoadMeshNodeRowsAsync();
            meshNodesGrid.ItemsSource = rows;
        };
    }

    void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Двойной щелчок по заголовку столбца сортирует, а не открывает правку.
        if (e.OriginalSource is DependencyObject source && FindParent<DataGridRow>(source) == null) return;
        EditSelected();
    }

    void EditBoundary_Click(object sender, RoutedEventArgs e) => EditSelected();

    /// <summary>Правка ГУ выбранного узла сетки (закрепление и пружины) с записью «вручную».</summary>
    void EditSelected()
    {
        EditBoundaries(this, _node.Owner, meshNodesGrid.SelectedItems.OfType<FemMeshNodeRow>().ToList());
        meshNodesGrid.Items.Refresh();
    }

    internal static bool EditBoundaries(FrameworkElement owner, FemSchemaTreeVM tree, List<FemMeshNodeRow> rows)
    {
        if (rows.Count == 0) return false;
        var (fix, k) = Services.FemBoundaryAuthoring.Common(
            rows.Select(r => (r.SupportMask, (IReadOnlyList<double>)r.Stiffnesses)).ToList());
        var dialog = rows.Count == 1 ? new FemMeshNodeBoundaryDialog(rows[0])
            : new FemMeshNodeBoundaryDialog(
                string.Format(Loc.S("FemNodeBoundaryNodesHeader"), FemBoundaryObjectList.FormatTags(rows.Select(r => r.NodeTag))),
                string.Join(", ", rows.Select(r => r.OriginText).Where(t => t.Length > 0).Distinct()),
                rows.Any(r => r.Origins.Any(o => o != CScore.Fem.FemLoadOrigin.Manual)), fix, k);
        dialog.Owner = Window.GetWindow(owner);
        if (dialog.ShowDialog() != true) return false;
        var edits = rows.Select(row =>
        {
            var result = dialog.Apply(row.SupportMask, row.Stiffnesses);
            return (row, result.Mask, (IReadOnlyList<double>)result.K);
        }).ToList();
        int invalidated = tree.SetMeshNodeBoundaries(edits);
        var log = (Application.Current?.MainWindow?.DataContext as AppViewModel)?.LogService;
        if (rows is [var row]) log?.Info(string.Format(Loc.S("FemMeshNodeBoundarySaved"), row.NodeTag,
            row.SupportText.Length > 0 ? row.SupportText : "—", row.SpringText.Length > 0 ? row.SpringText : "—"));
        if (invalidated > 0) log?.Info(string.Format(Loc.S("ScadBoundaryAnalysesInvalidated"), invalidated));
        return true;
    }

    static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var current = child; current != null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }
}
