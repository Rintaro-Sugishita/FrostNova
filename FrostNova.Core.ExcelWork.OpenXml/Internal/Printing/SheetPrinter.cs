using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using DocumentFormat.OpenXml;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>What headers and footers need to know about the whole print.</summary>
    internal sealed record PrintInfo(int TotalPages, DateTime Now, string? Location);

    /// <summary>Divides a sheet into pages and draws them.</summary>
    internal sealed partial class SheetPrinter
    {
        /// <summary>The rows and columns of one page.</summary>
        private sealed record PagePart(int Row1, int Row2, int Column1, int Column2, bool RepeatsRows, bool RepeatsColumns);

        private readonly SheetContext _sheet;
        private readonly PageSetup _setup;
        private readonly FontCatalog _fonts;
        private readonly LayoutRules _rules;
        private readonly RuleEvaluator _conditions;
        private readonly TableStyler _tables;
        private readonly Calculator _calculator;
        private readonly Action<string> _omit;
        private readonly TextFormat _normal;
        private readonly bool _isMonochrome, _showsZeros, _showsGridLines, _showsHeadings;
        // Set for an image: the cells to show, or none for the usual ones.
        private readonly bool _isImage;
        private readonly CellArea? _wanted;
        // Whether cells look as in Excel's window, on a page or in an image.
        private readonly bool _isScreen;
        private double Pixel => _isScreen ? 0.75 : 0;
        private readonly List<CellArea> _merges;
        private readonly Dictionary<(int, int), CellArea> _merged = new();
        private readonly Dictionary<(int, int), RuleEffect> _effects = new();

        private readonly int _paper;
        private readonly double _paperWidth, _paperHeight, _left, _top, _right, _bottom;
        private double _scale = 1;
        private Typesetter _type;
        // For the text of shapes and charts where it is set differently from that of cells.
        private readonly Typesetter? _exactType;
        private Typesetter DrawingType => _exactType ?? _type;
        // The positions of the edges of columns and rows at full size, in print and on the screen. Index 0 is unused.
        private double[] _columns = [], _rows = [], _screenColumns = [], _screenRows = [];
        private CellArea _content;
        private readonly List<PagePart> _pages = new();
        private (int From, int To)? _titleRows, _titleColumns;

        public int PageCount => _pages.Count;

        public SheetPrinter(SheetContext sheet, FontCatalog fonts, PrintOptions options, Calculator calculator, Action<string> omit, ImageOptions? image = null, CellArea? wanted = null)
        {
            (_isImage, _isScreen, _wanted) = (image != null, image != null || options.Layout == PrintLayout.Screen, wanted);
            (_sheet, _setup, _fonts, _calculator) = (sheet, new PageSetup(sheet), fonts, calculator);
            sheet.Anchors.Settle();
            _omit = text => omit($"{sheet.Name}: {text}");
            var (name, size) = sheet.Book.Styles.NormalFont;
            _normal = new TextFormat(name ?? "Calibri", size, false, false, Color.Black);
            var face = fonts.Find(_normal.Family, false, false).Face;
            var format = sheet.Xml.SheetFormatProperties;
            _rules = _isScreen ? new ScreenRules(face, size, format, options.ScreenDpi) : options.Layout == PrintLayout.LibreOffice ? new LibreOfficeRules(face, size, format) : new ExcelRules(face, size, format, options.ScreenDpi);
            _conditions = new RuleEvaluator(sheet, calculator, _omit);
            _tables = new TableStyler(sheet, _omit);
            _isMonochrome = image == null && _setup.IsBlackAndWhite;
            (_showsGridLines, _showsHeadings) = image == null ? (_setup.PrintsGridLines, _setup.PrintsHeadings) : (image.ShowsGridLines, image.ShowsHeadings);
            _showsZeros = sheet.Xml.Descendants<S.SheetView>().FirstOrDefault()?.ShowZeros?.Value != false;
            _merges = sheet.Xml.GetFirstChild<S.MergeCells>()?.Elements<S.MergeCell>().Select(m => CellArea.Parse(m.Reference!.Value!)).ToList() ?? [];
            _type = new Typesetter(fonts, _rules, 1);
            if (_isScreen) _exactType = new Typesetter(fonts, new ScreenRules(face, size, format, options.ScreenDpi, isExact: true), 1);

            _paper = (int)(_setup.PaperSize ?? options.DefaultPaperSize);
            var (w, h) = PaperOf((PaperSize)_paper);
            if (_setup.Orientation == PageOrientation.Landscape) (w, h) = (h, w);
            (_paperWidth, _paperHeight) = _rules.Paper(w, h);
            const double cm = 72 / 2.54;
            (_left, _right, _top, _bottom) = (_setup.LeftMargin * cm, _setup.RightMargin * cm, _setup.TopMargin * cm, _setup.BottomMargin * cm);
            if (_rules.HeaderPushes)
            {
                // The margins LibreOffice assumes when the file has none.
                if (sheet.Xml.GetFirstChild<S.PageMargins>() == null) (_left, _right, _top, _bottom) = (1.9 * cm, 1.9 * cm, 2.5 * cm, 2.5 * cm);
                // LibreOffice reserves the space for one line and moves the sheet when the header needs more.
                _top += Math.Max(0, HeaderHeight(_setup.Header) - NominalHeight(_setup.Header));
                _bottom += Math.Max(0, HeaderHeight(_setup.Footer) - NominalHeight(_setup.Footer));
            }
            Measure();
            if (_isImage) return;
            if (_isScreen) DivideLike(new SheetPrinter(sheet, fonts, options with { Layout = PrintLayout.Excel }, calculator, omit));
            else Divide();
        }

        private static (double width, double height) PaperOf(PaperSize paper)
        {
            const double mm = 72 / 25.4, inch = 72;
            return (int)paper switch
            {
                1 or 2 => (8.5 * inch, 11 * inch), 3 => (11 * inch, 17 * inch), 4 => (17 * inch, 11 * inch), 5 => (8.5 * inch, 14 * inch), 6 => (5.5 * inch, 8.5 * inch), 7 => (7.25 * inch, 10.5 * inch),
                8 => (297 * mm, 420 * mm), 11 => (148 * mm, 210 * mm), 12 => (257 * mm, 364 * mm), 13 => (182 * mm, 257 * mm), 14 => (8.5 * inch, 13 * inch), 16 => (10 * inch, 14 * inch), 17 => (11 * inch, 17 * inch),
                20 => (4.125 * inch, 9.5 * inch), 27 => (110 * mm, 220 * mm), 28 => (162 * mm, 229 * mm), 31 => (114 * mm, 162 * mm), 34 => (176 * mm, 125 * mm), 33 => (176 * mm, 250 * mm),
                43 => (100 * mm, 148 * mm), 66 => (420 * mm, 594 * mm), 69 => (200 * mm, 148 * mm), 70 => (105 * mm, 148 * mm), 72 => (240 * mm, 332 * mm), 73 => (216 * mm, 277 * mm), 74 => (120 * mm, 235 * mm), 75 => (90 * mm, 205 * mm),
                88 => (128 * mm, 182 * mm),
                _ => (210 * mm, 297 * mm),
            };
        }

        #region sizes

        private bool IsHidden(int row, int column) => row > 0 && _rows[row + 1] <= _rows[row] || column > 0 && _columns[column + 1] <= _columns[column];

        private void Measure()
        {
            foreach (var merge in _merges)
            {
                // Very large merged areas are only looked up by their corner.
                if ((long)(merge.Row2 - merge.Row1 + 1) * (merge.Column2 - merge.Column1 + 1) > 1_000_000) { _merged[(merge.Row1, merge.Column1)] = merge; continue; }
                for (int r = merge.Row1; r <= merge.Row2; r++) for (int c = merge.Column1; c <= merge.Column2; c++) _merged[(r, c)] = merge;
            }
            _content = ContentArea();
            var areas = PrintAreas();
            int lastRow = areas.Max(a => a.Row2), lastColumn = areas.Max(a => a.Column2);
            // Drawings may reach beyond, and text may run out of the last column.
            lastColumn = Math.Min(ExcelOperator.MAX_COLUMN, Math.Max(lastColumn, _content.Column2) + 40);
            lastRow = Math.Min(ExcelOperator.MAX_ROW_COUNT, Math.Max(lastRow, _content.Row2) + 200);

            _columns = new double[lastColumn + 2];
            _screenColumns = new double[lastColumn + 2];
            for (int c = 1; c <= lastColumn; c++)
            {
                var column = _sheet.FindColumn(c);
                double? width = column?.Width?.Value;
                bool isHidden = column?.Hidden?.Value == true || width == 0;
                _columns[c + 1] = _columns[c] + (isHidden ? 0 : _rules.ColumnWidth(width));
                _screenColumns[c + 1] = _screenColumns[c] + (isHidden ? 0 : _rules.ScreenColumnWidth(width));
            }
            bool hidesOthers = _sheet.Xml.SheetFormatProperties?.ZeroHeight?.Value == true;
            _rows = new double[lastRow + 2];
            _screenRows = new double[lastRow + 2];
            for (int r = 1; r <= lastRow; r++)
            {
                var row = _sheet.FindRow(r);
                double height = 0, screen = 0;
                if (row == null ? !hidesOthers : row.Hidden?.Value != true)
                {
                    bool isFixed = row?.Height != null && (row.CustomHeight?.Value == true || _rules.KeepsFittedHeights);
                    height = _rules.RowHeight(screen = isFixed ? row!.Height!.Value : _rules.DefaultRowHeight);
                    if (!isFixed)
                    {
                        double fitted = row != null ? FittedHeight(r) : 0;
                        if (!_rules.KeepsFittedHeights) fitted = Math.Max(fitted, _rules.FittedHeight([], _normal.Size, false));
                        if (fitted > height + 0.01) (screen, height) = (screen * fitted / height, fitted);
                    }
                }
                _rows[r + 1] = _rows[r] + height;
                _screenRows[r + 1] = _screenRows[r] + screen;
            }
        }

        /// <summary>The height the contents of a row need when it has no height of its own.</summary>
        private double FittedHeight(int row)
        {
            double result = 0;
            foreach (var (_, column, cell) in _sheet.CellsIn(new CellArea(row, 1, row, ExcelOperator.MAX_COLUMN)))
            {
                var style = _sheet.Book.Styles.Read(_sheet.StyleOf(cell));
                bool isMerged = _merged.ContainsKey((row, column)), isEmpty = cell.CellValue == null && cell.InlineString == null;
                if (style.FontSize == _normal.Size && !style.IsWrapped && style.Rotation == 0 && !style.IsVerticalText && _sheet.RunsOf(cell) == null && _rules.KeepsFittedHeights) continue;
                var format = Format(style);
                bool wraps = style.IsWrapped || style.HorizontalAlignment is HorizontalAlignment.Justify or HorizontalAlignment.Distributed || style.VerticalAlignment is VerticalAlignment.Justify or VerticalAlignment.Distributed;
                List<TextLine> lines = [];
                if (!isMerged && !isEmpty && column < _columns.Length - 1)
                {
                    var texts = Texts(row, column, style, out _);
                    var face = _fonts.Find(format.Family, false, false).Face;
                    double available = _columns[column + 1] - _columns[column] - _rules.InsetLeft(face, format.Size, 1) - _rules.InsetRight(face, format.Size, 1);
                    lines = _type.Lines(texts, wraps && available > 0 ? available : null);
                    if (style.Rotation != 0 || style.IsVerticalText)
                    {
                        double angle = Math.Abs(style.Rotation) * Math.PI / 180;
                        result = Math.Max(result, style.IsVerticalText ? lines.Max(l => l.Glyphs.Count * l.Height) : lines.Max(l => l.Width) * Math.Sin(angle) + lines.Sum(l => l.Height) * Math.Cos(angle) + 2);
                        continue;
                    }
                }
                // Merged cells count with their font as long as they are in one row and do not wrap.
                else if (_rules.KeepsFittedHeights && (!isMerged || !wraps && _merged[(row, column)] is var merge && merge.Row1 == merge.Row2)) lines = _type.Lines([new StyledText("", format)]);
                // LibreOffice looks at the text itself only when it can take several lines or has several formats.
                if (!_rules.KeepsFittedHeights && !wraps && _sheet.RunsOf(cell) == null) lines = [];
                result = Math.Max(result, _rules.FittedHeight(lines, style.FontSize, wraps));
            }
            return Math.Min(result, 409.5 * 1.1);
        }

        #endregion

        #region pages

        /// <summary>The cells that show something, from A1.</summary>
        private CellArea ContentArea()
        {
            int lastRow = 0, lastColumn = 0;
            void Include(int row, int column) => (lastRow, lastColumn) = (Math.Max(lastRow, row), Math.Max(lastColumn, column));
            foreach (var (row, column, cell) in _sheet.CellsIn(SheetContext.Everything))
            {
                bool isShown = cell.CellValue != null || cell.InlineString != null;
                if (!isShown)
                {
                    var style = _sheet.Book.Styles.Read(_sheet.StyleOf(cell));
                    isShown = style.Background != null || style.LeftBorder.Style != 0 || style.RightBorder.Style != 0 || style.TopBorder.Style != 0 || style.BottomBorder.Style != 0 || style.Diagonal != 0;
                }
                if (isShown) Include(row, column);
            }
            foreach (var merge in _merges) if (merge.Row1 <= lastRow && merge.Column1 <= lastColumn) Include(merge.Row2, merge.Column2);
            foreach (var table in _tables.Areas) Include(table.Row2, table.Column2);
            foreach (var (row, column) in DrawingEnds()) Include(Math.Min(row, ExcelOperator.MAX_ROW_COUNT), Math.Min(column, ExcelOperator.MAX_COLUMN));
            return new CellArea(1, 1, lastRow, lastColumn);
        }

        private List<CellArea> PrintAreas()
        {
            if (_wanted is { } wanted)
            {
                // Whole columns and rows end where the content does.
                return [wanted with { Row2 = wanted.Row2 == ExcelOperator.MAX_ROW_COUNT ? Math.Max(wanted.Row1, _content.Row2) : wanted.Row2, Column2 = wanted.Column2 == ExcelOperator.MAX_COLUMN ? Math.Max(wanted.Column1, _content.Column2) : wanted.Column2 }];
            }
            var result = new List<CellArea>();
            foreach (var part in (_setup.PrintArea ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!FormulaRef.TryParse(part.Trim(), out var r)) continue;
                // Whole columns and rows end where the content does.
                result.Add(r.Area with { Row2 = Math.Min(r.Area.Row2, r.Kind == FormulaRef.Notation.Columns ? Math.Max(r.Area.Row1, _content.Row2) : r.Area.Row2), Column2 = Math.Min(r.Area.Column2, r.Kind == FormulaRef.Notation.Rows ? Math.Max(r.Area.Column1, _content.Column2) : r.Area.Column2) });
            }
            if (_setup.PrintArea != null && result.Count == 0) _omit("The print area is not a plain range, so the whole sheet was printed.");
            return result.Count > 0 ? result : [new CellArea(1, 1, Math.Max(1, _content.Row2), Math.Max(1, _content.Column2))];
        }

        private double HeadingWidth(int lastRow) => !_showsHeadings ? 0 : _type.WidthOf(new string('0', Math.Max(3, lastRow.ToString().Length)), _normal) is var digits ? _rules.HeadingWidth(digits / _type.Scale) * _scale : 0;
        private double HeadingHeight => !_showsHeadings ? 0 : _type.Heights(_normal) is var (a, b) ? (a + b) * (_scale / _type.Scale) + _rules.HeadingExtra : 0;

        private static (int, int)? Span(string? text, bool isRows)
            => FormulaRef.TryParse(text ?? "", out var r) ? isRows ? (r.Area.Row1, r.Area.Row2) : (r.Area.Column1, r.Area.Column2) : null;

        private double AvailableWidth => _paperWidth - _left - _right;
        private double AvailableHeight => _paperHeight - _top - _bottom;

        private void Divide()
        {
            _titleRows = Span(_setup.TitleRows, true);
            _titleColumns = Span(_setup.TitleColumns, false);
            var areas = PrintAreas();
            if (_setup.PrintArea == null)
            {
                if (_content.Row2 == 0) return; // nothing to print
                areas[0] = WithOverflow(areas[0]);
            }

            if (_setup.IsFitToPages)
            {
                var page = _sheet.Xml.GetFirstChild<S.PageSetup>();
                int wide = (int)(page?.FitToWidth?.Value ?? 1), tall = (int)(page?.FitToHeight?.Value ?? 1);
                int percent = 100;
                for (; percent > 10; percent--)
                {
                    _scale = percent / 100.0;
                    _type = new Typesetter(_fonts, _rules, _scale);
                    if (areas.All(a => (wide == 0 || Cut(a, false, true).Count <= wide) && (tall == 0 || Cut(a, true, true).Count <= tall))) break;
                }
                _scale = percent / 100.0;
            }
            else
            {
                _scale = Math.Clamp(_setup.Scale, 10, 400) / 100.0;
            }
            _type = new Typesetter(_fonts, _rules, _scale);
            (_columns, _rows) = (Snap(_columns), Snap(_rows));

            foreach (var area in areas)
            {
                var rows = Cut(area, true, _setup.IsFitToPages);
                var columns = Cut(area, false, _setup.IsFitToPages);
                PagePart Part((int from, int to) r, (int from, int to) c)
                    => new(r.from, r.to, c.from, c.to, _titleRows is { } tr && r.from > tr.To, _titleColumns is { } tc && c.from > tc.To);
                var parts = _setup.IsOverThenDown ? rows.SelectMany(r => columns.Select(c => Part(r, c))) : columns.SelectMany(c => rows.Select(r => Part(r, c)));
                foreach (var part in parts)
                {
                    if (_rules.SkipsBlankPages && IsBlank(part)) continue;
                    _pages.Add(part);
                }
            }
            // Excel leaves out blank pages at the end only.
            while (_pages.Count > 1 && _pages[^1] is { RepeatsRows: false, RepeatsColumns: false } && IsBlank(_pages[^1])) _pages.RemoveAt(_pages.Count - 1);
        }

        /// <summary>
        /// Take over the pages of Excel's print, which the workbook was made for. The sizes on the screen differ a little, so
        /// all pages get smaller where one would not fit any more.
        /// </summary>
        private void DivideLike(SheetPrinter print)
        {
            (_titleRows, _titleColumns, _scale) = (print._titleRows, print._titleColumns, print._scale);
            _pages.AddRange(print._pages);
            double scale = _scale;
            foreach (var part in _pages)
            {
                var (width, height) = SizeOf(part);
                var (printedWidth, printedHeight) = print.SizeOf(part);
                // What was too large for its page before may stay so.
                scale = Math.Min(scale, _scale * Math.Min(Math.Max(AvailableWidth, printedWidth) / width, Math.Max(AvailableHeight, printedHeight) / height));
            }
            _scale = scale;
        }

        /// <summary>The space a page needs with its headings and repeated rows and columns.</summary>
        private (double width, double height) SizeOf(PagePart part)
        {
            double Size(double[] edges, int from, int to) => (edges[to + 1] - edges[from]) * _scale;
            double width = HeadingWidth(PrintAreas().Max(a => a.Row2)) + Size(_columns, part.Column1, part.Column2) + (part.RepeatsColumns && _titleColumns is { } c ? Size(_columns, c.From, c.To) : 0);
            double height = HeadingHeight + Size(_rows, part.Row1, part.Row2) + (part.RepeatsRows && _titleRows is { } r ? Size(_rows, r.From, r.To) : 0);
            return (Math.Max(width, 0.01), Math.Max(height, 0.01));
        }

        /// <summary>Give all sizes the value they really get at the chosen scale.</summary>
        private double[] Snap(double[] edges)
        {
            var result = new double[edges.Length];
            for (int i = 1; i + 1 < edges.Length; i++) result[i + 1] = result[i] + _rules.Scaled(edges[i + 1] - edges[i], _scale) / _scale;
            return result;
        }

        private bool IsBlank(PagePart part)
        {
            var area = new CellArea(part.Row1, part.Column1, part.Row2, part.Column2);
            foreach (var (row, column, cell) in _sheet.CellsIn(area))
            {
                if (cell.CellValue != null || cell.InlineString != null) return false;
                var s = _sheet.Book.Styles.Read(_sheet.StyleOf(cell));
                if (s.Background != null || s.LeftBorder.Style != 0 || s.RightBorder.Style != 0 || s.TopBorder.Style != 0 || s.BottomBorder.Style != 0) return false;
            }
            if (_merges.Any(m => m.Intersects(area))) return false;
            return !Drawings().Any(d => d.X < _columns[part.Column2 + 1] && d.X + d.Width > _columns[part.Column1] && d.Y < _rows[part.Row2 + 1] && d.Y + d.Height > _rows[part.Row1]);
        }

        /// <summary>Divide the rows or columns of an area into pages.</summary>
        private List<(int from, int to)> Cut(CellArea area, bool isRows, bool ignoresBreaks)
        {
            var edges = isRows ? _rows : _columns;
            var (first, last, titles) = isRows ? (area.Row1, area.Row2, _titleRows) : (area.Column1, area.Column2, _titleColumns);
            double page = (isRows ? AvailableHeight - HeadingHeight : AvailableWidth - HeadingWidth(area.Row2)) - _rules.PageReserve * (isRows || ignoresBreaks ? 1 : 0) + 0.02;
            var breaks = (ignoresBreaks ? [] : isRows ? _setup.RowBreaks : _setup.ColumnBreaks).ToHashSet();
            double Size(int i)
            {
                double size = (edges[i + 1] - edges[i]) * _scale;
                // At other scales Excel rounds columns up to whole dots when it looks for the scale that fits.
                if (ignoresBreaks && !isRows && _rules.KeepsFittedHeights) return Math.Ceiling(size / 0.12 - 0.001) * 0.12;
                // Rows count with the height they get in the end, or the last ones would not fit.
                return ignoresBreaks && isRows ? _rules.Scaled(edges[i + 1] - edges[i], _scale) : size;
            }
            double repeated = titles is { } t ? Enumerable.Range(t.From, t.To - t.From + 1).Where(i => i + 1 < edges.Length).Sum(Size) : 0;
            var result = new List<(int, int)>();
            int start = first;
            double used = 0;
            for (int i = first; i <= last; i++)
            {
                double size = Size(i), limit = titles is { } r && start > r.To ? Math.Max(page - repeated, page * 0.1) : page;
                if (i > start && (used + size > limit && size > 0 || breaks.Contains(i)))
                {
                    result.Add((start, i - 1));
                    (start, used) = (i, 0);
                }
                used += size;
            }
            result.Add((start, last));
            return result;
        }

        /// <summary>Include the empty columns that text of the last cells runs into.</summary>
        private CellArea WithOverflow(CellArea area)
        {
            int last = area.Column2;
            foreach (var row in _sheet.Data.Elements<S.Row>())
            {
                if (row.Hidden?.Value == true || row.Elements<S.Cell>().LastOrDefault(c => c.CellValue != null || c.InlineString != null) is not { } cell) continue;
                var position = CellArea.Parse(cell.CellReference!.Value!);
                if (cell.DataType?.Value != S.CellValues.SharedString && cell.DataType?.Value != S.CellValues.String && cell.DataType?.Value != S.CellValues.InlineString) continue;
                var style = _sheet.Book.Styles.Read(_sheet.StyleOf(cell));
                if (style.IsWrapped || style.IsShrunkToFit || style.Rotation != 0 || style.IsVerticalText || style.HorizontalAlignment is not (HorizontalAlignment.General or HorizontalAlignment.Left or HorizontalAlignment.Center) || _merged.ContainsKey((position.Row1, position.Column1))) continue;
                if (_sheet.RawValue(cell) is not string text || text.Length < 4) continue;
                double end = _columns[position.Column1] + _type.Lines(Texts(position.Row1, position.Column1, style, out _)).Max(l => l.Width) + 2;
                if (style.HorizontalAlignment == HorizontalAlignment.Center) end = (end + _columns[position.Column1 + 1]) / 2;
                while (last + 2 < _columns.Length && _columns[last + 1] < end) last++;
            }
            return area with { Column2 = last };
        }

        #endregion

        #region drawing

        private Color Shade(Color? color) => _isMonochrome ? Color.Black : color ?? Color.Black;

        public PrintPage Render(int index, int number, PrintInfo info)
        {
            var part = _pages[index];
            var page = new PrintPage(_paperWidth, _paperHeight) { Paper = _paper, IsLandscape = _setup.Orientation == PageOrientation.Landscape };
            double headingWidth = HeadingWidth(PrintAreas().Max(a => a.Row2)), headingHeight = HeadingHeight;
            var titleRows = part.RepeatsRows ? _titleRows : null;
            var titleColumns = part.RepeatsColumns ? _titleColumns : null;
            double titleWidth = titleColumns is { } tc ? (_columns[tc.To + 1] - _columns[tc.From]) * _scale : 0, titleHeight = titleRows is { } tr ? (_rows[tr.To + 1] - _rows[tr.From]) * _scale : 0;
            double bodyWidth = (_columns[part.Column2 + 1] - _columns[part.Column1]) * _scale, bodyHeight = (_rows[part.Row2 + 1] - _rows[part.Row1]) * _scale;
            double x = _left, y = _top, frame = _showsHeadings ? _rules.HeadingFrame : 0;
            if (_setup.IsCenteredHorizontally) x += Math.Max(0, (AvailableWidth - headingWidth - titleWidth - bodyWidth - frame) / 2);
            if (_setup.IsCenteredVertically) y += Math.Max(0, (AvailableHeight - headingHeight - titleHeight - bodyHeight - frame) / 2);

            var columnSpans = new List<(int from, int to, double at)>();
            if (titleColumns is { } c) columnSpans.Add((c.From, c.To, x + headingWidth));
            columnSpans.Add((part.Column1, part.Column2, x + headingWidth + titleWidth));
            var rowSpans = new List<(int from, int to, double at)>();
            if (titleRows is { } r) rowSpans.Add((r.From, r.To, y + headingHeight));
            rowSpans.Add((part.Row1, part.Row2, y + headingHeight + titleHeight));

            if (!_isScreen)
            {
                DrawSheet(page, x, y, headingWidth, headingHeight, columnSpans, rowSpans);
                DrawHeaderAndFooter(page, index, number, info);
                return page;
            }
            // The screen is drawn at 100 % and then made smaller or larger as a whole, so that no line breaks elsewhere.
            double scale = _scale;
            var screen = new PrintPage(_paperWidth / scale, _paperHeight / scale);
            _scale = 1;
            DrawSheet(screen, 0, 0, headingWidth / scale, headingHeight / scale, columnSpans.Select(s => (s.from, s.to, (s.at - x) / scale)).ToList(), rowSpans.Select(s => (s.from, s.to, (s.at - y) / scale)).ToList());
            _scale = scale;
            page.Add(screen, scale, x, y);
            DrawHeaderAndFooter(page, index, number, info);
            return page;
        }

        private void DrawSheet(PrintPage page, double x, double y, double headingWidth, double headingHeight, List<(int from, int to, double at)> columnSpans, List<(int from, int to, double at)> rowSpans)
        {
            var regions = rowSpans.SelectMany(rs => columnSpans.Select(cs => new Region(this, page, new CellArea(rs.from, cs.from, rs.to, cs.to), cs.at, rs.at))).ToList();
            foreach (var region in regions) region.DrawFills();
            foreach (var region in regions) region.DrawContents();
            foreach (var region in regions) region.DrawBorders();
            if (_showsHeadings) DrawHeadings(page, x, y, headingWidth, headingHeight, columnSpans, rowSpans);
            foreach (var region in regions) region.DrawDrawings();
        }

        /// <summary>Draw cells as the screen shows them, on a page of their own that starts with the headings.</summary>
        public PrintPage RenderCells()
        {
            var area = PrintAreas()[0];
            if (_wanted == null && _setup.PrintArea == null) area = WithOverflow(area);
            double x = HeadingWidth(area.Row2), y = HeadingHeight, width = _columns[area.Column2 + 1] - _columns[area.Column1], height = _rows[area.Row2 + 1] - _rows[area.Row1];
            var page = new PrintPage(x + width, y + height);
            var region = new Region(this, page, area, x, y);
            region.DrawFills();
            region.DrawContents();
            region.DrawBorders();
            if (_showsHeadings) DrawHeadings(page, 0, 0, x, y, [(area.Column1, area.Column2, x)], [(area.Row1, area.Row2, y)]);
            region.DrawDrawings();
            return page;
        }

        private OpenXmlElement? _only;

        /// <summary>Draw one chart, shape or picture alone, and say where it is on the page.</summary>
        public (PrintPage page, double left, double top, double width, double height) RenderDrawing(OpenXmlElement element)
        {
            var placed = Drawings().FirstOrDefault(d => d.Element == element || element.Ancestors().Contains(d.Element)) ?? throw new InvalidOperationException("The drawing is hidden or was removed from the sheet.");
            var page = new PrintPage(placed.X + placed.Width, placed.Y + placed.Height);
            _only = element;
            DrawDrawing(page, placed, placed.X, placed.Y, placed.Width, placed.Height);
            _only = null;
            // A chart keeps to its frame; a shape can be turned or stand out with its lines.
            if (placed.Element == element && element is DocumentFormat.OpenXml.Drawing.Spreadsheet.GraphicFrame) return (page, placed.X, placed.Y, placed.Width, placed.Height);
            var (left, top, right, bottom) = page.Bounds();
            return (page, left, top, right - left, bottom - top);
        }

        internal static readonly Color GridLineColor = Color.FromArgb(0xD4, 0xD4, 0xD4), HeadingLine = Color.FromArgb(0xB0, 0xB0, 0xB0), HeadingFill = Color.FromArgb(0xE6, 0xE6, 0xE6);

        private void DrawHeadings(PrintPage page, double x, double y, double width, double height, List<(int from, int to, double at)> columns, List<(int from, int to, double at)> rows)
        {
            double line = _rules.Border(BorderStyle.Thin).thickness * _scale, shift = _rules.LineOffset;
            void Put(string text, double left, double top, double right, double bottom, double rise)
            {
                var set = _type.Lines([new StyledText(text, _normal)])[0];
                _type.Draw(page, set, (left + right - set.Width) / 2 + 2 * shift, (top + bottom - set.Height) / 2 + set.Above - rise);
            }
            double end = columns[^1].at + (_columns[columns[^1].to + 1] - _columns[columns[^1].from]) * _scale, foot = rows[^1].at + (_rows[rows[^1].to + 1] - _rows[rows[^1].from]) * _scale;
            var ink = _isScreen ? HeadingLine : Color.Black;
            if (_isScreen && !_isMonochrome)
            {
                page.Fill(x, y, end, y + height, HeadingFill);
                page.Fill(x, y, x + width, foot, HeadingFill);
            }
            page.Line(x + shift, y + shift - line / 2, x + shift, foot + shift + line / 2, line, ink);
            page.Line(x + shift - line / 2, y + shift, end + shift + line / 2, y + shift, line, ink);
            if (_rules.KeepsFittedHeights)
            {
                page.Line(end + shift, y + shift, end + shift, foot + shift + line / 2, line, ink);
                page.Line(x + shift, foot + shift, end + shift + line / 2, foot + shift, line, ink);
            }
            foreach (var (from, to, at) in columns)
            {
                for (int c = from; c <= to; c++)
                {
                    if (IsHidden(0, c)) continue;
                    double left = at + (_columns[c] - _columns[from]) * _scale, right = at + (_columns[c + 1] - _columns[from]) * _scale;
                    Put(ExcelFunctions.GetColumnName(c), left, y, right, y + height, 0);
                    page.Line(right + shift, y + shift, right + shift, y + height + shift, line, ink);
                }
                page.Line(at + shift, y + shift, at + shift, y + height + shift, line, ink);
                page.Line(at + shift, y + height + shift, at + (_columns[to + 1] - _columns[from]) * _scale + shift, y + height + shift, line, ink);
            }
            foreach (var (from, to, at) in rows)
            {
                for (int r = from; r <= to; r++)
                {
                    if (IsHidden(r, 0)) continue;
                    double top = at + (_rows[r] - _rows[from]) * _scale, bottom = at + (_rows[r + 1] - _rows[from]) * _scale;
                    Put(r.ToString(CultureInfo.InvariantCulture), x, top, x + width, bottom, _rules.HeadingExtra * 2.5);
                    page.Line(x + shift, bottom + shift, x + width + shift, bottom + shift, line, ink);
                }
                page.Line(x + shift, at + shift, x + width + shift, at + shift, line, ink);
                page.Line(x + width + shift, at + shift, x + width + shift, at + (_rows[to + 1] - _rows[from]) * _scale + shift, line, ink);
            }
        }

        #endregion

        #region cell contents

        private TextFormat Format(CellStyle style) => new(style.FontFamily.Length > 0 ? style.FontFamily : _normal.Family, style.FontSize, style.IsBold, style.IsItalic, Shade(style.Foreground), style.Underline, style.IsStrikethrough, style.FontPosition);

        /// <summary>The cells of an area that may have a look: those in the file and those of tables, whose empty cells may be missing.</summary>
        private IEnumerable<(int row, int column)> StyledCells(CellArea area)
        {
            var tables = _tables.Areas.Where(t => t.Intersects(area)).ToList();
            foreach (var (row, column, _) in _sheet.CellsIn(area)) yield return (row, column);
            foreach (var t in tables)
                for (int row = Math.Max(t.Row1, area.Row1); row <= Math.Min(t.Row2, area.Row2); row++)
                    for (int column = Math.Max(t.Column1, area.Column1); column <= Math.Min(t.Column2, area.Column2); column++)
                        if (_sheet.FindCell(row, column) == null) yield return (row, column);
        }

        /// <summary>How a cell looks once the conditional formats are applied.</summary>
        private RuleEffect Look(int row, int column)
        {
            if (_effects.TryGetValue((row, column), out var known)) return known;
            var style = _sheet.Book.Styles.Read(_sheet.StyleAt(row, column));
            if (_tables.HasTables) style = _tables.Apply(row, column, style);
            return _effects[(row, column)] = _conditions.HasRules ? _conditions.Apply(row, column, style) : new RuleEffect(style);
        }

        /// <summary>The value to print. Formulas without a stored result are calculated.</summary>
        private object? ValueOf(S.Cell cell, int row, int column)
        {
            if (cell.CellFormula == null || cell.CellValue != null) return _sheet.RawValue(cell);
            try { return _calculator.CellValue(_sheet, row, column, 0); }
            catch (UnsupportedFormulaException e)
            {
                _omit($"{new CellArea(row, column, row, column)} has no result: {e.Message}");
                return null;
            }
        }

        /// <summary>The text of a cell with its formats.</summary>
        private List<StyledText> Texts(int row, int column, CellStyle style, out object? value)
        {
            value = null;
            if (_sheet.FindCell(row, column) is not { } cell) return [];
            value = ValueOf(cell, row, column);
            var format = Format(style);
            switch (value)
            {
                case null: return [];
                case bool b: return [new StyledText(b ? "TRUE" : "FALSE", format)];
                case ExcelError e: return [new StyledText(e.Code, format)];
                case double d:
                    if (d == 0 && !_showsZeros) return [];
                    var code = style.Format;
                    // LibreOffice shows Excel's built-in Japanese date without a year in a form of its own.
                    if (!_rules.KeepsFittedHeights && code == "m月d日" && !_sheet.Book.Styles.IsDeclared(code)) code = "mm\"月\"dd\"日\"";
                    var (text, color) = DisplayText.Shown(d, code, _sheet.Book.Uses1904);
                    return [new StyledText(text, color is { } c && !_isMonochrome ? format with { Color = c } : format)];
            }
            var content = ((string)value).Replace("\r\n", "\n");
            if (_sheet.RunsOf(cell) is not { } runs) return [new StyledText(DisplayText.OfText(content, style.Format), format)];
            var result = new List<StyledText>();
            foreach (var run in runs)
            {
                var part = SharedStringStore.Decode(run.Text?.Text ?? "").Replace("\r\n", "\n");
                if (part.Length == 0) continue;
                if (run.RunProperties is not { } p) { result.Add(new StyledText(part, format)); continue; }
                result.Add(new StyledText(part, new TextFormat(p.GetFirstChild<S.RunFont>()?.Val?.Value ?? format.Family, p.GetFirstChild<S.FontSize>()?.Val?.Value ?? format.Size,
                    StyleStore.IsOn(p.GetFirstChild<S.Bold>()), StyleStore.IsOn(p.GetFirstChild<S.Italic>()), Shade(_sheet.Book.Styles.Resolve(p.GetFirstChild<S.Color>()) ?? (p.GetFirstChild<S.Color>() == null ? style.Foreground : null)),
                    StyleStore.UnderlineOf(p.GetFirstChild<S.Underline>()), StyleStore.IsOn(p.GetFirstChild<S.Strike>()),
                    p.GetFirstChild<S.VerticalTextAlignment>()?.Val?.InnerText switch { "superscript" => FontPosition.Superscript, "subscript" => FontPosition.Subscript, _ => FontPosition.Normal })));
            }
            return result;
        }

        #endregion

        #region header and footer

        private double HeaderHeight(HeaderFooter content)
        {
            if (content.Left.Length + content.Center.Length + content.Right.Length == 0) return 0;
            var info = new PrintInfo(1, DateTime.Now, null);
            return new[] { content.Left, content.Center, content.Right }.Where(s => s.Length > 0).DefaultIfEmpty(" ").Max(s => new Typesetter(_fonts, _rules, 1).Lines(HeaderTexts(s, 1, info)).Sum(l => l.Height));
        }

        /// <summary>What LibreOffice expects a header to need when it opens the file: the font size of each line.</summary>
        private double NominalHeight(HeaderFooter content)
        {
            var info = new PrintInfo(1, DateTime.Now, null);
            return new[] { content.Left, content.Center, content.Right }.Where(s => s.Length > 0).DefaultIfEmpty(" ").Max(s => new Typesetter(_fonts, _rules, 1).Lines(HeaderTexts(s, 1, info)).Sum(l => l.Glyphs.Count == 0 ? _normal.Size : l.Glyphs.Max(g => g.Format.Size)));
        }

        private void DrawHeaderAndFooter(PrintPage page, int index, int number, PrintInfo info)
        {
            var (header, footer) = index == 0 && _setup.IsFirstPageDifferent ? (_setup.FirstPageHeader, _setup.FirstPageFooter)
                : _setup.IsEvenPageDifferent && number % 2 == 0 ? (_setup.EvenPageHeader, _setup.EvenPageFooter) : (_setup.Header, _setup.Footer);
            const double cm = 72 / 2.54;
            var element = _sheet.Xml.GetFirstChild<S.HeaderFooter>();
            var type = new Typesetter(_fonts, _rules, _rules.ScalesHeader && element?.ScaleWithDoc?.Value != false ? _scale : 1);
            double left = _left, right = _paperWidth - _right;
            if (element?.AlignWithMargins?.Value == false) (left, right) = (0.7 * 72, _paperWidth - 0.7 * 72);
            double headerHeight = _rules.HeaderPushes ? HeaderHeight(header) : 0, footerHeight = _rules.HeaderPushes ? HeaderHeight(footer) : 0;
            void Draw(string text, int position, bool isHeader)
            {
                if (text.Length == 0) return;
                var lines = type.Lines(HeaderTexts(text, number, info));
                double y = isHeader ? _setup.HeaderMargin * cm + _rules.HeaderDrop : _paperHeight - _setup.FooterMargin * cm - lines.Sum(l => l.Height) - _rules.FooterRise;
                // LibreOffice puts the shorter sections in the middle.
                if (_rules.HeaderPushes) y += ((isHeader ? headerHeight : -footerHeight) + (isHeader ? -1 : 1) * lines.Sum(l => l.Height)) / 2;
                foreach (var line in lines)
                {
                    double x = position == 0 ? left + 2 * _rules.LineOffset : position == 1 ? (left + right - line.Width) / 2 : right - line.Width - 2 * _rules.LineOffset;
                    type.Draw(page, line, x, y + line.Above);
                    y += line.Height;
                }
            }
            foreach (var (content, isHeader) in new[] { (header, true), (footer, false) })
            {
                Draw(content.Left, 0, isHeader);
                Draw(content.Center, 1, isHeader);
                Draw(content.Right, 2, isHeader);
            }
        }

        /// <summary>The text of a section with its codes replaced.</summary>
        private List<StyledText> HeaderTexts(string section, int number, PrintInfo info)
        {
            var result = new List<StyledText>();
            var format = _normal;
            var text = new StringBuilder();
            void End()
            {
                if (text.Length > 0) result.Add(new StyledText(text.ToString(), format));
                text.Clear();
            }
            for (int i = 0; i < section.Length; i++)
            {
                if (section[i] != '&' || i + 1 == section.Length) { text.Append(section[i]); continue; }
                char code = section[++i];
                if (char.IsAsciiDigit(code))
                {
                    int end = i;
                    while (end < section.Length && end < i + 3 && char.IsAsciiDigit(section[end])) end++;
                    End();
                    format = format with { Size = Math.Max(1, int.Parse(section[i..end], CultureInfo.InvariantCulture)) };
                    i = end - 1;
                    continue;
                }
                switch (char.ToUpperInvariant(code))
                {
                    case '&': text.Append('&'); break;
                    case 'P':
                        // "&P+1" and "&P-1" shift the number.
                        var shift = Regex.Match(section[(i + 1)..], @"^[+-]\d+");
                        text.Append(number + (shift.Success ? int.Parse(shift.Value, CultureInfo.InvariantCulture) : 0));
                        i += shift.Length;
                        break;
                    case 'N': text.Append(info.TotalPages); break;
                    case 'D': text.Append(info.Now.ToString("yyyy/M/d", CultureInfo.InvariantCulture)); break;
                    case 'T': text.Append(info.Now.ToString("H:mm", CultureInfo.InvariantCulture)); break;
                    case 'F': text.Append(info.Location == null ? "Book1" : Path.GetFileName(info.Location)); break;
                    case 'Z': if (info.Location != null) text.Append(Path.GetDirectoryName(info.Location)).Append(Path.DirectorySeparatorChar); break;
                    case 'A': text.Append(_sheet.Name); break;
                    case 'B': End(); format = format with { Bold = !format.Bold }; break;
                    case 'I': End(); format = format with { Italic = !format.Italic }; break;
                    case 'U': End(); format = format with { Underline = format.Underline == UnderlineStyle.Single ? UnderlineStyle.None : UnderlineStyle.Single }; break;
                    case 'E': End(); format = format with { Underline = format.Underline == UnderlineStyle.Double ? UnderlineStyle.None : UnderlineStyle.Double }; break;
                    case 'S': End(); format = format with { Strike = !format.Strike }; break;
                    case 'X': End(); format = format with { Position = format.Position == FontPosition.Superscript ? FontPosition.Normal : FontPosition.Superscript }; break;
                    case 'Y': End(); format = format with { Position = format.Position == FontPosition.Subscript ? FontPosition.Normal : FontPosition.Subscript }; break;
                    case 'G': _omit("The picture in the header or footer is not printed."); break;
                    case 'K':
                        End();
                        var rgb = Regex.Match(section[(i + 1)..], "^[0-9A-Fa-f]{6}");
                        var theme = Regex.Match(section[(i + 1)..], @"^(\d\d)([+-])(\d{3})");
                        if (theme.Success)
                        {
                            var color = _sheet.Book.Styles.Theme.ElementAtOrDefault(int.Parse(theme.Groups[1].Value, CultureInfo.InvariantCulture));
                            format = format with { Color = Shade(StyleStore.Tint(color, (theme.Groups[2].Value == "-" ? -1 : 1) * int.Parse(theme.Groups[3].Value, CultureInfo.InvariantCulture) / 100.0)) };
                        }
                        else if (rgb.Success) format = format with { Color = Shade(StyleStore.Parse(rgb.Value)) };
                        i += theme.Success ? theme.Length : rgb.Length;
                        break;
                    case '"':
                        int close = section.IndexOf('"', i + 1);
                        if (close < 0) break;
                        End();
                        var font = section[(i + 1)..close].Split(',');
                        if (font[0] is not ("-" or "")) format = format with { Family = font[0] };
                        if (font.Length > 1) format = format with { Bold = Regex.IsMatch(font[1], "Bold|太字", RegexOptions.IgnoreCase), Italic = Regex.IsMatch(font[1], "Italic|Oblique|斜体", RegexOptions.IgnoreCase) };
                        i = close;
                        break;
                }
            }
            End();
            return result;
        }

        #endregion
    }
}
