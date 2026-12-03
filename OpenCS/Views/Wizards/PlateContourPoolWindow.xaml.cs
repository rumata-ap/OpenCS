using System.Windows;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>Модальный диалог «Контур плиты из пула контуров»: «Применить» закрывает с true.</summary>
public partial class PlateContourPoolWindow : Window
{
    public PlateContourPoolWindow(PlateContourPoolVM vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
