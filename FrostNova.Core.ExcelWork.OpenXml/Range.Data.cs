using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>A column to sort by, counted from 1 within the range.</summary>
    public readonly record struct SortKey(int Column, bool IsDescending = false);

    public enum SparklineType { Line, Column, WinLoss }

    public partial class Range
    {
        #region sort

        /// <summary>Sort the rows by a column of the range, counted from 1.</summary>
        public void Sort(int column = 1, bool isDescending = false, bool hasHeader = false) => Sort(hasHeader, new SortKey(column, isDescending));

        /// <summary>
        /// Sort the rows by one or more columns: numbers, then texts, logical values, errors and empty cells, as in Excel.
        /// Texts are compared by their characters and not by their Japanese readings. Formulas move like copied ones.
        /// </summary>
        public void Sort(bool hasHeader, params SortKey[] keys)
        {
            if (keys.Length == 0) throw new ArgumentException("No column is given.", nameof(keys));
            foreach (var key in keys) if (key.Column < 1 || key.Column > ColumnCount) throw new ArgumentOutOfRangeException(nameof(keys), key.Column, "The range has no such column.");
            var area = hasHeader ? Area with { Row1 = Row + 1 } : Area;
            if (area.Row1 >= area.Row2) return;
            foreach (var merge in Merges(_sheet)) if (CellArea.Parse(merge.Reference!.Value!).Intersects(area)) throw new InvalidOperationException($"The range contains the merged cell {merge.Reference}.");
            if (CommentStore.Positions(_sheet).Any(c => area.Contains(new CellArea(c.row, c.column, c.row, c.column)))) throw new NotSupportedException("Cells with comments cannot be sorted.");
            var cells = _sheet.CellsIn(area);
            foreach (var (row, column, cell) in cells) if (cell.CellFormula?.FormulaType?.Value == S.CellFormulaValues.Array) throw new NotSupportedException($"The array formula at {new CellArea(row, column, row, column)} cannot be sorted.");
            if (_sheet.Book.Mode != CalculationMode.Never) _sheet.Book.CalculateIfNeeded();
            _sheet.Unshare();

            var compare = CultureInfo.GetCultureInfo("ja-JP").CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth;
            static int Kind(object? value) => value switch { double => 0, string => 1, bool => 2, null => 4, _ => 3 };
            int Order(object? a, object? b) => (a, b) switch
            {
                (double x, double y) => x.CompareTo(y),
                (string x, string y) => compare.Compare(x, y, options),
                (bool x, bool y) => x.CompareTo(y),
                _ => Kind(a).CompareTo(Kind(b)),
            };
            var values = keys.Select(k => Enumerable.Range(area.Row1, area.Row2 - area.Row1 + 1).ToDictionary(r => r, r => _sheet.FindCell(r, area.Column1 + k.Column - 1) is { } cell ? _sheet.RawValue(cell) : null)).ToList();
            var order = Comparer<int>.Create((a, b) =>
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    object? x = values[i][a], y = values[i][b];
                    int result = Order(x, y);
                    // Empty cells stay at the end in either direction.
                    if (keys[i].IsDescending && x != null && y != null) result = -result;
                    if (result != 0) return result;
                }
                return 0;
            });
            var rows = Enumerable.Range(area.Row1, area.Row2 - area.Row1 + 1).OrderBy(r => r, order).ToList();
            var target = rows.Select((source, i) => (source, row: area.Row1 + i)).ToDictionary(p => p.source, p => p.row);

            _sheet.Book.Touch();
            var copies = cells.Select(c => (c.row, c.column, cell: (S.Cell)c.cell.CloneNode(true))).ToList();
            foreach (var (_, _, cell) in cells) { _sheet.Clear(cell); cell.StyleIndex = null; }
            foreach (var (row, column, cell) in copies)
            {
                var place = _sheet.GetOrCreateCell(target[row], column);
                place.StyleIndex = cell.StyleIndex?.Value;
                place.DataType = cell.DataType?.Value;
                foreach (var child in cell.ChildElements) place.AppendChild(child.CloneNode(true));
                if (place.CellFormula is { Text.Length: > 0 } formula) formula.Text = FormulaRewriter.Translate(formula.Text, target[row] - row, 0);
            }
            foreach (var link in LinksIn(area).ToList())
            {
                var at = CellArea.Parse(link.Reference!.Value!);
                if (at.Row1 == at.Row2 && area.Contains(at)) link.Reference = (at with { Row1 = target[at.Row1], Row2 = target[at.Row1] }).ToString();
            }
        }

        #endregion

        #region data

        /// <summary>
        /// Write a table of data, starting at the top-left cell, and return the cells it takes. With
        /// <paramref name="repeatFormat"/> all rows get the format of the first row of data.
        /// </summary>
        public Range SetData(DataTable data, bool withHeader = true, bool repeatFormat = false)
            => Write(data.Columns.Cast<DataColumn>().Select(c => c.Caption).ToArray(), data.Rows.Cast<DataRow>().Select(r => r.ItemArray), withHeader, repeatFormat);

        /// <summary>
        /// Write the rows of a query, starting at the top-left cell, and return the cells they take. The rows are read one by
        /// one, so there may be many of them. The reader is not closed.
        /// </summary>
        public Range SetData(IDataReader reader, bool withHeader = true, bool repeatFormat = false)
        {
            return Write(Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray(), Rows(), withHeader, repeatFormat);

            IEnumerable<object?[]> Rows()
            {
                var values = new object?[reader.FieldCount];
                while (reader.Read())
                {
                    reader.GetValues(values!);
                    yield return values;
                }
            }
        }

        /// <summary>
        /// Write objects as rows with a column for each public property, starting at the top-left cell, and return the cells
        /// it takes. Headers come from [DisplayName] or the property name; [Browsable(false)] leaves a property out.
        /// The items are taken one by one, so there may be many of them. With <paramref name="repeatFormat"/> all rows get the
        /// format of the first row of data.
        /// </summary>
        public Range SetData<T>(IEnumerable<T> items, bool withHeader = true, bool repeatFormat = false)
        {
            var properties = Sheet.PropertiesOf(typeof(T)).Where(p => p.CanRead).ToArray();
            if (properties.Length == 0) throw new ArgumentException($"{typeof(T).Name} has no public properties.", nameof(items));
            return Write(properties.Select(Sheet.HeaderOf).ToArray(), items.Select(i => Array.ConvertAll(properties, p => p.GetValue(i))), withHeader, repeatFormat);
        }

        private Range Write(string[] header, IEnumerable<object?[]> rows, bool withHeader, bool repeatFormat)
        {
            int row = Row;
            if (withHeader)
            {
                for (int c = 0; c < header.Length; c++) _sheet.SetValue(row, Column + c, header[c]);
                row++;
            }
            var styles = repeatFormat ? Enumerable.Range(Column, header.Length).Select(c => _sheet.StyleAt(row, c)).ToArray() : null;
            row = _sheet.WriteRows(row, Column, header.Length, rows, styles);
            return new Range(_sheet, Row, Column, Math.Max(Row, row - 1), Column + header.Length - 1);
        }

        /// <summary>The cells as text with separators, as they are displayed.</summary>
        public string ToCsv(char separator = ',')
        {
            if (_sheet.Book.Mode != CalculationMode.Never) _sheet.Book.CalculateIfNeeded();
            var result = new StringBuilder();
            for (int r = Row; r <= ToRow; r++)
            {
                for (int c = Column; c <= ToColumn; c++)
                {
                    if (c > Column) result.Append(separator);
                    var text = _sheet.Peek(r, c) is { } cell ? _sheet.TextOf(cell, _sheet.Book.Styles.Read(_sheet.StyleOf(cell)).Format) : "";
                    result.Append(text.AsSpan().IndexOfAny([separator, '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text);
                }
                result.Append("\r\n");
            }
            return result.ToString();
        }

        /// <summary>
        /// Write separated text into cells, starting at the top-left cell, and return the cells it takes. Plain numbers become
        /// numbers unless that would lose something, as with "007"; everything else stays text.
        /// </summary>
        public Range SetCsv(string csv, char separator = ',', bool convertNumbers = true)
        {
            int row = Row, column = Column, lastColumn = Column;
            int i = 0;
            while (i < csv.Length)
            {
                string field;
                bool quoted = csv[i] == '"';
                if (quoted)
                {
                    var text = new StringBuilder();
                    for (i++; i < csv.Length; i++)
                    {
                        if (csv[i] != '"') text.Append(csv[i]);
                        else if (i + 1 < csv.Length && csv[i + 1] == '"') { text.Append('"'); i++; }
                        else { i++; break; }
                    }
                    int rest = i;
                    while (i < csv.Length && csv[i] != separator && csv[i] is not ('\r' or '\n')) i++;
                    field = text.Append(csv, rest, i - rest).ToString();
                }
                else
                {
                    int start = i;
                    while (i < csv.Length && csv[i] != separator && csv[i] is not ('\r' or '\n')) i++;
                    field = csv[start..i];
                }
                bool isNumber = convertNumbers && !quoted && Regex.IsMatch(field, @"^-?(0|[1-9]\d{0,14})(\.\d+)?$") && field.Count(char.IsDigit) <= 15;
                _sheet.SetValue(row, column, field.Length == 0 ? null : isNumber ? double.Parse(field, CultureInfo.InvariantCulture) : field);
                lastColumn = Math.Max(lastColumn, column);
                if (i >= csv.Length) { row++; break; }
                if (csv[i] == separator) { column++; i++; if (i == csv.Length) { lastColumn = Math.Max(lastColumn, column); row++; } continue; }
                i += csv[i] == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n' ? 2 : 1;
                row++;
                column = Column;
            }
            return new Range(_sheet, Row, Column, Math.Max(Row, row - 1), lastColumn);
        }

        #endregion

        /// <summary>
        /// Show small charts in the cells, one for each row (or, for a single row of cells, each column) of the data. LibreOffice
        /// shows them as well from version 7.4.
        /// </summary>
        public void AddSparklines(Range data, SparklineType type = SparklineType.Line, Color? color = null, bool showsMarkers = false)
        {
            bool byRow = data.RowCount == RowCount * ColumnCount, byColumn = data.ColumnCount == RowCount * ColumnCount;
            if (RowCount > 1 && ColumnCount > 1 || !byRow && !byColumn) throw new ArgumentException("The data must have a row or a column for each cell.", nameof(data));
            if (byRow && byColumn) byColumn = ColumnCount > 1;
            else byColumn = !byRow;
            var group = new X14.SparklineGroup { DisplayEmptyCellsAs = X14.DisplayBlanksAsValues.Gap, Markers = showsMarkers ? true : null };
            if (type != SparklineType.Line) group.Type = type == SparklineType.Column ? X14.SparklineTypeValues.Column : X14.SparklineTypeValues.Stacked;
            group.SeriesColor = new X14.SeriesColor { Rgb = StyleStore.Argb(color ?? Color.FromArgb(0x37, 0x60, 0x92)) };
            group.NegativeColor = new X14.NegativeColor { Rgb = "FFD00000" };
            group.AxisColor = new X14.AxisColor { Rgb = "FF000000" };
            group.MarkersColor = new X14.MarkersColor { Rgb = "FFD00000" };
            group.FirstMarkerColor = new X14.FirstMarkerColor { Rgb = "FFD00000" };
            group.LastMarkerColor = new X14.LastMarkerColor { Rgb = "FFD00000" };
            group.HighMarkerColor = new X14.HighMarkerColor { Rgb = "FFD00000" };
            group.LowMarkerColor = new X14.LowMarkerColor { Rgb = "FFD00000" };
            if (type == SparklineType.WinLoss) group.Negative = true;
            var lines = new X14.Sparklines();
            int index = 0;
            foreach (var (row, column) in Positions())
            {
                var source = byColumn ? new Range(data._sheet, data.Row, data.Column + index, data.ToRow, data.Column + index) : new Range(data._sheet, data.Row + index, data.Column, data.Row + index, data.ToColumn);
                index++;
                lines.AppendChild(new X14.Sparkline(new DocumentFormat.OpenXml.Office.Excel.Formula(source.QualifiedAddress.Replace("$", "")), new DocumentFormat.OpenXml.Office.Excel.ReferenceSequence(new CellArea(row, column, row, column).ToString())));
            }
            group.AppendChild(lines);

            const string uri = "{05C60535-1F16-4fd2-B633-F4F36F0B64E0}", ns = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
            var list = _sheet.Xml.GetFirstChild<S.WorksheetExtensionList>() ?? _sheet.AddElement(new S.WorksheetExtensionList());
            var extension = list.Elements<S.WorksheetExtension>().FirstOrDefault(e => string.Equals(e.Uri?.Value, uri, StringComparison.OrdinalIgnoreCase));
            if (extension == null)
            {
                extension = new S.WorksheetExtension { Uri = uri };
                extension.AddNamespaceDeclaration("x14", ns);
                list.AppendChild(extension);
            }
            var groups = extension.GetFirstChild<X14.SparklineGroups>();
            if (groups == null)
            {
                groups = new X14.SparklineGroups();
                groups.AddNamespaceDeclaration("xm", "http://schemas.microsoft.com/office/excel/2006/main");
                extension.AppendChild(groups);
            }
            groups.AppendChild(group);
        }
    }

    public partial class Sheet
    {
        #region find and replace

        /// <summary>The cells whose displayed text contains a text, from the top row to the bottom.</summary>
        public IReadOnlyList<Range> Find(string text, bool matchCase = false, bool wholeCell = false)
        {
            if (text.Length == 0) throw new ArgumentException("The text is empty.", nameof(text));
            if (_sheet.Book.Mode != CalculationMode.Never) _sheet.Book.CalculateIfNeeded();
            var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var result = new List<Range>();
            foreach (var (row, column, cell) in _sheet.CellsIn(SheetContext.Everything))
            {
                var shown = _sheet.TextOf(cell, _sheet.Book.Styles.Read(_sheet.StyleOf(cell)).Format);
                if (wholeCell ? string.Equals(shown, text, comparison) : shown.Contains(text, comparison)) result.Add(new Range(_sheet, row, column, row, column));
            }
            return result;
        }

        /// <summary>
        /// Replace a text in all cells that hold text and return the number of cells changed. Formulas and numbers are left
        /// alone. Texts with differently formatted parts keep them; the replacement looks like the first replaced character.
        /// </summary>
        public int Replace(string oldText, string newText, bool matchCase = true)
        {
            if (oldText.Length == 0) throw new ArgumentException("The text is empty.", nameof(oldText));
            var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int count = 0;
            foreach (var (row, column, cell) in _sheet.CellsIn(SheetContext.Everything))
            {
                if (cell.CellFormula != null || _sheet.RawValue(cell) is not string text || !text.Contains(oldText, comparison)) continue;
                count++;
                if (_sheet.RunsOf(cell) is not { } runs) { _sheet.SetValue(row, column, text.Replace(oldText, newText, comparison)); continue; }
                if (text.Replace(oldText, newText, comparison).Length > 32767) throw new ArgumentException("A cell holds at most 32,767 characters.", nameof(newText));

                var parts = runs.Select(r => SharedStringStore.Decode(r.Text?.Text ?? "")).ToList();
                var pieces = parts.Select(_ => new StringBuilder()).ToList();
                for (int at = 0; at < text.Length;)
                {
                    int found = text.IndexOf(oldText, at, comparison), end = found < 0 ? text.Length : found;
                    int start = 0;
                    for (int i = 0; i < parts.Count; start += parts[i++].Length)
                    {
                        int from = Math.Max(at, start), to = Math.Min(end, start + parts[i].Length);
                        if (from < to) pieces[i].Append(text, from, to - from);
                        if (found >= start && found < start + parts[i].Length) pieces[i].Append(newText);
                    }
                    at = found < 0 ? text.Length : found + oldText.Length;
                }
                var item = new S.SharedStringItem();
                for (int i = 0; i < runs.Count; i++)
                {
                    if (pieces[i].Length == 0) continue;
                    var run = (S.Run)runs[i].CloneNode(true);
                    run.Text = new S.Text(SharedStringStore.Encode(pieces[i].ToString())) { Space = SpaceProcessingModeValues.Preserve };
                    item.AppendChild(run);
                }
                if (!item.HasChildren) item.AppendChild(new S.Text(""));
                _sheet.Book.Touch();
                _sheet.Clear(cell);
                cell.DataType = S.CellValues.SharedString;
                cell.CellValue = new S.CellValue(_sheet.Book.Strings.Add(item).ToString(CultureInfo.InvariantCulture));
            }
            return count;
        }

        #endregion
    }
}
