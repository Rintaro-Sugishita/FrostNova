using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FrostNova.Core.Wpf.Controls.Converters
{
    /// <summary>Shows a number with group separators and the decimals it has, and reads such a text back.</summary>
    internal sealed class NumberTextConverter : IValueConverter
    {
        public static readonly NumberTextConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is decimal number ? number.ToString("N" + number.Scale, culture) : string.Empty;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => decimal.TryParse(value as string, NumberStyles.Number, culture, out var number) ? number : DependencyProperty.UnsetValue;
    }
}
