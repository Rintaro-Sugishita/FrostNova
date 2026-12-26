using System.Globalization;
using System.Net;
using System.Text.Json;
using FrostNova.Core.ExcelWork.SharePoint.Internal;

namespace FrostNova.Core.ExcelWork.SharePoint
{
    /// <summary>Cells read from a <see cref="LiveWorkbook"/>. The arrays begin at the first cell of <see cref="Address"/>.</summary>
    /// <param name="Address">The range without the sheet, such as "A1:C10".</param>
    /// <param name="Values">double, string, bool, or null for an empty cell. Dates are numbers and errors texts such as "#N/A".</param>
    /// <param name="Text">What the cells show.</param>
    /// <param name="Formulas">The formulas beginning with "="; the value as text in other cells.</param>
    public sealed record LiveRange(string Address, object?[,] Values, string[,] Text, string[,] Formulas);

    /// <summary>
    /// A workbook that stays on the server, where Excel itself makes the changes. Every method takes effect at once and
    /// there is no undo. Several calls on one workbook are sent one after another, as Microsoft asks for.
    /// </summary>
    public sealed class LiveWorkbook : IAsyncDisposable
    {
        /// <summary>Cells per request; larger ranges are divided.</summary>
        internal const int CellsPerRequest = 20_000;

        private readonly GraphConnection _graph;
        private readonly string _path;
        private readonly SemaphoreSlim _turn = new(1, 1);
        private string _session = "";
        private bool _closed;

        private LiveWorkbook(GraphConnection graph, string path)
        {
            _graph = graph;
            _path = path;
        }

        internal static async Task<LiveWorkbook> OpenAsync(GraphConnection graph, string path, CancellationToken cancel)
        {
            var workbook = new LiveWorkbook(graph, path);
            await workbook.StartSessionAsync(cancel).ConfigureAwait(false);
            return workbook;
        }

        /// <summary>The names of the sheets in their order.</summary>
        public async Task<IReadOnlyList<string>> GetSheetNamesAsync(CancellationToken cancel = default)
        {
            var names = new List<string>();
            for (string? next = _path + "/worksheets?$select=name"; next != null;)
            {
                var page = await SendAsync(HttpMethod.Get, next, null, true, cancel).ConfigureAwait(false);
                foreach (var sheet in GraphConnection.Get(page, "value").EnumerateArray()) names.Add(GraphConnection.Text(sheet, "name") ?? "");
                next = GraphConnection.Text(page, "@odata.nextLink");
            }
            return names;
        }

        /// <summary>Reads cells.</summary>
        /// <param name="address">Such as "A1:C10"; null for all cells with values.</param>
        public async Task<LiveRange> ReadAsync(string sheet, string? address = null, CancellationToken cancel = default)
        {
            var path = SheetPath(sheet);
            if (address == null)
            {
                var used = await SendAsync(HttpMethod.Get, path + "/usedRange(valuesOnly=true)?$select=address", null, true, cancel).ConfigureAwait(false);
                address = GraphConnection.Text(used, "address") ?? throw new SharePointException("The server did not name the used cells.");
                address = address[(address.LastIndexOf('!') + 1)..];
            }
            var (top, left, bottom, right) = Parse(address);
            int rows = bottom - top + 1, columns = right - left + 1, step = Math.Max(1, CellsPerRequest / columns);
            var result = new LiveRange(AddressOf(top, left, bottom, right), new object?[rows, columns], new string[rows, columns], new string[rows, columns]);
            for (int first = 0; first < rows; first += step)
            {
                int count = Math.Min(step, rows - first);
                var part = await SendAsync(HttpMethod.Get, $"{path}/range(address='{AddressOf(top + first, left, top + first + count - 1, right)}')?$select=values,text,formulas,valueTypes", null, true, cancel).ConfigureAwait(false);
                JsonElement values = Rows("values"), texts = Rows("text"), formulas = Rows("formulas"), types = Rows("valueTypes");
                for (int r = 0; r < count; r++)
                {
                    for (int c = 0; c < columns; c++)
                    {
                        result.Values[first + r, c] = types[r][c].GetString() == "Empty" ? null : ValueOf(values[r][c]);
                        result.Text[first + r, c] = TextOf(texts[r][c]);
                        result.Formulas[first + r, c] = TextOf(formulas[r][c]);
                    }
                }

                JsonElement Rows(string name) => GraphConnection.Get(part, name) is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() == count ? array
                    : throw new SharePointException("The answer of the server does not contain the cells asked for.");
            }
            return result;
        }

        /// <summary>
        /// Writes values from a cell on. Null leaves a cell as it is and an empty text empties it. Texts stay texts, also
        /// when they look like a number, a date or a formula. Dates and times are written as Excel's numbers for them, so
        /// the cells need a date format. More than 20,000 cells are written in several steps.
        /// </summary>
        /// <param name="cell">The first cell, such as "B3".</param>
        public Task WriteAsync(string sheet, string cell, object?[,] values, CancellationToken cancel = default) => WriteAsync(sheet, cell, values, "values", WriteValue, cancel);

