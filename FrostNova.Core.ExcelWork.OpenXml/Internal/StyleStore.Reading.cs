using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal sealed partial class StyleStore
    {
        private readonly Dictionary<uint, CellStyle> _styles = new();
        private Color[]? _theme;

        // The palette of old Excel versions, from index 8; the first eight are the same as the next eight.
        private const string Palette =
            "000000FFFFFFFF000000FF000000FFFFFF00FF00FF00FFFF800000008000000080808000800080008080C0C0C0808080"
            + "9999FF993366FFFFCCCCFFFF660066FF80800066CCCCCCFF000080FF00FFFFFF0000FFFF8000808000000080800000FF"
            + "00CCFFCCFFFFCCFFCCFFFF9999CCFFFF99CCCC99FFFFCC993366FF33CCCC99CC00FFCC00FF9900FF6600666699969696"
            + "003366339966003300333300993300993366333399333333";

        /// <summary>How a cell looks, with theme colors resolved.</summary>
        public CellStyle Read(uint index)
        {
            if (_styles.TryGetValue(index, out var known)) return known;
            var format = FormatAt(index);
            var font = FontAt(format.FontId?.Value ?? 0);
            var alignment = format.Alignment;
            var border = _sheet.Borders!.Elements<S.Border>().ElementAtOrDefault((int)(format.BorderId?.Value ?? 0));
            var pattern = _sheet.Fills!.Elements<S.Fill>().ElementAtOrDefault((int)(format.FillId?.Value ?? 0));
            var code = FormatCode(index);
            uint rotation = alignment?.TextRotation?.Value ?? 0;
            return _styles[index] = new CellStyle
            {
                FontFamily = font?.FontName?.Val?.Value ?? "",
                FontSize = font?.FontSize?.Val?.Value ?? 11,
                IsBold = IsOn(font?.Bold),
                IsItalic = IsOn(font?.Italic),
                IsStrikethrough = IsOn(font?.Strike),
                Underline = UnderlineOf(font?.Underline),
                FontPosition = font?.VerticalTextAlignment?.Val?.InnerText switch { "superscript" => FontPosition.Superscript, "subscript" => FontPosition.Subscript, _ => FontPosition.Normal },
                Foreground = Resolve(font?.Color),
                Background = BackgroundOf(pattern),
                HorizontalAlignment = Enum.TryParse<HorizontalAlignment>(alignment?.Horizontal?.InnerText, true, out var h) ? h : HorizontalAlignment.General,
                VerticalAlignment = Enum.TryParse<VerticalAlignment>(alignment?.Vertical?.InnerText, true, out var v) ? v : VerticalAlignment.Bottom,
                IsWrapped = alignment?.WrapText?.Value == true,
                IsShrunkToFit = alignment?.ShrinkToFit?.Value == true,
                Indent = (int)(alignment?.Indent?.Value ?? 0),
                IsVerticalText = rotation == 255,
                Rotation = rotation is > 90 and <= 180 ? 90 - (int)rotation : rotation > 180 ? 0 : (int)rotation,
                Format = code == "General" ? BuiltInDisplay(format.NumberFormatId?.Value ?? 0) : code,
                IsLocked = format.Protection?.Locked?.Value != false,
                IsFormulaHidden = format.Protection?.Hidden?.Value == true,
                LeftBorder = Line(border?.LeftBorder ?? (S.BorderPropertiesType?)border?.StartBorder),
                RightBorder = Line(border?.RightBorder ?? (S.BorderPropertiesType?)border?.EndBorder),
                TopBorder = Line(border?.TopBorder),
                BottomBorder = Line(border?.BottomBorder),
                DiagonalBorder = Line(border?.DiagonalBorder),
                Diagonal = (border?.DiagonalUp?.Value == true ? DiagonalBorder.Up : 0) | (border?.DiagonalDown?.Value == true ? DiagonalBorder.Down : 0),
            };
        }

        public static bool IsOn(S.BooleanPropertyType? property) => property != null && property.Val?.Value != false;

        public static UnderlineStyle UnderlineOf(S.Underline? underline)
            => underline == null ? UnderlineStyle.None : underline.Val?.InnerText switch
            {
                "none" => UnderlineStyle.None,
                "double" or "doubleAccounting" => UnderlineStyle.Double,
                _ => UnderlineStyle.Single,
            };

        private BorderLine Line(S.BorderPropertiesType? side)
            => side?.Style?.InnerText is { } name && Enum.TryParse<BorderStyle>(name == "slantDashDot" ? "mediumDashDot" : name, true, out var style) && style != BorderStyle.None
                ? new BorderLine(style, Resolve(side.Color) ?? Color.Black) : default;

        /// <summary>The color of a fill. Patterns are mixed from their two colors and gradients take the first one.</summary>
        public Color? BackgroundOf(S.Fill? fill, bool isRule = false)
        {
            if (fill?.GradientFill is { } gradient) return Resolve(gradient.Elements<S.GradientStop>().FirstOrDefault()?.Color);
            if (fill?.PatternFill is not { } pattern) return null;
            var type = pattern.PatternType?.InnerText;
            // In a rule a plain fill is written as the background, and the type may be missing.
            if (isRule && type is null or "solid") return Resolve(pattern.BackgroundColor) ?? Resolve(pattern.ForegroundColor);
            if (type is null or "none") return null;
            var front = Resolve(pattern.ForegroundColor) ?? Color.Black;
            if (type == "solid") return front;
            var back = Resolve(pattern.BackgroundColor) ?? Color.White;
            double share = type switch { "gray125" => 0.125, "gray0625" => 0.0625, "darkGray" => 0.75, "lightGray" => 0.25, "mediumGray" => 0.5, _ => type.StartsWith("dark") ? 0.5 : 0.25 };
            int Mix(int f, int b) => (int)Math.Round(f * share + b * (1 - share));
            return Color.FromArgb(Mix(front.R, back.R), Mix(front.G, back.G), Mix(front.B, back.B));
        }

        /// <summary>The color a file refers to, or null for the automatic one.</summary>
        public Color? Resolve(S.ColorType? color)
        {
            if (color == null || color.Auto?.Value == true) return null;
            Color? found = null;
            if (color.Rgb?.Value is { Length: >= 6 } rgb) found = Parse(rgb[^6..]);
            else if (color.Theme?.Value is { } theme) found = Theme.ElementAtOrDefault((int)theme);
            else if (color.Indexed?.Value is { } index) found = Indexed(index);
            return found is { } c ? Tint(c, color.Tint?.Value ?? 0) : null;
        }

        private Color? Indexed(uint index)
        {
            if (_sheet.Colors?.IndexedColors?.Elements<S.RgbColor>().ElementAtOrDefault((int)index)?.Rgb?.Value is { Length: >= 6 } own) return Parse(own[^6..]);
            if (index >= 8) index -= 8;
            return index < Palette.Length / 6 ? Parse(Palette.Substring((int)index * 6, 6)) : null;
        }

        /// <summary>A color of the standard palette by its index.</summary>
        public static Color? PaletteColor(int index) => index is >= 8 and < 64 ? Parse(Palette.Substring((index - 8) * 6, 6)) : null;

        public static Color Parse(string rgb) => int.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int n) ? Color.FromArgb(255, Color.FromArgb(n)) : Color.Black;

        /// <summary>The colors of the workbook's theme, in the order cells refer to them.</summary>
        public Color[] Theme
        {
            get
            {
                if (_theme != null) return _theme;
                string[] names = ["lt1", "dk1", "lt2", "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
                string[] office = ["FFFFFF", "000000", "E7E6E6", "44546A", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5", "70AD47", "0563C1", "954F72"];
                var scheme = _workbook.ThemePart?.Theme?.ThemeElements?.ColorScheme;
                return _theme = names.Select((name, i) =>
                {
                    var color = scheme?.ChildElements.FirstOrDefault(e => e.LocalName == name)?.FirstChild;
                    var value = color?.GetAttributes().FirstOrDefault(a => a.LocalName == "lastClr").Value ?? color?.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value;
                    return Parse(value is { Length: 6 } ? value : office[i]);
                }).ToArray();
            }
        }

        /// <summary>Lighten (positive) or darken a color, changing the lightness only.</summary>
        internal static Color Tint(Color color, double tint) => tint == 0 ? color : WithLight(color, light => tint < 0 ? light * (1 + tint) : light * (1 - tint) + tint);

        /// <summary>Add to the lightness of a color.</summary>
        internal static Color Lighten(Color color, double amount) => WithLight(color, light => Math.Clamp(light + amount, 0, 1));

        private static Color WithLight(Color color, Func<double, double> change)
        {
            double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), range = max - min;
            double light = (max + min) / 2, hue = 0, saturation = 0;
            if (range > 0)
            {
                saturation = light > 0.5 ? range / (2 - max - min) : range / (max + min);
                hue = (max == r ? (g - b) / range + 6 : max == g ? (b - r) / range + 2 : (r - g) / range + 4) / 6 % 1;
            }
            light = change(light);
            double q = light < 0.5 ? light * (1 + saturation) : light + saturation - light * saturation, p = 2 * light - q;
            int Channel(double t)
            {
                t = (t + 1) % 1;
                double v = t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
                return Math.Clamp((int)Math.Round(v * 255), 0, 255);
            }
            return Color.FromArgb(Channel(hue + 1 / 3.0), Channel(hue), Channel(hue - 1 / 3.0));
        }

        /// <summary>Add a format for rules, which holds only what differs from the cell, and return its index.</summary>
        public uint AddDifferential(S.DifferentialFormat format)
        {
            var all = _sheet.DifferentialFormats ??= new S.DifferentialFormats();
            return Intern(all, format);
        }

        public S.DifferentialFormat? DifferentialAt(uint index) => _sheet.DifferentialFormats?.Elements<S.DifferentialFormat>().ElementAtOrDefault((int)index);

        /// <summary>The style of slicers that name none.</summary>
        public string? DefaultSlicerStyle => _sheet.Descendants<X14.SlicerStyles>().FirstOrDefault()?.DefaultSlicerStyle?.Value;

        /// <summary>The formats of the buttons of a slicer style defined in this file.</summary>
        public Dictionary<X14.SlicerStyleTypeValues, S.DifferentialFormat> SlicerFormats(string name)
        {
            var result = new Dictionary<X14.SlicerStyleTypeValues, S.DifferentialFormat>();
            var formats = _sheet.Descendants<X14.DifferentialFormats>().FirstOrDefault()?.Elements<S.DifferentialFormat>().ToList();
            var style = _sheet.Descendants<X14.SlicerStyle>().FirstOrDefault(s => string.Equals(s.Name?.Value, name, StringComparison.OrdinalIgnoreCase));
            foreach (var element in style?.Descendants<X14.SlicerStyleElement>() ?? [])
                if (element.Type?.Value is { } type && element.FormatId?.Value is { } id && formats?.ElementAtOrDefault((int)id) is { } format) result[type] = format;
            return result;
        }

        /// <summary>The style of timelines that name none.</summary>
        public string? DefaultTimelineStyle => _sheet.Descendants<X15.TimelineStyles>().FirstOrDefault()?.DefaultTimelineStyle?.Value;

        /// <summary>The formats of the parts of a timeline style defined in this file.</summary>
        public Dictionary<string, S.DifferentialFormat> TimelineFormats(string name)
        {
            var result = new Dictionary<string, S.DifferentialFormat>();
            var formats = _sheet.Descendants<X15.DifferentialFormats>().FirstOrDefault()?.Elements<S.DifferentialFormat>().ToList();
            var style = _sheet.Descendants<X15.TimelineStyle>().FirstOrDefault(s => string.Equals(s.Name?.Value, name, StringComparison.OrdinalIgnoreCase));
            foreach (var element in style?.Descendants<X15.TimelineStyleElement>() ?? [])
                if (element.Type?.InnerText is { } type && element.FormatId?.Value is { } id && formats?.ElementAtOrDefault((int)id) is { } format) result[type] = format;
            return result;
        }

        /// <summary>A table style defined in this file.</summary>
        public S.TableStyle? TableStyle(string name) => _sheet.TableStyles?.Elements<S.TableStyle>().FirstOrDefault(s => string.Equals(s.Name?.Value, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Whether the file itself spells out a number format, rather than using a built-in number.</summary>
        public bool IsDeclared(string code) => _sheet.NumberingFormats?.Elements<S.NumberingFormat>().Any(f => f.FormatCode?.Value == code) == true;

        /// <summary>A number format as rules store it.</summary>
        public S.NumberingFormat NumberFormat(string code) => new() { NumberFormatId = NumberFormatId(code), FormatCode = code };

        /// <summary>The font of a cell format for a part of its text.</summary>
        public S.Font? FontOf(uint index) => FontAt(FormatAt(index).FontId?.Value ?? 0);

        /// <summary>Copy a format of another workbook and return its index here.</summary>
        public uint Import(StyleStore source, uint index)
        {
            var format = (S.CellFormat)source.FormatAt(index).CloneNode(true);
            OpenXmlElement? Own(OpenXmlCompositeElement collection, uint? id) => collection.ChildElements.ElementAtOrDefault((int)(id ?? 0))?.CloneNode(true);
            // Theme colors belong to the other workbook, so they become fixed ones.
            T Fixed<T>(T element) where T : OpenXmlElement
            {
                foreach (var color in element.Descendants<S.ColorType>().Where(c => c.Theme != null).ToList())
                {
                    if (source.Resolve(color) is not { } c) continue;
                    color.Theme = null;
                    color.Tint = null;
                    color.Rgb = Argb(c);
                }
                return element;
            }
            if (Own(source._sheet.Fonts!, format.FontId?.Value) is { } font)
            {
                foreach (var scheme in font.Elements<S.FontScheme>().ToList()) scheme.Remove();
                format.FontId = Intern(_sheet.Fonts!, Fixed(font));
            }
            if (Own(source._sheet.Fills!, format.FillId?.Value) is { } fill) format.FillId = Intern(_sheet.Fills!, Fixed(fill));
            if (Own(source._sheet.Borders!, format.BorderId?.Value) is { } border) format.BorderId = Intern(_sheet.Borders!, Fixed(border));
            var number = source._sheet.NumberingFormats?.Elements<S.NumberingFormat>().FirstOrDefault(f => f.NumberFormatId?.Value == format.NumberFormatId?.Value);
            if (number?.FormatCode?.Value is { } code) format.NumberFormatId = NumberFormatId(code);
            // Named styles are not carried over; the cell keeps its look because every part is applied directly.
            format.FormatId = 0;
            format.ApplyFont = format.ApplyFill = format.ApplyBorder = format.ApplyNumberFormat = true;
            if (format.Alignment != null) format.ApplyAlignment = true;
            if (format.Protection != null) format.ApplyProtection = true;
            uint count = (uint)_formats.Count;
            uint result = Intern(_sheet.CellFormats!, format);
            if (result == count) _formats.Add(format);
            return result;
        }
    }
}
