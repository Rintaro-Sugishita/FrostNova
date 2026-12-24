using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using NpoiBorderStyle = NPOI.SS.UserModel.BorderStyle;
using NpoiHAlign = NPOI.SS.UserModel.HorizontalAlignment;
using NpoiVAlign = NPOI.SS.UserModel.VerticalAlignment;
using IIndexedColorMap = NPOI.OOXML.XSSF.UserModel.IIndexedColorMap;

namespace FrostNova.Core.ExcelWork
{
    internal static class ColorHelper
    {
        public static XSSFColor ToXssf(System.Drawing.Color color)
        {
            // NPOI 2.8.0 replaced XSSFColor(byte[]) with XSSFColor(byte[], IIndexedColorMap);
            // a null color map is fine for plain RGB colors.
            return new XSSFColor(new byte[] { color.R, color.G, color.B }, (IIndexedColorMap?)null);
        }

        public static int ToRgb(System.Drawing.Color color)
        {
            return (color.R << 16) | (color.G << 8) | color.B;
        }

        public static XSSFColor RgbToXssf(int rgb)
        {
            return new XSSFColor(new byte[] { (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF) }, (IIndexedColorMap?)null);
        }
    }

    /// <summary>
    /// The set of style properties a caller explicitly asked to change. Null fields mean
    /// "keep whatever the cell already has"; they never mean "reset to the default".
    /// </summary>
    internal sealed class CellStyleChange
    {
        public string? FontName;
        public double? FontSize;
        public bool? Bold;
        public bool? Italic;
        public bool? Underline;
        public bool? Strike;
        public int? FontColorRgb;

        public int? FillRgb;

        public NpoiHAlign? HAlign;
        public NpoiVAlign? VAlign;

        public string? DataFormat;

        // Per side: index 0=Left, 1=Top, 2=Right, 3=Bottom
        public readonly NpoiBorderStyle?[] BorderStyles = new NpoiBorderStyle?[4];
        public readonly int?[] BorderColorRgb = new int?[4];

        public bool HasFontSettings =>
            FontName != null || FontSize != null || Bold != null || Italic != null ||
            Underline != null || Strike != null || FontColorRgb != null;

        /// <summary>A key that is equal for two changes that request exactly the same thing.</summary>
        public string Signature()
        {
            var sb = new StringBuilder();
            sb.Append(FontSignature()).Append('|')
              .Append(FillRgb).Append('|')
              .Append((int?)HAlign).Append('|').Append((int?)VAlign).Append('|');
            for (int i = 0; i < 4; i++)
            {
                sb.Append((int?)BorderStyles[i]).Append(',').Append(BorderColorRgb[i]).Append(';');
            }
            return sb.Append('|').Append(DataFormat).ToString();
        }

        /// <summary>The font-related part of <see cref="Signature"/>.</summary>
        public string FontSignature()
        {
            return new StringBuilder()
                .Append(FontName).Append('|')
                .Append(FontSize?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(Bold).Append('|').Append(Italic).Append('|')
                .Append(Underline).Append('|').Append(Strike).Append('|')
                .Append(FontColorRgb)
                .ToString();
        }
    }

    /// <summary>
    /// Derives cell styles from the style a cell already has. NPOI shares <see cref="ICellStyle"/> objects
    /// across cells, so a style must not be mutated in place. Each request copies the existing style and
    /// changes only the requested properties; everything else (theme colors, wrapping, indent, rotation,
    /// protection, named style, ...) is preserved. Results are cached per (existing style, change), so
    /// repeated styling does not grow the workbook towards Excel's style and font limits.
    /// </summary>
    internal sealed class StyleCache
    {
        private readonly XSSFWorkbook _workbook;
        private readonly Dictionary<(int baseStyle, string change), ICellStyle> _styles = new();
        private readonly Dictionary<(int baseFont, string change), XSSFFont> _fonts = new();

        public StyleCache(IWorkbook workbook)
        {
            _workbook = (XSSFWorkbook)workbook;
        }

        /// <summary>Apply only the requested changes on top of the cell's current style.</summary>
        public void Apply(ICell cell, CellStyleChange change)
        {
            cell.CellStyle = Resolve((XSSFCellStyle)cell.CellStyle, change);
        }

        private ICellStyle Resolve(XSSFCellStyle baseStyle, CellStyleChange change)
        {
            var key = ((int)baseStyle.Index, change.Signature());
            if (_styles.TryGetValue(key, out var cached)) return cached;

            var style = CopyStyle(baseStyle);

            if (change.HasFontSettings)
            {
                style.SetFont(ResolveFont(baseStyle.GetFont(), change));
            }

            if (change.FillRgb is int fill)
            {
                style.FillPattern = FillPattern.SolidForeground;
                style.SetFillForegroundColor(ColorHelper.RgbToXssf(fill));
            }

            if (change.HAlign is NpoiHAlign h) style.Alignment = h;
            if (change.VAlign is NpoiVAlign v) style.VerticalAlignment = v;

            if (change.DataFormat is string fmt)
            {
                style.DataFormat = _workbook.CreateDataFormat().GetFormat(fmt);
            }

            for (int i = 0; i < 4; i++)
            {
                if (change.BorderStyles[i] is NpoiBorderStyle bs)
                {
                    SetBorderStyle(style, i, bs);
                }
                if (change.BorderColorRgb[i] is int rgb)
                {
                    SetBorderColor(style, i, ColorHelper.RgbToXssf(rgb));
                }
            }

            _styles[key] = style;
            return style;
        }

