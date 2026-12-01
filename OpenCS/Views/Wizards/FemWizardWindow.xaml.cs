using System.Windows;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>
/// Немодальное окно «Мастер схемы»: параметры слева, живой эскиз и загружения справа. Закрытие и «Отмена» — без
/// вопросов (параметры запоминаются только при «Создать»); после создания окно закрывается, результат обрабатывает
/// подписчик <see cref="FemWizardWindowVM.Created"/>.
/// </summary>
public partial class FemWizardWindow : Window
{
    public FemWizardWindow(FemWizardWindowVM vm)
    {
        InitializeComponent();
        DataContext = vm;
        vm.Created += _ => Close();
        Loaded += (_, _) =>
        {
            TagBox.Focus();
            TagBox.SelectAll();
        };
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
