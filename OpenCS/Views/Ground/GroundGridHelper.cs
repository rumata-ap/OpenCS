using System.Windows.Controls;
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
}
