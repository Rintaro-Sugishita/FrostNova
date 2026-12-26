using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>The style properties a caller asked to change; null means "keep what the cell has".</summary>
    internal sealed record StyleChange
    {
        public string? FontName { get; init; }
        public double? FontSize { get; init; }
        public bool? Bold { get; init; }
        public bool? Italic { get; init; }
        public bool? Underline { get; init; }
        public bool? Strike { get; init; }
        public System.Drawing.Color? FontColor { get; init; }
        public System.Drawing.Color? Fill { get; init; }
        public bool ClearFill { get; init; }
        public HorizontalAlignment? Horizontal { get; init; }
        public bool? Wrap { get; init; }
        public bool? Shrink { get; init; }
        public int? Indent { get; init; }
        public uint? Rotation { get; init; }
        public bool? Locked { get; init; }
        public bool? FormulaHidden { get; init; }
        public bool? DoubleUnderline { get; init; }
        public FontPosition? Position { get; init; }
        public DiagonalBorder? Diagonal { get; init; }
        public VerticalAlignment? Vertical { get; init; }
        public string? Format { get; init; }
        /// <summary>The button of a field in a pivot table.</summary>
        public bool? PivotButton { get; init; }
        public BorderPosition BorderSides { get; init; }
        public BorderStyle BorderStyle { get; init; }
        public System.Drawing.Color BorderColor { get; init; }

        public bool HasFont => FontName != null || FontSize != null || Bold != null || Italic != null
            || Underline != null || Strike != null || FontColor != null || DoubleUnderline != null || Position != null;
    }

    /// <summary>
    /// Derives cell formats from existing ones. A format is never modified in place: the current record is
    /// copied, only the requested properties change, and equal results are shared.
    /// </summary>
    internal sealed partial class StyleStore
    {
        private readonly S.Stylesheet _sheet;
        private readonly WorkbookPart _workbook;
        private readonly List<S.CellFormat> _formats;
        private readonly Dictionary<(uint, StyleChange), uint> _derived = new();
        private readonly Dictionary<OpenXmlCompositeElement, Dictionary<string, uint>> _known = new();
        private readonly Dictionary<uint, bool> _isDate = new();

        public StyleStore(WorkbookPart workbook)
        {
            _workbook = workbook;
            var part = workbook.WorkbookStylesPart ?? workbook.AddNewPart<WorkbookStylesPart>();
            // LibreOffice takes the font of the workbook from the style "Normal", and one of its own without it.
            _sheet = part.Stylesheet ??= new S.Stylesheet { CellStyles = new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0, BuiltinId = 0 }) };
            _sheet.Fonts ??= new S.Fonts(new S.Font(new S.FontSize { Val = 11 }, new S.FontName { Val = "Calibri" }));
            _sheet.Fills ??= new S.Fills(
                new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None }),
                new S.Fill(new S.PatternFill { PatternType = S.PatternValues.Gray125 }));
            _sheet.Borders ??= new S.Borders(new S.Border(new S.LeftBorder(), new S.RightBorder(), new S.TopBorder(), new S.BottomBorder(), new S.DiagonalBorder()));
            _sheet.CellStyleFormats ??= new S.CellStyleFormats(new S.CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0 });
            _sheet.CellFormats ??= new S.CellFormats(new S.CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0, FormatId = 0 });
            _formats = _sheet.CellFormats.Elements<S.CellFormat>().ToList();
        }

        private S.CellFormat FormatAt(uint index) => _formats[index < _formats.Count ? (int)index : 0];

        /// <summary>The index of a format equal to <paramref name="index"/> except for the requested change.</summary>
        public uint Derive(uint index, StyleChange change)
        {
            if (_derived.TryGetValue((index, change), out var known)) return known;

            var format = (S.CellFormat)FormatAt(index).CloneNode(true);
            if (change.HasFont)
            {
                format.FontId = AddFont(format.FontId?.Value ?? 0, change);
                format.ApplyFont = true;
            }
            if (change.Fill is { } fill)
            {
                format.FillId = Intern(_sheet.Fills!, new S.Fill(new S.PatternFill(
                    new S.ForegroundColor { Rgb = Argb(fill) }, new S.BackgroundColor { Indexed = 64 })
                { PatternType = S.PatternValues.Solid }));
                format.ApplyFill = true;
            }
            if (change.ClearFill)
            {
                format.FillId = 0;
                format.ApplyFill = true;
            }
            if (change.BorderSides != BorderPosition.None || change.Diagonal != null)
            {
                format.BorderId = AddBorder(format.BorderId?.Value ?? 0, change);
                format.ApplyBorder = true;
            }
            if (change.Horizontal is { } h)
            {
                (format.Alignment ??= new S.Alignment()).Horizontal = ToXml(h);
                format.ApplyAlignment = true;
            }
            if (change.Vertical is { } v)
            {
                (format.Alignment ??= new S.Alignment()).Vertical = ToXml(v);
                format.ApplyAlignment = true;
            }
            if (change.Wrap is { } wrap) Align(a => a.WrapText = wrap ? true : null);
            if (change.Shrink is { } shrink) Align(a => a.ShrinkToFit = shrink ? true : null);
            if (change.Indent is { } indent) Align(a => a.Indent = indent > 0 ? (uint)indent : null);
            if (change.Rotation is { } rotation) Align(a => a.TextRotation = rotation > 0 ? rotation : null);
            if (change.Locked is { } locked) Protect(p => p.Locked = locked ? null : false);
            if (change.FormulaHidden is { } hidden) Protect(p => p.Hidden = hidden ? true : null);
            if (change.Format is { } code)
            {
                format.NumberFormatId = NumberFormatId(code);
                format.ApplyNumberFormat = true;
            }

            if (change.PivotButton is { } button) format.PivotButton = button ? true : null;

            void Align(Action<S.Alignment> set)
            {
                set(format.Alignment ??= new S.Alignment());
                format.ApplyAlignment = true;
            }

            void Protect(Action<S.Protection> set)
            {
                set(format.Protection ??= new S.Protection());
                format.ApplyProtection = true;
            }

            uint count = (uint)_formats.Count;
            uint result = Intern(_sheet.CellFormats!, format);
            if (result == count) _formats.Add(format);
            return _derived[(index, change)] = result;
        }

        private uint AddFont(uint index, StyleChange change)
        {
            var font = (S.Font)_sheet.Fonts!.Elements<S.Font>().ElementAt((int)index).CloneNode(true);

            void Set<T>(T? element) where T : OpenXmlElement
            {
                font.RemoveAllChildren<T>();
                if (element != null) font.AddChild(element);
            }

            if (change.FontName is { } name)
            {
                Set(new S.FontName { Val = name });
                // A theme scheme or a family of another font would win over the requested name.
                font.RemoveAllChildren<S.FontScheme>();
                font.RemoveAllChildren<S.FontFamilyNumbering>();
            }
            if (change.FontSize is { } size) Set(new S.FontSize { Val = size });
            if (change.Bold is { } bold) Set(bold ? new S.Bold() : null);
            if (change.Italic is { } italic) Set(italic ? new S.Italic() : null);
            if (change.Underline is { } underline) Set(underline ? new S.Underline() : null);
            if (change.DoubleUnderline is { } twice) Set(twice ? new S.Underline { Val = S.UnderlineValues.Double } : null);
            if (change.Position is { } position) Set(position == FontPosition.Normal ? null
                : new S.VerticalTextAlignment { Val = position == FontPosition.Superscript ? S.VerticalAlignmentRunValues.Superscript : S.VerticalAlignmentRunValues.Subscript });
            if (change.Strike is { } strike) Set(strike ? new S.Strike() : null);
            if (change.FontColor is { } color) Set(new S.Color { Rgb = Argb(color) });
            return Intern(_sheet.Fonts!, font);
        }

        private uint AddBorder(uint index, StyleChange change)
        {
            var border = (S.Border)_sheet.Borders!.Elements<S.Border>().ElementAt((int)index).CloneNode(true);

            T Side<T>() where T : S.BorderPropertiesType, new()
            {
                var side = new T();
                if (change.BorderStyle != BorderStyle.None)
                {
                    side.Style = ToXml(change.BorderStyle);
                    side.Color = new S.Color { Rgb = Argb(change.BorderColor) };
                }
                return side;
            }

            if (change.BorderSides.HasFlag(BorderPosition.Left)) border.LeftBorder = Side<S.LeftBorder>();
            if (change.BorderSides.HasFlag(BorderPosition.Right)) border.RightBorder = Side<S.RightBorder>();
            if (change.BorderSides.HasFlag(BorderPosition.Top)) border.TopBorder = Side<S.TopBorder>();
            if (change.BorderSides.HasFlag(BorderPosition.Bottom)) border.BottomBorder = Side<S.BottomBorder>();
            if (change.Diagonal is { } diagonal)
            {
                border.DiagonalUp = diagonal.HasFlag(DiagonalBorder.Up) ? true : null;
                border.DiagonalDown = diagonal.HasFlag(DiagonalBorder.Down) ? true : null;
                border.DiagonalBorder = diagonal == DiagonalBorder.None ? new S.DiagonalBorder() : Side<S.DiagonalBorder>();
            }
            return Intern(_sheet.Borders!, border);
        }

        /// <summary>Index of an equal element in the collection, appending it when there is none.</summary>
        private uint Intern(OpenXmlCompositeElement collection, OpenXmlElement element)
        {
            if (!_known.TryGetValue(collection, out var known))
            {
                known = new Dictionary<string, uint>();
                uint position = 0;
                foreach (var child in collection.ChildElements) known.TryAdd(child.OuterXml, position++);
                _known[collection] = known;
            }

            var key = element.OuterXml;
            if (known.TryGetValue(key, out var index)) return index;
            index = (uint)collection.ChildElements.Count;
            collection.AppendChild(element);
            collection.SetAttribute(new OpenXmlAttribute("count", "", (index + 1).ToString()));
            return known[key] = index;
        }

        // Only codes whose meaning does not depend on the display language.
        private static readonly Dictionary<string, uint> BuiltIn = new()
        {
            [""] = 0, ["General"] = 0, ["0"] = 1, ["0.00"] = 2, ["#,##0"] = 3, ["#,##0.00"] = 4,
            ["0%"] = 9, ["0.00%"] = 10, ["0.00E+00"] = 11, ["@"] = 49,
        };

        public uint NumberFormatId(string code)
        {
            if (BuiltIn.TryGetValue(code, out var id)) return id;
            var formats = _sheet.NumberingFormats ??= new S.NumberingFormats();
            var all = formats.Elements<S.NumberingFormat>().ToList();
            var same = all.FirstOrDefault(f => f.FormatCode?.Value == code);
            if (same?.NumberFormatId?.Value is { } existing) return existing;
            id = Math.Max(163, all.Select(f => f.NumberFormatId?.Value ?? 0).DefaultIfEmpty(0u).Max()) + 1;
            formats.AppendChild(new S.NumberingFormat { NumberFormatId = id, FormatCode = code });
            formats.Count = (uint)all.Count + 1;
            return id;
        }

        /// <summary>The code of a number format, or null when it is a built-in one that is not listed here.</summary>
        public string? CodeOf(uint id) => _sheet.NumberingFormats?.Elements<S.NumberingFormat>().FirstOrDefault(f => f.NumberFormatId?.Value == id)?.FormatCode?.Value ?? BuiltIn.FirstOrDefault(p => p.Value == id && p.Key != "").Key;

        /// <summary>The number format code of a cell format, or "General" for built-ins that are not listed here.</summary>
        public string FormatCode(uint index)
        {
            uint id = FormatAt(index).NumberFormatId?.Value ?? 0;
            var custom = _sheet.NumberingFormats?.Elements<S.NumberingFormat>().FirstOrDefault(f => f.NumberFormatId?.Value == id);
            if (custom?.FormatCode?.Value is { } code) return code;
            return BuiltIn.FirstOrDefault(p => p.Value == id && p.Key != "").Key ?? "General";
        }

        /// <summary>The built-in number formats beyond <see cref="BuiltIn"/>, as Japanese Excel shows them.</summary>
        private static string BuiltInDisplay(uint id) => id switch
        {
            5 or 6 => "¥#,##0;¥-#,##0", 7 or 8 => "¥#,##0.00;¥-#,##0.00",
            12 => "# ?/?", 13 => "# ??/??",
            14 => "yyyy/m/d", 15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy",
            18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "yyyy/m/d h:mm",
            27 or 36 or 50 or 57 => "ge.m.d", 28 or 29 or 51 or 54 or 58 => "ggge年m月d日", 30 => "m/d/yy", 31 => "yyyy年m月d日",
            32 => "h時mm分", 33 => "h時mm分ss秒", 34 or 52 or 55 => "yyyy年m月", 35 or 53 or 56 => "m月d日",
            37 or 38 => "#,##0 ;-#,##0 ", 39 or 40 => "#,##0.00 ;-#,##0.00 ",
            41 or 42 => " ¥* #,##0 ", 43 or 44 => " ¥* #,##0.00 ",
            45 => "mm:ss", 46 => "[h]:mm:ss", 47 => "mm:ss.0", 48 => "##0.0E+0",
            _ => "General",
        };

        /// <summary>The font column widths are based on: that of the workbook's normal style.</summary>
        public (string? Name, double Size) NormalFont
        {
            get
            {
                uint style = _sheet.CellStyles?.Elements<S.CellStyle>().FirstOrDefault(s => s.BuiltinId?.Value == 0)?.FormatId?.Value ?? 0;
                uint font = _sheet.CellStyleFormats?.Elements<S.CellFormat>().ElementAtOrDefault((int)style)?.FontId?.Value ?? 0;
                return FontAt(font) is { } f ? (f.FontName?.Val?.Value, f.FontSize?.Val?.Value ?? 11) : (null, 11);
            }
        }

        private S.Font? FontAt(uint index) => _sheet.Fonts!.Elements<S.Font>().ElementAtOrDefault((int)index);

        /// <summary>The properties of a format that decide how much space a cell needs.</summary>
        public CellLook LookOf(uint index)
        {
            var format = FormatAt(index);
            var font = FontAt(format.FontId?.Value ?? 0);
            var alignment = format.Alignment;
            var code = FormatCode(index);
            return new CellLook(font?.FontName?.Val?.Value, font?.FontSize?.Val?.Value ?? 11, font?.Bold is { } bold && bold.Val?.Value != false,
                // Justified and distributed text is wrapped as well.
                alignment?.WrapText?.Value == true || alignment?.Horizontal?.InnerText is "justify" or "distributed" || alignment?.Vertical?.InnerText is "justify" or "distributed",
                alignment?.TextRotation?.Value ?? 0, alignment?.Indent?.Value ?? 0,
                code == "General" ? BuiltInDisplay(format.NumberFormatId?.Value ?? 0) : code);
        }

        public static bool IsGeneralCode(string code) => code.Length == 0 || code.Equals("General", StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the format has no number format of its own.</summary>
        public bool IsGeneral(uint index) => (FormatAt(index).NumberFormatId?.Value ?? 0) == 0;

        /// <summary>A copy of the format that shows a date (and a time when needed) in the user's locale.</summary>
        public uint WithDate(uint index, uint builtInId)
        {
            var format = (S.CellFormat)FormatAt(index).CloneNode(true);
            format.NumberFormatId = builtInId;
            format.ApplyNumberFormat = true;
            uint count = (uint)_formats.Count;
            uint result = Intern(_sheet.CellFormats!, format);
            if (result == count) _formats.Add(format);
            return result;
        }

        /// <summary>True when numbers with this format are displayed as dates or times.</summary>
        public bool IsDate(uint index)
        {
            if (_isDate.TryGetValue(index, out var known)) return known;
            uint id = FormatAt(index).NumberFormatId?.Value ?? 0;
            bool result = id is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58;
            var custom = _sheet.NumberingFormats?.Elements<S.NumberingFormat>().FirstOrDefault(f => f.NumberFormatId?.Value == id);
            if (custom?.FormatCode?.Value is { } code) result = IsDateCode(code);
            return _isDate[index] = result;
        }

        internal static bool IsDateCode(string code)
        {
            // Drop literals, escapes, padding and brackets (except elapsed time), then look for date letters.
            code = code.Split(';')[0];
            code = Regex.Replace(code, "\"[^\"]*\"|\\\\.|_.|\\*.", "");
            code = Regex.Replace(code, @"\[(?!(h+|m+|s+)\])[^\]]*\]", "", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(code, "General|G/標準", RegexOptions.IgnoreCase)) return false;
            return Regex.IsMatch(code, @"[ymdhsg]|a{3}|e(?![+\-])", RegexOptions.IgnoreCase);
        }

        internal static HexBinaryValue Argb(System.Drawing.Color c) => $"FF{c.R:X2}{c.G:X2}{c.B:X2}";

        private static S.BorderStyleValues ToXml(BorderStyle style) => style switch
        {
            BorderStyle.Hair => S.BorderStyleValues.Hair,
            BorderStyle.Dotted => S.BorderStyleValues.Dotted,
            BorderStyle.DashDot => S.BorderStyleValues.DashDot,
            BorderStyle.Thin => S.BorderStyleValues.Thin,
            BorderStyle.DashDotDot => S.BorderStyleValues.DashDotDot,
            BorderStyle.Dashed => S.BorderStyleValues.Dashed,
            BorderStyle.MediumDashDotDot => S.BorderStyleValues.MediumDashDotDot,
            BorderStyle.MediumDashed => S.BorderStyleValues.MediumDashed,
            BorderStyle.MediumDashDot => S.BorderStyleValues.MediumDashDot,
            BorderStyle.Thick => S.BorderStyleValues.Thick,
            BorderStyle.Medium => S.BorderStyleValues.Medium,
            BorderStyle.Double => S.BorderStyleValues.Double,
            _ => S.BorderStyleValues.None,
        };

        private static S.HorizontalAlignmentValues ToXml(HorizontalAlignment align) => align switch
        {
            HorizontalAlignment.Left => S.HorizontalAlignmentValues.Left,
            HorizontalAlignment.Center => S.HorizontalAlignmentValues.Center,
            HorizontalAlignment.CenterContinuous => S.HorizontalAlignmentValues.CenterContinuous,
            HorizontalAlignment.Right => S.HorizontalAlignmentValues.Right,
            HorizontalAlignment.Fill => S.HorizontalAlignmentValues.Fill,
            HorizontalAlignment.Distributed => S.HorizontalAlignmentValues.Distributed,
            HorizontalAlignment.Justify => S.HorizontalAlignmentValues.Justify,
            _ => S.HorizontalAlignmentValues.General,
        };

        private static S.VerticalAlignmentValues ToXml(VerticalAlignment align) => align switch
        {
            VerticalAlignment.Center => S.VerticalAlignmentValues.Center,
            VerticalAlignment.Bottom => S.VerticalAlignmentValues.Bottom,
            VerticalAlignment.Distributed => S.VerticalAlignmentValues.Distributed,
            VerticalAlignment.Justify => S.VerticalAlignmentValues.Justify,
            _ => S.VerticalAlignmentValues.Top,
        };
    }
}
