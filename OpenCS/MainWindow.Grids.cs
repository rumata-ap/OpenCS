using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CScore.Grids;
using OpenCS.Views;

namespace OpenCS
{
   /// <summary>Меню, выбор и двойной щелчок узлов «Сетки осей» обоих деревьев.</summary>
   public partial class MainWindow
   {
      void CoordinateGridItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
      {
         if (sender is not FrameworkElement { ContextMenu: { } menu, DataContext: { } data }) return;
         CoordinateGridMenus.Fill(menu, data, vm);
         e.Handled = menu.Items.Count == 0;
      }

      /// <summary>Страница выбранной в дереве сетки: сводка и сетка в 3D.</summary>
      void ShowCoordinateGridPage(CoordinateGrid grid)
      {
         string owner = grid.OwnerSchemaId is { } id
            ? vm.FemSchemas.FirstOrDefault(s => s.Id == id)?.Tag ?? ""
            : Utilites.Loc.S("GridOwnerProject");
         vm.CurrentPage = new CoordinateGridPage(grid, owner, vm);
      }

      void CoordinateGridItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
      {
         if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: CoordinateGrid grid }) return;
         e.Handled = true;
         // Окно — после обработки щелчка, иначе дерево доберёт нажатие уже под диалогом.
         Dispatcher.BeginInvoke(() => vm.EditCoordinateGrid(grid));
      }
   }
}
