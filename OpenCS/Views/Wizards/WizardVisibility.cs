using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OpenCS.Views.Wizards;

/// <summary>Видимость полей окна мастера по нескольким флажкам.</summary>
public static class WizardVisibility
{
    /// <summary>Все значения — true → Visible, иначе Collapsed.</summary>
    public static IMultiValueConverter AllTrue { get; } = new AllTrueConverter();

    /// <summary>Непустая строка → Visible, null и «» → Collapsed (строки ошибок под полями).</summary>
    public static IValueConverter NotEmpty { get; } = new NotEmptyConverter();

    /// <summary>Не null → true (доступность полей выбранного элемента).</summary>
    public static IValueConverter NotNull { get; } = new NotNullConverter();

    sealed class NotNullConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value != null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    sealed class NotEmptyConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
            string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    sealed class AllTrueConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values.All(v => v is true) ? Visibility.Visible : Visibility.Collapsed;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
