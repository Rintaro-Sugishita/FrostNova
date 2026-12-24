using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>Cell access for one worksheet, with an index so that lookups do not scan the XML.</summary>
    internal sealed class SheetContext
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
        }

        public string Name => Entry.Name?.Value ?? "";
        public S.Worksheet Xml => Part.Worksheet!;
        public S.SheetData Data => Xml.GetFirstChild<S.SheetData>() ?? AddElement(new S.SheetData());

        /// <summary>Add a worksheet child at the position the schema requires.</summary>
        public T AddElement<T>(T element) where T : OpenXmlElement
        {
            if (!Xml.AddChild(element, false)) Xml.AppendChild(element);
            return element;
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

        public S.Cell? FindCell(int row, int column)
            => Rows.TryGetValue(row, out var entry) && entry.Cells.TryGetValue(column, out var cell) ? cell : null;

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

        /// <summary>All existing cells of an area as (row, column, cell), detached from later index changes.</summary>
        public List<(int row, int column, S.Cell cell)> CellsIn(CellArea area)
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
            return row1 == 0 ? null : new CellArea(row1, column1, row2, column2);
        }

        #endregion

        #region values

        public uint StyleOf(S.Cell? cell) => cell?.StyleIndex?.Value ?? 0;

        public object? GetValue(int row, int column)
        {
            var cell = FindCell(row, column);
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
            if (!Book.Styles.IsDate(StyleOf(cell))) return number;
            double serial = number + (Book.Uses1904 ? 1462 : 0);
            return serial is >= 0 and < 2958466 ? DateTime.FromOADate(serial) : number;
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
            if (type == S.CellValues.Error) return new Calculation.ExcelError(raw);
            if (type == S.CellValues.Date) return Calculation.Values.Serial(DateTime.Parse(raw, CultureInfo.InvariantCulture), Book.Uses1904);
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
        }

        /// <summary>Remove the content of a cell, keeping its format.</summary>
        public void Clear(S.Cell cell)
        {
            if (cell.CellFormula != null)
            {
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
            if (text?.Length > 32767) throw new ArgumentException("A cell holds at most 32,767 characters.", nameof(value));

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

        private void SetDate(S.Cell cell, DateTime value)
            => SetSerial(cell, value.ToOADate() - (Book.Uses1904 ? 1462 : 0), value.TimeOfDay == TimeSpan.Zero ? 14u : 22u);

        /// <summary>Write a date serial, giving the cell a date format only when it has no number format yet.</summary>
        private void SetSerial(S.Cell cell, double serial, uint defaultFormat)
        {
            cell.CellValue = new S.CellValue(serial.ToString(CultureInfo.InvariantCulture));
            if (Book.Styles.IsGeneral(StyleOf(cell))) cell.StyleIndex = Book.Styles.WithDate(StyleOf(cell), defaultFormat);
        }

        public void SetFormula(int row, int column, string formula)
        {
            Book.Touch();
            var cell = GetOrCreateCell(row, column);
            Clear(cell);
            formula = formula.StartsWith('=') ? formula[1..] : formula;
            cell.CellFormula = new S.CellFormula(SharedStringStore.Encode(FormulaRewriter.AddFunctionPrefixes(formula)));
            Book.FormulasChanged = true;
        }

        /// <summary>Turn shared formulas into ordinary ones, so that each cell can be edited on its own.</summary>
        public void Unshare()
        {
            foreach (var (cell, text) in SharedFormulas()) cell.CellFormula = new S.CellFormula(text);
        }

        /// <summary>The cells with shared formulas, and what each one's own formula is.</summary>
        public List<(S.Cell cell, string text)> SharedFormulas()
        {
            var result = new List<(S.Cell, string)>();
            var masters = new Dictionary<uint, (int row, int column, string text)>();
            var shared = CellsIn(Everything).Where(c => c.cell.CellFormula?.FormulaType?.Value == S.CellFormulaValues.Shared).ToList();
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

        public double DefaultColumnWidth => Xml.SheetFormatProperties?.DefaultColumnWidth?.Value ?? 9.140625;
        public double DefaultRowHeight => Xml.SheetFormatProperties?.DefaultRowHeight?.Value ?? 15;

        public double ColumnWidth(int column) => FindColumn(column)?.Width?.Value ?? DefaultColumnWidth;
        public double RowHeight(int row) => FindRow(row)?.Height?.Value ?? DefaultRowHeight;

        public void SetColumnWidth(int column, double width)
        {
            Book.Touch();
            var element = GetOrCreateColumn(column);
            element.Width = width;
            element.CustomWidth = true;
            element.BestFit = null;
        }

        public void SetRowHeight(int row, double height)
        {
            Book.Touch();
            var element = GetOrCreateRow(row);
            element.Height = height;
            element.CustomHeight = true;
        }

        /// <summary>Column width in pixels at 100 %, assuming the usual 7-pixel digit width.</summary>
        public int ColumnPixels(int column)
            => FindColumn(column)?.Hidden?.Value == true ? 0 : (int)Math.Truncate((256 * ColumnWidth(column) + Math.Truncate(128 / 7.0)) / 256 * 7);

        public int RowPixels(int row) => FindRow(row)?.Hidden?.Value == true ? 0 : (int)Math.Round(RowHeight(row) * 96 / 72);

        #endregion

        #region cell movement

        /// <summary>Move or drop the cells affected by an insert or delete. Other sheet content is not touched.</summary>
        public void ShiftCells(ShiftOperation op)
        {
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
            var moved = CellsIn(band);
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
            if (_rows != null && Xml.SheetDimension != null) Xml.SheetDimension.Reference = (UsedArea() ?? new CellArea(1, 1, 1, 1)).ToString();
            foreach (var part in Part.TableDefinitionParts) SyncTableHeader(part.Table!);
        }

        /// <summary>Table column names must equal the header cells, or Excel reports the file as damaged.</summary>
        private void SyncTableHeader(S.Table table)
        {
            if (table.HeaderRowCount?.Value == 0 || table.TableColumns == null) return;
            var area = CellArea.Parse(table.Reference!.Value!);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int column = area.Column1;
            foreach (var definition in table.TableColumns.Elements<S.TableColumn>())
            {
                var stored = SharedStringStore.Decode(definition.Name?.Value ?? "");
                var text = Convert.ToString(GetValue(area.Row1, column), CultureInfo.CurrentCulture);
                var name = string.IsNullOrEmpty(text) ? stored : text;
                for (int n = 2; !used.Add(name); n++) name = (string.IsNullOrEmpty(text) ? stored : text) + n;
                if (GetValue(area.Row1, column) as string != name) SetValue(area.Row1, column, name);
                if (stored != name) definition.Name = name.Replace("\r\n", "\n").Replace("\n", "_x000a_");
                column++;
            }
        }
    }
}
