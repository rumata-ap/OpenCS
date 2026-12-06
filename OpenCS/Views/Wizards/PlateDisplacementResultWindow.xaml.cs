using System.Windows;
using OpenCS.Services;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>Модальный диалог «Смещения из результата»: «Взять» читает точки и закрывает с true (пусто — замечание, окно открыто).</summary>
public partial class PlateDisplacementResultWindow : Window
{
    readonly PlateDisplacementResultVM _vm;

    public PlateDisplacementResultWindow(PlateDisplacementResultVM vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
    }

    /// <summary>Взятые точки; null — отмена.</summary>
    public FemDisplacementTable? Table { get; private set; }

    void Take_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Take() is not { } table) return;
        Table = table;
        DialogResult = true;
    }
}
