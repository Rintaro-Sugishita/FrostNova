using System.Globalization;
using System.Text.Json;

namespace FrostNova.Core.ExcelWork.SharePoint.Host
{
    /// <summary>The "params" of a request.</summary>
    internal readonly struct Parameters(JsonElement json)
    {
        private static readonly string[] _dates = ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"];

        /// <summary>Null when it is missing or null.</summary>
        public JsonElement? Find(string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

        public JsonElement Get(string name) => Find(name) ?? throw new ArgumentException($"\"{name}\" is missing.");

        public string? FindText(string name) => Find(name) is not { } value ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString() : throw new ArgumentException($"\"{name}\" must be a text.");

        public string Text(string name) => FindText(name) ?? throw new ArgumentException($"\"{name}\" is missing.");

        public bool Flag(string name) => Find(name) is { } value && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ArgumentException($"\"{name}\" must be true or false."),
        };

        public DateTimeOffset? FindTime(string name) => Find(name) is not { } value ? null
            : value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) ? time : throw new ArgumentException($"\"{name}\" must be a time such as \"2026-12-31T09:00:00Z\".");

        /// <summary>A list of rows of the same length.</summary>
        public object?[][] Rows(string name)
        {
            var value = Get(name);
            if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(r => r.ValueKind != JsonValueKind.Array)) throw new ArgumentException($"\"{name}\" must be a list of rows, such as [[1, 2], [3, 4]].");
            var rows = value.EnumerateArray().Select(r => r.EnumerateArray().Select(Cell).ToArray()).ToArray();
            return rows.All(r => r.Length == rows[0].Length) ? rows : throw new ArgumentException($"All rows of \"{name}\" need the same number of values.");
        }

        public T[,] Grid<T>(string name, Func<object?, T> convert)
        {
            var rows = Rows(name);
            var grid = new T[rows.Length, rows.Length == 0 ? 0 : rows[0].Length];
            for (int r = 0; r < grid.GetLength(0); r++)
            {
                for (int c = 0; c < grid.GetLength(1); c++) grid[r, c] = convert(rows[r][c]);
            }
            return grid;
        }

        private static object? Cell(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Null: return null;
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Number: return value.GetDouble();
                case JsonValueKind.String: return value.GetString();
                case JsonValueKind.Object when value.TryGetProperty("date", out var date) && date.ValueKind == JsonValueKind.String:
                    // A cell has no time zone, so one that is given would have to be guessed away.
                    return DateTime.TryParseExact(date.GetString(), _dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) ? result
                        : throw new ArgumentException($"\"{date.GetString()}\" is not a date such as \"2026-12-31\" or \"2026-12-31T09:00:00\", without a time zone.");
                default: throw new ArgumentException("A cell must be a number, a text, true, false, null or {\"date\": \"2026-12-31\"}.");
            }
        }
    }
}
