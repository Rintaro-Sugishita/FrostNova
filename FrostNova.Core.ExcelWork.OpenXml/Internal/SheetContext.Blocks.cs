using DocumentFormat.OpenXml;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    // Large data, which is kept apart from the XML.
    internal sealed partial class SheetContext
    {
        /// <summary>Fewer rows become ordinary cells at once.</summary>
        internal const int BlockThreshold = 1000;

        // In the order of their rows. No row of a block has an element in the XML.
        private readonly List<RowBlock> _blocks = new();

        public IReadOnlyList<RowBlock> Blocks => _blocks;

        private RowBlock? BlockAt(int row)
        {
            foreach (var block in _blocks) if (block.Row <= row && row <= block.LastRow) return block;
            return null;
        }

        /// <summary>Turn a block into ordinary cells.</summary>
        private void Expand(RowBlock block)
        {
            _blocks.Remove(block);
            foreach (var (row, values) in block.Rows())
            {
                for (int c = 0; c < values.Length; c++)
                {
                    if (values[c] == null && !block.KeepsBlank(c)) continue;
                    var cell = GetOrCreateCell(row, block.Column + c);
                    if (block.BaseStyle(c) is { } style) cell.StyleIndex = style; else cell.StyleIndex = null;
                    if (values[c] != null) SetValue(row, block.Column + c, values[c]);
                }
            }
        }

        public void ExpandAll()
        {
            while (_blocks.Count > 0) Expand(_blocks[^1]);
        }

        /// <summary>Expand the blocks an insertion or deletion does not just move.</summary>
        public void ExpandFor(ShiftOperation op)
        {
            foreach (var block in _blocks.ToList())
            {
                if (op.Along(block.Area).to >= op.At && (!op.IsFullBand || op.CutsInto(Whole(block)))) Expand(block);
            }
        }

        // Blank rows at the start and the end belong to it, too.
        private static CellArea Whole(RowBlock block) => block.Area with { Row1 = block.Row, Column1 = block.Column, Row2 = block.LastRow };

        private void ShiftBlocks(ShiftOperation op)
        {
            foreach (var block in _blocks.ToList())
            {
                if (op.Along(block.Area).to < op.At) continue;
                if (op.Map(Whole(block)) is { } area) block.MoveTo(area.Row1, area.Column1); else _blocks.Remove(block);
            }
        }

        /// <summary>Change the format of cells. Whole columns and rows get it themselves, as in Excel, instead of a million cells.</summary>
        public void ApplyStyle(CellArea area, StyleChange change)
        {
            uint Derived(uint style) => Book.Styles.Derive(style, change);
            bool isWholeColumn = area.Row1 == 1 && area.Row2 == ExcelOperator.MAX_ROW_COUNT, isWholeRow = !isWholeColumn && area.Column1 == 1 && area.Column2 == ExcelOperator.MAX_COLUMN;

            // Large data whose columns change from top to bottom stays as it is.
            var kept = new List<RowBlock>();
            foreach (var block in _blocks.ToList())
            {
                if (block.LastRow < area.Row1 || block.Row > area.Row2) continue;
                int first = Math.Max(0, area.Column1 - block.Column), last = Math.Min(block.ColumnCount - 1, area.Column2 - block.Column);
                bool isInside = area.Column1 >= block.Column && area.Column2 < block.Column + block.ColumnCount;
                // Dates get a format when the column has none, so taking it away needs real cells.
                if (area.Row1 > block.Row || area.Row2 < block.LastRow || !isWholeColumn && !isInside || change.Format is { } format && StyleStore.IsGeneralCode(format)) { Expand(block); continue; }
                if (first <= last) block.Restyle(first, last, Derived, keepsBlanks: !isWholeColumn);
                kept.Add(block);
            }

            if (isWholeColumn)
            {
                foreach (var (row, entry) in Rows)
                {
                    if (entry.Element.CustomFormat?.Value == true) for (int c = area.Column1; c <= area.Column2; c++) GetOrCreateCell(row, c);
                }
                Each(StoredCells(area));
                for (int c = area.Column1; c <= area.Column2; c++)
                {
                    var column = GetOrCreateColumn(c);
                    column.Style = Derived(column.Style?.Value ?? 0);
                }
                return;
            }
            if (isWholeRow)
            {
                var columns = (Xml.GetFirstChild<S.Columns>()?.Elements<S.Column>() ?? []).Where(c => c.Style?.Value > 0).ToList();
                for (int r = area.Row1; r <= area.Row2; r++)
                {
                    var row = GetOrCreateRow(r);
                    if (row.CustomFormat?.Value != true) foreach (var column in columns) for (uint c = column.Min!.Value; c <= column.Max!.Value; c++) GetOrCreateCell(r, (int)c);
                    row.StyleIndex = Derived(row.CustomFormat?.Value == true ? row.StyleIndex?.Value ?? 0 : 0);
                    row.CustomFormat = true;
                }
                Each(StoredCells(area));
                return;
            }
            for (int r = area.Row1; r <= area.Row2; r++)
            {
                if (kept.Find(b => b.Row <= r && r <= b.LastRow) is { } block) { r = block.LastRow; continue; }
                for (int c = area.Column1; c <= area.Column2; c++) Style(GetOrCreateCell(r, c));
            }

            void Style(S.Cell cell) => cell.StyleIndex = Derived(StyleOf(cell));
            void Each(List<(int row, int column, S.Cell cell)> cells) => cells.ForEach(c => Style(c.cell));
        }

        /// <summary>Remove the formats of whole columns and rows in an area.</summary>
        public void ClearBandFormats(CellArea area)
        {
            if (area.Row1 == 1 && area.Row2 == ExcelOperator.MAX_ROW_COUNT)
            {
                for (int c = area.Column1; c <= area.Column2; c++) if (FindColumn(c)?.Style != null) GetOrCreateColumn(c).Style = null;
            }
            if (area.Column1 == 1 && area.Column2 == ExcelOperator.MAX_COLUMN)
            {
                foreach (var (row, entry) in Rows) if (row >= area.Row1 && row <= area.Row2) (entry.Element.StyleIndex, entry.Element.CustomFormat) = (null, null);
            }
        }

        public void CopyBlocksFrom(SheetContext source) => _blocks.AddRange(source._blocks.Select(b => b.Copy()));

        /// <summary>
        /// Write rows of values. Where the sheet has no rows yet, many of them are kept in a compact form.
        /// </summary>
        /// <param name="styles">The format of each column, or null to use that of the cells.</param>
        /// <returns>The row after the last one.</returns>
        public int WriteRows(int row, int column, int columnCount, IEnumerable<object?[]> rows, uint[]? styles = null)
        {
            RowBlock.Builder? builder = null;
            int start = row, end = 0; // the free rows the builder may fill
            void Finish()
            {
                if (builder?.Build() is { } block)
                {
                    bool isFree = BlockAt(start) == null && NextRow(start) >= start + builder.RowCount;
                    if (!isFree || builder.RowCount < BlockThreshold) Expand(block);
                    else
                    {
                        _blocks.Add(block);
                        _blocks.Sort((a, b) => a.Row.CompareTo(b.Row));
                        Book.Touch();
                    }
                }
                builder = null;
            }
            try
            {
                foreach (var values in rows)
                {
                    if (row > ExcelOperator.MAX_ROW_COUNT) throw new InvalidOperationException($"The data has more rows than the sheet, which ends at row {ExcelOperator.MAX_ROW_COUNT}.");
                    if (builder != null && row >= end) Finish();
                    if (builder == null && values.Length <= columnCount && column + columnCount - 1 <= ExcelOperator.MAX_COLUMN && BlockAt(row) == null && NextRow(row) > row)
                    {
                        (start, end) = (row, NextRow(row));
                        builder = new RowBlock.Builder(row, column, styles ?? Enumerable.Range(column, columnCount).Select(c => FindColumn(c)?.Style?.Value ?? 0).ToArray(), styles != null, this);
                    }
                    if (builder != null) builder.Add(values);
                    else
                    {
                        for (int c = 0; c < values.Length; c++)
                        {
                            if (styles != null) GetOrCreateCell(row, column + c).StyleIndex = styles[c];
                            SetValue(row, column + c, values[c]);
                        }
                    }
                    row++;
                }
            }
            finally
            {
                Finish();
            }
            return row;
        }

        /// <summary>The first row from a position on that exists, or the one after the last of the sheet.</summary>
        private int NextRow(int row)
        {
            int i = LowerBound(Rows, row);
            int next = i < Rows.Count ? Rows.Keys[i] : ExcelOperator.MAX_ROW_COUNT + 1;
            foreach (var block in _blocks) if (block.Row >= row) next = Math.Min(next, block.Row);
            return next;
        }

        /// <summary>A cell only for reading: large data stays as it is.</summary>
        public S.Cell? Peek(int row, int column) => _blocks.Count > 0 && BlockAt(row) is { } block ? block.CellAt(row, column) : FindCell(row, column);

        /// <summary>The cells of an area only for reading, row by row: large data stays as it is.</summary>
        public IEnumerable<(int row, int column, S.Cell cell)> ReadCells(CellArea area)
        {
            return _blocks.Count == 0 ? StoredCells(area) : All();

            IEnumerable<(int row, int column, S.Cell cell)> All()
            {
                int next = area.Row1;
                foreach (var block in _blocks.ToList())
                {
                    if (block.LastRow < next) continue;
                    if (block.Row > area.Row2) break;
                    foreach (var cell in StoredCells(area with { Row1 = next, Row2 = block.Row - 1 })) yield return cell;
                    foreach (var cell in block.Cells(area with { Row1 = Math.Max(next, block.Row) })) yield return cell;
                    next = block.LastRow + 1;
                }
                if (next <= area.Row2) foreach (var cell in StoredCells(area with { Row1 = next })) yield return cell;
            }
        }

        /// <summary>The rows that hold a value.</summary>
        public IEnumerable<SheetRow> ReadRows(int from)
        {
            if (Book.RowsInFile(this, from) is { } direct) return direct;
            return Read();

            IEnumerable<SheetRow> Read()
            {
                var values = new List<(object?, bool)>();
                int current = 0;
                foreach (var (row, column, cell) in ReadCells(new CellArea(from, 1, ExcelOperator.MAX_ROW_COUNT, ExcelOperator.MAX_COLUMN)))
                {
                    if (row != current && values.Count > 0)
                    {
                        yield return new SheetRow(current, values.ToArray(), Book.Uses1904);
                        values.Clear();
                    }
                    current = row;
                    if (cell.CellFormula != null) Book.Update(this, row, column);
                    if (RawValue(cell) is not { } value || value is Calculation.ExcelError) continue;
                    while (values.Count < column) values.Add(default);
                    values[column - 1] = (value, value is double && Book.Styles.IsDate(StyleOf(cell)));
                }
                if (values.Count > 0) yield return new SheetRow(current, values.ToArray(), Book.Uses1904);
            }
        }

        #region saving

        private const string Marker = "frostnova:";

        /// <summary>Put an empty row in the place of each block. Returns what removes them again.</summary>
        public Action MarkBlocks()
        {
            var markers = new List<S.Row>();
            for (int i = 0; i < _blocks.Count; i++)
            {
                var marker = new S.Row { RowIndex = (uint)_blocks[i].Row, Spans = new ListValue<StringValue> { InnerText = Marker + i } };
                int position = LowerBound(Rows, _blocks[i].Row);
                if (position > 0) Data.InsertAfter(marker, i > 0 && _blocks[i - 1].Row > Rows.Keys[position - 1] ? markers[^1] : Rows.Values[position - 1].Element);
                else if (i > 0) Data.InsertAfter(marker, markers[^1]);
                else Data.PrependChild(marker);
                markers.Add(marker);
            }
            return () => markers.ForEach(m => m.Remove());
        }

        /// <summary>Copy the XML of the sheet, with the rows of the blocks in place of the markers.</summary>
        public void WriteWithBlocks(Stream from, Stream to)
        {
            var xml = new StreamReader(from).ReadToEnd();
            using var writer = new StreamWriter(to, new System.Text.UTF8Encoding(false), 65536, leaveOpen: true);
            int position = 0;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(xml, $"<(\\w+:)?row [^<>]*spans=\"{Marker}(\\d+)\"[^<>]*(/>|></(\\w+:)?row>)"))
            {
                writer.Write(xml.AsSpan(position, match.Index - position));
                _blocks[int.Parse(match.Groups[2].Value)].WriteXml(writer, match.Groups[1].Value);
                position = match.Index + match.Length;
            }
            writer.Write(xml.AsSpan(position));
        }

        #endregion
    }
}
