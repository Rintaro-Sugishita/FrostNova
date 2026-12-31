using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FrostNova.Core.ExcelWork.SharePoint.Internal
{
    /// <summary>Sends requests to Microsoft Graph, repeats those that may be repeated and turns errors into exceptions.</summary>
    internal sealed class GraphConnection : IDisposable
    {
        private readonly Func<CancellationToken, Task<string>> _getToken;
        private readonly HttpClient _http;
        private readonly Uri _endpoint;

        public GraphConnection(Func<CancellationToken, Task<string>> getToken, SharePointOptions options)
        {
            Options = options;
            _getToken = getToken;
            _endpoint = options.Endpoint.AbsoluteUri.EndsWith('/') ? options.Endpoint : new Uri(options.Endpoint.AbsoluteUri + "/");
            if (_endpoint.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("The endpoint must use https.", nameof(options));
            _http = options.HttpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        }

        public SharePointOptions Options { get; }

        public void Dispose()
        {
            if (Options.HttpClient == null) _http.Dispose();
        }

        public Task WaitAsync(TimeSpan delay, CancellationToken cancel) => Task.Delay(delay, Options.TimeProvider, cancel);

        /// <summary>Waits 1, 2, 4 … up to 30 seconds, or as long as the server asks for.</summary>
        public Task BackOffAsync(int attempt, HttpResponseMessage? response, CancellationToken cancel)
        {
            var asked = response?.Headers.RetryAfter is not { } after ? null : after.Delta ?? after.Date - Options.TimeProvider.GetUtcNow();
            return WaitAsync(asked is { } time ? (time > TimeSpan.Zero ? time : TimeSpan.Zero) : TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(attempt, 5))), cancel);
        }

        /// <summary>The JSON a request answers with; undefined when the answer is empty.</summary>
        /// <param name="repeatable">False when sending twice would do the thing twice.</param>
        public async Task<JsonElement> SendAsync(HttpMethod method, string path, byte[]? json = null, CancellationToken cancel = default, bool repeatable = true, params (string Name, string Value)[] headers)
        {
            using var response = await SendRawAsync(method, path, json, cancel, repeatable, headers).ConfigureAwait(false);
            return await ReadJsonAsync(response, cancel).ConfigureAwait(false);
        }

        /// <summary>As <see cref="SendAsync"/>, with the whole answer. Its content has been read.</summary>
        public async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, byte[]? json, CancellationToken cancel, bool repeatable, params (string Name, string Value)[] headers)
        {
            var url = new Uri(_endpoint, path);
            // The token must never reach another server, whatever address an answer contained.
            if (url.Scheme != _endpoint.Scheme || url.Authority != _endpoint.Authority) throw new SharePointException("The server named an address outside Microsoft Graph.");
            for (int attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(method, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _getToken(cancel).ConfigureAwait(false));
                foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
                if (json != null) request.Content = new ByteArrayContent(json) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, cancel).ConfigureAwait(false);
                }
                catch (Exception e) when (IsNetworkError(e, cancel))
                {
                    if (!repeatable) throw Unknown(e);
                    if (attempt >= Options.RequestRetries) throw NoAnswer(e);
                    await BackOffAsync(attempt, null, cancel).ConfigureAwait(false);
                    continue;
                }
                if (response.IsSuccessStatusCode) return response;
                using (response)
                {
                    var status = response.StatusCode;
                    // A server that names a time to come back has not done anything yet; otherwise nobody knows.
                    bool refused = status == HttpStatusCode.TooManyRequests || status == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter != null;
                    if (IsBusy(status) && (repeatable || refused) && attempt < Options.RequestRetries)
                    {
                        await BackOffAsync(attempt, response, cancel).ConfigureAwait(false);
                        continue;
                    }
                    if (!repeatable && !refused && (int)status >= 500) throw Unknown(await ErrorAsync(response, cancel).ConfigureAwait(false));
                    throw await ErrorAsync(response, cancel).ConfigureAwait(false);
                }
            }
        }

        /// <summary>The content of a file.</summary>
        public async Task<byte[]> DownloadAsync(string path, CancellationToken cancel)
        {
            // Answered with a redirect to an address that needs no token; HttpClient leaves the token out there.
            using var response = await SendRawAsync(HttpMethod.Get, path, null, cancel, true).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
        }

        /// <summary>Sends to an address that carries its own permission: without the token, and only once.</summary>
        public Task<HttpResponseMessage> SendWithoutTokenAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new SharePointException("The server named an address that is not secure.");
            return _http.SendAsync(request, cancel);
        }

        public static bool IsBusy(HttpStatusCode status) => (int)status is 429 or 502 or 503 or 504 or 509;

        public static bool IsNetworkError(Exception e, CancellationToken cancel) => !cancel.IsCancellationRequested && e is HttpRequestException or IOException or TaskCanceledException && !cancel.IsCancellationRequested;

        public static SharePointException NoAnswer(Exception? e) => new("SharePoint could not be reached.", inner: e);

        public static SharePointException Unknown(Exception? e) =>
            new("The connection failed while the change was being made. It is not known whether it was made; look at the file before repeating it.", (e as SharePointException)?.StatusCode ?? 0, (e as SharePointException)?.Code ?? "", e) { IsOutcomeUnknown = true };

        public static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancel)
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
            if (bytes.Length == 0) return default;
            try
            {
                using var document = JsonDocument.Parse(bytes);
                return document.RootElement.Clone();
            }
            catch (JsonException e)
            {
                throw new SharePointException("The answer of the server could not be read.", (int)response.StatusCode, inner: e);
            }
        }

        public static async Task<SharePointException> ErrorAsync(HttpResponseMessage response, CancellationToken cancel)
        {
            JsonElement body = default;
            try
            {
                body = await ReadJsonAsync(response, cancel).ConfigureAwait(false);
            }
            catch (SharePointException)
            {
                // A proxy may answer with a page of its own; the status is all there is then.
            }
            return Error((int)response.StatusCode, body);
        }

        public static SharePointException Error(int status, JsonElement body)
        {
            var (code, text) = ("", "");
            for (var error = Get(body, "error"); error.ValueKind == JsonValueKind.Object; error = Get(error, "innerError") is { ValueKind: JsonValueKind.Object } inner ? inner : Get(error, "innererror"))
            {
                if (Text(error, "code") is { Length: > 0 } c) code = c;
                if (text == "" && Text(error, "message") is { Length: > 0 } m) text = m;
            }
            var detail = (code, text) switch { ("", "") => "", ("", _) => " " + text, (_, "") => $" ({code})", _ => $" {text} ({code})" };
            if (status == 423 || Is(code, "accessConflict") || Is(code, "invalidSessionAccessConflict") || Is(code, "resourceLocked"))
                return new SharePointLockedException("The file is locked: somebody has it open, or checked it out. OpenLiveAsync can write cells while a workbook is open in Excel." + detail, status, code);
            if (status == 412 || Is(code, "nameAlreadyExists") || Is(code, "resourceModified"))
                return new SharePointConflictException((Is(code, "nameAlreadyExists") ? "A file of that name exists already." : "The file was changed by somebody else.") + detail, status, code);
            return new SharePointException(status switch
            {
                401 => "SharePoint did not accept the access token.",
                403 => "The account or the app has no permission for this.",
                404 => "The file, sheet or table was not found, or is not visible to the account.",
                507 => "The storage of the site is full.",
                _ => $"SharePoint answered with an error ({status}).",
            } + detail, status, code);
        }

        public static bool Is(string code, string other) => string.Equals(code, other, StringComparison.OrdinalIgnoreCase);

        public static JsonElement Get(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

        public static string? Text(JsonElement element, string name) => Get(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

        /// <summary>JSON written with a <see cref="Utf8JsonWriter"/>.</summary>
        public static byte[] Json(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                write(writer);
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }

        /// <summary>The token that stands for an address in "shares/…".</summary>
        public static string ShareToken(string url) => "u!" + Convert.ToBase64String(Encoding.UTF8.GetBytes(url)).TrimEnd('=').Replace('/', '_').Replace('+', '-');

        /// <summary>A path with its parts escaped.</summary>
        public static string EscapePath(string path) => string.Join('/', path.Split('/', '\\').Where(p => p != "").Select(Uri.EscapeDataString));
    }
}
