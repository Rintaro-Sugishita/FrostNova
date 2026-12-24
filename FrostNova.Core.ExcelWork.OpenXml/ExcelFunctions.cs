using System.Text.RegularExpressions;
using FrostNova.Core.ExcelWork.Internal;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>Address / column-name helpers. Column indexes are 1-based.</summary>
    public static partial class ExcelFunctions
    {
        /// <summary>Convert an A1-style column name (e.g. "A", "AB") to a 1-based column index, or -1 when empty.</summary>
        public static int GetColumnIndex(string columnName)
        {
            if (string.IsNullOrEmpty(columnName)) return -1;

            int sum = 0;
            foreach (char c in columnName)
            {
                sum = sum * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
            }
            return sum;
        }

        /// <summary>Convert a 1-based column index to its A1-style column name.</summary>
        public static string GetColumnName(int columnIndex)
        {
            string name = "";
            while (columnIndex > 0)
            {
                int modulo = (columnIndex - 1) % 26;
                name = (char)('A' + modulo) + name;
                columnIndex = (columnIndex - modulo) / 26;
            }
            return name;
        }

        /// <summary>True when <paramref name="address"/> denotes a single cell (e.g. "B3").</summary>
        public static bool IsValidSingleAddress(string address)
            => !string.IsNullOrEmpty(address) && !address.Contains(':') && CellArea.TryParse(address, out _);

        /// <summary>Parse an A1 address (single cell or range) into 1-based row/column bounds.</summary>
        internal static (int fromRow, int fromColumn, int toRow, int toColumn) ParseAddress(string address)
        {
            if (!CellArea.TryParse(address, out var area))
            {
                throw new ArgumentException($"'{address}' is not a valid A1 address.", nameof(address));
            }
            return (area.Row1, area.Column1, area.Row2, area.Column2);
        }
    }
}
