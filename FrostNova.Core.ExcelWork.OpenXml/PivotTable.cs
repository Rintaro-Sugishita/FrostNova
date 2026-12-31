using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>How the row fields of a pivot table are arranged.</summary>
    public enum PivotLayout
    {
        /// <summary>All row fields in one column, indented. Excel's default.</summary>
        Compact,
        /// <summary>A column for each row field, with subtotals above their items.</summary>
        Outline,
        /// <summary>A column for each row field, with subtotals below their items.</summary>
        Tabular,
    }

    public enum PivotFunction { Sum, Count, Average, Max, Min, Product, CountNumbers, StdDev, StdDevP, Var, VarP }

    public enum PivotShowAs { Value, PercentOfTotal, PercentOfColumn, PercentOfRow }

    public enum PivotSort
    {
        Ascending,
        Descending,
        /// <summary>In the order the values first appear in the source.</summary>
        Source,
    }

    /// <summary>Items made of ranges of values rather than of each value.</summary>
    public enum PivotGrouping
    {
        None,
        Years,
        Quarters,
        /// <summary>The months of all years together; use a field with <see cref="Years"/> before it to keep the years apart.</summary>
        Months,
        /// <summary>The days of all years together, or ranges of days when <see cref="PivotField.GroupInterval"/> is above 1.</summary>
        Days,
        /// <summary>Ranges of numbers as wide as <see cref="PivotField.GroupInterval"/>.</summary>
        Numbers,
    }

    /// <summary>A column of the source used for grouping or filtering. A plain string can be given instead.</summary>
    public sealed record PivotField(string Column)
    {
        public PivotSort Sort { get; init; }
        /// <summary>Show subtotals when further fields follow.</summary>
        public bool HasSubtotal { get; init; } = true;
        /// <summary>
        /// Put dates or numbers into groups. A column of dates may be used for several fields with different groups, such as
        /// years and months.
        /// </summary>
        public PivotGrouping GroupBy { get; init; }
        /// <summary>The width of the ranges for <see cref="PivotGrouping.Numbers"/>, or their number of days for <see cref="PivotGrouping.Days"/>.</summary>
        public double GroupInterval { get; init; } = 1;
        /// <summary>Where the ranges of numbers begin and end; values outside get an item of their own. By default all values are inside.</summary>
        public double? GroupStart { get; init; }
        /// <inheritdoc cref="GroupStart"/>
        public double? GroupEnd { get; init; }
        /// <summary>The only values to include; null stands for empty cells. By default all values are included.
        /// For groups these are the captions, or the number of a year, quarter or month.</summary>
        public IReadOnlyCollection<object?>? Only { get; init; }

        /// <summary>Order the items by one of the values rather than by their captions: its name, or its column. <see cref="Sort"/> gives the direction.</summary>
        public string? SortBy { get; init; }
        /// <summary>Which items to leave out by their values or captions, such as all but the ten largest. For row and column fields.</summary>
        public IReadOnlyList<PivotFilter> Conditions { get; init; } = [];

        /// <summary>The order of values found in an existing pivot table.</summary>
        internal List<object?>? Order { get; init; }

        public static implicit operator PivotField(string column) => new(column);
    }

    /// <summary>A column of the source to be summarized. A plain string can be given instead for a sum.</summary>
    public sealed record PivotValue(string Column, PivotFunction Function = PivotFunction.Sum)
    {
        /// <summary>The caption; by default like "Sum of Sales". It must differ from the names of the source columns.</summary>
        public string? Name { get; init; }
        /// <summary>The number format, such as "#,##0".</summary>
        public string? Format { get; init; }
        public PivotShowAs ShowAs { get; init; }

        public static implicit operator PivotValue(string column) => new(column);
    }

    /// <summary>
    /// A field that calculates with the sums of the source columns, for each cell of the table and for its totals. A price
    /// per unit is "=Sales/Quantity", for example.
    /// </summary>
    /// <param name="Formula">Refers to columns by their names, in apostrophes when they contain spaces or other signs, as in "='Unit price'*2".</param>
    public sealed record PivotCalculatedField(string Name, string Formula);

    /// <summary>
    /// An additional item of a row or column field that calculates with the other items of the field, for each cell of the
    /// table. As in Excel, it counts in the totals like any other item.
    /// </summary>
    /// <param name="Column">The column whose items the formula uses.</param>
    /// <param name="Formula">Refers to items by their captions, in apostrophes when they contain spaces or other signs, as in "=East+'South West'*2".</param>
    public sealed record PivotCalculatedItem(string Column, string Name, string Formula);

    public sealed record PivotOptions
    {
        /// <summary>By default "PivotTable1", "PivotTable2" ….</summary>
        public string? Name { get; init; }
        /// <summary>At least one is needed.</summary>
        public IReadOnlyList<PivotField> Rows { get; init; } = [];
        public IReadOnlyList<PivotField> Columns { get; init; } = [];
        /// <summary>Fields shown above the table to filter all of it.</summary>
        public IReadOnlyList<PivotField> Filters { get; init; } = [];
        /// <summary>At least one is needed.</summary>
        public IReadOnlyList<PivotValue> Values { get; init; } = [];
        /// <summary>Fields calculated from the sums of other columns, to be used in <see cref="Values"/> by their name.</summary>
        public IReadOnlyList<PivotCalculatedField> CalculatedFields { get; init; } = [];
        /// <summary>Items calculated from other items of the same field. Where two of them meet in a cell, the later one decides.</summary>
        public IReadOnlyList<PivotCalculatedItem> CalculatedItems { get; init; } = [];
        /// <summary>Put several values below each other instead of side by side.</summary>
        public bool HasValuesInRows { get; init; }
        /// <summary>How many row fields, or column fields, come before the values. By default the values come last.</summary>
        public int? ValuesPosition { get; init; }
        public PivotLayout Layout { get; init; }
        /// <summary>Show the total of each row at the right, when there are column fields.</summary>
        public bool HasRowTotals { get; init; } = true;
        /// <summary>Show the total of each column at the bottom.</summary>
        public bool HasColumnTotals { get; init; } = true;
        public string? StyleName { get; init; } = "PivotStyleLight16";
        /// <summary>
        /// Let Excel read the source again when it opens the file, so that later changes to the source are included. The
        /// contents are written in any case, for viewers and for printing.
        /// </summary>
        public bool RefreshOnOpen { get; init; } = true;
        /// <summary>The language of captions such as "Grand Total": Japanese, or English for all others. By default that of the thread.</summary>
        public CultureInfo Culture { get; init; } = CultureInfo.CurrentUICulture;
    }

    /// <summary>A pivot table, created by this library or found in the file.</summary>
    public sealed partial class PivotTable
    {
        private readonly SheetContext _sheet;
        private readonly PivotTablePart _part;

        internal PivotTable(SheetContext sheet, PivotTablePart part) => (_sheet, _part) = (sheet, part);

        /// <summary>The table's XML, for settings this library does not wrap.</summary>
        public S.PivotTableDefinition Element => _part.PivotTableDefinition!;

        public string Name => Element.Name?.Value ?? "";

        /// <summary>The cells of the table, without its filters.</summary>
        public Range Range
        {
            get
            {
                var area = CellArea.Parse(Element.Location!.Reference!.Value!);
                return new Range(_sheet, area.Row1, area.Column1, area.Row2, area.Column2);
            }
        }

        private S.PivotCacheDefinition Cache => _part.PivotTableCacheDefinitionPart!.PivotCacheDefinition!;

        /// <summary>
        /// Let Excel read the source again when it opens the file. This is all it takes when the source of a table in a
        /// template has been filled in, whatever features the table uses.
        /// </summary>
        public bool RefreshOnOpen { get => Cache.RefreshOnLoad?.Value == true; set => Cache.RefreshOnLoad = value ? true : null; }

        /// <summary>
        /// The source cells, or null when the source is not in this workbook. Setting them does not change the contents until
        /// <see cref="Refresh"/> or, with <see cref="RefreshOnOpen"/>, until Excel opens the file.
        /// </summary>
        public Range? Source
        {
            get => PivotStore.SourceOf(_sheet.Book, Cache) is var (sheet, area) ? new Range(sheet, area.Row1, area.Column1, area.Row2, area.Column2) : null;
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                Cache.CacheSource = new S.CacheSource(new S.WorksheetSource { Reference = value.Area.ToString(), Sheet = value.Context.Name }) { Type = S.SourceValues.Worksheet };
            }
        }

        /// <summary>
        /// Read the source again and lay the table out anew, without Excel. Tables with features this library does not know,
        /// such as those of a data model, are refused and left as they are; use <see cref="RefreshOnOpen"/> for them.
        /// </summary>
        public void Refresh() => PivotStore.Refresh(_sheet, _part);

        /// <summary>Remove the table and the contents of its cells.</summary>
        public void Delete() => PivotStore.Delete(_sheet, _part);
    }

    public partial class Sheet
    {
        public IReadOnlyList<PivotTable> PivotTables => _sheet.Part.PivotTableParts.Select(p => new PivotTable(_sheet, p)).ToList();
    }

    public partial class Range
    {
        internal SheetContext Context => _sheet;

        /// <summary>
        /// Summarize this range, whose first row holds the column names, in a pivot table.
        /// </summary>
        /// <param name="destination">Its first cell becomes the top left corner, filters included. The cells needed must be empty.</param>
        public PivotTable CreatePivotTable(Range destination, PivotOptions options) => PivotStore.Create(_sheet, Area, null, destination, options);
    }

    public sealed partial class ExcelTable
    {
        /// <summary>Summarize the table in a pivot table. Rows added to the table later belong to the source, too.</summary>
        /// <inheritdoc cref="Range.CreatePivotTable"/>
        public PivotTable CreatePivotTable(Range destination, PivotOptions options)
            => PivotStore.Create(_sheet, Area with { Row2 = Area.Row2 - TotalRows }, Name, destination, options);
    }
}
