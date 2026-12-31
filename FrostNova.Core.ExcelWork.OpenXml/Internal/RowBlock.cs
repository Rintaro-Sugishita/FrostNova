using System.Globalization;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Many rows of plain values, kept compressed instead of as XML elements, which take about a hundred times the memory.
    /// Reading and saving use them as they are; a change to one of the rows turns the block into ordinary cells first.
    /// </summary>
    internal sealed class RowBlock
    {
        /// <summary>Rows are compressed in groups, so that a single cell can be read without reading everything.</summary>
        private const int GroupSize = 2048;

        private enum Kind : byte { Blank, Double, Long, ULong, Decimal, Single, Text, True, False, Date, DateTime, DateTimeOffset, Time, Duration }

        private Content _content;
        private (int index, object?[][] rows) _last = (-1, []);

        private RowBlock(int row, int column, Content content) => (Row, Column, _content) = (row, column, content);

        /// <summary>The position, which changes when rows or columns are inserted or deleted before the block.</summary>
        public int Row { get; private set; }
        public int Column { get; private set; }

        public int LastRow => Row + _content.RowCount - 1;

        /// <summary>The bounding box of the cells.</summary>
        public CellArea Area => new(Row + _content.Used.Row1, Column + _content.Used.Column1, Row + _content.Used.Row2, Column + _content.Used.Column2);

        public void MoveTo(int row, int column) => (Row, Column) = (row, column);

        public RowBlock Copy() => new(Row, Column, _content);

        private object?[][] Group(int index)
        {
            if (_last.index == index) return _last.rows;
            using var reader = new BinaryReader(new BufferedStream(new DeflateStream(new MemoryStream(_content.Groups[index]), CompressionMode.Decompress), 65536), Encoding.Unicode);
            var rows = new object?[Math.Min(GroupSize, _content.RowCount - index * GroupSize)][];
            for (int r = 0; r < rows.Length; r++)
            {
                var values = rows[r] = new object?[reader.ReadUInt16()];
                for (int c = 0; c < values.Length; c++) values[c] = Read(reader);
            }
            _last = (index, rows);
            return rows;
        }

        private static object? Read(BinaryReader reader) => (Kind)reader.ReadByte() switch
        {
            Kind.Double => reader.ReadDouble(),
            Kind.Long => reader.ReadInt64(),
            Kind.ULong => reader.ReadUInt64(),
            Kind.Decimal => reader.ReadDecimal(),
            Kind.Single => reader.ReadSingle(),
            Kind.Text => ReadText(reader),
            Kind.True => true,
            Kind.False => false,
            Kind.Date => DateOnly.FromDayNumber(reader.ReadInt32()),
            Kind.DateTime => new DateTime(reader.ReadInt64()),
            Kind.DateTimeOffset => new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero),
            Kind.Time => new TimeOnly(reader.ReadInt64()),
            Kind.Duration => new TimeSpan(reader.ReadInt64()),
            _ => null,
        };

        private static string ReadText(BinaryReader reader)
        {
            int length = reader.ReadUInt16();
            return string.Create(length, reader, static (span, r) =>
            {
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(span);
                while (bytes.Length > 0)
                {
                    int read = r.Read(bytes);
                    if (read == 0) throw new EndOfStreamException();
                    bytes = bytes[read..];
                }
            });
        }

        private uint StyleOf(int column, object? value) => _content.StyleOf(column, value switch
        {
            DateOnly => 14,
            DateTime d => DateFormat(d),
            DateTimeOffset d => DateFormat(d.DateTime),
            TimeOnly => 21,
            TimeSpan => 46,
            _ => 0,
        });

        private static uint DateFormat(DateTime value) => value.TimeOfDay == TimeSpan.Zero ? 14u : 22u;

        /// <summary>The rows as they were given, with the format each column has besides that of its values.</summary>
        public IEnumerable<(int row, object?[] values)> Rows(int from = 1)
        {
            for (int r = Math.Max(0, from - Row); r < _content.RowCount; r++) yield return (Row + r, Group(r / GroupSize)[r % GroupSize]);
        }

        public uint? BaseStyle(int index) => _content.Styles[index] is not 0 and var style ? style : null;

        public bool KeepsBlank(int index) => _content.KeepsBlanks[index];

        public int ColumnCount => _content.Styles.Length;

        /// <summary>Change the format of columns, from first to last (counted from 0).</summary>
        public void Restyle(int first, int last, Func<uint, uint> change, bool keepsBlanks)
        {
            var (styles, blanks) = ((uint[])_content.Styles.Clone(), (bool[])_content.KeepsBlanks.Clone());
            for (int c = first; c <= last; c++) (styles[c], blanks[c]) = (change(styles[c]), blanks[c] || keepsBlanks);
            _content = _content.With(styles, blanks);
        }

        /// <summary>A cell like the one that would be in the file. It does not belong to the sheet, so changing it has no effect.</summary>
        public S.Cell? CellAt(int row, int column)
        {
            int r = row - Row, c = column - Column;
            if (r < 0 || r >= _content.RowCount || c < 0) return null;
            var values = Group(r / GroupSize)[r % GroupSize];
            return c < values.Length ? CellOf(row, c, values[c]) : null;
        }

        private S.Cell? CellOf(int row, int c, object? value)
        {
            if (value == null && !_content.KeepsBlanks[c]) return null;
            uint style = StyleOf(c, value);
            var cell = new S.Cell { CellReference = ExcelFunctions.GetColumnName(Column + c) + row };
            if (style != 0) cell.StyleIndex = style;
            if (value == null) return cell;
            var (type, text) = Stored(value);
            cell.DataType = type switch { "inlineStr" => S.CellValues.String, "b" => S.CellValues.Boolean, "e" => S.CellValues.Error, _ => null };
            cell.CellValue = new S.CellValue(type == "inlineStr" ? SharedStringStore.Encode(text) : text);
            return cell;
        }

        public IEnumerable<(int row, int column, S.Cell cell)> Cells(CellArea area)
        {
            foreach (var (row, values) in Rows(area.Row1))
            {
                if (row > area.Row2) yield break;
                for (int c = Math.Max(0, area.Column1 - Column); c < values.Length && Column + c <= area.Column2; c++)
                {
                    if (CellOf(row, c, values[c]) is { } cell) yield return (row, Column + c, cell);
                }
            }
        }

        /// <summary>The type and the text of a value in the file.</summary>
        private (string? type, string text) Stored(object value)
        {
            string Date(DateTime d) => (d.ToOADate() - (_content.Uses1904 ? 1462 : 0)).ToString(CultureInfo.InvariantCulture);
            return value switch
            {
                string s => ("inlineStr", s),
                bool b => ("b", b ? "1" : "0"),
                double d when !double.IsFinite(d) => ("e", "#NUM!"),
                float f when !float.IsFinite(f) => ("e", "#NUM!"),
                DateOnly d => (null, Date(d.ToDateTime(TimeOnly.MinValue))),
                DateTime d => (null, Date(d)),
                DateTimeOffset d => (null, Date(d.DateTime)),
                TimeOnly t => (null, t.ToTimeSpan().TotalDays.ToString(CultureInfo.InvariantCulture)),
                TimeSpan t => (null, t.TotalDays.ToString(CultureInfo.InvariantCulture)),
                _ => (null, ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture)),
            };
        }

        /// <summary>Write the rows as XML with the given namespace prefix ("x:" or "").</summary>
        public void WriteXml(TextWriter writer, string prefix)
        {
            var names = Enumerable.Range(Column, _content.Styles.Length).Select(ExcelFunctions.GetColumnName).ToArray();
            string cellStart = $"<{prefix}c r=\"", valueStart = $"<{prefix}v>", valueEnd = $"</{prefix}v></{prefix}c>",
                textStart = $" t=\"inlineStr\"><{prefix}is><{prefix}t xml:space=\"preserve\">", textEnd = $"</{prefix}t></{prefix}is></{prefix}c>";
            foreach (var (row, values) in Rows())
            {
                var number = row.ToString(CultureInfo.InvariantCulture);
                bool isEmpty = true;
                for (int c = 0; c < values.Length; c++)
                {
                    var value = values[c];
                    if (value == null && !_content.KeepsBlanks[c]) continue;
                    if (isEmpty)
                    {
                        writer.Write($"<{prefix}row r=\"");
                        writer.Write(number);
                        writer.Write("\">");
                        isEmpty = false;
                    }
                    writer.Write(cellStart);
                    writer.Write(names[c]);
                    writer.Write(number);
                    writer.Write('"');
                    if (StyleOf(c, value) is not 0 and var style)
                    {
                        writer.Write(" s=\"");
                        writer.Write(style);
                        writer.Write('"');
                    }
                    if (value == null) { writer.Write("/>"); continue; }
                    var (type, text) = Stored(value);
                    if (type == "inlineStr")
                    {
                        writer.Write(textStart);
                        Escape(writer, SharedStringStore.Encode(text));
                        writer.Write(textEnd);
                        continue;
                    }
                    if (type != null) { writer.Write(" t=\""); writer.Write(type); writer.Write('"'); }
                    writer.Write('>');
                    writer.Write(valueStart);
                    writer.Write(text);
                    writer.Write(valueEnd);
                }
                if (!isEmpty) writer.Write($"</{prefix}row>");
            }
        }

        private static void Escape(TextWriter writer, string text)
        {
            var rest = text.AsSpan();
            while (rest.IndexOfAny('&', '<', '>') is >= 0 and var i)
            {
                writer.Write(rest[..i]);
                writer.Write(rest[i] switch { '&' => "&amp;", '<' => "&lt;", _ => "&gt;" });
                rest = rest[(i + 1)..];
            }
            writer.Write(rest);
        }

        private sealed class Content(uint[] styles, bool[] keepsBlanks, StyleStore store, bool uses1904)
        {
            private readonly Dictionary<(uint, uint), uint> _dated = new();

            public List<byte[]> Groups { get; } = new();
            public int RowCount { get; set; }
            public CellArea Used { get; set; }
            public bool Uses1904 => uses1904;
            public uint[] Styles => styles;
            public bool[] KeepsBlanks => keepsBlanks;

            public Content With(uint[] newStyles, bool[] newBlanks)
            {
                var result = new Content(newStyles, newBlanks, store, uses1904) { RowCount = RowCount };
                result.Groups.AddRange(Groups);
                int first = Array.IndexOf(newBlanks, true), last = Array.LastIndexOf(newBlanks, true);
                result.Used = first < 0 ? Used : new CellArea(0, Math.Min(first, Used.Column1), RowCount - 1, Math.Max(last, Used.Column2));
                return result;
            }

            public uint StyleOf(int column, uint defaultFormat)
            {
                uint style = styles[column];
                if (defaultFormat == 0) return style;
                if (_dated.TryGetValue((style, defaultFormat), out uint known)) return known;
                return _dated[(style, defaultFormat)] = store.IsGeneral(style) ? store.WithDate(style, defaultFormat) : style;
            }
        }

        /// <summary>Takes rows one by one and packs them.</summary>
        public sealed class Builder
        {
            private readonly int _row, _column;
            private readonly Content _content;
            private readonly MemoryStream _buffer = new();
            private readonly BinaryWriter _writer;
            private int _row1 = -1, _row2, _column1 = int.MaxValue, _column2;

            /// <param name="styles">The format of each column.</param>
            /// <param name="keepsBlanks">Whether blank cells are to have a format, too.</param>
            public Builder(int row, int column, uint[] styles, bool keepsBlanks, SheetContext sheet)
            {
                (_row, _column) = (row, column);
                _content = new Content(styles, Enumerable.Repeat(keepsBlanks, styles.Length).ToArray(), sheet.Book.Styles, sheet.Book.Uses1904);
                _writer = new BinaryWriter(_buffer);
            }

            public int RowCount => _content.RowCount;

            public void Add(object?[] values)
            {
                _writer.Write((ushort)_content.Styles.Length);
                for (int c = 0; c < _content.Styles.Length; c++)
                {
                    bool exists = Write(c < values.Length ? values[c] : null, c) || _content.KeepsBlanks[c];
                    if (!exists) continue;
                    if (_row1 < 0) _row1 = RowCount;
                    _row2 = RowCount;
                    _column1 = Math.Min(_column1, c);
                    _column2 = Math.Max(_column2, c);
                }
                if (++_content.RowCount % GroupSize == 0) Pack();
            }

            private bool Write(object? value, int column)
            {
                void Tag(Kind kind) => _writer.Write((byte)kind);
                switch (value)
                {
                    case null or DBNull: Tag(Kind.Blank); return false;
                    case string s: Text(s); break;
                    case bool b: Tag(b ? Kind.True : Kind.False); break;
                    case double d: Tag(Kind.Double); _writer.Write(d); break;
                    case decimal m: Tag(Kind.Decimal); _writer.Write(m); break;
                    case float f: Tag(Kind.Single); _writer.Write(f); break;
                    case ulong u: Tag(Kind.ULong); _writer.Write(u); break;
                    case sbyte or byte or short or ushort or int or uint or long: Tag(Kind.Long); _writer.Write(Convert.ToInt64(value, CultureInfo.InvariantCulture)); break;
                    case DateOnly d: Tag(Kind.Date); _writer.Write(d.DayNumber); _content.StyleOf(column, 14); break;
                    case DateTime d: Tag(Kind.DateTime); _writer.Write(d.Ticks); _content.StyleOf(column, DateFormat(d)); break;
                    case DateTimeOffset d: Tag(Kind.DateTimeOffset); _writer.Write(d.DateTime.Ticks); _content.StyleOf(column, DateFormat(d.DateTime)); break;
                    case TimeOnly t: Tag(Kind.Time); _writer.Write(t.Ticks); _content.StyleOf(column, 21); break;
                    case TimeSpan t: Tag(Kind.Duration); _writer.Write(t.Ticks); _content.StyleOf(column, 46); break;
                    default: Text(Convert.ToString(value, CultureInfo.CurrentCulture) ?? ""); break;
                }
                return true;

                void Text(string text)
                {
                    SheetContext.CheckText(text);
                    Tag(Kind.Text);
                    _writer.Write((ushort)text.Length);
                    _writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan()));
                }
            }

            private void Pack()
            {
                _writer.Flush();
                var packed = new MemoryStream();
                using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(_buffer.GetBuffer(), 0, (int)_buffer.Length);
                _content.Groups.Add(packed.ToArray());
                _buffer.SetLength(0);
            }

            /// <summary>The finished block, or null when no cell has anything in it.</summary>
            public RowBlock? Build()
            {
                if (_buffer.Length > 0) Pack();
                if (_row1 < 0) return null;
                _content.Used = new CellArea(_row1, _column1, _row2, _column2);
                return new RowBlock(_row, _column, _content);
            }
        }
    }
}
