using System.Windows;
using System.Windows.Controls;
using CScore.Grids;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using OpenCS.Views.Helpers;

namespace OpenCS.Views;

/// <summary>Контекстные меню узлов «Сетки осей» и самих сеток (общие для обоих деревьев).</summary>
public static class CoordinateGridMenus
{
    public static void Fill(ContextMenu menu, object dataContext, AppViewModel vm)
    {
        menu.Items.Clear();
        if (dataContext is CoordinateGridsNode node) FillNode(menu, node, vm);
        else if (dataContext is CoordinateGrid grid) FillGrid(menu, grid, vm);
    }

    static MenuItem Item(ContextMenu menu, string key, Action action, bool enabled = true)
    {
        var item = CommandIcons.Item(key);
        item.IsEnabled = enabled;
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    static void FillNode(ContextMenu menu, CoordinateGridsNode node, AppViewModel vm)
    {
        Item(menu, "GridNew", () => vm.NewCoordinateGrid(node), node.CanEdit);
        Item(menu, "GridImportProject", () => vm.ImportCoordinateGrids(node), node.CanEdit);
        Item(menu, "GridImportDxf", () => vm.ImportCoordinateGridDxf(node, null), node.CanEdit);
    }

    static void FillGrid(ContextMenu menu, CoordinateGrid grid, AppViewModel vm)
    {
        Item(menu, "GridEdit", () => vm.EditCoordinateGrid(grid));
        Item(menu, "GridDuplicate", () => vm.DuplicateCoordinateGrid(grid));
        Item(menu, "GridImportDxf", () => vm.ImportCoordinateGridDxf(null, grid));
        menu.Items.Add(new Separator());
        Item(menu, "GridDelete", () => vm.DeleteCoordinateGrid(grid));
    }
}
