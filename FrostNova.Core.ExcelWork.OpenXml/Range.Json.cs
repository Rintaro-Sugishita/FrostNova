using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using FrostNova.Core.ExcelWork.Internal;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>Tables of data as JSON: a list of objects with a property for each column.</summary>
    internal static partial class JsonTable
    {
        [GeneratedRegex(@"^\d{4}-\d\d-\d\d(T\d\d:\d\d(:\d\d(\.\d{1,7})?)?(Z|[+-]\d\d:\d\d)?)?$")]
        private static partial Regex Date();
        [GeneratedRegex(@"^\d\d:\d\d:\d\d(\.\d{1,7})?$")]
        private static partial Regex Time();

        public static string Write(SheetContext sheet, IReadOnlyList<string> names, CellArea data, bool isIndented)
        {
            if (sheet.Book.Mode != CalculationMode.Never) sheet.Book.CalculateIfNeeded();
            for (int i = 0; i < names.Count; i++)
            {
                if (names[i].Length > 0 && names.Take(i).Contains(names[i])) throw new InvalidOperationException($"Two columns are called '{names[i]}'.");
                int column = data.Column1 + i;
                if (names[i].Length == 0 && data.Row2 >= data.Row1 && sheet.CellsIn(new CellArea(data.Row1, column, data.Row2, column)).Any(c => sheet.GetValue(c.row, c.column) != null)) throw new InvalidOperationException($"Column {ExcelFunctions.GetColumnName(column)} has data but no name.");
            }
            using var stream = new MemoryStream();
            // Japanese stays readable; what could end a script in a page is escaped.
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = isIndented, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }))
            {
                json.WriteStartArray();
                for (int r = data.Row1; r <= data.Row2; r++)
                {
                    json.WriteStartObject();
                    for (int i = 0; i < names.Count; i++)
                    {
                        if (names[i].Length == 0) continue;
                        json.WritePropertyName(names[i]);
                        Write(json, sheet, r, data.Column1 + i);
                    }
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void Write(Utf8JsonWriter json, SheetContext sheet, int row, int column)
        {
            switch (sheet.GetValue(row, column))
            {
                case double number: json.WriteNumberValue(number); break;
                case bool value: json.WriteBooleanValue(value); break;
                case string text: json.WriteStringValue(text); break;
                case DateTime date:
                    var cell = sheet.Peek(row, column)!;
                    double serial = sheet.RawValue(cell) as double? ?? 0;
                    bool isElapsed = Regex.IsMatch(sheet.Book.Styles.Read(sheet.StyleOf(cell)).Format, @"\[(h+|m+|s+)\]", RegexOptions.IgnoreCase);
                    var span = TimeSpan.FromMilliseconds(Math.Round(serial * 86400000));
                    if (isElapsed) json.WriteStringValue(span.ToString("c", CultureInfo.InvariantCulture));
                    else if (serial is >= 0 and < 1 && span.Days == 0) json.WriteStringValue(span.ToString(span.Milliseconds == 0 ? @"hh\:mm\:ss" : @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture));
                    else json.WriteStringValue(date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : date.Millisecond == 0 ? "yyyy-MM-ddTHH:mm:ss" : "yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture));
                    break;
                default: json.WriteNullValue(); break;
            }
        }

        /// <summary>Read a list of objects. The names are in the order in which they first appear.</summary>
        public static (List<string> names, List<object?[]> rows) Read(string json, bool convertDates)
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw new ArgumentException("The JSON must be a list of objects.", nameof(json));
            var names = new List<string>();
            var columns = new Dictionary<string, int>();
            var rows = new List<object?[]>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) throw new ArgumentException($"Item {rows.Count + 1} of the JSON is not an object.", nameof(json));
                var values = new List<object?>(new object?[names.Count]);
                foreach (var property in item.EnumerateObject())
                {
                    if (!columns.TryGetValue(property.Name, out int column))
                    {
                        columns[property.Name] = column = names.Count;
                        names.Add(property.Name);
                    }
                    while (values.Count <= column) values.Add(null);
                    values[column] = Value(property.Value, convertDates) is var value && value is not JsonElement ? value
                        : throw new NotSupportedException($"'{property.Name}' of item {rows.Count + 1} is a list or an object, which does not fit into a cell.");
                }
                rows.Add([.. values]);
            }
            return (names, rows.Select(r => r.Length == names.Count ? r : [.. r, .. new object?[names.Count - r.Length]]).ToList());
        }

        private static object? Value(JsonElement element, bool convertDates)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null: return null;
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Number:
                    // A cell keeps 15 digits. A longer whole number is most likely a code.
                    var raw = element.GetRawText();
                    if (raw.All(c => char.IsAsciiDigit(c) || c == '-') && raw.TrimStart('-').TrimEnd('0').Length > 15) return raw;
                    return element.GetDouble() is var number && double.IsFinite(number) ? number : raw;
                case JsonValueKind.String:
                    var text = element.GetString()!;
                    if (!convertDates) return text;
                    // The time as it is written; an offset is not converted.
                    if (Date().Match(text) is { Success: true } match && DateTime.TryParse(match.Groups[4].Success ? text[..match.Groups[4].Index] : text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year >= 1900) return date;
                    if (Time().IsMatch(text) && TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out var time)) return time;
                    return text;
                default: return element;
            }
        }
    }

    public partial class Range
    {
        /// <summary>
        /// The cells as a JSON list with an object for each row; the first row has the names. Dates become "2026-12-26" or
        /// "2026-12-26T09:30:00", times "09:30:00", empty cells and errors null.
        /// </summary>
        public string ToJson(bool isIndented = false)
        {
            if (_sheet.Book.Mode != CalculationMode.Never) _sheet.Book.CalculateIfNeeded();
            var names = Enumerable.Range(Column, ColumnCount).Select(c => _sheet.Peek(Row, c) is { } cell ? _sheet.TextOf(cell, _sheet.Book.Styles.Read(_sheet.StyleOf(cell)).Format) : "").ToList();
            return JsonTable.Write(_sheet, names, Area with { Row1 = Row + 1 }, isIndented);
        }

        /// <summary>
        /// Write a JSON list of objects as rows with a column for each property, starting at the top-left cell, and return the
        /// cells it takes. Texts that are ISO dates or times become dates or times; numbers with more digits than a cell keeps
        /// become texts. With <paramref name="repeatFormat"/> all rows get the format of the first row of data.
        /// </summary>
        public Range SetJson(string json, bool withHeader = true, bool repeatFormat = false, bool convertDates = true)
        {
            var (names, rows) = JsonTable.Read(json, convertDates);
            if (names.Count == 0) return new Range(_sheet, Row, Column, Row, Column);
            return Write([.. names], rows, withHeader, repeatFormat);
        }
    }

    public sealed partial class ExcelTable
    {
        /// <summary>The data as a JSON list with an object for each row, without the totals. See <see cref="Range.ToJson"/>.</summary>
        public string ToJson(bool isIndented = false) => JsonTable.Write(_sheet, ColumnNames, DataRange.Area, isIndented);

        /// <summary>
        /// Add the objects of a JSON list at the end of the data. The names of their properties must be those of columns;
        /// columns without one stay empty or continue their formula.
        /// </summary>
        public void AppendJson(string json, bool convertDates = true)
        {
            var (names, rows) = JsonTable.Read(json, convertDates);
            var columns = ColumnNames;
            var places = names.Select(n =>
            {
                int at = columns.ToList().FindIndex(c => string.Equals(c, n, StringComparison.OrdinalIgnoreCase));
                return at >= 0 ? at : throw new ArgumentException($"The table has no column '{n}'.", nameof(json));
            }).ToList();
            if (places.Distinct().Count() < places.Count) throw new ArgumentException("Two properties belong to the same column.", nameof(json));
            AppendRows(rows.Select(r =>
            {
                var values = new object?[columns.Count];
                for (int i = 0; i < r.Length; i++) values[places[i]] = r[i];
                return values;
            }));
        }
    }
}