        /// <summary>Writes one value; see <see cref="WriteAsync(string, string, object?[,], CancellationToken)"/>.</summary>
        public Task WriteAsync(string sheet, string cell, object? value, CancellationToken cancel = default) =>
            value is object?[,] values ? WriteAsync(sheet, cell, values, cancel) : WriteAsync(sheet, cell, new[,] { { value } }, cancel);

        /// <summary>Writes formulas in English with commas, such as "=SUM(A1:A3)", from a cell on. Null leaves a cell as it is.</summary>
        public Task WriteFormulasAsync(string sheet, string cell, string?[,] formulas, CancellationToken cancel = default)
        {
            foreach (var formula in formulas)
            {
                if (formula != null && !formula.StartsWith('=')) throw new ArgumentException("A formula begins with \"=\".", nameof(formulas));
            }
            return WriteAsync(sheet, cell, formulas, "formulas", (w, v) => w.WriteStringValue((string?)v), cancel);
        }

        /// <summary>
        /// Adds rows to the end of a table, also while others add rows. When the connection fails, it can remain unknown
        /// whether the rows were added; they are not sent twice then, see <see cref="SharePointException.IsOutcomeUnknown"/>.
        /// </summary>
        /// <param name="rows">As many values for each row as the table has columns; null leaves a calculated column alone.</param>
        public async Task AddRowsAsync(string table, IEnumerable<IReadOnlyList<object?>> rows, CancellationToken cancel = default)
        {
            var all = rows.ToList();
            if (all.Count == 0) return;
            int columns = all[0].Count;
            if (columns == 0 || all.Any(r => r.Count != columns)) throw new ArgumentException("All rows need the same number of values.", nameof(rows));
            var parts = all.Chunk(Math.Max(1, CellsPerRequest / columns)).Select(part => GraphConnection.Json(w =>
            {
                w.WriteStartArray("values");
                foreach (var row in part)
                {
                    w.WriteStartArray();
                    foreach (var value in row) WriteValue(w, value);
                    w.WriteEndArray();
                }
                w.WriteEndArray();
            })).ToList();
            foreach (var part in parts) await SendAsync(HttpMethod.Post, $"{_path}/tables/{Uri.EscapeDataString(table)}/rows", part, false, cancel).ConfigureAwait(false);
        }

        /// <summary>Ends the session. What was written stays, also without this.</summary>
        public async ValueTask DisposeAsync()
        {
            await _turn.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_closed) return;
                _closed = true;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await _graph.SendAsync(HttpMethod.Post, _path + "/closeSession", null, limit.Token, true, ("workbook-session-id", _session)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is SharePointException or OperationCanceledException)
            {
                // The server ends an unused session after a few minutes.
            }
            finally
            {
                _turn.Release();
            }
        }

        private async Task WriteAsync(string sheet, string cell, object?[,] values, string property, Action<Utf8JsonWriter, object?> write, CancellationToken cancel)
        {
            var (top, left, _, _) = Parse(cell);
            int rows = values.GetLength(0), columns = values.GetLength(1);
            if (rows == 0 || columns == 0) return;
            if (top + rows - 1 > 1048576 || left + columns - 1 > 16384) throw new ArgumentException("The values do not fit on the sheet.", nameof(values));
            int step = Math.Max(1, CellsPerRequest / columns);
            // All of it is put into words first, so that a value that cannot be written stops everything.
            var parts = new List<(string Address, byte[] Json)>();
            for (int first = 0; first < rows; first += step)
            {
                int start = first, count = Math.Min(step, rows - first);
                parts.Add((AddressOf(top + start, left, top + start + count - 1, left + columns - 1), GraphConnection.Json(w =>
                {
                    w.WriteStartArray(property);
                    for (int r = start; r < start + count; r++)
                    {
                        w.WriteStartArray();
                        for (int c = 0; c < columns; c++) write(w, values[r, c]);
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                })));
            }
            foreach (var (address, json) in parts)
                await SendAsync(HttpMethod.Patch, $"{SheetPath(sheet)}/range(address='{address}')", json, true, cancel).ConfigureAwait(false);
        }

        #region session

        private async Task StartSessionAsync(CancellationToken cancel)
        {
            using var response = await _graph.SendRawAsync(HttpMethod.Post, _path + "/createSession", GraphConnection.Json(w => w.WriteBoolean("persistChanges", true)), cancel, true, ("Prefer", "respond-async")).ConfigureAwait(false);
            var body = await GraphConnection.ReadJsonAsync(response, cancel).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                // A large workbook takes a while; the server names a place to ask at.
                var operation = response.Headers.Location?.OriginalString ?? throw new SharePointException("The server did not say where to ask for the workbook.");
                for (int attempt = 0; ; attempt++)
                {
                    await _graph.WaitAsync(TimeSpan.FromSeconds(Math.Min(30, 2 << Math.Min(attempt, 4))), cancel).ConfigureAwait(false);
                    var state = await _graph.SendAsync(HttpMethod.Get, operation, cancel: cancel).ConfigureAwait(false);
                    var status = GraphConnection.Text(state, "status");
                    if (status == "succeeded")
                    {
                        body = await _graph.SendAsync(HttpMethod.Get, GraphConnection.Text(state, "resourceLocation") ?? "", cancel: cancel).ConfigureAwait(false);
                        break;
                    }
                    if (status is not ("running" or "notStarted")) throw GraphConnection.Error(500, state);
                }
            }
            _session = GraphConnection.Text(body, "id") ?? throw new SharePointException("The server did not open the workbook.");
        }

