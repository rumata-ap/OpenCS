using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace OpenCS.Views.Ground;

/// <summary>Вспомогательный коммит активных редактируемых ячеек DataGrid перед сохранением/пересчётом.</summary>
internal static class GroundGridHelper
{
    public static void CommitEdits(params DataGrid?[] grids)
    {
        if (Keyboard.FocusedElement is TextBox tb)
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        foreach (var g in grids)
        {
            if (g is null) continue;
            g.CommitEdit(DataGridEditingUnit.Cell, true);
            g.CommitEdit(DataGridEditingUnit.Row, true);
        }
    }

    /// <summary>Принудительно отправляет текущее значение из элемента редактирования ячейки в источник привязки.</summary>
    public static void FlushEditingElement(FrameworkElement? editingElement)
    {
        if (editingElement is TextBox tb)
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        else if (editingElement is Selector sel)
            sel.GetBindingExpression(Selector.SelectedValueProperty)?.UpdateSource();
    }

    /// <summary>Безопасно обновляет представление DataGrid, не бросая InvalidOperationException во время EditItem/AddNew.</summary>
    public static void SafeRefresh(DataGrid? grid)
    {
        if (grid is null) return;
        CommitEdits(grid);
        if (grid.Items is IEditableCollectionView view)
        {
            if (view.IsEditingItem)
            {
                try { view.CommitEdit(); }
                catch (InvalidOperationException) { }
            }
            if (view.IsEditingItem || view.IsAddingNew)
                return;
        }
        grid.Items.Refresh();
    }
}
