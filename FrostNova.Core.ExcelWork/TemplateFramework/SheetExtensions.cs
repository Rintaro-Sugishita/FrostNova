using OfficeOpenXml;
using System;
using System.Collections.Generic;
using System.Text;

namespace FrostNova.Core.ExcelWork.TemplateFramework
{
    public static class SheetExtensions
    {
        // reserveRows: how many times the template block will be flushed with Flush(value, pasteRow).
        // Passing it makes room for every row in ONE insert instead of one insert per row, which keeps
        // a large export from paying the backend's workbook-wide formula shifting once per row.
        // See RangeTemplate.Reserve. 0 (the default) keeps the previous behaviour exactly.
        public static RangeTemplate GetTemplate(this Sheet sheet, int fromRow, int fromColumn, int toRow, int toColumn, InsertShiftType? shiftType = null, int reserveRows = 0)
        {
            return new RangeTemplate(sheet, fromRow, fromColumn, toRow, toColumn, shiftType, reserveRows);
        }
        public static RangeTemplate GetTemplate(this Sheet sheet, int fromRow, string fromColumn, int toRow, string toColumn, InsertShiftType? shiftType = null, int reserveRows = 0)
        {
            return new RangeTemplate(sheet, fromRow, ExcelFunctions.GetColumnIndex(fromColumn), toRow, ExcelFunctions.GetColumnIndex(toColumn), shiftType, reserveRows);
        }
        public static RangeTemplate GetTemplate(this Sheet sheet, string fromAddress, string toAddress, InsertShiftType? shiftType = null, int reserveRows = 0)
        {
            var address1 = new ExcelAddress(fromAddress);
            var address2 = new ExcelAddress(toAddress);

            return new RangeTemplate(sheet, address1.Rows, address1.Columns, address2.Rows, address2.Columns, shiftType, reserveRows);
        }

        public static RangeTemplate GetTemplate(this Sheet sheet, InsertShiftType? shiftType = null, int reserveRows = 0)
        {
            using (var range = sheet.GetUsedRange())
            {
                return GetTemplate(sheet, range.Row, range.Column, range.Row + range.RowCount - 1, range.Column + range.ColumnCount - 1, shiftType, reserveRows);
            }
        }

    }
}