        /// <summary>
        /// Append an independent copy of a style. <c>CloneStyleFrom</c> is deliberately avoided: it also
        /// overwrites the named style ("Normal", ...) that the new style is attached to.
        /// </summary>
        private XSSFCellStyle CopyStyle(XSSFCellStyle source)
        {
            // Look the copy up again by index: the instance returned by Clone() is bound to the wrong
            // named style, whereas GetCellStyleAt resolves it from the copied record.
            var copy = (XSSFCellStyle)source.Clone();
            return (XSSFCellStyle)_workbook.GetCellStyleAt(copy.Index);
        }

        private XSSFFont ResolveFont(XSSFFont baseFont, CellStyleChange change)
        {
            var key = ((int)baseFont.Index, change.FontSignature());
            if (_fonts.TryGetValue(key, out var cached)) return cached;

            var font = new XSSFFont(baseFont.GetCTFont().Clone());
            if (change.FontName is string name)
            {
                font.FontName = name;
                // A theme scheme (major/minor) takes precedence over the name in Excel.
                font.SetScheme(FontScheme.NONE);
            }
            if (change.FontSize is double size) font.FontHeightInPoints = size;
            if (change.Bold is bool bold) font.IsBold = bold;
            if (change.Italic is bool italic) font.IsItalic = italic;
            if (change.Underline is bool underline)
                font.Underline = underline ? FontUnderlineType.Single : FontUnderlineType.None;
            if (change.Strike is bool strike) font.IsStrikeout = strike;
            if (change.FontColorRgb is int color) font.SetColor(ColorHelper.RgbToXssf(color));
            font.RegisterTo(_workbook.GetStylesSource());

            _fonts[key] = font;
            return font;
        }

        private static void SetBorderStyle(ICellStyle style, int side, NpoiBorderStyle bs)
        {
            switch (side)
            {
                case 0: style.BorderLeft = bs; break;
                case 1: style.BorderTop = bs; break;
                case 2: style.BorderRight = bs; break;
                case 3: style.BorderBottom = bs; break;
            }
        }

        private static void SetBorderColor(XSSFCellStyle style, int side, XSSFColor color)
        {
            switch (side)
            {
                case 0: style.SetLeftBorderColor(color); break;
                case 1: style.SetTopBorderColor(color); break;
                case 2: style.SetRightBorderColor(color); break;
                case 3: style.SetBottomBorderColor(color); break;
            }
        }
    }

    internal static class EnumMapping
    {
        public static NpoiBorderStyle ToNpoi(this BorderStyle style)
        {
            return style switch
            {
                BorderStyle.None => NpoiBorderStyle.None,
                BorderStyle.Hair => NpoiBorderStyle.Hair,
                BorderStyle.Dotted => NpoiBorderStyle.Dotted,
                BorderStyle.DashDot => NpoiBorderStyle.DashDot,
                BorderStyle.Thin => NpoiBorderStyle.Thin,
                BorderStyle.DashDotDot => NpoiBorderStyle.DashDotDot,
                BorderStyle.Dashed => NpoiBorderStyle.Dashed,
                BorderStyle.MediumDashDotDot => NpoiBorderStyle.MediumDashDotDot,
                BorderStyle.MediumDashed => NpoiBorderStyle.MediumDashed,
                BorderStyle.MediumDashDot => NpoiBorderStyle.MediumDashDot,
                BorderStyle.Thick => NpoiBorderStyle.Thick,
                BorderStyle.Medium => NpoiBorderStyle.Medium,
                BorderStyle.Double => NpoiBorderStyle.Double,
                _ => NpoiBorderStyle.None,
            };
        }

        public static NpoiHAlign ToNpoi(this HorizontalAlignment align)
        {
            return align switch
            {
                HorizontalAlignment.General => NpoiHAlign.General,
                HorizontalAlignment.Left => NpoiHAlign.Left,
                HorizontalAlignment.Center => NpoiHAlign.Center,
                HorizontalAlignment.CenterContinuous => NpoiHAlign.CenterSelection,
                HorizontalAlignment.Right => NpoiHAlign.Right,
                HorizontalAlignment.Fill => NpoiHAlign.Fill,
                HorizontalAlignment.Distributed => NpoiHAlign.Distributed,
                HorizontalAlignment.Justify => NpoiHAlign.Justify,
                _ => NpoiHAlign.General,
            };
        }

        public static NpoiVAlign ToNpoi(this VerticalAlignment align)
        {
            return align switch
            {
                VerticalAlignment.Top => NpoiVAlign.Top,
                VerticalAlignment.Center => NpoiVAlign.Center,
                VerticalAlignment.Bottom => NpoiVAlign.Bottom,
                VerticalAlignment.Distributed => NpoiVAlign.Distributed,
                VerticalAlignment.Justify => NpoiVAlign.Justify,
                _ => NpoiVAlign.Top,
            };
        }
    }
}
