using FrostNova.Core.ExcelWork.Internal;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>The values of one row, as <see cref="Sheet.ReadRows(int)"/> returns them. It is a copy and stays valid.</summary>
    public sealed class SheetRow
    {
        // Dates are kept as the numbers they are in the file, with a mark.
        private readonly (object? raw, bool isDate)[] _values;
        private readonly bool _uses1904;

        internal SheetRow(int index, (object? raw, bool isDate)[] values, bool uses1904)
        {
            Index = index;
            _values = values;
            _uses1904 = uses1904;
        }

        /// <summary>The 1-based number of the row.</summary>
        public int Index { get; }

        /// <summary>The number of the last column with a value.</summary>
        public int ColumnCount => _values.Length;

        /// <summary>The value in a column, counted from 1. Null for a blank cell.</summary>
        public object? this[int column] => Value(column);

        /// <summary>The value in a column, such as "B".</summary>
        public object? this[string column] => Value(ExcelFunctions.GetColumnIndex(column));

        /// <summary>The value as a given type, or default when the cell is blank or cannot be converted.</summary>
        public T? GetValue<T>(int column) => Convert(column, typeof(T)) is T value ? value : default;

        public T? GetValue<T>(string column) => GetValue<T>(ExcelFunctions.GetColumnIndex(column));

        /// <summary>All values from the first column on.</summary>
        public object?[] ToArray() => Enumerable.Range(1, _values.Length).Select(Value).ToArray();

        internal object? Convert(int column, Type type) => CellHelper.Convert(Value(column), Raw(column).raw as double?, type, _uses1904);

        private (object? raw, bool isDate) Raw(int column)
            => column < 1 ? throw new ArgumentOutOfRangeException(nameof(column), column, "Columns are counted from 1.")
            : column <= _values.Length ? _values[column - 1] : default;

        private object? Value(int column) => Raw(column) is var (raw, isDate) && isDate && raw is double number ? CellHelper.DateOf(number, _uses1904) : raw;
    }
}
