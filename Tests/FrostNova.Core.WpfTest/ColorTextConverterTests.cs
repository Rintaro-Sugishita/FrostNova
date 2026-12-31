using System.Windows.Media;
using FrostNova.Core.Wpf.Converters;

namespace FrostNova.Core.WpfTest
{
    /// <summary>
    /// Tests that colors survive a round trip through their text form.
    /// </summary>
    public class ColorTextConverterTests
    {
        [Theory]
        [InlineData(0xFF)]
        [InlineData(0x80)]
        [InlineData(0x00)]
        public void Color_RoundTripsWithAlpha(byte alpha)
        {
            var color = Color.FromArgb(alpha, 0x12, 0x34, 0x56);

            Assert.Equal(color, ColorTextConverter.ConvertBack(ColorTextConverter.Convert(color)));
        }
    }
}
