using System.Windows;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>Модальный диалог «Контур плиты из DXF»: «Применить» закрывает с true.</summary>
public partial class PlateDxfImportWindow : Window
{
    public PlateDxfImportWindow(PlateDxfImportVM vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
