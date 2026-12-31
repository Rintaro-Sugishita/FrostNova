using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    public enum PageOrientation { Portrait, Landscape }

    /// <summary>Paper sizes. The values are those of Windows and Excel, so others can be given as a number.</summary>
    public enum PaperSize
    {
        Letter = 1, Tabloid = 3, Legal = 5, A3 = 8, A4 = 9, A5 = 11,
        /// <summary>B4 (JIS), 257 x 364 mm.</summary>
        B4 = 12,
        /// <summary>B5 (JIS), 182 x 257 mm.</summary>
        B5 = 13,
        /// <summary>Japanese postcard, 100 x 148 mm.</summary>
        Postcard = 43,
        A6 = 70,
    }

    /// <summary>
    /// The print settings of a sheet. Only what is set here changes; everything else in the template stays as it is.
    /// </summary>
    public sealed class PageSetup
    {
        private const string AreaName = "_xlnm.Print_Area", TitlesName = "_xlnm.Print_Titles";
        private const int MaxBreaks = 1026;

        private readonly SheetContext _sheet;

        internal PageSetup(SheetContext sheet)
        {
            _sheet = sheet;
            Header = new HeaderFooter(sheet, HeaderFooterPage.All, isHeader: true);
            Footer = new HeaderFooter(sheet, HeaderFooterPage.All, isHeader: false);
            FirstPageHeader = new HeaderFooter(sheet, HeaderFooterPage.First, isHeader: true);
            FirstPageFooter = new HeaderFooter(sheet, HeaderFooterPage.First, isHeader: false);
            EvenPageHeader = new HeaderFooter(sheet, HeaderFooterPage.Even, isHeader: true);
            EvenPageFooter = new HeaderFooter(sheet, HeaderFooterPage.Even, isHeader: false);
        }

        #region print area and titles

        /// <summary>The cells to print, such as "A1:H40" or "A1:D9,F1:H9". Null prints the whole sheet.</summary>
        public string? PrintArea
        {
            get => _sheet.Book.LocalName(_sheet, AreaName) is { } text ? WithoutSheets(text) : null;
            set => _sheet.Book.SetLocalName(_sheet, AreaName, string.IsNullOrWhiteSpace(value) ? null : string.Join(',', value.Split(',').Select(p => Qualify(p, nameof(PrintArea)))));
        }

        /// <summary>The rows repeated at the top of every page, such as "1:3". Null for none.</summary>
        public string? TitleRows
        {
            get => Title(FormulaRef.Notation.Rows);
            set => SetTitles(value, TitleColumns);
        }

        /// <summary>The columns repeated at the left of every page, such as "A:B". Null for none.</summary>
        public string? TitleColumns
        {
            get => Title(FormulaRef.Notation.Columns);
            set => SetTitles(TitleRows, value);
        }

        private string? Title(FormulaRef.Notation kind)
        {
            if (_sheet.Book.LocalName(_sheet, TitlesName) is not { } text) return null;
            return WithoutSheets(text).Split(',').FirstOrDefault(p => FormulaRef.TryParse(p, out var r) && r.Kind == kind);
        }

        private void SetTitles(string? rows, string? columns)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(columns)) parts.Add(Qualify(Span(columns), nameof(TitleColumns), FormulaRef.Notation.Columns));
            if (!string.IsNullOrWhiteSpace(rows)) parts.Add(Qualify(Span(rows), nameof(TitleRows), FormulaRef.Notation.Rows));
            _sheet.Book.SetLocalName(_sheet, TitlesName, parts.Count == 0 ? null : string.Join(',', parts));
            static string Span(string s) => s.Contains(':') ? s : $"{s}:{s}";
        }

        private string Qualify(string address, string property, FormulaRef.Notation? kind = null)
        {
            if (!FormulaRef.TryParse(address.Trim(), out var r) || kind != null && r.Kind != kind) throw new ArgumentException($"'{address}' cannot be used as {property}.", property);
            return FormulaRewriter.QuoteSheet(_sheet.Name) + "!" + new FormulaRef(r.Area, r.Kind, true, true, true, true);
        }

        private static string WithoutSheets(string text) => Regex.Replace(text, @"(?:'(?:[^']|'')*'|[^'!,()]+)!", "").Replace("$", "");

        #endregion

        #region page

        private S.PageSetup Page => _sheet.Xml.GetFirstChild<S.PageSetup>() ?? _sheet.AddElement(new S.PageSetup());
        private S.PageSetup? PageOrNull => _sheet.Xml.GetFirstChild<S.PageSetup>();

        public PageOrientation Orientation
        {
            get => PageOrNull?.Orientation?.Value == S.OrientationValues.Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
            set => Page.Orientation = value == PageOrientation.Landscape ? S.OrientationValues.Landscape : S.OrientationValues.Portrait;
        }

        /// <summary>Null when the file does not say, and the printer's own paper size is used.</summary>
        public PaperSize? PaperSize
        {
            get => (PaperSize?)PageOrNull?.PaperSize?.Value;
            set => Page.PaperSize = value is { } size ? (uint)size : null;
        }

        /// <summary>The scale in percent, 10 to 400. Setting it ends <see cref="FitToPages"/>.</summary>
        public int Scale
        {
            get => (int)(PageOrNull?.Scale?.Value ?? 100);
            set
            {
                if (value is < 10 or > 400) throw new ArgumentOutOfRangeException(nameof(value), value, "The scale must be 10 to 400 percent.");
                Page.Scale = (uint)value;
                if (_sheet.Xml.SheetProperties?.PageSetupProperties is { } p) p.FitToPage = null;
            }
        }

        /// <summary>
        /// Shrink the print so that it takes at most this many pages. Null means as many as needed: FitToPages(1, null)
        /// fits all columns on one page and lets the rows go on. Excel ignores page breaks set by hand while this is on.
        /// </summary>
        public void FitToPages(int? wide = 1, int? tall = 1)
        {
            if (wide is < 1 or > 32767) throw new ArgumentOutOfRangeException(nameof(wide), wide, "The number of pages must be 1 to 32767.");
            if (tall is < 1 or > 32767) throw new ArgumentOutOfRangeException(nameof(tall), tall, "The number of pages must be 1 to 32767.");
            var properties = _sheet.Xml.SheetProperties ??= new S.SheetProperties();
            (properties.PageSetupProperties ??= new S.PageSetupProperties()).FitToPage = true;
            Page.FitToWidth = (uint)(wide ?? 0);
            Page.FitToHeight = (uint)(tall ?? 0);
        }

        /// <summary>Whether <see cref="FitToPages"/> is on, instead of <see cref="Scale"/>.</summary>
        public bool IsFitToPages => _sheet.Xml.SheetProperties?.PageSetupProperties?.FitToPage?.Value == true;

        /// <summary>The number printed on the first page. Null counts on automatically.</summary>
        public int? FirstPageNumber
        {
            get => PageOrNull is { UseFirstPageNumber.Value: true } p ? (int)(p.FirstPageNumber?.Value ?? 1) : null;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), value, "The page number must not be negative.");
                Page.FirstPageNumber = (uint?)value;
                Page.UseFirstPageNumber = value == null ? null : true;
            }
        }

        public bool IsBlackAndWhite
        {
            get => PageOrNull?.BlackAndWhite?.Value == true;
            set => Page.BlackAndWhite = value ? true : null;
        }

        /// <summary>Print pages to the right before those further down.</summary>
        public bool IsOverThenDown
        {
            get => PageOrNull?.PageOrder?.Value == S.PageOrderValues.OverThenDown;
            set => Page.PageOrder = value ? S.PageOrderValues.OverThenDown : null;
        }

        #endregion

        #region margins, in centimeters

        public double LeftMargin { get => Margin(m => m.Left, 0.7); set => SetMargin(value, (m, v) => m.Left = v); }
        public double RightMargin { get => Margin(m => m.Right, 0.7); set => SetMargin(value, (m, v) => m.Right = v); }
        public double TopMargin { get => Margin(m => m.Top, 0.75); set => SetMargin(value, (m, v) => m.Top = v); }
        public double BottomMargin { get => Margin(m => m.Bottom, 0.75); set => SetMargin(value, (m, v) => m.Bottom = v); }

        /// <summary>From the edge of the paper to the header, in centimeters.</summary>
        public double HeaderMargin { get => Margin(m => m.Header, 0.3); set => SetMargin(value, (m, v) => m.Header = v); }

        /// <summary>From the edge of the paper to the footer, in centimeters.</summary>
        public double FooterMargin { get => Margin(m => m.Footer, 0.3); set => SetMargin(value, (m, v) => m.Footer = v); }

        /// <summary>Set the margins around the page, in centimeters.</summary>
        public void SetMargins(double top, double bottom, double left, double right)
            => (TopMargin, BottomMargin, LeftMargin, RightMargin) = (top, bottom, left, right);

        private double Margin(Func<S.PageMargins, DoubleValue?> read, double inches)
            => Math.Round((_sheet.Xml.GetFirstChild<S.PageMargins>() is { } margins && read(margins)?.Value is { } value ? value : inches) * 2.54, 4);

        private void SetMargin(double centimeters, Action<S.PageMargins, double> write)
        {
            if (!(centimeters is >= 0 and < 125)) throw new ArgumentOutOfRangeException(nameof(centimeters), centimeters, "The margin is out of range.");
            // The file needs all six of them.
            var margins = _sheet.Xml.GetFirstChild<S.PageMargins>()
                ?? _sheet.AddElement(new S.PageMargins { Left = 0.7, Right = 0.7, Top = 0.75, Bottom = 0.75, Header = 0.3, Footer = 0.3 });
            write(margins, centimeters / 2.54);
        }

        #endregion

        #region options

        public bool IsCenteredHorizontally { get => Options?.HorizontalCentered?.Value == true; set => SetOption(o => o.HorizontalCentered = value ? true : null); }
        public bool IsCenteredVertically { get => Options?.VerticalCentered?.Value == true; set => SetOption(o => o.VerticalCentered = value ? true : null); }

        /// <summary>Print the grid lines between the cells.</summary>
        public bool PrintsGridLines { get => Options?.GridLines?.Value == true; set => SetOption(o => o.GridLines = value ? true : null); }

        /// <summary>Print the row numbers and column letters.</summary>
        public bool PrintsHeadings { get => Options?.Headings?.Value == true; set => SetOption(o => o.Headings = value ? true : null); }

        private S.PrintOptions? Options => _sheet.Xml.GetFirstChild<S.PrintOptions>();

        private void SetOption(Action<S.PrintOptions> write) => write(Options ?? _sheet.AddElement(new S.PrintOptions()));

        #endregion

        #region header and footer

        /// <summary>The header of all pages, or of the odd ones when even pages have their own.</summary>
        public HeaderFooter Header { get; }
        public HeaderFooter Footer { get; }

        /// <summary>The header of the first page. It is used once <see cref="IsFirstPageDifferent"/> is on; setting a text turns that on.</summary>
        public HeaderFooter FirstPageHeader { get; }
        public HeaderFooter FirstPageFooter { get; }

        /// <summary>The header of even pages. It is used once <see cref="IsEvenPageDifferent"/> is on; setting a text turns that on.</summary>
        public HeaderFooter EvenPageHeader { get; }
        public HeaderFooter EvenPageFooter { get; }

        public bool IsFirstPageDifferent
        {
            get => _sheet.Xml.GetFirstChild<S.HeaderFooter>()?.DifferentFirst?.Value == true;
            set { if (value != IsFirstPageDifferent) HeaderFooter.Element(_sheet).DifferentFirst = value ? true : null; }
        }

        public bool IsEvenPageDifferent
        {
            get => _sheet.Xml.GetFirstChild<S.HeaderFooter>()?.DifferentOddEven?.Value == true;
            set { if (value != IsEvenPageDifferent) HeaderFooter.Element(_sheet).DifferentOddEven = value ? true : null; }
        }

        #endregion

        #region page breaks

        /// <summary>The rows that start a new page, as set by hand.</summary>
        public IReadOnlyList<int> RowBreaks => Positions(_sheet.Xml.GetFirstChild<S.RowBreaks>());

        /// <summary>The columns that start a new page, as set by hand.</summary>
        public IReadOnlyList<int> ColumnBreaks => Positions(_sheet.Xml.GetFirstChild<S.ColumnBreaks>());

        /// <summary>Start a new page with this row.</summary>
        public void AddRowBreak(int row)
        {
            if (row is < 2 or > ExcelOperator.MAX_ROW_COUNT) throw new ArgumentOutOfRangeException(nameof(row), row, "A page can start with row 2 or later.");
            AddBreak(_sheet.Xml.GetFirstChild<S.RowBreaks>() ?? _sheet.AddElement(new S.RowBreaks()), row, ExcelOperator.MAX_COLUMN);
        }

        /// <summary>Start a new page with this column.</summary>
        public void AddColumnBreak(int column)
        {
            if (column is < 2 or > ExcelOperator.MAX_COLUMN) throw new ArgumentOutOfRangeException(nameof(column), column, "A page can start with column 2 or later.");
            AddBreak(_sheet.Xml.GetFirstChild<S.ColumnBreaks>() ?? _sheet.AddElement(new S.ColumnBreaks()), column, ExcelOperator.MAX_ROW_COUNT);
        }

        public void RemoveRowBreak(int row) => RemoveBreaks(_sheet.Xml.GetFirstChild<S.RowBreaks>(), row);
        public void RemoveColumnBreak(int column) => RemoveBreaks(_sheet.Xml.GetFirstChild<S.ColumnBreaks>(), column);

        /// <summary>Remove all page breaks set by hand.</summary>
        public void ClearBreaks()
        {
            RemoveBreaks(_sheet.Xml.GetFirstChild<S.RowBreaks>(), null);
            RemoveBreaks(_sheet.Xml.GetFirstChild<S.ColumnBreaks>(), null);
        }

        // The file holds the last row or column of the page before the break.
        private static List<int> Positions(OpenXmlElement? breaks)
            => breaks?.Elements<S.Break>().Select(b => (int)(b.Id?.Value ?? 0) + 1).Order().ToList() ?? [];

        private static void AddBreak(OpenXmlCompositeElement breaks, int position, int size)
        {
            var items = breaks.Elements<S.Break>().ToList();
            if (items.Find(b => b.Id?.Value == position - 1) is { } known)
            {
                known.ManualPageBreak = true;
            }
            else
            {
                if (items.Count >= MaxBreaks) throw new InvalidOperationException($"Excel allows up to {MaxBreaks} page breaks.");
                var item = new S.Break { Id = (uint)position - 1, Max = (uint)size - 1, ManualPageBreak = true };
                if (items.Find(b => b.Id?.Value > item.Id.Value) is { } next) breaks.InsertBefore(item, next); else breaks.AppendChild(item);
            }
            Count(breaks);
        }

        private static void RemoveBreaks(OpenXmlCompositeElement? breaks, int? position)
        {
            if (breaks == null) return;
            foreach (var item in breaks.Elements<S.Break>().Where(b => position == null || b.Id?.Value == position - 1).ToList()) item.Remove();
            Count(breaks);
        }

        /// <summary>Keep the counts right, or remove an empty list.</summary>
        internal static void Count(OpenXmlCompositeElement breaks)
        {
            if (!breaks.HasChildren) { breaks.Remove(); return; }
            breaks.SetAttribute(new OpenXmlAttribute("count", "", breaks.ChildElements.Count.ToString()));
            breaks.SetAttribute(new OpenXmlAttribute("manualBreakCount", "", breaks.Elements<S.Break>().Count(b => b.ManualPageBreak?.Value == true).ToString()));
        }

        #endregion
    }

    internal enum HeaderFooterPage { All, First, Even }

    /// <summary>
    /// A header or footer with its three sections. The texts may contain Excel's codes; the constants here cover the
    /// usual ones: <c>Center = HeaderFooter.PageNumber + " / " + HeaderFooter.PageCount</c>. A plain "&amp;" has to be
    /// doubled, which <see cref="Escape"/> does.
    /// </summary>
    public sealed class HeaderFooter
    {
        public const string PageNumber = "&P", PageCount = "&N", Date = "&D", Time = "&T", FileName = "&F", FilePath = "&Z", SheetName = "&A";
        private const int MaxLength = 255;

        private readonly SheetContext _sheet;
        private readonly HeaderFooterPage _page;
        private readonly bool _isHeader;

        internal HeaderFooter(SheetContext sheet, HeaderFooterPage page, bool isHeader) => (_sheet, _page, _isHeader) = (sheet, page, isHeader);

        public string Left { get => Sections()[0]; set => Set(0, value); }
        public string Center { get => Sections()[1]; set => Set(1, value); }
        public string Right { get => Sections()[2]; set => Set(2, value); }

        /// <summary>Set all three sections.</summary>
        public void Set(string left = "", string center = "", string right = "") => Write([left, center, right]);

        /// <summary>Make a text appear as it is, even when it contains "&amp;".</summary>
        public static string Escape(string text) => text.Replace("&", "&&");

        internal static S.HeaderFooter Element(SheetContext sheet) => sheet.Xml.GetFirstChild<S.HeaderFooter>() ?? sheet.AddElement(new S.HeaderFooter());

        private string Text => (_sheet.Xml.GetFirstChild<S.HeaderFooter>() is not { } e ? null : (_page, _isHeader) switch
        {
            (HeaderFooterPage.All, true) => e.OddHeader?.Text,
            (HeaderFooterPage.All, false) => e.OddFooter?.Text,
            (HeaderFooterPage.First, true) => e.FirstHeader?.Text,
            (HeaderFooterPage.First, false) => e.FirstFooter?.Text,
            (_, true) => e.EvenHeader?.Text,
            _ => e.EvenFooter?.Text,
        }) is { } text ? SharedStringStore.Decode(text) : "";

        private string[] Sections()
        {
            StringBuilder[] sections = [new(), new(), new()];
            int current = 1; // text before the first code belongs to the center
            var text = Text;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '&' || i + 1 == text.Length) { sections[current].Append(text[i]); continue; }
                char code = text[++i];
                if (code is 'L' or 'C' or 'R') { current = code == 'L' ? 0 : code == 'C' ? 1 : 2; continue; }
                sections[current].Append('&').Append(code);
                if (code != '"') continue;
                // A font name may contain anything up to its closing quotation mark.
                while (i + 1 < text.Length && text[i] is var c)
                {
                    sections[current].Append(text[++i]);
                    if (text[i] == '"') break;
                }
            }
            return sections.Select(s => s.ToString()).ToArray();
        }

        private void Set(int section, string value)
        {
            var sections = Sections();
            sections[section] = value;
            Write(sections);
        }

        private void Write(string[] sections)
        {
            var all = string.Concat(sections.Select((s, i) => string.IsNullOrEmpty(s) ? "" : "&" + "LCR"[i] + s.Replace("\r\n", "\n")));
            if (all.Length > MaxLength) throw new ArgumentException($"A header or footer can have up to {MaxLength} characters, codes included.");
            if (all.Length == 0 && Text.Length == 0) return;

            var e = Element(_sheet);
            string? text = all.Length == 0 ? null : SharedStringStore.Encode(all);
            switch (_page, _isHeader)
            {
                case (HeaderFooterPage.All, true): e.OddHeader = text == null ? null : new S.OddHeader(text); break;
                case (HeaderFooterPage.All, false): e.OddFooter = text == null ? null : new S.OddFooter(text); break;
                case (HeaderFooterPage.First, true): e.FirstHeader = text == null ? null : new S.FirstHeader(text); break;
                case (HeaderFooterPage.First, false): e.FirstFooter = text == null ? null : new S.FirstFooter(text); break;
                case (_, true): e.EvenHeader = text == null ? null : new S.EvenHeader(text); break;
                default: e.EvenFooter = text == null ? null : new S.EvenFooter(text); break;
            }
            if (text == null) return;
            if (_page == HeaderFooterPage.First) e.DifferentFirst = true;
            if (_page == HeaderFooterPage.Even) e.DifferentOddEven = true;
        }
    }
}
