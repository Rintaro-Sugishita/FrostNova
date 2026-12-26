using System.Drawing;
using System.Globalization;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork.Internal.Signing
{
    /// <summary>Draws signature lines the way Excel does.</summary>
    internal static class SignatureLinePainter
    {
        /// <param name="Signer">The name in the certificate, or null while the line is not signed.</param>
        internal sealed record Content(SignatureLineOptions Line, string? Signer = null, string? Text = null, byte[]? Image = null, DateTimeOffset? Time = null, bool IsInvalid = false);

        private static string Local(string english, string japanese) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? japanese : english;

        public static void Draw(PrintPage page, Typesetter type, Content content, double x, double y, double width, double height)
        {
            // Excel divides the picture into 512 x 256 units.
            double unit = Math.Min(width / 512, height / 256) / type.Scale, sx = width / 512, sy = height / 256;
            void Write(string text, double left, double baseline, double size, double room, Color color, bool isAtRight = false)
            {
                if (text.Length == 0) return;
                var format = new TextFormat("Meiryo UI", size * unit, false, false, color);
                double wide = type.WidthOf(text, format);
                if (wide > room * sx) format = format with { Size = format.Size * room * sx / wide };
                foreach (var line in type.Lines([new StyledText(text, format)]).Take(1)) type.Draw(page, line, x + left * sx + (isAtRight ? room * sx - line.Width : 0), y + baseline * sy);
            }
            page.Fill(x, y, x + width, y + height, Color.White);
            page.Fill(x, y + 132 * sy, x + width, y + 134 * sy, Color.Black);
            Write("X", 21, 128, 32, 40, Color.Black);
            if (content.IsInvalid) Write(Local("Invalid signature", "無効な署名"), 21, 34, 24, 300, Color.Red);
            if (content.Time is { } time && content.Line.ShowsDate) Write(time.LocalDateTime.ToString("d", CultureInfo.CurrentCulture), 331, 34, 24, 160, Color.Black, isAtRight: true);
            if (content.Image != null)
            {
                var image = Bitmap.Read(content.Image);
                double scale = Math.Min(408 * sx / image.Width, 76 * sy / image.Height);
                page.Items.Add(new ImageItem(image, x + 83 * sx, y + 131 * sy - image.Height * scale, image.Width * scale, image.Height * scale));
            }
            else if (content.Text != null) Write(content.Text, 83, 122, 48, 408, Color.Black);
            var below = new[] { content.Line.SignerName, content.Line.SignerTitle, content.Signer == null ? "" : Local("Signed by: ", "署名者: ") + content.Signer };
            int position = 0;
            foreach (var text in below.Where(t => t.Length > 0)) Write(text, 41, 167 + 38 * position++, 24, 450, Color.Black);
        }

        public static byte[] ToPng(Content content, double width, double height)
        {
            var fonts = new FontCatalog([]);
            var type = new Typesetter(fonts, new ScreenRules(fonts.Find("Meiryo UI", false, false).Face, 9, null, null, isExact: true), 1);
            var page = new PrintPage(width, height);
            Draw(page, type, content, 0, 0, width, height);
            const double scale = 4;
            int wide = Math.Max(1, (int)Math.Round(width * scale)), high = Math.Max(1, (int)Math.Round(height * scale));
            using var stream = new MemoryStream();
            ImageWriter.WritePng(stream, Raster.Draw(page, 0, 0, wide, high, scale, Color.White, _ => { }), wide, high, 72 * scale);
            return stream.ToArray();
        }
    }
}
