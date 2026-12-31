using System.Globalization;
using System.Windows.Data;

namespace FrostNova.Core.Wpf.Controls.Converters
{
    /// <summary>
    /// Converts a color component to text, and clamps typed text to the range of the component:
    /// 0-255 for <see cref="byte"/> and 0-1 for <see cref="float"/>.
    /// </summary>
    public class ColorComponentConverter : IValueConverter
    {
        /// <summary>Formats the component for display.</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is float number ? number.ToString("0.00", culture) : System.Convert.ToString(value, culture) ?? string.Empty;

        /// <summary>Parses the text. Text that is not a number becomes 0.</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            decimal.TryParse(value as string, NumberStyles.Number, culture, out var number);
            return targetType == typeof(float)
                ? (float)Math.Clamp(number, 0m, 1m)
                : (byte)Math.Clamp(number, 0m, 255m);
        }
    }
}
