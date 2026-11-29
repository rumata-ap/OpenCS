using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenCS.ViewModels;
using OpenCS.Views;

namespace OpenCS
{
   /// <summary>Меню и двойной щелчок узла «Узлы продавливания».</summary>
   public partial class MainWindow
   {
      void PunchingJointItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
      {
         if (sender is not FrameworkElement { ContextMenu: { } menu, DataContext: { } data }) return;
         PunchingJointMenus.Fill(menu, data, vm);
         e.Handled = menu.Items.Count == 0;
      }

      void PunchingJointItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
      {
         if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: PunchingJointItem item }) return;
         e.Handled = true;
         // Окно — после обработки щелчка, иначе дерево доберёт нажатие уже под диалогом.
         Dispatcher.BeginInvoke(() => vm.EditPunchingJoint(item.Joint));
      }
   }
}
