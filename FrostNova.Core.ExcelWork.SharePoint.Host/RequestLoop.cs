using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FrostNova.Core.ExcelWork.SharePoint.Host
{
    /// <summary>
    /// Reads requests, one JSON object per line, and answers each with a line. Requests run at the same time, so the answers
    /// come in the order they are ready. At the end of the input the running requests are finished.
    /// </summary>
    internal sealed class RequestLoop
    {
        /// <summary>Writes the "result" of a request.</summary>
        private delegate void Answer(Utf8JsonWriter json);

        private static readonly JsonWriterOptions _format = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private static readonly Answer _nothing = json => json.WriteNullValue();

        private readonly TextReader _input;
        private readonly TextWriter _output;
        private readonly Lock _writing = new();
        private readonly TokenStore _tokens;
        private readonly SharePointClient _client;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
        private readonly ConcurrentDictionary<string, LiveWorkbook> _workbooks = new();
        private int _lastWorkbook;

        public RequestLoop(TextReader input, TextWriter output, SharePointOptions options)
        {
            (_input, _output) = (input, output);
            _tokens = new TokenStore(() => WriteLine(json => json.WriteString("event", "tokenNeeded")), options.TimeProvider);
            _client = new SharePointClient(_tokens.GetAsync, options);
        }

        public async Task RunAsync()
        {
            using var _ = _client;
            var tasks = new List<Task>();
            while (await _input.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                tasks.RemoveAll(t => t.IsCompleted);
                tasks.Add(HandleAsync(line));
            }
            _tokens.Close();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            await Task.WhenAll(_workbooks.Values.Select(CloseAsync)).ConfigureAwait(false);
        }

        private async Task HandleAsync(string line)
        {
            JsonElement id = default;
            string method = "", key = "";
            CancellationTokenSource? cancel = null;
            try
            {
                using (var document = JsonDocument.Parse(line))
                {
                    var request = document.RootElement.Clone();
                    var fields = new Parameters(request);
                    id = fields.Get("id");
                    if (id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
                    {
                        id = default;
                        throw new ArgumentException("\"id\" must be a number or a text.");
                    }
                    method = fields.Text("method");
                    var parameters = new Parameters(fields.Find("params") ?? default);
                    var source = new CancellationTokenSource();
                    if (!_running.TryAdd(key = id.GetRawText(), source))
                    {
                        source.Dispose();
                        throw new ArgumentException("A request with this \"id\" is still running.");
                    }
                    cancel = source;
                    var answer = await RunAsync(method, parameters, cancel.Token).ConfigureAwait(false);
                    WriteLine(json =>
                    {
                        WriteId(json, id);
                        json.WritePropertyName("result");
                        answer(json);
                    });
                }
            }
            catch (Exception e)
            {
                if (e is SharePointException { StatusCode: 401 }) _tokens.Forget();
                WriteLine(json =>
                {
                    WriteId(json, id);
                    WriteError(json, e, method);
                });
            }
            finally
            {
                if (cancel != null)
                {
                    _running.TryRemove(key, out _);
                    cancel.Dispose();
                }
            }
        }

        private async Task<Answer> RunAsync(string method, Parameters p, CancellationToken cancel)
        {
            switch (method)
            {
                case "setToken":
                    _tokens.Set(p.Text("token"), p.FindTime("expiresOn"));
                    return _nothing;
                case "cancel":
                    var found = _running.TryGetValue(p.Get("id").GetRawText(), out var other);
                    try
                    {
                        other?.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        found = false;
                    }
                    return json => json.WriteBooleanValue(found);

                case "info":
                    return Describe(await FileAsync(p, cancel).ConfigureAwait(false));
                case "download":
                    return await DownloadAsync(p, cancel).ConfigureAwait(false);
                case "upload":
                    return await UploadAsync(p, cancel).ConfigureAwait(false);
                case "create":
                    return await CreateAsync(p, cancel).ConfigureAwait(false);
                case "checkOut":
                    await (await FileAsync(p, cancel).ConfigureAwait(false)).CheckOutAsync(cancel).ConfigureAwait(false);
                    return _nothing;
                case "checkIn":
                    var comment = p.FindText("comment") ?? "";
                    await (await FileAsync(p, cancel).ConfigureAwait(false)).CheckInAsync(comment, cancel).ConfigureAwait(false);
                    return _nothing;
                case "discardCheckOut":
                    await (await FileAsync(p, cancel).ConfigureAwait(false)).DiscardCheckOutAsync(cancel).ConfigureAwait(false);
                    return _nothing;

                case "openLive":
                    var opened = await (await FileAsync(p, cancel).ConfigureAwait(false)).OpenLiveAsync(cancel).ConfigureAwait(false);
                    var name = Interlocked.Increment(ref _lastWorkbook).ToString(CultureInfo.InvariantCulture);
                    _workbooks[name] = opened;
                    return json =>
                    {
                        json.WriteStartObject();
                        json.WriteString("workbook", name);
                        json.WriteEndObject();
                    };
                case "closeLive":
                    var closing = Workbook(p);
                    _workbooks.TryRemove(p.Text("workbook"), out _);
                    await CloseAsync(closing).ConfigureAwait(false);
                    return _nothing;
                case "sheetNames":
                    var names = await Workbook(p).GetSheetNamesAsync(cancel).ConfigureAwait(false);
                    return json =>
                    {
                        json.WriteStartArray();
                        foreach (var sheet in names) json.WriteStringValue(sheet);
                        json.WriteEndArray();
                    };
                case "readCells":
                    return Describe(await Workbook(p).ReadAsync(p.Text("sheet"), p.FindText("address"), cancel).ConfigureAwait(false));
                case "writeCells":
                    await Workbook(p).WriteAsync(p.Text("sheet"), p.Text("cell"), p.Grid("values", v => v), cancel).ConfigureAwait(false);
                    return _nothing;
                case "writeFormulas":
                    var formulas = p.Grid("formulas", v => v is null or string ? (string?)v : throw new ArgumentException("A formula must be a text or null."));
                    await Workbook(p).WriteFormulasAsync(p.Text("sheet"), p.Text("cell"), formulas, cancel).ConfigureAwait(false);
                    return _nothing;
                case "addRows":
                    await Workbook(p).AddRowsAsync(p.Text("table"), p.Rows("rows"), cancel).ConfigureAwait(false);
                    return _nothing;

                default:
                    throw new ArgumentException($"There is no method \"{method}\".");
            }
        }

        #region files

        private Task<SharePointFile> FileAsync(Parameters p, CancellationToken cancel)
        {
            var file = p.Get("file");
            if (file.ValueKind == JsonValueKind.String) return _client.GetFileAsync(file.GetString()!, cancel);
            var (site, path, library) = Place(file);
            return _client.GetFileAsync(site, path, library, cancel);
        }

        private static (string Site, string Path, string? Library) Place(JsonElement file)
        {
            var place = file.ValueKind == JsonValueKind.Object ? new Parameters(file) : throw new ArgumentException("\"file\" must be an address or {\"site\": …, \"path\": …}.");
            return (place.Text("site"), place.Text("path"), place.FindText("library"));
        }

        private async Task<Answer> DownloadAsync(Parameters p, CancellationToken cancel)
        {
            var target = p.FindText("saveTo");
            var file = await FileAsync(p, cancel).ConfigureAwait(false);
            var (content, version) = await file.DownloadAsync(cancel).ConfigureAwait(false);
            if (target != null) await File.WriteAllBytesAsync(target, content, cancel).ConfigureAwait(false);
            return json =>
            {
                json.WriteStartObject();
                WriteProperties(json, file, version);
                if (target == null) json.WriteBase64String("content", content);
                json.WriteEndObject();
            };
        }

        private async Task<Answer> UploadAsync(Parameters p, CancellationToken cancel)
        {
            var version = p.FindText("version");
            if ((version != null) == p.Flag("overwrite")) throw new ArgumentException("Pass the \"version\" the content is based on, or \"overwrite\": true to replace the changes of others.");
            var content = await ContentAsync(p, cancel).ConfigureAwait(false);
            var file = await FileAsync(p, cancel).ConfigureAwait(false);
            await file.SaveContentAsync(content, version, cancel).ConfigureAwait(false);
            return Describe(file);
        }

        private async Task<Answer> CreateAsync(Parameters p, CancellationToken cancel)
        {
            bool overwrite = p.Flag("overwrite");
            if (p.FindText("folder") is { } folder)
            {
                var name = p.Text("name");
                return Describe(await _client.CreateFileAsync(folder, name, await ContentAsync(p, cancel).ConfigureAwait(false), overwrite, cancel).ConfigureAwait(false));
            }
            var (site, path, library) = Place(p.Find("file") ?? throw new ArgumentException("\"folder\" and \"name\", or \"file\" is missing."));
            return Describe(await _client.CreateFileAsync(site, path, library, await ContentAsync(p, cancel).ConfigureAwait(false), overwrite, cancel).ConfigureAwait(false));
        }

        private static async Task<byte[]> ContentAsync(Parameters p, CancellationToken cancel)
        {
            var source = p.FindText("readFrom");
            if ((source != null) == (p.Find("content") != null)) throw new ArgumentException("Pass either \"readFrom\", the path of a file, or \"content\" in Base64.");
            byte[]? content;
            if (source != null) content = await File.ReadAllBytesAsync(source, cancel).ConfigureAwait(false);
            else if (p.Get("content") is not { ValueKind: JsonValueKind.String } text || !text.TryGetBytesFromBase64(out content)) throw new ArgumentException("\"content\" is not Base64.");
            return content.Length > 0 ? content : throw new ArgumentException("The content is empty.");
        }

        private static Answer Describe(SharePointFile file) => json =>
        {
            json.WriteStartObject();
            WriteProperties(json, file, file.ContentVersion);
            json.WriteEndObject();
        };

        private static void WriteProperties(Utf8JsonWriter json, SharePointFile file, string version)
        {
            json.WriteString("name", file.Name);
            json.WriteString("webUrl", file.WebUrl);
            json.WriteNumber("size", file.Size);
            if (file.LastModified is { } time) json.WriteString("lastModified", time);
            else json.WriteNull("lastModified");
            json.WriteString("lastModifiedBy", file.LastModifiedBy);
            json.WriteString("version", version);
        }

        #endregion

        #region cells

        private LiveWorkbook Workbook(Parameters p) => _workbooks.TryGetValue(p.Text("workbook"), out var workbook) ? workbook
            : throw new ArgumentException("This workbook is not open. Open it with \"openLive\".");

        private static async Task CloseAsync(LiveWorkbook workbook)
        {
            try
            {
                await workbook.DisposeAsync().ConfigureAwait(false);
            }
            catch (TokenException)
            {
                // The server ends an unused session after a few minutes.
            }
        }

        private static Answer Describe(LiveRange range) => json =>
        {
            json.WriteStartObject();
            json.WriteString("address", range.Address);
            WriteGrid(json, "values", range.Values);
            WriteGrid(json, "text", range.Text);
            WriteGrid(json, "formulas", range.Formulas);
            json.WriteEndObject();
        };

        private static void WriteGrid(Utf8JsonWriter json, string name, object?[,] cells)
        {
            json.WriteStartArray(name);
            for (int r = 0; r < cells.GetLength(0); r++)
            {
                json.WriteStartArray();
                for (int c = 0; c < cells.GetLength(1); c++)
                {
                    switch (cells[r, c])
                    {
                        case double number: json.WriteNumberValue(number); break;
                        case bool flag: json.WriteBooleanValue(flag); break;
                        case string text: json.WriteStringValue(text); break;
                        default: json.WriteNullValue(); break;
                    }
                }
                json.WriteEndArray();
            }
            json.WriteEndArray();
        }

        #endregion

        #region answers

        private static void WriteId(Utf8JsonWriter json, JsonElement id)
        {
            json.WritePropertyName("id");
            if (id.ValueKind == JsonValueKind.Undefined) json.WriteNullValue();
            else id.WriteTo(json);
        }

        private static void WriteError(Utf8JsonWriter json, Exception e, string method)
        {
            var known = e as SharePointException;
            bool canceled = e is OperationCanceledException;
            json.WriteStartObject("error");
            json.WriteString("type", e switch
            {
                SharePointConflictException => "conflict",
                SharePointLockedException => "locked",
                SharePointException => "sharePoint",
                TokenException => "token",
                OperationCanceledException => "canceled",
                ArgumentException or JsonException or ObjectDisposedException => "invalidRequest",
                IOException or UnauthorizedAccessException => "localFile",
                _ => "internal",
            });
            json.WriteString("message", canceled ? "The request was canceled." : e.Message);
            json.WriteNumber("status", known?.StatusCode ?? 0);
            json.WriteString("code", known?.Code ?? "");
            // Canceling can come too late for something that was already sent.
            json.WriteBoolean("isOutcomeUnknown", known?.IsOutcomeUnknown ?? canceled && method is not ("info" or "download" or "sheetNames" or "readCells"));
            json.WriteEndObject();
        }

        private void WriteLine(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream, _format))
            {
                json.WriteStartObject();
                write(json);
                json.WriteEndObject();
            }
            var line = System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
            lock (_writing)
            {
                _output.Write(line);
                _output.Write('\n');
                _output.Flush();
            }
        }

        #endregion
    }
}
