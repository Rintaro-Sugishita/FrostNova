using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>Cell access for one worksheet, with an index so that lookups do not scan the XML.</summary>
    internal sealed partial class SheetContext
    {
        private sealed class RowEntry(S.Row element)
        {
            public S.Row Element { get; } = element;
            public SortedList<int, S.Cell> Cells { get; } = new();
        }

        private SortedList<int, RowEntry>? _rows;

        public WorkbookContext Book { get; }
        public S.Sheet Entry { get; }
        public WorksheetPart Part { get; }

        public SheetContext(WorkbookContext book, S.Sheet entry, WorksheetPart part)
        {
            Book = book;
            Entry = entry;
            Part = part;
            Anchors = new AnchorStore(this);
            FormControls = new FormControlStore(this);
        }

        /// <summary>The places of the drawings.</summary>
        public AnchorStore Anchors { get; }

        public FormControlStore FormControls { get; }

        public string Name => Entry.Name?.Value ?? "";
        public S.Worksheet Xml => Part.Worksheet!;
        public S.SheetData Data => Xml.GetFirstChild<S.SheetData>() ?? AddElement(new S.SheetData());

        /// <summary>Add a worksheet child at the position the schema requires.</summary>
        public T AddElement<T>(T element) where T : OpenXmlElement
        {
            // The SDK loses its way when there is content with alternatives, such as form controls.
            if (Xml.ChildElements.Any(e => e is AlternateContent)) InsertInOrder(element);
            else if (!Xml.AddChild(element, false)) Xml.AppendChild(element);
            return element;
        }

        private static readonly string[] ElementOrder =
        [
            "sheetPr", "dimension", "sheetViews", "sheetFormatPr", "cols", "sheetData", "sheetCalcPr", "sheetProtection", "protectedRanges", "scenarios", "autoFilter", "sortState", "dataConsolidate",
            "customSheetViews", "mergeCells", "phoneticPr", "conditionalFormatting", "dataValidations", "hyperlinks", "printOptions", "pageMargins", "pageSetup", "headerFooter", "rowBreaks", "colBreaks",
            "customProperties", "cellWatches", "ignoredErrors", "smartTags", "drawing", "legacyDrawing", "legacyDrawingHF", "drawingHF", "picture", "oleObjects", "controls", "webPublishItems", "tableParts", "extLst",
        ];

        private void InsertInOrder(OpenXmlElement element)
        {
            static int Rank(OpenXmlElement e) => Array.IndexOf(ElementOrder, e.LocalName) is >= 0 and var rank ? rank
                : e.Descendants().Select(d => Array.IndexOf(ElementOrder, d.LocalName)).FirstOrDefault(r => r >= 0, ElementOrder.Length);
            int own = Rank(element);
            if (Xml.ChildElements.LastOrDefault(e => Rank(e) <= own) is { } before) before.InsertAfterSelf(element);
            else Xml.PrependChild(element);
        }

        #region index

        /// <summary>Forget the index; it is rebuilt from the XML on next use.</summary>
        public void Invalidate() => _rows = null;

        private SortedList<int, RowEntry> Rows
        {
            get
            {
                if (_rows != null) return _rows;
                var rows = new SortedList<int, RowEntry>();
                int lastRow = 0;
                foreach (var row in Data.Elements<S.Row>())
                {
                    // Row and cell positions are optional in the format; make them explicit.
                    int r = (int)(row.RowIndex?.Value ?? (uint)lastRow + 1);
                    row.RowIndex ??= (uint)r;
                    lastRow = r;
                    var entry = new RowEntry(row);
                    int lastColumn = 0;
                    foreach (var cell in row.Elements<S.Cell>())
                    {
                        int c = cell.CellReference?.Value is { } reference ? CellArea.Parse(reference).Column1 : lastColumn + 1;
                        cell.CellReference ??= Address(r, c);
                        lastColumn = c;
                        entry.Cells[c] = cell;
                    }
                    rows[r] = entry;
                }
                return _rows = rows;
            }
        }

        private static string Address(int row, int column) => ExcelFunctions.GetColumnName(column) + row;

        /// <summary>Index of the first key that is not less than <paramref name="key"/>.</summary>
        private static int LowerBound<T>(SortedList<int, T> list, int key)
        {
            int low = 0, high = list.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (list.Keys[middle] < key) low = middle + 1; else high = middle;
            }
            return low;
        }

        private RowEntry GetOrCreateRowEntry(int row)
        {
            if (Rows.TryGetValue(row, out var entry)) return entry;
            if (_blocks.Count > 0 && BlockAt(row) is { } block)
            {
                Expand(block);
                return GetOrCreateRowEntry(row);
            }
            if (row < 1 || row > ExcelOperator.MAX_ROW_COUNT) throw new ArgumentOutOfRangeException(nameof(row), row, "Row is outside the sheet.");
            var element = new S.Row { RowIndex = (uint)row };
            int position = LowerBound(Rows, row);
            if (position == 0) Data.PrependChild(element);
            else Data.InsertAfter(element, Rows.Values[position - 1].Element);
            Rows.Add(row, entry = new RowEntry(element));
            return entry;
        }

        public S.Row? FindRow(int row) => Rows.TryGetValue(row, out var entry) ? entry.Element : null;
        public S.Row GetOrCreateRow(int row) => GetOrCreateRowEntry(row).Element;

        /// <summary>A cell that may be changed. To read it, <see cref="Peek"/> is enough.</summary>
        public S.Cell? FindCell(int row, int column)
        {
            if (_blocks.Count > 0 && BlockAt(row) is { } block) Expand(block);
            return Rows.TryGetValue(row, out var entry) && entry.Cells.TryGetValue(column, out var cell) ? cell : null;
        }

        /// <summary>Get a cell, creating it with the format of its row or column as Excel does.</summary>
        public S.Cell GetOrCreateCell(int row, int column)
        {
            if (FindCell(row, column) is { } existing) return existing;
            if (column < 1 || column > ExcelOperator.MAX_COLUMN) throw new ArgumentOutOfRangeException(nameof(column), column, "Column is outside the sheet.");
            var entry = GetOrCreateRowEntry(row);
            var cell = new S.Cell();
            uint style = entry.Element.CustomFormat?.Value == true ? entry.Element.StyleIndex?.Value ?? 0 : FindColumn(column)?.Style?.Value ?? 0;
            if (style != 0) cell.StyleIndex = style;
            Place(entry, cell, row, column);
            return cell;
        }

        private static void Place(RowEntry entry, S.Cell cell, int row, int column)
        {
            cell.CellReference = Address(row, column);
            int position = LowerBound(entry.Cells, column);
            if (position == 0) entry.Element.PrependChild(cell);
            else entry.Element.InsertAfter(cell, entry.Cells.Values[position - 1]);
            entry.Cells.Add(column, cell);
            entry.Element.Spans = null; // optional hint that would now be wrong
        }

        /// <summary>Put a row with copies of cells in the place of an old one.</summary>
        /// <param name="look">The row whose height and format it takes, or null for none.</param>
        public void ReplaceRow(int row, S.Row? look, IEnumerable<(int column, S.Cell cell)> cells)
        {
            RemoveRow(row);
            var element = look == null ? new S.Row() : (S.Row)look.CloneNode(false);
            (element.RowIndex, element.Spans) = ((uint)row, null);
            var entry = new RowEntry(element);
            foreach (var (column, cell) in cells)
            {
                cell.CellReference = Address(row, column);
                element.AppendChild(cell);
                entry.Cells.Add(column, cell);
            }
            int position = LowerBound(Rows, row);
            if (position == 0) Data.PrependChild(element);
            else Data.InsertAfter(element, Rows.Values[position - 1].Element);
            Rows.Add(row, entry);
        }

        public void RemoveRow(int row)
        {
            if (!Rows.TryGetValue(row, out var entry)) return;
            entry.Element.Remove();
            Rows.Remove(row);
        }

        /// <summary>All existing cells of an area as (row, column, cell), detached from later index changes. They may be changed.</summary>
        public List<(int row, int column, S.Cell cell)> CellsIn(CellArea area)
        {
            foreach (var block in _blocks.ToList()) if (block.Row <= area.Row2 && block.LastRow >= area.Row1) Expand(block);
            return StoredCells(area);
        }

        /// <summary>As <see cref="CellsIn"/> without large data, which never holds formulas.</summary>
        public List<(int row, int column, S.Cell cell)> StoredCells(CellArea area)
        {
            var result = new List<(int, int, S.Cell)>();
            for (int i = LowerBound(Rows, area.Row1); i < Rows.Count && Rows.Keys[i] <= area.Row2; i++)
            {
                var cells = Rows.Values[i].Cells;
                for (int j = LowerBound(cells, area.Column1); j < cells.Count && cells.Keys[j] <= area.Column2; j++)
                {
                    result.Add((Rows.Keys[i], cells.Keys[j], cells.Values[j]));
                }
            }
            return result;
        }

        public static readonly CellArea Everything = new(1, 1, ExcelOperator.MAX_ROW_COUNT, ExcelOperator.MAX_COLUMN);

        /// <summary>The bounding box of all cells present in the file, formatted blanks included.</summary>
        public CellArea? UsedArea()
        {
            int row1 = 0, row2 = 0, column1 = int.MaxValue, column2 = 0;
            foreach (var (row, entry) in Rows)
            {
                if (entry.Cells.Count == 0) continue;
                if (row1 == 0) row1 = row;
                row2 = row;
                column1 = Math.Min(column1, entry.Cells.Keys[0]);
                column2 = Math.Max(column2, entry.Cells.Keys[^1]);
            }
            foreach (var block in _blocks)
            {
                var area = block.Area;
                row1 = row1 == 0 ? area.Row1 : Math.Min(row1, area.Row1);
                row2 = Math.Max(row2, area.Row2);
                column1 = Math.Min(column1, area.Column1);
                column2 = Math.Max(column2, area.Column2);
            }
            return row1 == 0 ? null : new CellArea(row1, column1, row2, column2);
        }

        #endregion

        #region values

        public uint StyleOf(S.Cell? cell) => cell?.StyleIndex?.Value ?? 0;

        /// <summary>The format of a position, which comes from the row or the column when the cell does not exist.</summary>
        public uint StyleAt(int row, int column)
        {
            if (FindCell(row, column) is { } cell) return StyleOf(cell);
            return FindRow(row) is { CustomFormat.Value: true } element ? element.StyleIndex?.Value ?? 0 : FindColumn(column)?.Style?.Value ?? 0;
        }

        /// <summary>The differently formatted parts of a cell's text, or null when there is only one format.</summary>
        public List<S.Run>? RunsOf(S.Cell cell)
        {
            OpenXmlCompositeElement? item = cell.DataType?.Value == S.CellValues.InlineString ? cell.InlineString
                : cell.DataType?.Value == S.CellValues.SharedString && int.TryParse(cell.CellValue?.Text, out int index) ? Book.Strings.ItemAt(index) : null;
            return item?.Elements<S.Run>().ToList() is { Count: > 0 } runs ? runs : null;
        }

        /// <summary>The text a cell shows with a number format.</summary>
        public string TextOf(S.Cell cell, string format)
        {
            if (cell.DataType?.Value == S.CellValues.Error) return RawValue(cell)?.ToString() ?? "";
            return RawValue(cell) switch
            {
                string s => DisplayText.OfText(s.Replace("\r\n", "\n"), format),
                bool b => b ? "TRUE" : "FALSE",
                double d => Plain(DisplayText.Shown(d, format, Book.Uses1904).text),
                _ => "",
            };
        }

        /// <summary>A displayed text without the marks for the layout: a space for a gap, nothing for a filling.</summary>
        private static string Plain(string text) => System.Text.RegularExpressions.Regex.Replace(text, $"({Printing.Typesetter.Gap}|{Printing.Typesetter.Filler}).", m => m.Value[0] == Printing.Typesetter.Gap ? " " : "", System.Text.RegularExpressions.RegexOptions.Singleline);

        public object? GetValue(int row, int column)
        {
            var cell = Peek(row, column);
            if (cell == null) return null;
            var type = cell.DataType?.Value;
            if (type == S.CellValues.InlineString) return cell.InlineString is { } inline ? SharedStringStore.TextOf(inline) : null;

            var raw = cell.CellValue?.Text;
            if (raw == null) return null;
            if (type == S.CellValues.SharedString) return Book.Strings[int.Parse(raw, CultureInfo.InvariantCulture)];
            if (type == S.CellValues.String) return SharedStringStore.Decode(raw);
            if (type == S.CellValues.Boolean) return raw is "1" or "true";
            if (type == S.CellValues.Error) return null;
            if (type == S.CellValues.Date) return DateTime.Parse(raw, CultureInfo.InvariantCulture);
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) return null;
            return Book.Styles.IsDate(StyleOf(cell)) ? CellHelper.DateOf(number, Book.Uses1904) : number;
        }

        /// <summary>
        /// The value as a given type. Dates and times are read from the number in the cell, whatever its format is, so
        /// this also works for the result of a formula in an unformatted cell.
        /// </summary>
        public T? GetValue<T>(int row, int column)
        {
            var value = GetValue(row, column);
            var number = value is double or DateTime ? RawValue(Peek(row, column)!) as double? : null;
            return CellHelper.Convert(value, number, typeof(T), Book.Uses1904) is T result ? result : default;
        }

        /// <summary>The reading (furigana) of a cell's text, "" for a cell without text, or null when it is not certain.</summary>
        public string? ReadingOf(S.Cell cell)
        {
            var type = cell.DataType?.Value;
            if (type == S.CellValues.InlineString) return cell.InlineString is { } inline ? SharedStringStore.ReadingOf(inline) : "";
            if (type == S.CellValues.SharedString) return Book.Strings.ReadingOf(int.Parse(cell.CellValue!.Text, CultureInfo.InvariantCulture));
            return cell.CellFormula == null ? "" : null;
        }

        /// <summary>The stored value for calculations: null, double (dates included), string, bool or an error.</summary>
        public object? RawValue(S.Cell cell)
        {
            var type = cell.DataType?.Value;
            if (type == S.CellValues.InlineString) return cell.InlineString is { } inline ? SharedStringStore.TextOf(inline) : null;
            if (cell.CellValue?.Text is not { } raw) return null;
            if (type == S.CellValues.SharedString) return Book.Strings[int.Parse(raw, CultureInfo.InvariantCulture)];
            if (type == S.CellValues.String) return SharedStringStore.Decode(raw);
            if (type == S.CellValues.Boolean) return raw is "1" or "true";
            if (type == S.CellValues.Error) return Book.Spills.Errors.TryGetValue(cell, out var error) ? error : new Calculation.ExcelError(raw);
            if (type == S.CellValues.Date) return Calculation.Values.Serial(DateTime.Parse(raw, CultureInfo.InvariantCulture), Book.Uses1904);
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
        }

        /// <summary>Remove the content of a cell, keeping its format.</summary>
        public void Clear(S.Cell cell)
        {
            Book.Spills.Cells.Remove(cell);
            if (cell.CellFormula != null)
            {
                if (SpillStore.IsDynamic(cell)) Book.Spills.Withdraw(this, cell);
                // Other cells may be defined through this one.
                if (cell.CellFormula.FormulaType?.Value == S.CellFormulaValues.Shared) Unshare();
                Book.FormulasChanged = true;
            }
            cell.CellFormula = null;
            cell.CellValue = null;
            cell.InlineString = null;
            cell.DataType = null;
            cell.CellMetaIndex = null;
            cell.ValueMetaIndex = null;
        }

        public void SetValue(int row, int column, object? value)
        {
            Book.Touch();
            if (value is null or DBNull)
            {
                if (FindCell(row, column) is { } existing) Clear(existing);
                return;
            }

            // Validate before touching the cell.
            string? text = value switch
            {
                string s => s,
                bool or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan => null,
                sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal => null,
                _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? "",
            };
            if (text != null) CheckText(text);

            var cell = GetOrCreateCell(row, column);
            Clear(cell);
            if (text != null)
            {
                cell.DataType = S.CellValues.SharedString;
                cell.CellValue = new S.CellValue(Book.Strings.Add(text).ToString(CultureInfo.InvariantCulture));
                return;
            }

            switch (value)
            {
                case bool b:
                    cell.DataType = S.CellValues.Boolean;
                    cell.CellValue = new S.CellValue(b ? "1" : "0");
                    break;
                case DateTime d: SetDate(cell, d); break;
                case DateTimeOffset d: SetDate(cell, d.DateTime); break;
                case DateOnly d: SetDate(cell, d.ToDateTime(TimeOnly.MinValue)); break;
                case TimeOnly t: SetSerial(cell, t.ToTimeSpan().TotalDays, 21); break;
                case TimeSpan t: SetSerial(cell, t.TotalDays, 46); break;
                case float f when !float.IsFinite(f):
                case double d2 when !double.IsFinite(d2):
                    // XML cannot hold NaN or infinity; Excel's equivalent is an error value.
                    cell.DataType = S.CellValues.Error;
                    cell.CellValue = new S.CellValue("#NUM!");
                    break;
                default:
                    cell.CellValue = new S.CellValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                    break;
            }
        }

        public static void CheckText(string value)
        {
            if (value.Length > 32767) throw new ArgumentException("A cell holds at most 32,767 characters.", nameof(value));
        }

        private void SetDate(S.Cell cell, DateTime value)
            => SetSerial(cell, value.ToOADate() - (Book.Uses1904 ? 1462 : 0), value.TimeOfDay == TimeSpan.Zero ? 14u : 22u);

        /// <summary>Write a date serial, giving the cell a date format only when it has no number format yet.</summary>
        private void SetSerial(S.Cell cell, double serial, uint defaultFormat)
        {
            cell.CellValue = new S.CellValue(serial.ToString(CultureInfo.InvariantCulture));
            if (Book.Styles.IsGeneral(StyleOf(cell))) cell.StyleIndex = Book.Styles.WithDate(StyleOf(cell), defaultFormat);
        }

        /// <param name="spills">Whether the result may fill other cells; null if it is meant to by the functions used.</param>
        public void SetFormula(int row, int column, string formula, bool? spills = null)
        {
            formula = formula.StartsWith('=') ? formula[1..] : formula;
            if (FormulaRewriter.FaultIn(formula) is { } fault) throw new ArgumentException($"Excel could not open a file with the formula '{formula}': {fault}.", nameof(formula));
            Book.Touch();
            if (formula.Contains('[')) formula = FormulaRewriter.StoreTableReferences(formula, TableAt(row, column)?.DisplayName?.Value);
            formula = FormulaRewriter.StoreTableNames(formula, Book.TableNames());
            formula = FormulaRewriter.StoreSpills(formula);
            bool isDynamic = spills ?? FormulaRewriter.ReturnsArray(formula);
            formula = FormulaRewriter.StoreIntersections(formula, isDynamic);
            var cell = GetOrCreateCell(row, column);
            Clear(cell);
            cell.CellFormula = new S.CellFormula(SharedStringStore.Encode(FormulaRewriter.AddFunctionPrefixes(formula)));
            if (isDynamic) Book.Spills.Mark(cell);
            Book.FormulasChanged = true;
        }

        /// <summary>The table a cell belongs to, or null.</summary>
        private S.Table? TableAt(int row, int column)
            => Part.TableDefinitionParts.Select(p => p.Table!).FirstOrDefault(t => CellArea.Parse(t.Reference!.Value!).Contains(new CellArea(row, column, row, column)));

        /// <summary>Turn shared formulas into ordinary ones, so that each cell can be edited on its own.</summary>
        public void Unshare()
        {
            foreach (var (cell, text) in SharedFormulas()) cell.CellFormula = new S.CellFormula(text);
        }

        /// <summary>The formula of a cell in its storage form, or null.</summary>
        public string? FormulaOf(int row, int column)
        {
            if (Peek(row, column) is not { CellFormula: { } formula } cell) return null;
            return formula.Text.Length > 0 ? formula.Text : SharedFormulas().Find(s => s.cell == cell).text;
        }

        /// <summary>The cells with shared formulas, and what each one's own formula is.</summary>
        public List<(S.Cell cell, string text)> SharedFormulas()
        {
            var result = new List<(S.Cell, string)>();
            var masters = new Dictionary<uint, (int row, int column, string text)>();
            var shared = StoredCells(Everything).Where(c => c.cell.CellFormula?.FormulaType?.Value == S.CellFormulaValues.Shared).ToList();
            foreach (var (row, column, cell) in shared)
            {
                if (cell.CellFormula!.SharedIndex?.Value is { } index && cell.CellFormula.Text.Length > 0) masters.TryAdd(index, (row, column, cell.CellFormula.Text));
            }
            foreach (var (row, column, cell) in shared)
            {
                var formula = cell.CellFormula!;
                if (formula.SharedIndex?.Value is not { } index || !masters.TryGetValue(index, out var master)) continue;
                var text = formula.Text.Length > 0 ? formula.Text : FormulaRewriter.Translate(master.text, row - master.row, column - master.column);
                result.Add((cell, text));
            }
            return result;
        }

        #endregion

        /// <summary>This sheet, with the result of one cell brought up to date when results are always to be current.</summary>
        public SheetContext Current(int row, int column)
        {
            Book.Update(this, row, column);
            return this;
        }

        /// <summary>The first view of the sheet, created when missing.</summary>
        public S.SheetView View
        {
            get
            {
                var views = Xml.GetFirstChild<S.SheetViews>() ?? AddElement(new S.SheetViews());
                return views.GetFirstChild<S.SheetView>() ?? views.AppendChild(new S.SheetView { WorkbookViewId = 0 });
            }
        }

        #region columns

        public S.Column? FindColumn(int column)
            => Xml.GetFirstChild<S.Columns>()?.Elements<S.Column>().FirstOrDefault(c => c.Min!.Value <= column && column <= c.Max!.Value);

        /// <summary>The definition of exactly one column, split out of a wider one when necessary.</summary>
        public S.Column GetOrCreateColumn(int column)
        {
            var columns = Xml.GetFirstChild<S.Columns>() ?? AddElement(new S.Columns());
            var found = FindColumn(column);
            if (found == null)
            {
                found = new S.Column { Min = (uint)column, Max = (uint)column, Width = DefaultColumnWidth };
                var next = columns.Elements<S.Column>().FirstOrDefault(c => c.Min!.Value > column);
                if (next == null) columns.AppendChild(found); else columns.InsertBefore(found, next);
                return found;
            }
            if (found.Min!.Value < column)
            {
                var left = (S.Column)found.CloneNode(true);
                left.Max = (uint)column - 1;
                columns.InsertBefore(left, found);
            }
            if (found.Max!.Value > column)
            {
                var right = (S.Column)found.CloneNode(true);
                right.Min = (uint)column + 1;
                columns.InsertAfter(right, found);
            }
            found.Min = found.Max = (uint)column;
            return found;
        }

        private double? _digit;

        /// <summary>The unit of column widths: a digit of the workbook's normal font in whole pixels at 100 %.</summary>
        private double Digit
        {
            get
            {
                if (_digit is { } known) return known;
                var (name, size) = Book.Styles.NormalFont;
                double digit = FontMetrics.Of(name).Digit * size * 96 / 72;
                return (_digit = Math.Max(1, Math.Round(digit))).Value;
            }
        }

        public double DefaultColumnWidth
        {
            get
            {
                if (Xml.SheetFormatProperties?.DefaultColumnWidth?.Value is { } width) return width;
                // Room for a number of digits, rounded up to 8 pixels.
                double pixels = (Xml.SheetFormatProperties?.BaseColumnWidth?.Value ?? 8) * Digit + 2 * Math.Ceiling(Digit / 4) + 1;
                return Math.Ceiling(pixels / 8) * 8 / Digit;
            }
        }
        public double DefaultRowHeight => Xml.SheetFormatProperties?.DefaultRowHeight?.Value ?? 15;

        public double ColumnWidth(int column) => FindColumn(column)?.Width?.Value ?? DefaultColumnWidth;
        public double RowHeight(int row) => FindRow(row)?.Height?.Value ?? DefaultRowHeight;

        public void SetColumnWidth(int column, double width, bool fitted = false)
        {
            Anchors.Remember();
            var element = GetOrCreateColumn(column);
            element.Width = width;
            element.CustomWidth = true;
            element.BestFit = fitted ? true : null;
        }

        public void SetRowHeight(int row, double height)
        {
            Anchors.Remember();
            var element = GetOrCreateRow(row);
            element.Height = height;
            element.CustomHeight = true;
        }

        /// <summary>
        /// Set a height that is not fixed: Excel adjusts it again when the row is edited. Null means the default height.
        /// </summary>
        public void FitRowHeight(int row, double? height, bool isFixed)
        {
            Anchors.Remember();
            var element = GetOrCreateRow(row);
            element.Height = height;
            element.CustomHeight = height != null && isFixed ? true : null;
        }

        /// <summary>Column width in pixels at 100 %.</summary>
        public int ColumnPixels(int column)
            => FindColumn(column)?.Hidden?.Value == true ? 0 : (int)Math.Round(ColumnWidth(column) * Digit);

        public int RowPixels(int row) => FindRow(row)?.Hidden?.Value == true ? 0 : (int)Math.Round(RowHeight(row) * 96 / 72);

        #endregion

        #region cell movement

        /// <summary>Move or drop the cells affected by an insert or delete. Other sheet content is not touched.</summary>
        public void ShiftCells(ShiftOperation op)
        {
            ShiftBlocks(op);
            if (op.IsRow && op.IsFullBand)
            {
                foreach (var (row, entry) in Rows.ToList())
                {
                    if (row < op.At) continue;
                    if (op.MapIndex(row) is not { } target) { entry.Element.Remove(); continue; }
                    entry.Element.RowIndex = (uint)target;
                    foreach (var (column, cell) in entry.Cells) cell.CellReference = Address(target, column);
                }
                Invalidate();
                return;
            }

            var band = op.IsRow
                ? new CellArea(op.At, op.BandFrom, ExcelOperator.MAX_ROW_COUNT, op.BandTo)
                : new CellArea(op.BandFrom, op.At, op.BandTo, ExcelOperator.MAX_COLUMN);
            var moved = StoredCells(band);
            foreach (var (row, column, cell) in moved)
            {
                cell.Remove();
                Rows[row].Cells.Remove(column);
            }
            foreach (var (row, column, cell) in moved)
            {
                if (op.MapIndex(op.IsRow ? row : column) is not { } target) continue;
                var (newRow, newColumn) = op.IsRow ? (target, column) : (row, target);
                Place(GetOrCreateRowEntry(newRow), cell, newRow, newColumn);
            }
        }

        #endregion

        /// <summary>Bring derived information in line with the cells before saving.</summary>
        public void PrepareSave()
        {
            if ((_rows != null || _blocks.Count > 0) && Xml.SheetDimension != null) Xml.SheetDimension.Reference = (UsedArea() ?? new CellArea(1, 1, 1, 1)).ToString();
            SyncTableHeaders();
        }

        /// <summary>Bring the column names of the tables in line with their header cells.</summary>
        public void SyncTableHeaders()
        {
            foreach (var part in Part.TableDefinitionParts) SyncTableHeader(part.Table!);
        }

        /// <summary>Table column names must equal the header cells, or Excel reports the file as damaged.</summary>
        private void SyncTableHeader(S.Table table)
        {
            if (table.HeaderRowCount?.Value == 0 || table.TableColumns == null) return;
            var area = CellArea.Parse(table.Reference!.Value!);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int column = area.Column1;
            foreach (var definition in table.TableColumns.Elements<S.TableColumn>())
            {
                var stored = SharedStringStore.Decode(definition.Name?.Value ?? "");
                var text = Convert.ToString(GetValue(area.Row1, column), CultureInfo.CurrentCulture);
                var name = string.IsNullOrEmpty(text) ? stored : text;
                for (int n = 2; !used.Add(name); n++) name = (string.IsNullOrEmpty(text) ? stored : text) + n;
                if (GetValue(area.Row1, column) as string != name) SetValue(area.Row1, column, name);
                if (stored != name)
                {
                    definition.Name = name.Replace("\r\n", "\n").Replace("\n", "_x000a_");
                    renamed[stored] = name.Replace("\r\n", "\n");
                }
                column++;
            }
            if (renamed.Count == 0 || table.DisplayName?.Value is not { } tableName) return;
            foreach (var cache in Book.Part.SlicerCacheParts)
                if (SlicerStore.TableLink(cache)?.TableId?.Value == table.Id?.Value && renamed.TryGetValue(SharedStringStore.Decode(cache.SlicerCacheDefinition!.SourceName?.Value ?? ""), out var now)) cache.SlicerCacheDefinition.SourceName = SharedStringStore.Encode(now);
            // Formulas refer to columns by name.
            Book.RewriteFormulas((_, f) => f.Contains('[') ? FormulaRewriter.RenameColumns(f, tableName, renamed) : f);
        }
    }
}
