using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>A single worksheet. Row and column indexes are 1-based.</summary>
    public partial class Sheet
    {
        private readonly SheetContext _sheet;

        internal Sheet(SheetContext sheet)
        {
            _sheet = sheet;
        }

        internal SheetContext Context => _sheet;

        /// <summary>The underlying part, for features this library does not wrap.</summary>
        public WorksheetPart WorksheetPart
        {
            get { _sheet.Book.Expose(); return _sheet.Part; }
        }

        /// <summary>Re-read the cells after they were changed through <see cref="WorksheetPart"/>.</summary>
        public void Refresh()
        {
            _sheet.Invalidate();
            _sheet.Book.Touch();
        }

        /// <summary>The sheet name. Renaming also updates formulas, names and charts that refer to the sheet.</summary>
        public string Name
        {
            get => _sheet.Name;
            set => _sheet.Book.RenameSheet(_sheet, value);
        }

        #region range

        public Range GetRange(int row, int column) => new Range(_sheet, row, column, row, column);

        public Range GetRange(int fromRow, int fromColumn, int toRow, int toColumn)
            => new Range(_sheet, fromRow, fromColumn, toRow, toColumn);

        public Range GetRangeFromCount(int fromRow, int fromColumn, int rowCount, int columnCount)
            => new Range(_sheet, fromRow, fromColumn, fromRow + rowCount - 1, fromColumn + columnCount - 1);

        public Range GetRange(string address)
        {
            var (fromRow, fromColumn, toRow, toColumn) = ExcelFunctions.ParseAddress(address);
            return new Range(_sheet, fromRow, fromColumn, toRow, toColumn);
        }

        /// <summary>The range of all cells in the file, including empty cells that carry a format.</summary>
        public Range GetUsedRange(bool needA1Cell = true)
        {
            if (_sheet.UsedArea() is not { } used) return GetRange(1, 1);
            return needA1Cell ? GetRange(1, 1, used.Row2, used.Column2) : GetRange(used.Row1, used.Column1, used.Row2, used.Column2);
        }

        /// <summary>True when cells, merges or drawings exist below a row.</summary>
        internal bool HasContentBelow(int row)
        {
            if (_sheet.UsedArea() is { } used && used.Row2 > row) return true;
            if (_sheet.Xml.Descendants<S.MergeCell>().Any(m => CellArea.Parse(m.Reference!.Value!).Row2 > row)) return true;
            return GetDrawings().Any(d => d.LastRow > row);
        }

        /// <summary>
        /// The rows that hold a value, one after the other. In a file that was just opened they are read directly from it, so
        /// even a million rows need little memory. Formulas give their stored results. Do not change the sheet meanwhile.
        /// </summary>
        public IEnumerable<SheetRow> ReadRows(int fromRow = 1)
        {
            if (fromRow < 1) throw new ArgumentOutOfRangeException(nameof(fromRow), fromRow, "Rows are counted from 1.");
            return _sheet.ReadRows(fromRow);
        }

        /// <summary>
        /// The rows below a header as objects. A column belongs to the property whose [DisplayName] or name its header shows;
        /// other columns and properties are left out. Blank cells give null or the default value. A value that does not
        /// fit its property throws <see cref="FormatException"/>. Memory use is as with <see cref="ReadRows(int)"/>.
        /// </summary>
        public IEnumerable<T> ReadRows<T>(int headerRow = 1) where T : new()
        {
            var rows = ReadRows(headerRow);
            var properties = PropertiesOf(typeof(T)).Where(p => p.CanWrite).ToList();
            return Read();

            IEnumerable<T> Read()
            {
                List<(int column, PropertyInfo property)>? columns = null;
                foreach (var row in rows)
                {
                    if (columns == null)
                    {
                        var headers = row.Index == headerRow ? row.ToArray().Select(v => Convert.ToString(v, CultureInfo.CurrentCulture)?.Trim()).ToList() : [];
                        columns = properties.Select(p => (headers.FindIndex(h => string.Equals(h, HeaderOf(p).Trim(), StringComparison.OrdinalIgnoreCase)) + 1, p)).Where(c => c.Item1 > 0).ToList();
                        if (columns.Count == 0) throw new InvalidOperationException($"No header in row {headerRow} of sheet '{Name}' fits a property of {typeof(T).Name}.");
                        continue;
                    }
                    object item = new T();
                    foreach (var (column, property) in columns)
                    {
                        if (row[column] is not { } value || value is "") continue;
                        property.SetValue(item, row.Convert(column, property.PropertyType)
                            ?? throw new FormatException($"{Name}!{ExcelFunctions.GetColumnName(column)}{row.Index}: '{value}' does not fit {property.Name} ({(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType).Name})."));
                    }
                    yield return (T)item;
                }
            }
        }

        /// <summary>The properties that stand for columns.</summary>
        internal static IEnumerable<PropertyInfo> PropertiesOf(Type type)
            => type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false);

        internal static string HeaderOf(PropertyInfo property) => property.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? property.Name;

        /// <summary>
        /// The value of a cell. For a formula this is the last stored result; after edits call
        /// <see cref="ExcelOperator.Calculate"/> to update it. Null when there is no result.
        /// </summary>
        public object? GetValue(int row, int column) => _sheet.Current(row, column).GetValue(row, column);

        public object? GetValue(int row, string columnText)
            => GetValue(row, ExcelFunctions.GetColumnIndex(columnText));

        public object? GetValue(string singleCellsAddress)
        {
            var (r, c, _, _) = ExcelFunctions.ParseAddress(singleCellsAddress);
            return GetValue(r, c);
        }

        /// <summary>
        /// The value of a cell as a given type, or default when it is blank or cannot be converted. Use a nullable type
        /// such as <c>TimeSpan?</c> to tell blank cells apart. Dates and times can be read as <see cref="DateTime"/>,
        /// <see cref="DateOnly"/>, <see cref="TimeOnly"/> (time of day), <see cref="TimeSpan"/> (duration, may exceed
        /// 24 hours) or <see cref="double"/> (Excel's number of days), whatever the format of the cell is.
        /// </summary>
        public T? GetValue<T>(int row, int column) => _sheet.Current(row, column).GetValue<T>(row, column);

        public T? GetValue<T>(int row, string columnText)
            => GetValue<T>(row, ExcelFunctions.GetColumnIndex(columnText));

        public T? GetValue<T>(string singleCellsAddress)
        {
            var (r, c, _, _) = ExcelFunctions.ParseAddress(singleCellsAddress);
            return GetValue<T>(r, c);
        }

        /// <summary>
        /// Set the value of a cell, keeping its format. <see cref="DateTime"/>, <see cref="DateOnly"/>,
        /// <see cref="TimeOnly"/> and <see cref="TimeSpan"/> are stored as real Excel dates and times that formulas can
        /// calculate with; only a cell without a number format gets a matching one ([h]:mm:ss for a TimeSpan).
        /// </summary>
        public void SetValue(int row, int column, object? value) => _sheet.SetValue(row, column, value);

        public void SetValue(string address, object? value)
        {
            var (r, c, _, _) = ExcelFunctions.ParseAddress(address);
            SetValue(r, c, value);
        }

        #endregion

        #region print

        /// <summary>Print area, titles, paper, margins, header, footer and page breaks.</summary>
        public PageSetup PageSetup => new PageSetup(_sheet);

        #endregion

        #region width and height

        public double GetColumnWidth(int column) => _sheet.ColumnWidth(column);

        public void SetColumnWidth(int column, double width) => _sheet.SetColumnWidth(column, width);

        /// <summary>
        /// Fit all used columns to their contents, as Excel does on a double click on the column border: the text as
        /// displayed, with its font, counts; merged cells do not, and wrapped text never widens a column. The widths are
        /// estimates, because the fonts themselves are not available on every platform.
        /// </summary>
        public void AutoFit()
        {
            if (_sheet.UsedArea() is { } used) AutoFit(used.Column1, used.Column2);
        }

        public void AutoFit(int column) => AutoFit(column, column);

        public void AutoFit(int fromColumn, int toColumn)
        {
            _sheet.Book.CalculateIfNeeded();
            new SizeEstimator(_sheet).FitColumns(fromColumn, toColumn);
        }

        /// <summary>
        /// Fit the height of all used rows to their contents: font size, line breaks and text wrapped at the current
        /// column widths, so set or fit the columns first. Cells merged across columns count too, which Excel itself
        /// does not support; cells merged across rows do not. The heights are estimates.
        /// </summary>
        public void AutoFitRow()
        {
            if (_sheet.UsedArea() is { } used) AutoFitRow(used.Row1, used.Row2);
        }

        public void AutoFitRow(int row) => AutoFitRow(row, row);

        public void AutoFitRow(int fromRow, int toRow)
        {
            _sheet.Book.CalculateIfNeeded();
            new SizeEstimator(_sheet).FitRows(fromRow, toRow);
        }

        /// <summary>Row height in points.</summary>
        public double GetRowHeight(int row) => _sheet.RowHeight(row);

        public void SetRowHeight(int row, double height) => _sheet.SetRowHeight(row, height);

        #endregion

        #region row and column

        /// <summary>Insert rows. Formulas, charts, shapes and formatting rules in the whole workbook follow the move.</summary>
        public void InsertRow(int row, int count = 1) => SheetShifter.Run(_sheet, ShiftOperation.Rows(row, count, insert: true));

        public void InsertColumn(int column, int count = 1) => SheetShifter.Run(_sheet, ShiftOperation.Columns(column, count, insert: true));

        public void InsertRange(int fromRow, int fromColumn, int toRow, int toColumn, InsertShiftType shiftType)
            => GetRange(fromRow, fromColumn, toRow, toColumn).Insert(shiftType);

        public void CopyRow(int srcRow, int count, int destRow)
        {
            int last = _sheet.UsedArea()?.Column2 ?? 1;
            GetRange(srcRow, 1, srcRow + count - 1, last).CopyToRange(GetRange(destRow, 1, destRow + count - 1, last));
        }

        public void CopyColumn(int srcColumn, int count, int destColumn)
        {
            int last = _sheet.UsedArea()?.Row2 ?? 1;
            GetRange(1, srcColumn, last, srcColumn + count - 1).CopyToRange(GetRange(1, destColumn, last, destColumn + count - 1));
        }

        public void DeleteRow(int row, int count = 1) => SheetShifter.Run(_sheet, ShiftOperation.Rows(row, count, insert: false));

        public void DeleteColumn(int column, int count = 1) => SheetShifter.Run(_sheet, ShiftOperation.Columns(column, count, insert: false));

        public void DeleteRange(int fromRow, int fromColumn, int toRow, int toColumn, DeleteShiftType shiftType)
            => GetRange(fromRow, fromColumn, toRow, toColumn).Delete(shiftType);

        #endregion

        #region select

        public void Select(string address) => GetRange(address).Select();

        /// <summary>Make this the active sheet.</summary>
        public void Select() => _sheet.Book.Activate(_sheet);

        public void Select(int row, int column) => GetRange(row, column).Select();

        public void Select(int row, string column) => Select(row, ExcelFunctions.GetColumnIndex(column));

        public void Select(int fromRow, int fromColumn, int toRow, int toColumn) => GetRange(fromRow, fromColumn, toRow, toColumn).Select();

        public void Select(int fromRow, string fromColumn, int toRow, string toColumn)
            => Select(fromRow, ExcelFunctions.GetColumnIndex(fromColumn), toRow, ExcelFunctions.GetColumnIndex(toColumn));

        public void SetSelect() => Select();

        public bool IsTabSelected => _sheet.Xml.Descendants<S.SheetView>().Any(v => v.TabSelected?.Value == true);

        #endregion
    }
}