        private async Task<JsonElement> SendAsync(HttpMethod method, string path, byte[]? json, bool repeatable, CancellationToken cancel)
        {
            await _turn.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                for (bool again = false; ; again = true)
                {
                    try
                    {
                        return await _graph.SendAsync(method, path, json, cancel, repeatable, ("workbook-session-id", _session)).ConfigureAwait(false);
                    }
                    catch (SharePointException e) when (!again && IsSessionLost(e))
                    {
                        await StartSessionAsync(cancel).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _turn.Release();
            }
        }

        /// <summary>A session ends after a few minutes without a request. The request was refused then, so it can be sent again.</summary>
        private static bool IsSessionLost(SharePointException e) => !e.IsOutcomeUnknown &&
            (GraphConnection.Is(e.Code, "invalidSessionReCreatable") || GraphConnection.Is(e.Code, "invalidSessionNotFound") || e.StatusCode is 502 or 503 || e.StatusCode == 404 && !GraphConnection.Is(e.Code, "itemNotFound"));

        #endregion

        #region values

        private static void WriteValue(Utf8JsonWriter w, object? value)
        {
            switch (value)
            {
                case null or DBNull: w.WriteNullValue(); break;
                case bool b: w.WriteBooleanValue(b); break;
                case string s: w.WriteStringValue(Literal(s)); break;
                case char c: w.WriteStringValue(Literal(c.ToString())); break;
                case double or float:
                    var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    if (!double.IsFinite(number)) throw new ArgumentException("Excel cannot store NaN or infinity.");
                    // A float keeps the digits it shows.
                    w.WriteNumberValue(value is float f ? double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : number);
                    break;
                case Enum e: w.WriteStringValue(Literal(e.ToString())); break;
                case decimal or byte or sbyte or short or ushort or int or uint or long or ulong: w.WriteNumberValue(Convert.ToDecimal(value, CultureInfo.InvariantCulture)); break;
                case DateTime d: w.WriteNumberValue(Serial(d)); break;
                case DateTimeOffset d: w.WriteNumberValue(Serial(d.DateTime)); break;
                case DateOnly d: w.WriteNumberValue(Serial(d.ToDateTime(default))); break;
                case TimeOnly t: w.WriteNumberValue(t.ToTimeSpan().TotalDays); break;
                case TimeSpan t: w.WriteNumberValue(t.TotalDays); break;
                default: w.WriteStringValue(Literal(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")); break;
            }
        }

        private static double Serial(DateTime date)
        {
            if (date.Year < 1900) throw new ArgumentException("Excel has no dates before 1900.");
            var serial = date.ToOADate();
            // Excel counts a February 29, 1900, which did not exist.
            return serial < 61 ? serial - 1 : serial;
        }

        /// <summary>Excel reads what is sent as if it were typed. An apostrophe in front keeps a text a text; it is left out where nothing could be misread.</summary>
        private static string Literal(string text) => text != "" && (text.Any(char.IsDigit) || "=+-@'#".Contains(text[0]) || text.Trim().ToUpperInvariant() is "TRUE" or "FALSE") ? "'" + text : text;

        private static object? ValueOf(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetString(),
            _ => null,
        };

        private static string TextOf(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.True => "TRUE",
            JsonValueKind.False => "FALSE",
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        };

        #endregion

        #region addresses

        private string SheetPath(string sheet) => $"{_path}/worksheets/{Uri.EscapeDataString(sheet)}";

        private static (int Top, int Left, int Bottom, int Right) Parse(string address)
        {
            var cells = address.Replace("$", "").Split(':');
            if (cells.Length <= 2 && Cell(cells[0]) is { } a && Cell(cells[^1]) is { } b)
                return (Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column), Math.Max(a.Row, b.Row), Math.Max(a.Column, b.Column));
            throw new ArgumentException($"\"{address}\" is not a range such as A1:C10.", nameof(address));

            static (int Row, int Column)? Cell(string text)
            {
                int letters = 0, column = 0;
                while (letters < text.Length && letters < 4 && char.IsAsciiLetter(text[letters])) column = column * 26 + (text[letters++] & 31);
                return letters > 0 && int.TryParse(text.AsSpan(letters), NumberStyles.None, CultureInfo.InvariantCulture, out var row) && row is >= 1 and <= 1048576 && column <= 16384 ? (row, column) : null;
            }
        }

        private static string AddressOf(int top, int left, int bottom, int right) => top == bottom && left == right ? Name(top, left) : $"{Name(top, left)}:{Name(bottom, right)}";

        private static string Name(int row, int column)
        {
            var letters = "";
            for (; column > 0; column = (column - 1) / 26) letters = (char)('A' + (column - 1) % 26) + letters;
            return letters + row.ToString(CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
