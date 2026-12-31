using System.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// What Excel and LibreOffice do differently when they lay out a page. All numbers were measured in PDF files of
    /// Excel 2021 and LibreOffice 26.8 made from the same workbooks.
    /// </summary>
    internal abstract class LayoutRules
    {
        /// <summary>The size text really gets; printers have a limited resolution.</summary>
        public abstract double DeviceSize(double size);
        /// <summary>The room a glyph takes in a line.</summary>
        /// <param name="isSubstitute">Whether the font stands in for one that lacks the character.</param>
        public virtual double GlyphWidth(FontFace face, ushort glyph, double size, bool isSubstitute) => face.Advance(glyph) * size;
        public abstract double Above(FontFace face, double size);
        public abstract double Below(FontFace face, double size);
        public abstract double RaisedSize { get; }
        public abstract double RaisedBy { get; }
        public abstract double LoweredBy { get; }
        public abstract IEnumerable<(double below, double thickness)> Underline(bool isDouble);
        public abstract (double height, double thickness) Strike { get; }

        /// <summary>The width of a column in points, given its width in characters or null for the default.</summary>
        public abstract double ColumnWidth(double? characters);
        /// <summary>The width a column has on the screen, which drawings are placed by.</summary>
        public abstract double ScreenColumnWidth(double? characters);
        public abstract double RowHeight(double points);
        public abstract double DefaultRowHeight { get; }
        /// <summary>The size a row or column has on a scaled page.</summary>
        public abstract double Scaled(double size, double scale);
        /// <summary>Whether the height in the file is used although it was not set by hand.</summary>
        public abstract bool KeepsFittedHeights { get; }
        /// <summary>The height a row without one needs for some lines of text.</summary>
        public abstract double FittedHeight(IReadOnlyList<TextLine> lines, double largestSize, bool isWrapped);

        /// <summary>The space between the grid line and the text.</summary>
        public abstract double InsetLeft(FontFace face, double size, double scale);
        public abstract double InsetRight(FontFace face, double size, double scale);
        public abstract double InsetTop(double scale);
        public abstract double InsetBottom(double scale);
        /// <summary>Lines are drawn this far right of and below the edge between two cells.</summary>
        public abstract double LineOffset { get; }
        public abstract (double thickness, double[]? dashes) Border(BorderStyle style);
        public abstract double GridLine { get; }

        /// <summary>What row and column headings need beyond their text, and for the frame when they are centered.</summary>
        public abstract double HeadingExtra { get; }
        public abstract double HeadingFrame { get; }

        public abstract double HeaderDrop { get; }
        public abstract double FooterRise { get; }
        public abstract bool ScalesHeader { get; }
        /// <summary>Whether a tall header or footer takes space from the page.</summary>
        public abstract bool HeaderPushes { get; }
        public abstract bool SkipsBlankPages { get; }
        /// <summary>The space the last grid line of a page needs.</summary>
        public abstract double PageReserve { get; }
        public abstract (double width, double height) Paper(double width, double height);
        public abstract string TooWide(double width, double sign);
        public abstract HorizontalAlignment Upright(int rotation);

        /// <summary>Fonts tried first for characters the chosen one lacks.</summary>
        public abstract string[] Fallbacks { get; }
        /// <summary>Whether the font of a cell alone decides about the line height, not the ones that stand in for it.</summary>
        public abstract bool IgnoresFallbackHeight { get; }
        /// <summary>Whether a comma or full stop may stand out at the end of a line.</summary>
        public abstract bool HangsPunctuation { get; }
        /// <summary>Whether a line may end after a hyphen that a digit follows.</summary>
        public virtual bool BreaksBeforeDigits => false;
        /// <summary>The width of the row headings for some digits, at full size.</summary>
        public abstract double HeadingWidth(double digits);

        /// <summary>
        /// Where turned text starts: the baseline of its first line, as distances from the edge the text is put to
        /// (see <see cref="TurnedPlace"/>).
        /// </summary>
        public abstract TurnedPlace Turned(FontFace face, double size, double width, int lines, int rotation, double inset);

        protected static double Digit(FontFace face) => face.Advance(face.Glyph('0'));
    }

    /// <summary>The place of turned text in its cell.</summary>
    /// <param name="Left">From the left edge to the start of the baseline, for text put to the left.</param>
    /// <param name="Right">From the right edge back to the start of the baseline, for text put to the right.</param>
    /// <param name="Top">From the top edge down to the start of the baseline, for text put to the top.</param>
    /// <param name="Bottom">From the bottom edge up to the start of the baseline.</param>
    /// <param name="SlantedLeft">The same as Left for a cell with slanted borders, at the bottom edge.</param>
    /// <param name="SlantedRight">The same as Right for a cell with slanted borders, at the bottom edge.</param>
    internal readonly record struct TurnedPlace(double Left, double Right, double Top, double Bottom, double SlantedLeft, double SlantedRight);

    internal class ExcelRules : LayoutRules
    {
        // Excel lays pages out for the printer; PDF files use 600 dots per inch.
        private const double Dot = 72 / 600.0;

        /// <summary>
        /// Line heights by font: of the printer and of the screen as a factor of the size plus some dots, and the part
        /// below the baseline.
        /// </summary>
        private static readonly Dictionary<string, (double Factor, double Plus, double Below, double ScreenFactor, double ScreenPlus)> Measured = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Yu Gothic"] = (1.567, 9.4, 0.432, 1.608, 0.6),
            ["MS PGothic"] = (1, 10, 0.138, 1.151, 0.8),
            ["MS Gothic"] = (1, 10, 0.138, 1.151, 0.8),
            ["MS UI Gothic"] = (1, 10, 0.138, 1.151, 0.8),
            ["MS PMincho"] = (1, 10, 0.138, 1.151, 0.8),
            ["MS Mincho"] = (1, 10, 0.138, 1.151, 0.8),
            ["Calibri"] = (1.216, 8.7, 0.264, 1.271, 1.1),
            ["Meiryo"] = (1.555, 8.5, 0.497, 1.563, 1.4),
            ["Meiryo UI"] = (1.335, 7.8, 0.277, 1.352, 0.5),
            ["Arial"] = (1.163, 6.8, 0.222, 1.184, 1.9),
            ["BIZ UDPGothic"] = (1, 10, 0.119, 1.123, 0.9),
            ["BIZ UDGothic"] = (1, 10, 0.119, 1.123, 0.9),
            ["Segoe UI"] = (1.393, 9.3, 0.324, 1.377, 4),
            ["Times New Roman"] = (1.167, 8.9, 0.240, 1.247, 1.1),
        };

        /// <summary>The descent Excel notes in the file at 96 dots per inch; on finer screens it is larger.</summary>
        private static readonly Dictionary<string, double> UsualDescent = new(StringComparer.OrdinalIgnoreCase) { ["Yu Gothic"] = 0.4, ["MS PGothic"] = 0.15, ["Calibri"] = 0.25 };

        private readonly FontFace _normal;
        private readonly double _size, _printDigit, _screenDigit, _rowFactor, _defaultWidth;
        private readonly int _dpi;
        // The size of a dot of the screen in points.
        private protected double Pixel => 72.0 / _dpi;

        public ExcelRules(FontFace normal, double size, S.SheetFormatProperties? format, int? screenDpi)
        {
            (_normal, _size) = (normal, size);
            _printDigit = Math.Round(Digit(normal) * Math.Round(size / Dot));
            double height = format?.DefaultRowHeight?.Value ?? 0;
            // The default height in the file tells on which kind of screen the workbook was made.
            _dpi = screenDpi ?? (height > 0 && format?.CustomHeight?.Value != true
                ? new[] { 96, 120, 144, 168, 192, 240, 288 }.MinBy(d => Math.Abs(ScreenHeight(d) * 72 / d - height) + (d == 96 ? -0.05 : 0))
                : UsualDescent.TryGetValue(normal.Family, out var usual) && format?.DyDescent?.Value > usual * 1.4 ? 192 : 96);
            _rowFactor = LineDots(normal, Math.Round(size / Dot)) * Dot / (ScreenHeight(_dpi) * 72 / _dpi);
            DefaultRowHeight = height > 0 ? height : ScreenHeight(_dpi) * 72 / _dpi;
            double digit = Digit(normal) * size * _dpi / 72;
            _screenDigit = Math.Max(1, normal.Family.StartsWith("MS ") ? Math.Ceiling(digit) : Math.Round(digit));
            double pixels = Math.Ceiling(((format?.BaseColumnWidth?.Value ?? 8) * _screenDigit + 2 * Math.Ceiling(_screenDigit / 4) + 1) / 8) * 8;
            _defaultWidth = format?.DefaultColumnWidth?.Value ?? pixels / _screenDigit;
        }

        private protected static (double Factor, double Plus, double Below, double ScreenFactor, double ScreenPlus) Of(FontFace face)
        {
            if (Measured.TryGetValue(face.Family, out var known)) return known;
            double height = face.WinAscent + face.WinDescent + face.LineGap;
            return (height, 9, face.WinDescent + face.LineGap * 0.4, height, 1);
        }

        private static double LineDots(FontFace face, double em) => Math.Round(Of(face).Factor * em + Of(face).Plus);

        private double ScreenHeight(int dpi) => Math.Round(Of(_normal).ScreenFactor * Math.Round(_size * dpi / 72) + Of(_normal).ScreenPlus);

        public override double DeviceSize(double size) => Math.Max(1, Math.Round(size / Dot)) * Dot;
        public override double Below(FontFace face, double size) => Math.Round(Of(face).Below * size / Dot) * Dot;
        public override double Above(FontFace face, double size) => LineDots(face, size / Dot) * Dot - Below(face, size);
        public override double RaisedSize => 2 / 3.0;
        public override double RaisedBy => 0.5;
        public override double LoweredBy => 0.13;
        public override IEnumerable<(double below, double thickness)> Underline(bool isDouble) => isDouble ? [(0.125, 0.054), (0.234, 0.054)] : [(0.125, 0.054)];
        public override (double height, double thickness) Strike => (0.424, 0.054);

        public override double ColumnWidth(double? characters) => Math.Floor((characters ?? _defaultWidth) * _printDigit + 0.55) * Dot;
        public override double ScreenColumnWidth(double? characters) => Math.Round((characters ?? _defaultWidth) * _screenDigit) * 72 / _dpi;
        public override double RowHeight(double points) => Math.Round(points * _dpi / 72) * 72 / _dpi * _rowFactor;
        public override double DefaultRowHeight { get; }
        public override double Scaled(double size, double scale) => size <= 0 ? 0 : Math.Max(1, Math.Round(size * scale / Dot)) * Dot;
        public override bool KeepsFittedHeights => true;
        public override double FittedHeight(IReadOnlyList<TextLine> lines, double largestSize, bool isWrapped) => lines.Sum(l => l.Height);

        private static double Quarter(FontFace face, double size) => Math.Ceiling(Math.Round(Digit(face) * size / Dot) / 4) * Dot;
        public override double InsetLeft(FontFace face, double size, double scale) => Quarter(face, size) + 0.96;
        public override double InsetRight(FontFace face, double size, double scale) => Quarter(face, size);
        public override double InsetTop(double scale) => 0;
        public override double InsetBottom(double scale) => 0.54 * scale;
        public override double LineOffset => 0.48;
        public override double GridLine => 0.12;

        public override (double thickness, double[]? dashes) Border(BorderStyle style) => style switch
        {
            BorderStyle.Hair => (0.12, null),
            BorderStyle.Medium => (1.92, null),
            BorderStyle.Thick => (2.88, null),
            BorderStyle.Double => (2.88, null),
            BorderStyle.Dotted => (0.96, [0.96, 0.96]),
            BorderStyle.Dashed => (0.96, [2.88, 0.96]),
            BorderStyle.DashDot => (0.96, [8.64, 2.88, 2.88, 2.88]),
            BorderStyle.DashDotDot => (0.96, [8.64, 2.88, 2.88, 2.88, 2.88, 2.88]),
            BorderStyle.MediumDashed => (1.92, [8.64, 2.88]),
            BorderStyle.MediumDashDot => (1.92, [8.64, 2.88, 2.88, 2.88]),
            BorderStyle.MediumDashDotDot => (1.92, [8.64, 2.88, 2.88, 2.88, 2.88, 2.88]),
            _ => (0.96, null),
        };

        public override double HeadingExtra => 0.24;
        public override double HeadingFrame => 2.04;
        public override double HeaderDrop => 0;
        public override double FooterRise => 1.8;
        public override bool ScalesHeader => true;
        public override bool HeaderPushes => false;
        public override bool SkipsBlankPages => false;
        public override double PageReserve => 0.96;
        public override (double width, double height) Paper(double width, double height) => (Math.Round(width / Dot) * Dot, Math.Round(height / Dot) * Dot);
        public override string TooWide(double width, double sign) => new('#', Math.Max(1, (int)(width / sign + 0.001)));
        // Text that was turned upwards all the way or downwards is put to the right.
        public override HorizontalAlignment Upright(int rotation) => rotation is 90 or < 0 and > -90 ? HorizontalAlignment.Right : HorizontalAlignment.Left;

        // Windows puts MS Gothic in for Western fonts; the line height stays that of the font asked for.
        public override string[] Fallbacks => ["MS Gothic", "MS PGothic"];
        public override bool IgnoresFallbackHeight => true;
        public override bool HangsPunctuation => false;
        public override bool BreaksBeforeDigits => true;
        public override double HeadingWidth(double digits) => digits + 4 + HeadingExtra;

        public override TurnedPlace Turned(FontFace face, double size, double width, int lines, int rotation, double inset)
        {
            double angle = Math.Abs(rotation) * Math.PI / 180, sin = Math.Sin(angle), cos = Math.Cos(angle);
            double above = Above(face, size), below = Below(face, size), line = above + below, more = (lines - 1) * line, along = width * sin, across = width * cos;
            double box = along + (0.915 * line + more) * cos + 3.4, low = 0.9 * cos - 0.5;
            if (rotation == 90) return new(above + 0.2 + inset - 2.5, below + 3.2 + more + inset - 2.5, box - 0.3, 0.5, 0, 0);
            if (rotation == -90) return new(below + 0.7 + more + inset - 2.5, above + 2.6 + inset - 2.5, 2.5, along + 1, 0, 0);
            if (rotation > 0)
            {
                double right = 1.1 + (below - 0.9) * sin + more * sin;
                return new(inset + (above + 1) * sin, right + across, box + low, more * cos - low, (line + 0.2) / sin, right);
            }
            return new(inset + more * sin, 1.5 + (line - 0.6) * sin + across, box - along + low, along + more * cos - low, inset - across + more / sin, (line + 0.5) / sin + across);
        }
    }

    /// <summary>
    /// Excel's window at 100 %: the sizes are those of the screen instead of the printer. In cells, letters and the space
    /// each takes are whole pixels, which decides where lines break; shapes and charts are set exactly.
    /// </summary>
    internal sealed class ScreenRules(FontFace normal, double size, S.SheetFormatProperties? format, int? screenDpi, bool isExact = false) : ExcelRules(normal, size, format, screenDpi)
    {
        // The distance of two lines in pixels for letters of 8 to 64 pixels, measured in Excel. Hints make it irregular.
        private static readonly Dictionary<string, int[]> LinePixels = new (string[] fonts, int[] pixels)[]
        {
            (["Yu Gothic"], [13, 15, 16, 17, 21, 22, 23, 25, 26, 27, 30, 32, 33, 34, 36, 37, 40, 42, 43, 44, 45, 47, 48, 51, 53, 54, 55, 57, 58, 59, 60, 62, 65, 66, 68, 69, 70, 72, 73, 76, 78, 79, 80, 81, 83, 86, 87, 89, 90, 91, 93, 96, 97, 98, 100, 101, 102]),
            (["MS PGothic", "MS Gothic", "MS UI Gothic", "MS PMincho", "MS Mincho"], [12, 13, 14, 14, 15, 16, 17, 18, 19, 20, 22, 23, 24, 25, 26, 27, 28, 30, 31, 32, 33, 34, 35, 36, 38, 39, 40, 41, 42, 43, 44, 45, 47, 48, 49, 50, 51, 52, 53, 55, 56, 57, 58, 59, 60, 61, 63, 64, 65, 66, 67, 68, 69, 71, 72, 73, 74]),
            (["Calibri"], [11, 12, 14, 15, 16, 17, 19, 20, 21, 23, 24, 25, 26, 28, 29, 30, 31, 33, 34, 35, 37, 38, 39, 40, 42, 43, 44, 45, 47, 48, 49, 50, 52, 53, 54, 56, 57, 58, 59, 61, 62, 63, 64, 66, 67, 68, 70, 71, 72, 73, 75, 76, 77, 78, 80, 81, 82]),
            (["Meiryo"], [13, 16, 17, 19, 20, 22, 23, 25, 26, 27, 29, 30, 32, 33, 35, 36, 38, 41, 42, 44, 45, 47, 48, 50, 51, 53, 54, 55, 57, 58, 60, 61, 63, 64, 67, 69, 70, 72, 73, 75, 76, 78, 79, 80, 82, 83, 85, 86, 88, 89, 91, 94, 95, 97, 98, 100, 101]),
            (["Meiryo UI"], [11, 14, 15, 16, 16, 19, 20, 21, 22, 24, 25, 26, 27, 28, 30, 31, 32, 35, 36, 38, 39, 40, 41, 43, 44, 45, 46, 47, 49, 50, 51, 52, 53, 55, 58, 59, 60, 61, 63, 64, 65, 66, 68, 69, 70, 71, 72, 74, 75, 76, 77, 80, 82, 83, 84, 85, 86]),
            (["Arial"], [11, 13, 14, 15, 16, 17, 18, 19, 20, 22, 23, 24, 25, 27, 28, 29, 31, 31, 33, 34, 35, 36, 38, 39, 40, 41, 42, 44, 45, 46, 48, 49, 50, 51, 52, 54, 55, 56, 57, 58, 59, 61, 62, 63, 65, 66, 67, 68, 70, 71, 72, 73, 74, 75, 76, 78, 79]),
            (["BIZ UDPGothic", "BIZ UDGothic"], [12, 13, 14, 15, 16, 16, 17, 18, 19, 20, 21, 22, 23, 25, 26, 27, 28, 29, 30, 31, 32, 33, 35, 36, 37, 38, 39, 40, 41, 42, 44, 45, 46, 47, 48, 49, 50, 51, 53, 54, 55, 56, 57, 58, 59, 60, 61, 63, 64, 65, 66, 67, 68, 69, 70, 72, 73]),
            (["Segoe UI"], [13, 14, 13, 14, 16, 19, 21, 22, 23, 25, 28, 27, 32, 34, 33, 34, 35, 39, 40, 41, 42, 44, 45, 46, 50, 49, 50, 51, 52, 54, 55, 56, 58, 59, 62, 64, 65, 66, 67, 66, 70, 71, 72, 73, 75, 76, 77, 80, 79, 81, 82, 83, 87, 88, 91, 92, 92]),
            (["Times New Roman"], [11, 14, 13, 15, 16, 17, 18, 20, 21, 22, 23, 25, 26, 27, 28, 30, 31, 32, 33, 35, 36, 37, 38, 39, 41, 42, 43, 44, 46, 47, 48, 49, 51, 52, 53, 54, 56, 57, 58, 59, 61, 62, 63, 64, 66, 67, 68, 69, 71, 72, 73, 76, 77, 79, 80, 81, 82]),
            (["Yu Mincho"], [13, 15, 16, 17, 21, 22, 23, 24, 26, 27, 30, 32, 33, 34, 35, 37, 40, 41, 43, 44, 45, 46, 48, 51, 52, 54, 55, 56, 58, 61, 62, 63, 65, 66, 67, 71, 72, 73, 74, 76, 77, 78, 82, 83, 84, 85, 87, 88, 91, 93, 94, 95, 97, 98, 101, 102, 104]),
            (["Verdana"], [11, 14, 13, 14, 15, 17, 18, 19, 20, 21, 23, 24, 27, 26, 27, 29, 30, 33, 34, 33, 35, 36, 37, 40, 39, 41, 42, 43, 46, 47, 47, 48, 49, 50, 53, 53, 54, 55, 56, 59, 61, 60, 61, 62, 63, 67, 66, 67, 68, 69, 73, 74, 75, 74, 75, 77, 80]),
            (["Tahoma"], [11, 12, 13, 14, 15, 17, 18, 19, 20, 22, 23, 24, 25, 26, 28, 29, 30, 31, 32, 34, 35, 36, 37, 38, 40, 41, 42, 43, 44, 46, 47, 48, 49, 50, 52, 53, 54, 55, 57, 58, 59, 60, 61, 63, 64, 65, 66, 67, 69, 70, 71, 72, 73, 75, 76, 77, 78]),
            (["Cambria"], [11, 12, 13, 14, 16, 17, 18, 19, 21, 22, 23, 24, 25, 27, 28, 29, 30, 32, 33, 34, 35, 36, 38, 39, 40, 41, 43, 44, 45, 46, 47, 49, 50, 51, 52, 54, 55, 56, 57, 58, 60, 61, 62, 63, 65, 66, 67, 68, 69, 71, 72, 73, 74, 76, 77, 78, 79]),
            (["Aptos Narrow"], [11, 12, 14, 15, 16, 18, 19, 20, 21, 23, 24, 25, 26, 28, 29, 30, 32, 33, 34, 35, 37, 38, 39, 41, 42, 43, 44, 46, 47, 48, 49, 51, 52, 53, 55, 56, 57, 58, 60, 61, 62, 63, 65, 66, 69, 71, 72, 73, 74, 76, 77, 78, 79, 81, 82, 83, 85]),
        }.SelectMany(l => l.fonts.Select(f => (f, l.pixels))).ToDictionary(l => l.f, l => l.pixels, StringComparer.OrdinalIgnoreCase);

        private double Snap(double size) => Math.Round(size / Pixel, MidpointRounding.AwayFromZero) * Pixel;

        public override double DeviceSize(double size) => isExact ? size : Math.Max(Pixel, Snap(size));
        public override double GlyphWidth(FontFace face, ushort glyph, double size, bool isSubstitute)
        {
            if (isExact) return base.GlyphWidth(face, glyph, size, isSubstitute);
            int height = (int)Math.Round(size / Pixel);
            // Windows takes a larger MS Gothic beside Western letters of 13 pixels.
            if (isSubstitute && height == 13 && face.Family == "MS Gothic") height = 16;
            return face.PixelAdvance(glyph, height) * Pixel;
        }
        public override double Above(FontFace face, double size) => ScreenLine(face, size) - Below(face, size);
        public override double Below(FontFace face, double size) => isExact ? Of(face).Below * size : Snap(Of(face).Below * size);
        private double ScreenLine(FontFace face, double size)
        {
            if (isExact) return Of(face).ScreenFactor * size + Of(face).ScreenPlus * 0.75;
            int height = (int)Math.Round(size / Pixel);
            return height is >= 8 and <= 64 && LinePixels.TryGetValue(face.Family, out var pixels) ? pixels[height - 8] * Pixel : Snap(Of(face).ScreenFactor * size + Of(face).ScreenPlus * Pixel);
        }

        public override double ColumnWidth(double? characters) => ScreenColumnWidth(characters);
        public override double RowHeight(double points) => Math.Round(points / Pixel) * Pixel;
        public override double Scaled(double size, double scale) => size * scale;

        // A quarter of a digit on both sides, and the line on the right.
        private double Quarter(FontFace face, double size) => Math.Ceiling(Math.Round(Digit(face) * size / Pixel, MidpointRounding.AwayFromZero) / 4) * Pixel;
        public override double InsetLeft(FontFace face, double size, double scale) => Quarter(face, size) + Pixel;
        public override double InsetRight(FontFace face, double size, double scale) => Quarter(face, size);
        public override double InsetBottom(double scale) => 0.75 * scale;
        public override double LineOffset => 0;
        public override double GridLine => 0.75;

        public override (double thickness, double[]? dashes) Border(BorderStyle style)
        {
            const double p = 0.75;
            return style switch
            {
                BorderStyle.Hair => (p, [p, p]),
                BorderStyle.Medium => (2 * p, null),
                BorderStyle.Thick or BorderStyle.Double => (3 * p, null),
                BorderStyle.Dotted => (p, [2 * p, 2 * p]),
                BorderStyle.Dashed => (p, [3 * p, p]),
                BorderStyle.DashDot => (p, [9 * p, 3 * p, 3 * p, 3 * p]),
                BorderStyle.DashDotDot => (p, [9 * p, 3 * p, 3 * p, 3 * p, 3 * p, 3 * p]),
                BorderStyle.MediumDashed => (2 * p, [9 * p, 3 * p]),
                BorderStyle.MediumDashDot => (2 * p, [9 * p, 3 * p, 3 * p, 3 * p]),
                BorderStyle.MediumDashDotDot => (2 * p, [9 * p, 3 * p, 3 * p, 3 * p, 3 * p, 3 * p]),
                _ => (p, null),
            };
        }
    }

    internal sealed class LibreOfficeRules : LayoutRules
    {
        private const double Margin = 1; // 0.35 mm around the text of a cell

        private readonly double _digit, _defaultWidth;

        public LibreOfficeRules(FontFace normal, double size, S.SheetFormatProperties? format)
        {
            _digit = Math.Floor(Digit(normal) * size * 20 + 0.49) / 20;
            _defaultWidth = format?.DefaultColumnWidth?.Value is { } width ? width * _digit : (format?.BaseColumnWidth?.Value ?? 8) * _digit + 1.89;
            DefaultRowHeight = Floor(format?.DefaultRowHeight?.Value ?? 15);
        }

        // Heights are cut down to whole pixels of a usual screen.
        private static double Floor(double points) => Math.Floor(points / 0.75 + 0.001) * 0.75;

        public override double DeviceSize(double size) => size;
        public override double Above(FontFace face, double size) => (face.HheaAscent + face.HheaDescent > 0 ? face.HheaAscent : face.WinAscent) * size;
        public override double Below(FontFace face, double size) => (face.HheaAscent + face.HheaDescent > 0 ? face.HheaDescent : face.WinDescent) * size;
        public override double RaisedSize => 0.58;
        public override double RaisedBy => 0.33;
        public override double LoweredBy => 0.33;
        public override IEnumerable<(double below, double thickness)> Underline(bool isDouble) => isDouble ? [(0.101, 0.036), (0.209, 0.036)] : [(0.136, 0.054)];
        public override (double height, double thickness) Strike => (0.392, 0.054);

        public override double ColumnWidth(double? characters) => characters is { } c ? c * _digit : _defaultWidth;
        public override double ScreenColumnWidth(double? characters) => ColumnWidth(characters);
        public override double RowHeight(double points) => Floor(points) * 0.9994;
        public override double DefaultRowHeight { get; }
        public override double Scaled(double size, double scale) => size * scale;
        public override bool KeepsFittedHeights => false;

        public override double FittedHeight(IReadOnlyList<TextLine> lines, double largestSize, bool isWrapped)
            => Math.Max(largestSize * 1.18 + 0.8, lines.Count == 0 ? 0 : lines.Sum(l => l.Height) + 1.45);

        public override double InsetLeft(FontFace face, double size, double scale) => Margin * scale;
        public override double InsetRight(FontFace face, double size, double scale) => Margin * scale;
        public override double InsetTop(double scale) => Margin * scale;
        public override double InsetBottom(double scale) => Margin * scale;
        public override double LineOffset => 0;
        public override double GridLine => 0.1;

        public override (double thickness, double[]? dashes) Border(BorderStyle style) => style switch
        {
            BorderStyle.Hair => (0.1, null),
            BorderStyle.Medium => (1.75, null),
            BorderStyle.Thick => (2.5, null),
            BorderStyle.Double => (1.75, null),
            BorderStyle.Dotted => (0.75, [0.75, 1.5]),
            BorderStyle.Dashed => (0.75, [2.25, 0.75]),
            BorderStyle.DashDot => (0.75, [6, 2.25, 2.25, 2.25]),
            BorderStyle.DashDotDot => (0.75, [6, 2.25, 2.25, 2.25, 2.25, 2.25]),
            BorderStyle.MediumDashed => (1.75, [7, 2.6]),
            BorderStyle.MediumDashDot => (1.75, [7, 2.6, 2.6, 2.6]),
            BorderStyle.MediumDashDotDot => (1.75, [7, 2.6, 2.6, 2.6, 2.6, 2.6]),
            _ => (0.75, null),
        };

        public override double HeadingExtra => 0;
        public override double HeadingFrame => 0;
        public override double HeaderDrop => 0;
        public override double FooterRise => 0;
        public override bool ScalesHeader => false;
        public override bool HeaderPushes => true;
        public override bool SkipsBlankPages => true;
        public override double PageReserve => 0;
        public override (double width, double height) Paper(double width, double height) => (width, height);
        public override string TooWide(double width, double sign) => "###";
        public override HorizontalAlignment Upright(int rotation) => rotation is 90 or < 0 and > -90 ? HorizontalAlignment.Right : HorizontalAlignment.Left;

        public override string[] Fallbacks => ["Noto Sans JP", "Noto Sans CJK JP"];
        public override bool IgnoresFallbackHeight => false;
        public override bool HangsPunctuation => true;
        public override double HeadingWidth(double digits) => 28;

        public override TurnedPlace Turned(FontFace face, double size, double width, int lines, int rotation, double inset)
        {
            double angle = Math.Abs(rotation) * Math.PI / 180, sin = Math.Sin(angle), cos = Math.Cos(angle);
            double above = Above(face, size), below = Below(face, size), line = above + below, more = (lines - 1) * line, along = width * sin, across = width * cos;
            if (rotation == 90) return new(inset + above, inset + below + more + 2, 1 + along, 1, 0, 0);
            if (rotation == -90) return new(inset + below + more, inset + above + 2, 1, 1 + along, 0, 0);
            double low = 1 + below * cos + more * cos;
            return rotation > 0
                ? new(inset + above * sin, inset + (below + more) * sin + across, 1 + along + above * cos, low, above / sin + 0.2, (below + more) / sin + 2)
                : new(inset + (below + more) * sin, inset + above * sin + across, 1 + above * cos, low + along, (below + more) / sin - across + 1, above / sin + across);
        }
    }
}
