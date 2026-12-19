using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenCS.Views.Ground;

/// <summary>Преобразует hex-строку цвета #RRGGBB в <see cref="SolidColorBrush"/> для свотчей ИГЭ и бейджей.</summary>
public sealed class GroundHexToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string s && !string.IsNullOrWhiteSpace(s))
        {
            try
            {
                return (SolidColorBrush)new BrushConverter().ConvertFromString(s)!;
            }
            catch
            {
                return Brushes.Tan;
            }
        }
        return Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
