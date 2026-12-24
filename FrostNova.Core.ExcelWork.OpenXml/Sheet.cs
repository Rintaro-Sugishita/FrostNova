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

        /// <summary>The underlying part, for features this library does not wrap.</summary>
        public WorksheetPart WorksheetPart => _sheet.Part;

        /// <summary>Re-read the cells after they were changed through <see cref="WorksheetPart"/>.</summary>
        public void Refresh() => _sheet.Invalidate();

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
        /// The value of a cell. For a formula this is the last stored result; after edits call
        /// <see cref="ExcelOperator.Calculate"/> to update it. Null when there is no result.
        /// </summary>
        public object? GetValue(int row, int column) => _sheet.GetValue(row, column);

        public object? GetValue(int row, string columnText)
            => GetValue(row, ExcelFunctions.GetColumnIndex(columnText));

        public object? GetValue(string singleCellsAddress)
        {
            var (r, c, _, _) = ExcelFunctions.ParseAddress(singleCellsAddress);
            return GetValue(r, c);
        }

        public T? GetValue<T>(int row, int column)
            => CellHelper.ConvertTo<T>(GetValue(row, column));

        public T? GetValue<T>(int row, string columnText)
            => GetValue<T>(row, ExcelFunctions.GetColumnIndex(columnText));

        public T? GetValue<T>(string singleCellsAddress)
        {
            var (r, c, _, _) = ExcelFunctions.ParseAddress(singleCellsAddress);
            return GetValue<T>(r, c);
        }

        public void SetValue(int row, int column, object? value) => _sheet.SetValue(row, column, value);

        public void SetValue(string address, object? value)
        {
            var (r, c, _, _) = ExcelFunctions.ParseAddress(address);
            SetValue(r, c, value);
        }

        #endregion

        #region width and height

        public double GetColumnWidth(int column) => _sheet.ColumnWidth(column);

        public void SetColumnWidth(int column, double width) => _sheet.SetColumnWidth(column, width);

        /// <summary>Estimate column widths from the text length (full-width characters count double).</summary>
        public void AutoFit()
        {
            if (_sheet.UsedArea() is { } used) AutoFit(used.Column1, used.Column2);
        }

        public void AutoFit(int column) => AutoFit(column, column);

        public void AutoFit(int fromColumn, int toColumn)
        {
            var widths = new Dictionary<int, int>();
            foreach (var (row, column, _) in _sheet.CellsIn(new CellArea(1, fromColumn, ExcelOperator.MAX_ROW_COUNT, toColumn)))
            {
                var text = _sheet.GetValue(row, column)?.ToString() ?? "";
                int length = text.Split('\n').Max(line => line.Sum(c => c < 0x1100 || c is >= '\uFF61' and <= '\uFF9F' ? 1 : 2));
                if (length > 0) widths[column] = Math.Max(length, widths.GetValueOrDefault(column));
            }
            foreach (var (column, length) in widths) _sheet.SetColumnWidth(column, Math.Min(length + 2, 255));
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
