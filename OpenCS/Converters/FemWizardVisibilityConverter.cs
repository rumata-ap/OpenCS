using System.Globalization;
using System.Windows;
using System.Windows.Data;
using CScore.Fem;

namespace OpenCS.Converters;

/// <summary>Видимость пункта меню только у схемы, созданной мастером (<see cref="FemSchema.WizardKind"/> задан).</summary>
public sealed class FemWizardVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is FemSchema { WizardKind: not null, WizardParamsJson: not null } ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
