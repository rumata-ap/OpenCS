using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenCS.ViewModels.Wizards;

namespace OpenCS.Views.Wizards;

/// <summary>
/// Модальный диалог «Контур плиты из DXF»: «Применить» закрывает с true. Фокус при открытии — на «Применить» (в свежем
/// окне первый щелчок по кнопке терялся на уходе фокуса из таблицы слоёв); Enter применяет и из таблицы слоёв — таблица
/// иначе забирает его себе (переход на следующую строку), кроме открытого списка роли.
/// </summary>
public partial class PlateDxfImportWindow : Window
{
    public PlateDxfImportWindow(PlateDxfImportVM vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += (_, _) => ApplyButton.Focus();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not PlateDxfImportVM { CanApply: true }) return;
        // открытый список роли: Enter выбирает пункт (фокус — на пункте во всплывающем окне или на самом списке)
        if (Keyboard.FocusedElement is ComboBoxItem || Keyboard.FocusedElement is DependencyObject d && FindParent<ComboBox>(d) is { IsDropDownOpen: true })
            return;
        e.Handled = true;
        DialogResult = true;
    }

    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p != null;
             p = (p is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(p) : null) ?? LogicalTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
