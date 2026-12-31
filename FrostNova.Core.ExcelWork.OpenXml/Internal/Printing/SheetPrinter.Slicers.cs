using DocumentFormat.OpenXml;
using System.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed partial class SheetPrinter
    {
        /// <summary>How a button looks. The second color is that of the bottom, when the fill changes from top to bottom.</summary>
        private sealed record ButtonLook(Color? Fill, Color? Edge, Color Text, Color? Bottom = null, bool IsBold = false, bool IsItalic = false);

        /// <param name="Buttons">Those not selected and those selected, each with data and without.</param>
        private sealed record SlicerLook(Color? Back, Color? Frame, Color? Underline, Color Caption, ButtonLook[] Buttons, bool IsCaptionBold = true);

        private SlicerLook LookOf(string? name)
        {
            var styles = _sheet.Book.Styles;
            name ??= styles.DefaultSlicerStyle ?? "SlicerStyleLight1";
            if (styles.TableStyle(name) is { } own) return LookOf(own);
            static Color Rgb(string rgb) => StyleStore.Parse(rgb);
            Color pale = Rgb("E0E0E0"), line = Rgb("CCCCCC"), strong = Rgb("999999"), faded = Rgb("828282"), dim = Rgb("959595");
            int number = name.Length > 0 && char.IsDigit(name[^1]) ? name[^1] - '0' : 1;
            if (name.StartsWith("SlicerStyleOther", StringComparison.OrdinalIgnoreCase))
            {
                if (number != 2)
                    return new SlicerLook(Color.White, Rgb("808080"), Rgb("A6A6A6"), Color.Black, [new(Color.White, line, Color.Black), new(Color.White, pale, dim), new(Rgb("BFBFBF"), strong, Color.Black), new(Rgb("D9D9D9"), line, Color.Black)]);
                return new SlicerLook(Color.White, Rgb("4F81BD"), Rgb("4F81BD"), Color.Black,
                    [new(Rgb("E7EAED"), line, Color.Black, Rgb("F9F9FB")), new(Rgb("F1F3F5"), pale, faded, Color.White), new(Rgb("A2BADE"), strong, Color.Black, Rgb("CBDFF7")), new(Rgb("D0DFF4"), line, faded, Rgb("EAF3FC"))]);
            }
            var accent = styles.Theme[3 + Math.Clamp(number, 1, 6)];
            if (name.StartsWith("SlicerStyleDark", StringComparison.OrdinalIgnoreCase))
            {
                Color grey = Rgb("C0C0C0"), light = Rgb("DFDFDF"), soft = StyleStore.Tint(accent, 0.6);
                return new SlicerLook(Color.White, accent, accent, Color.Black, [new(grey, grey, Color.Black), new(light, light, dim), new(accent, accent, Color.White), new(soft, soft, StyleStore.Tint(accent, -0.25))]);
            }
            return new SlicerLook(Color.White, accent, accent, Color.Black, [new(Color.White, line, Color.Black), new(Color.White, pale, faded), new(StyleStore.Tint(accent, 0.6), strong, Color.Black), new(StyleStore.Tint(accent, 0.8), line, faded)]);
        }

        /// <summary>A style defined in the workbook.</summary>
        private SlicerLook LookOf(S.TableStyle own)
        {
            var styles = _sheet.Book.Styles;
            S.DifferentialFormat? Element(S.TableStyleValues type) => own.Elements<S.TableStyleElement>().FirstOrDefault(e => e.Type?.Value == type)?.FormatId?.Value is { } id ? styles.DifferentialAt(id) : null;
            S.DifferentialFormat? whole = Element(S.TableStyleValues.WholeTable), header = Element(S.TableStyleValues.HeaderRow);
            Color? Edge(S.DifferentialFormat? format) => format?.Border is { } border && new S.BorderPropertiesType?[] { border.BottomBorder, border.LeftBorder, border.TopBorder }.FirstOrDefault(b => b?.Style != null && b.Style.Value != S.BorderStyleValues.None) is { } side ? styles.Resolve(side.Color) ?? Color.Black : null;
            Color Text(S.DifferentialFormat? format) => styles.Resolve(format?.Font?.GetFirstChild<S.Color>()) ?? styles.Resolve(whole?.Font?.GetFirstChild<S.Color>()) ?? Color.Black;
            var formats = styles.SlicerFormats(own.Name!.Value!);
            ButtonLook Button(X14.SlicerStyleTypeValues type)
            {
                var format = formats.GetValueOrDefault(type);
                var stops = format?.Fill?.GradientFill?.Elements<S.GradientStop>().ToList();
                return new ButtonLook(styles.BackgroundOf(format?.Fill, true), Edge(format), Text(format), stops?.Count > 1 ? styles.Resolve(stops[^1].Color) : null, StyleStore.IsOn(format?.Font?.GetFirstChild<S.Bold>()), StyleStore.IsOn(format?.Font?.GetFirstChild<S.Italic>()));
            }
            return new SlicerLook(styles.BackgroundOf(whole?.Fill, true), Edge(whole), Edge(header), Text(header),
                [Button(X14.SlicerStyleTypeValues.UnselectedItemWithData), Button(X14.SlicerStyleTypeValues.UnselectedItemWithNoData), Button(X14.SlicerStyleTypeValues.SelectedItemWithData), Button(X14.SlicerStyleTypeValues.SelectedItemWithNoData)],
                StyleStore.IsOn(header?.Font?.GetFirstChild<S.Bold>() ?? whole?.Font?.GetFirstChild<S.Bold>()));
        }

        private void DrawSlicer(PrintPage page, Slicer slicer, double x, double y, double width, double height)
        {
            // Measured in PDF files by Excel, in points.
            const double pad = 6.72, line = 0.96, barWidth = 13.56, barGap = 2.76, columnGap = 2.16, rowGap = 2.8;
            double s = _scale, edge = line * s;
            if (width <= 0 || height <= 0) return;
            var look = LookOf(slicer.StyleName);
            void Fill(double left, double top, double wide, double high, Color color, Color? bottom = null)
            {
                if (wide <= 0 || high <= 0) return;
                List<(double, Color)> stops = bottom is { } end ? [(0, color), (1, end)] : [(0, color)];
                Paint(page, Outline.Rectangle(left, top, wide, high), (stops, 90), null, left, top, wide, high);
            }
            void Box(double left, double top, double wide, double high, Color color)
                => page.Items.Add(new PathItem(Outline.Rectangle(left + edge / 2, top + edge / 2, Math.Max(0, wide - edge), Math.Max(0, high - edge)), null, Shade(color), edge, null));
            void Write(string text, double left, double middle, double room, Color color, bool isBold, bool isItalic)
            {
                TextLine Set(string t) => DrawingType.Lines([new StyledText(t.ReplaceLineEndings(" "), _normal with { Color = Shade(color), Bold = isBold, Italic = isItalic })])[0];
                var set = Set(text);
                for (int length = text.Length - 1; set.Width > room && length > 0; length--) set = Set(text[..length].TrimEnd() + "...");
                // Excel sets them a little above the middle.
                DrawingType.Draw(page, set, left, middle - 0.8 * s + (set.Above - set.Below) / 2);
            }

            page.Clip(x - edge, y - edge, x + width + edge, y + height + edge);
            if (look.Back is { } back) Fill(x, y, width, height, back);
            double top = y + pad * s;
            if (slicer.HasHeader)
            {
                Write(slicer.Caption, x + pad * s, y + 10.4 * s, width - 2 * pad * s, look.Caption, look.IsCaptionBold, false);
                if (look.Underline is { } under) page.Line(x + 7.2 * s, y + 20.28 * s, x + width - 7.2 * s, y + 20.28 * s, edge, Shade(under));
                top = y + 24.24 * s;
            }
            double bottom = y + height - pad * s, pitch = (slicer.ButtonHeight + rowGap) * s, high = (slicer.ButtonHeight + 0.75) * s;
            var items = slicer.Items;
            int columns = slicer.ColumnCount, rows = (items.Count + columns - 1) / columns;
            bool isLong = top + rows * pitch - (pitch - high) > bottom + 0.1;
            double area = width - 2 * pad * s - (isLong ? (barWidth + barGap) * s : 0), wide = (area - (columns - 1) * columnGap * s) / columns;
            if (bottom > top && wide > 0)
            {
                if (isLong) Fill(x + width - (pad + barWidth) * s, top, barWidth * s, bottom - top, StyleStore.Parse("F0F0F0"));
                page.Clip(x, top, x + width, bottom);
                int first = isLong ? Math.Min(slicer.FirstItem / columns, rows - 1) : 0;
                bool fades = slicer.Fades;
                for (int i = first * columns; i < items.Count; i++)
                {
                    double left = x + pad * s + i % columns * (wide + columnGap * s), at = top + (i / columns - first) * pitch;
                    if (at >= bottom) break;
                    var item = items[i];
                    var button = look.Buttons[(item.IsSelected ? 2 : 0) + (item.HasData || !fades ? 0 : 1)];
                    if (button.Fill is { } fill) Fill(left, at, wide, high, fill, button.Bottom);
                    if (button.Edge is { } frame) Box(left, at, wide, high, frame);
                    Write(item.Text, left + pad * s, at + high / 2, wide - 2 * pad * s, _isMonochrome ? Color.Black : button.Text, button.IsBold, button.IsItalic);
                }
                page.Unclip();
            }
            if (look.Frame is { } around) Box(x, y, width, height, around);
            page.Unclip();
        }
    }
}
