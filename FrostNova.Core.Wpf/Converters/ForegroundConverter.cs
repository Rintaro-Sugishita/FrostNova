using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Media;

namespace FrostNova.Core.Wpf.Converters
{
    public class ForegroundConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is SolidColorBrush brush)
            {
                Color background = brush.Color;
return                Convert(background);
            }
            else if (value is Color color)
            {
                return Convert(color);
            }
                return Colors.Black;
        }


        /// <summary>
        /// 地の色の上に置く文字色として、黒と白のうちコントラストが高いほうを返す。
        /// </summary>
        /// <remarks>
        /// WCAG 2.x の相対輝度とコントラスト比で決める。
        /// 単純な明度(R*0.299+G*0.587+B*0.114)としきい値だと、
        /// シアン(#00F0EA)のように目には十分明るい色が「暗い」と判定されて白文字になり、読めなくなる。
        /// </remarks>
        public static Color Convert(Color background)
        {
            double luminance = RelativeLuminance(background);

            // コントラスト比 = (明るいほう + 0.05) / (暗いほう + 0.05)
            double againstWhite = 1.05 / (luminance + 0.05);
            double againstBlack = (luminance + 0.05) / 0.05;

            return againstWhite > againstBlack ? Colors.White : Colors.Black;
        }

        /// <summary>WCAG の相対輝度（0=黒, 1=白）。</summary>
        private static double RelativeLuminance(Color color)
        {
            return (0.2126 * ToLinear(color.R))
                 + (0.7152 * ToLinear(color.G))
                 + (0.0722 * ToLinear(color.B));
        }

        /// <summary>sRGB の 0-255 をガンマを外した 0-1 に直す。</summary>
        private static double ToLinear(byte channel)
        {
            double v = channel / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
