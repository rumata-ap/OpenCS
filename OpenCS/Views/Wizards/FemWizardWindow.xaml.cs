using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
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
        vm.Confirm = text => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            == MessageBoxResult.Yes;
        Loaded += (_, _) =>
        {
            TagBox.Focus();
            TagBox.SelectAll();
        };
        // Enter в таблице (строки колонн, вершин, нагрузок), не обработанный ею самой, не нажимает «Создать»: иначе
        // Enter в последней строке создаёт схему и запускает расчёт
        AddHandler(KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == Key.Enter && IsInDataGrid(e.OriginalSource as DependencyObject)) e.Handled = true;
        }));
    }

    /// <summary>Элемент лежит в таблице (DataGrid) окна.</summary>
    internal static bool IsInDataGrid(DependencyObject? d)
    {
        for (; d != null; d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is DataGrid) return true;
        return false;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Enter в поле ввода фиксирует значение и переводит фокус в следующее поле (не на кнопку), а не нажимает «Создать».</summary>
    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not TextBox box || box.AcceptsReturn) return;
        BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
        if (box.TemplatedParent is ComboBox combo)
            BindingOperations.GetBindingExpression(combo, ComboBox.TextProperty)?.UpdateSource();
        // к следующему полю ввода: кнопки (удаление строки, «Добавить…») пропускаются — второй Enter не должен их нажать
        var start = box;
        for (int i = 0; i < 64; i++)
        {
            if (Keyboard.FocusedElement is not UIElement cur || !cur.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next))) break;
            var now = Keyboard.FocusedElement;
            if (ReferenceEquals(now, start) || now is not ButtonBase) break;
        }
        // следующее поле — сразу под замену: значение выделено, рамка фокуса толще (стиль окна)
        if (Keyboard.FocusedElement is TextBox next && !next.IsReadOnly) next.SelectAll();
        e.Handled = true;
    }
}
