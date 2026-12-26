using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    public enum TotalFunction { None, Sum, Average, Count, CountNumbers, Max, Min, StdDev, Var }

    /// <summary>A table: a list with a header row that formulas can refer to by the names of its columns.</summary>
    public sealed partial class ExcelTable
    {
        private readonly SheetContext _sheet;
        private readonly TableDefinitionPart _part;

        internal ExcelTable(SheetContext sheet, TableDefinitionPart part)
        {
            _sheet = sheet;
            _part = part;
        }

        /// <summary>The table's XML, for settings this library does not wrap.</summary>
        public S.Table Element => _part.Table!;

        private CellArea Area => CellArea.Parse(Element.Reference!.Value!);
        private int HeaderRows => (int)(Element.HeaderRowCount?.Value ?? 1);
        private int TotalRows => (int)(Element.TotalsRowCount?.Value ?? 0);

        /// <summary>The name formulas use.</summary>
        public string Name => Element.DisplayName?.Value ?? "";

        /// <summary>All cells, header and totals included.</summary>
        public Range Range => RangeOf(Area);

        /// <summary>The cells between the header and the totals.</summary>
        public Range DataRange => RangeOf(Area with { Row1 = Area.Row1 + HeaderRows, Row2 = Area.Row2 - TotalRows });

        private Range RangeOf(CellArea area) => new(_sheet, area.Row1, area.Column1, area.Row2, area.Column2);

        public IReadOnlyList<string> ColumnNames
        {
            get
            {
                _sheet.SyncTableHeaders();
                return Element.TableColumns!.Elements<S.TableColumn>().Select(c => SharedStringStore.Decode(c.Name?.Value ?? "")).ToList();
            }
        }

        /// <summary>The style, such as "TableStyleMedium2" (Light1–21, Medium1–28, Dark1–11), or null for none.</summary>
        public string? StyleName
        {
            get => Element.TableStyleInfo?.Name?.Value;
            set => Look.Name = value;
        }

        public bool HasBandedRows { get => Element.TableStyleInfo?.ShowRowStripes?.Value == true; set => Look.ShowRowStripes = value; }
        public bool HasBandedColumns { get => Element.TableStyleInfo?.ShowColumnStripes?.Value == true; set => Look.ShowColumnStripes = value; }
        public bool HighlightsFirstColumn { get => Element.TableStyleInfo?.ShowFirstColumn?.Value == true; set => Look.ShowFirstColumn = value; }
        public bool HighlightsLastColumn { get => Element.TableStyleInfo?.ShowLastColumn?.Value == true; set => Look.ShowLastColumn = value; }

        private S.TableStyleInfo Look => Element.TableStyleInfo ??= new S.TableStyleInfo { ShowFirstColumn = false, ShowLastColumn = false, ShowRowStripes = true, ShowColumnStripes = false };

        /// <summary>The filter of the header, or null when it has no buttons.</summary>
        public AutoFilter? AutoFilter => Element.AutoFilter is { } filter ? new AutoFilter(_sheet, filter, TotalRows) : null;

        /// <summary>
        /// Add rows of values at the end of the data. Cells below the table move down when there is not enough room. The new
        /// rows take the format of the last one, and columns with a formula continue it unless a value is given.
        /// </summary>
        public void AppendRows(IEnumerable<object?[]> rows)
        {
            var list = rows.ToList();
            if (list.Count == 0) return;
            if (list.Max(r => r.Length) > Area.Column2 - Area.Column1 + 1) throw new ArgumentException("A row has more values than the table has columns.", nameof(rows));
            var data = DataRange.Area;
            // A new table has one empty row, which is used first.
            int used = data.Row1 == data.Row2 && _sheet.CellsIn(data).All(c => c.cell.CellValue == null && c.cell.CellFormula == null && c.cell.InlineString == null) ? 0 : 1;
            int first = data.Row2 + used, added = list.Count - 1 + used;
            if (added > 0)
            {
                var below = new CellArea(Area.Row2 + 1, Area.Column1, Math.Min(Area.Row2 + added, ExcelOperator.MAX_ROW_COUNT), Area.Column2);
                if (TotalRows > 0 || _sheet.CellsIn(below).Any(c => c.cell.CellValue != null || c.cell.CellFormula != null || c.cell.InlineString != null))
                {
                    var before = Area;
                    // Inserting at the row after the data moves the totals and what is below, but does not widen the table.
                    int at = data.Row2 + 1;
                    if (TotalRows > 0) RangeOf(new CellArea(at, before.Column1, at + added - 1, before.Column2)).Insert(InsertShiftType.Down);
                    else RangeOf(below).Insert(InsertShiftType.Down);
                    if (Area == before) Resize(before.Row2 + added);
                }
                else Resize(Area.Row2 + added);
                RangeOf(data with { Row1 = data.Row2 }).CopyFormatTo(RangeOf(data with { Row1 = data.Row2 + 1, Row2 = data.Row2 + added }));
            }
            var formulas = Element.TableColumns!.Elements<S.TableColumn>().Select(c => c.CalculatedColumnFormula?.Text).ToList();
            for (int r = 0; r < list.Count; r++)
            {
                for (int c = 0; c <= Area.Column2 - Area.Column1; c++)
                {
                    var value = c < list[r].Length ? list[r][c] : null;
                    if (value == null && formulas[c] is { Length: > 0 } formula)
                    {
                        // Cell addresses in a column's formula are those of its first row.
                        _sheet.SetFormula(first + r, Area.Column1 + c, FormulaRewriter.Translate(formula, first + r - data.Row1, 0));
                    }
                    else _sheet.SetValue(first + r, Area.Column1 + c, value);
                }
            }
        }

        /// <summary>Change which rows the table covers, up to and including <paramref name="lastRow"/>. Cells do not move.</summary>
        public void Resize(int lastRow)
        {
            if (lastRow < Area.Row1 + HeaderRows + TotalRows || lastRow > ExcelOperator.MAX_ROW_COUNT) throw new ArgumentOutOfRangeException(nameof(lastRow), lastRow, "A table needs at least one row of data.");
            if (TotalRows > 0 && lastRow != Area.Row2) throw new NotSupportedException("A table with totals is extended with AppendRows or by inserting rows.");
            SetArea(Area with { Row2 = lastRow });
        }

        internal void SetArea(CellArea area)
        {
            TableStore.CheckFree(_sheet, area, _part);
            Element.Reference = area.ToString();
            if (Element.AutoFilter is { } filter) filter.Reference = (area with { Row2 = area.Row2 - TotalRows }).ToString();
            _sheet.Book.Touch();
        }

        /// <summary>
        /// Show a total below a column, or remove it. The totals row is added with the first total. It stays when the last one
        /// is removed; see <see cref="RemoveTotals"/>.
        /// </summary>
        public void SetTotal(string column, TotalFunction function)
        {
            int index = IndexOf(column);
            EnsureTotals();
            var definition = Element.TableColumns!.Elements<S.TableColumn>().ElementAt(index);
            definition.TotalsRowFormula = null;
            definition.TotalsRowLabel = null;
            definition.TotalsRowFunction = function switch
            {
                TotalFunction.None => null,
                TotalFunction.Sum => S.TotalsRowFunctionValues.Sum,
                TotalFunction.Average => S.TotalsRowFunctionValues.Average,
                TotalFunction.Count => S.TotalsRowFunctionValues.Count,
                TotalFunction.CountNumbers => S.TotalsRowFunctionValues.CountNumbers,
                TotalFunction.Max => S.TotalsRowFunctionValues.Maximum,
                TotalFunction.Min => S.TotalsRowFunctionValues.Minimum,
                TotalFunction.StdDev => S.TotalsRowFunctionValues.StandardDeviation,
                _ => S.TotalsRowFunctionValues.Variance,
            };
            int code = function switch { TotalFunction.Average => 101, TotalFunction.CountNumbers => 102, TotalFunction.Count => 103, TotalFunction.Max => 104, TotalFunction.Min => 105, TotalFunction.StdDev => 107, TotalFunction.Var => 110, _ => 109 };
            int cell = Area.Column1 + index;
            if (function == TotalFunction.None) _sheet.SetValue(Area.Row2, cell, null);
            else _sheet.SetFormula(Area.Row2, cell, $"SUBTOTAL({code},{Name}[{Regex.Replace(ColumnNames[index], @"['#\[\]@]", "'$0")}])");
        }

        /// <summary>Write a text into the totals row, such as "Total".</summary>
        public void SetTotalLabel(string column, string label)
        {
            int index = IndexOf(column);
            EnsureTotals();
            var definition = Element.TableColumns!.Elements<S.TableColumn>().ElementAt(index);
            definition.TotalsRowFunction = null;
            definition.TotalsRowFormula = null;
            definition.TotalsRowLabel = label;
            _sheet.SetValue(Area.Row2, Area.Column1 + index, label);
        }

        private int IndexOf(string column)
        {
            int index = ColumnNames.ToList().FindIndex(c => string.Equals(c, column, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : throw new ArgumentException($"The table '{Name}' has no column '{column}'.", nameof(column));
        }

        private void EnsureTotals()
        {
            if (TotalRows > 0) return;
            var area = Area;
            var row = new CellArea(area.Row2 + 1, area.Column1, area.Row2 + 1, area.Column2);
            if (_sheet.CellsIn(row).Any(c => c.cell.CellValue != null || c.cell.CellFormula != null || c.cell.InlineString != null)) RangeOf(row).Insert(InsertShiftType.Down);
            TableStore.CheckFree(_sheet, area with { Row2 = row.Row2 }, _part);
            Element.Reference = (area with { Row2 = row.Row2 }).ToString();
            Element.TotalsRowCount = 1;
            Element.TotalsRowShown = null;
        }

        /// <summary>Remove the totals row and its contents.</summary>
        public void RemoveTotals()
        {
            if (TotalRows == 0) return;
            var area = Area;
            RangeOf(area with { Row1 = area.Row2 }).ClearContents();
            foreach (var column in Element.TableColumns!.Elements<S.TableColumn>())
            {
                column.TotalsRowFunction = null;
                column.TotalsRowLabel = null;
                column.TotalsRowFormula = null;
            }
            Element.TotalsRowCount = null;
            Element.TotalsRowShown = false;
            Element.Reference = (area with { Row2 = area.Row2 - 1 }).ToString();
            _sheet.Book.Touch();
        }

        /// <summary>
        /// Turn the table into ordinary cells. Formulas that use its name cannot be calculated afterwards, so this is refused
        /// while there are any.
        /// </summary>
        public void Delete()
        {
            var name = new Regex($@"(?<![\p{{L}}\p{{N}}_.\\]){Regex.Escape(Name)}(?![\p{{L}}\p{{N}}_.\\(])", RegexOptions.IgnoreCase);
            foreach (var sheet in _sheet.Book.Sheets)
            {
                foreach (var (row, column, cell) in sheet.StoredCells(SheetContext.Everything))
                {
                    if (cell.CellFormula?.Text is { Length: > 0 } text && name.IsMatch(Regex.Replace(text, "\"[^\"]*\"", "")))
                        throw new InvalidOperationException($"The formula in {sheet.Name}!{new CellArea(row, column, row, column)} uses the table '{Name}'.");
                }
            }
            var id = _sheet.Part.GetIdOfPart(_part);
            var parts = _sheet.Xml.GetFirstChild<S.TableParts>();
            foreach (var entry in parts?.Elements<S.TablePart>().Where(t => t.Id?.Value == id).ToList() ?? []) entry.Remove();
            if (parts is { HasChildren: false }) parts.Remove(); else if (parts != null) parts.Count = (uint)parts.ChildElements.Count;
            _sheet.Part.DeletePart(_part);
            SlicerStore.Clean(_sheet.Book);
        }
    }

    public partial class Sheet
    {
        public IReadOnlyList<ExcelTable> Tables => _sheet.Part.TableDefinitionParts.Select(p => new ExcelTable(_sheet, p)).ToList();
    }

    public partial class Range
    {
        /// <summary>
        /// Make the range a table. Its first row becomes the header: empty cells get a name, and repeated names a number.
        /// </summary>
        /// <param name="name">The name for formulas; by default "Table1", "Table2" ….</param>
        public ExcelTable CreateTable(string? name = null, string? styleName = "TableStyleMedium2") => TableStore.Create(_sheet, Area, name, styleName);
    }
}

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static class TableStore
    {
        /// <summary>Tables may not overlap anything that has a shape of its own.</summary>
        public static void CheckFree(SheetContext sheet, CellArea area, TableDefinitionPart? except = null, PivotTablePart? exceptPivot = null)
        {
            foreach (var part in sheet.Part.TableDefinitionParts.Where(p => p != except))
                if (CellArea.Parse(part.Table!.Reference!.Value!).Intersects(area)) throw new InvalidOperationException($"The cells overlap the table '{part.Table!.DisplayName?.Value}'.");
            foreach (var merge in sheet.Xml.Descendants<S.MergeCell>())
                if (CellArea.Parse(merge.Reference!.Value!).Intersects(area)) throw new InvalidOperationException($"The table would contain the merged cell at {merge.Reference}.");
            foreach (var pivot in sheet.Part.PivotTableParts.Where(p => p != exceptPivot))
                if (CellArea.Parse(pivot.PivotTableDefinition!.Location!.Reference!.Value!).Intersects(area)) throw new InvalidOperationException("The cells overlap a pivot table.");
        }

        public static ExcelTable Create(SheetContext sheet, CellArea area, string? name, string? styleName)
        {
            var used = new HashSet<string>(sheet.Book.TableNames().Concat(sheet.Book.Xml.DefinedNames?.Elements<S.DefinedName>().Select(d => d.Name?.Value ?? "") ?? []), StringComparer.OrdinalIgnoreCase);
            if (name == null)
            {
                int n = 1;
                while (used.Contains("Table" + n)) n++;
                name = "Table" + n;
            }
            else if (!Regex.IsMatch(name, @"^[\p{L}_\\][\p{L}\p{N}\p{M}_.\\]*$") || name.Length > 255 || CellArea.TryParse(name, out _) || Regex.IsMatch(name, @"^([rc]|r\d*c\d*)$", RegexOptions.IgnoreCase))
                throw new ArgumentException($"'{name}' cannot be used as a table name. It must start with a letter or _, hold no spaces, and not look like a cell address.", nameof(name));
            else if (used.Contains(name)) throw new ArgumentException($"The name '{name}' is already in use.", nameof(name));
            CheckFree(sheet, area);
            if (sheet.Xml.GetFirstChild<S.AutoFilter>() is { } filter && CellArea.Parse(filter.Reference!.Value!).Intersects(area)) AutoFilter.Remove(sheet);
            if (area.Row1 == area.Row2)
            {
                area = area with { Row2 = area.Row2 + 1 };
                CheckFree(sheet, area);
            }

            uint id = sheet.Book.Sheets.SelectMany(s => s.Part.TableDefinitionParts).Select(p => p.Table!.Id?.Value ?? 0).DefaultIfEmpty(0u).Max() + 1;
            var part = sheet.Part.AddNewPart<TableDefinitionPart>();
            var columns = new S.TableColumns { Count = (uint)(area.Column2 - area.Column1 + 1) };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int c = area.Column1; c <= area.Column2; c++)
            {
                // Header cells must hold plain text.
                var cell = sheet.FindCell(area.Row1, c);
                var text = cell == null ? "" : cell.CellFormula != null ? Convert.ToString(sheet.GetValue(area.Row1, c)) ?? "" : sheet.TextOf(cell, sheet.Book.Styles.Read(sheet.StyleOf(cell)).Format);
                if (text.Length == 0) text = "Column" + (c - area.Column1 + 1);
                if (text.Length > 255) text = text[..255];
                var unique = text;
                for (int n = 2; !names.Add(unique); n++) unique = text + n;
                if (cell?.CellFormula != null || sheet.GetValue(area.Row1, c) as string != unique) sheet.SetValue(area.Row1, c, unique);
                columns.AppendChild(new S.TableColumn { Id = (uint)(c - area.Column1 + 1), Name = unique.Replace("\r\n", "\n").Replace("\n", "_x000a_") });
            }
            part.Table = new S.Table(new S.AutoFilter { Reference = area.ToString() }, columns,
                new S.TableStyleInfo { Name = styleName, ShowFirstColumn = false, ShowLastColumn = false, ShowRowStripes = true, ShowColumnStripes = false })
            { Id = id, Name = name, DisplayName = name, Reference = area.ToString(), TotalsRowShown = false };
            var parts = sheet.Xml.GetFirstChild<S.TableParts>() ?? sheet.AddElement(new S.TableParts());
            parts.AppendChild(new S.TablePart { Id = sheet.Part.GetIdOfPart(part) });
            parts.Count = (uint)parts.ChildElements.Count;
            sheet.Book.Touch();
            return new ExcelTable(sheet, part);
        }
    }
}
