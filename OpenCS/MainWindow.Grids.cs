using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CScore.Grids;
using OpenCS.Views;

namespace OpenCS
{
   /// <summary>Меню и двойной щелчок узлов «Сетки осей» обоих деревьев.</summary>
   public partial class MainWindow
   {
      void CoordinateGridItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
      {
         if (sender is not FrameworkElement { ContextMenu: { } menu, DataContext: { } data }) return;
         CoordinateGridMenus.Fill(menu, data, vm);
         e.Handled = menu.Items.Count == 0;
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
