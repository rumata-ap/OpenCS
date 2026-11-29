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
        // 3D есть только у схемы: у сеток проекта показывать негде.
        if (grid.OwnerSchemaId is not null)
        {
            menu.Items.Add(new Separator());
            var show = new MenuItem { Header = Loc.S("GridShow3D"), IsCheckable = true, IsChecked = grid.Visible };
            show.Click += (_, _) => vm.SetCoordinateGridDisplay(grid, !grid.Visible, grid.DisplayLevelId);
            menu.Items.Add(show);
            if (grid.Levels.Count > 0)
            {
                var levels = new MenuItem { Header = Loc.S("GridDisplayLevel") };
                foreach (var (id, name) in new (Guid?, string)[] { (null, Loc.S("GridDisplayLevelLowest")) }
                             .Concat(grid.Levels.Select(l => ((Guid?)l.Id, l.Name))))
                {
                    var item = new MenuItem { Header = name.Replace("_", "__"), IsCheckable = true, IsChecked = grid.DisplayLevelId == id };
                    item.Click += (_, _) => vm.SetCoordinateGridDisplay(grid, grid.Visible, id);
                    levels.Items.Add(item);
                }
                menu.Items.Add(levels);
            }
        }
        menu.Items.Add(new Separator());
        Item(menu, "GridDelete", () => vm.DeleteCoordinateGrid(grid));
    }
}
