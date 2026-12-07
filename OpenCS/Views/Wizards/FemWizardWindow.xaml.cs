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

    /// <summary>Что делает Enter в окне мастера.</summary>
    internal enum EnterAction
    {
        /// <summary>Не трогать: обработает сам элемент (кнопка, таблица, многострочное поле, открытый список).</summary>
        Pass,
        /// <summary>Зафиксировать значение и перейти к следующему полю.</summary>
        NextField,
        /// <summary>«Создать» (Ctrl+Enter).</summary>
        Create,
    }

    /// <summary>
    /// Ctrl+Enter — «Создать» из любого места; Enter в поле (текст, список, флажок…) — к следующему полю, чтобы «Создать»
    /// (IsDefault) не нажималось случайно (схема создаётся и считается); кнопки, таблицы, многострочные поля и открытый
    /// список Enter обрабатывают сами.
    /// </summary>
    internal static EnterAction ClassifyEnter(DependencyObject? source, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Control) != 0) return EnterAction.Create;
        // Кнопка — нажимается сама; флажок и переключатель (тоже ButtonBase) — поля.
        if (source is TextBox { AcceptsReturn: true } or Button or RepeatButton || IsInDataGrid(source)) return EnterAction.Pass;
        for (var d = source; d != null; d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ComboBox { IsDropDownOpen: true }) return EnterAction.Pass;
        return EnterAction.NextField;
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var action = ClassifyEnter(e.OriginalSource as DependencyObject, Keyboard.Modifiers);
        if (action == EnterAction.Pass) return;
        // Значение поля — в модель сразу (у привязок с задержкой — тоже).
        if (e.OriginalSource is TextBox box)
        {
            BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
            if (box.TemplatedParent is ComboBox combo)
                BindingOperations.GetBindingExpression(combo, ComboBox.TextProperty)?.UpdateSource();
        }
        e.Handled = true;
        if (action == EnterAction.Create)
        {
            if (DataContext is FemWizardWindowVM vm && vm.CreateCommand.CanExecute(null)) vm.CreateCommand.Execute(null);
            return;
        }
        // к следующему полю ввода: кнопки (удаление строки, «Добавить…») пропускаются — второй Enter не должен их нажать
        var start = Keyboard.FocusedElement;
        for (int i = 0; i < 64; i++)
        {
            if (Keyboard.FocusedElement is not UIElement cur || !cur.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next))) break;
            var now = Keyboard.FocusedElement;
            if (ReferenceEquals(now, start) || now is not ButtonBase) break;
        }
        // следующее поле — сразу под замену: значение выделено, рамка фокуса толще (стиль окна)
        if (Keyboard.FocusedElement is TextBox next && !next.IsReadOnly) next.SelectAll();
    }
}
